using System.Text.Json;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Views;
using Trulic.Compiler.Docs;
using Trulic.Compiler.CodeGen;

namespace Trulic.Compiler.Tests.CodeGen;

/// <summary>
/// Doc-emitter surfacing and disclosure tests for the launch-blocker set:
/// <list type="bullet">
/// <item>#504 — transition-level <c>verify</c> blocks and the transitions
/// block's <c>using [...]</c> capability clause appear in both emitters.</item>
/// <item>#408 — shape/entity-level tag applications and <c>implement</c>
/// blocks appear in both emitters.</item>
/// <item>#406 / ADR-0017 — <c>@Secret</c> (and any <c>redacts</c>-bearing
/// tag) sample values and verify literals are always redacted in both
/// emitters; <c>@PII</c> renders as-is.</item>
/// </list>
/// </summary>
public class DocSurfacingAndRedactionTests
{
    /// <summary>Writes a JSON element as <c>docs.json</c> does, quotes unescaped.</summary>
    private static readonly JsonSerializerOptions Relaxed = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>One fixture exercising every surface under test. The
    /// `sk-super-secret` literal is the canary: it must never appear in any
    /// emitted artifact.</summary>
    private const string Source = """
        module Test.DocSurface

        tag Secret propagates redacts
        tag PII propagates
        tag DataOwner {
          Team: String
        }

        trait Billable {
          Total: Decimal
        }

        union Status {
          Draft
          Active
        }

        @DataOwner(Team: "Compliance")
        shape Credentials {
          Owner: String
          @PII
          Email: String
          @Secret
          ApiKey: String

          example Standard {
            Owner: "alice"
            Email: "alice@example.com"
            ApiKey: "sk-super-secret"
          }
        }

        shape Invoice : Billable {
          GrandTotal: Decimal

          implement Billable {
            Total = GrandTotal
          }
        }

        entity Job {
          Id: Uuid
          Status: Status

          transitions on Status {
            using [Moment]

            Activate {
              Draft => Active
            }

            verify "activation" {
              Activate(Job.Fresh) is { Status: Status.Active }
            }
          }

          example Fresh {
            Id: "11111111-1111-1111-1111-111111111111"
            Status: Status.Draft
          }
        }

        pure CheckKey(key: @Secret String): Boolean
        {
          return true

          verify "key check" {
            ("sk-super-secret") == true
          }
        }
        """;

    private static string EmitJson(string source)
    {
        var module = TrulicParser.Parse(source);
        var result = SemanticAnalyzer.Analyze([module]);
        return DocRender.Json([module], result);
    }

    private static string EmitMarkdown(string source) =>
        DocRender.Markdown(TrulicParser.Parse(source));

    private static JsonElement FindShape(JsonDocument doc, string name)
    {
        foreach (var module in doc.RootElement.GetProperty("modules").EnumerateArray())
            foreach (var shape in module.GetProperty("shapes").EnumerateArray())
                if (shape.GetProperty("name").GetString() == name)
                    return shape;
        throw new Xunit.Sdk.XunitException($"shape '{name}' not found in artifact");
    }

    private static JsonElement FindEntity(JsonDocument doc, string name)
    {
        foreach (var module in doc.RootElement.GetProperty("modules").EnumerateArray())
            foreach (var entity in module.GetProperty("entities").EnumerateArray())
                if (entity.GetProperty("name").GetString() == name)
                    return entity;
        throw new Xunit.Sdk.XunitException($"entity '{name}' not found in artifact");
    }

    // =========================================================================
    // #504 — transition verify blocks + transition capabilities
    // =========================================================================

    [Fact]
    public void Json_TransitionGraph_SurfacesCapabilitiesAndVerifyBlocks()
    {
        using var doc = JsonDocument.Parse(EmitJson(Source));
        var graph = FindEntity(doc, "Job").GetProperty("transitionGraph");

        var capabilities = graph.GetProperty("capabilities").EnumerateArray()
            .Select(c => c.GetString()).ToList();
        Assert.Equal(["Moment"], capabilities);

        var verifications = graph.GetProperty("verifications").EnumerateArray().ToList();
        Assert.Single(verifications);
        Assert.Equal("activation", verifications[0].GetProperty("name").GetString());
        var assertions = verifications[0].GetProperty("assertions").EnumerateArray().ToList();
        Assert.Single(assertions);
        Assert.Equal(
            ["Activate(Job.Fresh)"],
            assertions[0].GetProperty("inputs").EnumerateArray().Select(i => i.GetProperty("value").GetProperty("text").GetString()).ToList());
        Assert.Equal("matches", assertions[0].GetProperty("expected").GetProperty("kind").GetString());
    }

    [Fact]
    public void Json_TransitionGraph_WithoutCapabilitiesOrVerifies_OmitsBothFields()
    {
        using var doc = JsonDocument.Parse(EmitJson("""
            module Test.Plain

            union Status {
              Draft
              Active
            }

            shape Order {
              Status: Status
              transitions on Status {
                Activate {
                  Draft => Active
                }
              }
            }
            """));
        var graph = FindShape(doc, "Order").GetProperty("transitionGraph");
        Assert.False(graph.TryGetProperty("capabilities", out _));
        Assert.False(graph.TryGetProperty("verifications", out _));
    }

    [Fact]
    public void Markdown_TransitionSection_SurfacesCapabilitiesAndVerifyBlocks()
    {
        var md = EmitMarkdown(Source);

        Assert.Contains("**Uses capabilities:** `Moment`", md);
        Assert.Contains("**Verified transitions:**", md);
        Assert.Contains("- **activation**", md);
        Assert.Contains("  - `Activate(Job.Fresh)` is { Status: Status.Active }", md);
    }

    [Fact]
    public void ARowReportsItsOwnClockAndKeepsAnOverrideOnItsCall()
    {
        const string source = """
            module Test.Clock
            contextual Read(n: Integer): Instant using [Moment] {
              return Moment
              verify "shared" { (1, Moment: "2026-02-01T10:00:00Z") == it(2) }
              verify "override" { (1) != it(1, Moment: "2026-02-01T10:00:00Z") }
            }
            """;
        using var doc = JsonDocument.Parse(EmitJson(source));
        var module = doc.RootElement.GetProperty("modules")[0];
        var rows = module.GetProperty("functions")[0].GetProperty("verifications")
            .EnumerateArray().Select(block => block.GetProperty("assertions")[0]).ToList();
        Assert.Equal(["[{\"name\":\"Moment\",\"input\":1}]", "[{\"name\":\"Moment\"}]"],
            rows.Select(row => JsonSerializer.Serialize(row.GetProperty("capabilities"))));
        Assert.Equal(["it(2)", "it(1, Moment: \"2026-02-01T10:00:00Z\")"],
            rows.Select(row => row.GetProperty("expected").GetProperty("value").GetProperty("text").GetString()));
        Assert.Equal("override", Assert.Single(module.GetProperty("trust").EnumerateArray()).GetProperty("subject").GetString());
    }

    [Fact]
    public void Collation_IsSurfacedForFunctionsAndTransitions()
    {
        const string source = """
            module Test.CollationDocs

            union Status {
              Draft
              Active
            }

            contextual Sort(values: List<String>): List<String>
              using [Collation]
            { return values.sort(value => value, Collation) }

            shape Order {
              Status: Status
              transitions on Status {
                using [Collation]
                Activate() { Draft => Active }
              }
            }
            """;

        var markdown = EmitMarkdown(source);
        Assert.Equal(2, markdown.Split("**Uses capabilities:** `Collation`").Length - 1);

        using var json = JsonDocument.Parse(EmitJson(source));
        var module = json.RootElement.GetProperty("modules")[0];
        Assert.Equal("Collation", module.GetProperty("functions")[0]
            .GetProperty("capabilities")[0].GetString());
        Assert.Equal("Collation", FindShape(json, "Order").GetProperty("transitionGraph")
            .GetProperty("capabilities")[0].GetString());
    }

    // =========================================================================
    // #408 — shape/entity-level tags and implement blocks
    // =========================================================================

    [Fact]
    public void Json_ShapeLevelTags_RenderedWithArguments()
    {
        using var doc = JsonDocument.Parse(EmitJson(Source));
        var tags = FindShape(doc, "Credentials").GetProperty("tags").EnumerateArray()
            .Select(t => (t.GetProperty("name").GetString(), t.GetProperty("text").GetString())).ToList();
        Assert.Equal([("DataOwner", "@DataOwner(Team: \"Compliance\")")], tags);
    }

    [Fact]
    public void Json_UntaggedShape_OmitsTagsProperty()
    {
        using var doc = JsonDocument.Parse(EmitJson(Source));
        Assert.False(FindShape(doc, "Invoice").TryGetProperty("tags", out _));
    }

    [Fact]
    public void Json_ImplementBlocks_SurfaceTraitFieldMappings()
    {
        using var doc = JsonDocument.Parse(EmitJson(Source));
        var blocks = FindShape(doc, "Invoice").GetProperty("implementBlocks")
            .EnumerateArray().ToList();
        Assert.Single(blocks);
        Assert.Equal("Billable", blocks[0].GetProperty("trait").GetString());
        var mappings = blocks[0].GetProperty("mappings").EnumerateArray().ToList();
        Assert.Single(mappings);
        Assert.Equal("Total", mappings[0].GetProperty("traitField").GetString());
        Assert.Equal("GrandTotal", mappings[0].GetProperty("source").GetString());
    }

    [Fact]
    public void Json_EntityLevelTags_Surface()
    {
        using var doc = JsonDocument.Parse(EmitJson("""
            module Test.EntityTags

            tag DataOwner {
              Team: String
            }

            @DataOwner(Team: "Billing")
            entity Account {
              Id: Uuid
            }
            """));
        var tags = FindEntity(doc, "Account").GetProperty("tags").EnumerateArray()
            .Select(t => (t.GetProperty("name").GetString(), t.GetProperty("text").GetString())).ToList();
        Assert.Equal([("DataOwner", "@DataOwner(Team: \"Billing\")")], tags);
    }

    [Fact]
    public void Markdown_ShapeLevelTags_AndImplementBlocks_Surface()
    {
        var md = EmitMarkdown(Source);

        Assert.Contains("**Tags:** `@DataOwner(Team: \"Compliance\")`", md);
        Assert.Contains("**Trait mappings:**", md);
        Assert.Contains("- `Billable.Total` ← `GrandTotal`", md);
    }

    [Fact]
    public void Markdown_EntityLevelTags_SurfaceOnEntityImplementBlocks()
    {
        var md = EmitMarkdown("""
            module Test.EntityTags

            tag DataOwner {
              Team: String
            }

            trait Auditable {
              CreatedBy: String
            }

            @DataOwner(Team: "Billing")
            entity Account {
              Id: Uuid
              Creator: String

              implement Auditable {
                CreatedBy = Creator
              }
            }
            """);

        Assert.Contains("**Tags:** `@DataOwner(Team: \"Billing\")`", md);
        Assert.Contains("- `Auditable.CreatedBy` ← `Creator`", md);
    }

    // =========================================================================
    // #406 / ADR-0017 — @Secret redaction, always-on; @PII rendered as-is
    // =========================================================================

    [Fact]
    public void SecretValue_NeverAppears_InMarkdownOrJson()
    {
        var md = EmitMarkdown(Source);
        var json = EmitJson(Source);

        // The governance guarantee for the flagship artifact: the tagged value
        // must be absent from the whole output, not merely from one section.
        Assert.DoesNotContain("sk-super-secret", md, StringComparison.Ordinal);
        Assert.DoesNotContain("sk-super-secret", json, StringComparison.Ordinal);
    }

    [Fact]
    public void Json_SecretExampleAssignment_FlaggedRedacted_WithNoValue()
    {
        using var doc = JsonDocument.Parse(EmitJson(Source));
        var assignments = FindShape(doc, "Credentials")
            .GetProperty("examples").EnumerateArray().Single()
            .GetProperty("assignments").EnumerateArray().ToList();

        // Assert the full mapping over all three assignments: PII and plain
        // values render as-is; only the @Secret one is redacted.
        Assert.Equal(3, assignments.Count);

        Assert.Equal(
            [
                """{"path":"Owner","value":{"kind":"shown","text":"\"alice\"","type":"String"}}""",
                """{"path":"Email","value":{"kind":"shown","text":"\"alice@example.com\"","type":"String"}}""",
                """{"path":"ApiKey","value":{"kind":"redacted"}}""",
            ],
            assignments.Select(a => JsonSerializer.Serialize(a, Relaxed)));
    }

    [Fact]
    public void Json_SecretVerifyInput_RendersRedactionPlaceholder()
    {
        using var doc = JsonDocument.Parse(EmitJson(Source));
        var function = doc.RootElement.GetProperty("modules").EnumerateArray().Single()
            .GetProperty("functions").EnumerateArray()
            .Single(f => f.GetProperty("name").GetString() == "CheckKey");
        var inputs = function.GetProperty("verifications").EnumerateArray().Single()
            .GetProperty("assertions").EnumerateArray().Single()
            .GetProperty("inputs").EnumerateArray()
            .Select(i => i.GetRawText().ReplaceLineEndings("").Replace(" ", "")).ToList();
        // The value at a redacting parameter is a redacted value, not text.
        Assert.Equal(["""{"value":{"kind":"redacted"}}"""], inputs);
    }

    [Fact]
    public void ReorderedLabelledSecretInput_KeepsItsLabelAndRedactsItsValue()
    {
        const string source = """
            module Test.LabelledSecret

            tag Secret propagates redacts

            contextual Same(plain: String, secret: @Secret String): Boolean using [Moment]
            {
              return plain == secret

              verify "labelled" {
                (secret: "leak-me-not", Moment: "2026-02-01T10:00:00Z", plain: "shown") == false
              }
            }
            """;

        var markdown = EmitMarkdown(source);
        var json = EmitJson(source);

        Assert.Contains("(secret: [redacted], Moment: \"2026-02-01T10:00:00Z\", plain: \"shown\")", markdown, StringComparison.Ordinal);
        using var doc = JsonDocument.Parse(json);
        var row = doc.RootElement.GetProperty("modules")[0].GetProperty("functions")[0].GetProperty("verifications")[0]
            .GetProperty("assertions")[0];
        var inputs = row.GetProperty("inputs");
        var capability = Assert.Single(row.GetProperty("capabilities").EnumerateArray());
        var index = capability.GetProperty("input").GetInt32();
        Assert.Equal((1, "Moment", "Moment"), (index, capability.GetProperty("name").GetString(), inputs[index].GetProperty("path").GetString()));
        Assert.Equal(
            """[{"path":"secret","value":{"kind":"redacted"}},{"path":"Moment","value":{"kind":"shown","text":"\"2026-02-01T10:00:00Z\"","type":"Instant"}},{"path":"plain","value":{"kind":"shown","text":"\"shown\"","type":"String"}}]""",
            JsonSerializer.Serialize(inputs, Relaxed));
        Assert.DoesNotContain("leak-me-not", markdown, StringComparison.Ordinal);
        Assert.DoesNotContain("leak-me-not", json, StringComparison.Ordinal);
    }

    [Fact]
    public void Markdown_SecretExampleValue_AndVerifyInput_ShowPlaceholder()
    {
        var md = EmitMarkdown(Source);

        Assert.Contains("ApiKey: [redacted]", md);
        Assert.Contains("`[redacted]` == true", md);
        // @PII renders as-is (ADR-0017): sample values are authored source.
        Assert.Contains("Email: \"alice@example.com\"", md);
    }

    [Fact]
    public void ExplicitRedaction_OtherThanSecret_AlsoRedacts()
    {
        var source = """
            module Test.Blocks

            tag Credential redacts

            shape Vault {
              @Credential
              Token: String

              example Standard {
                Token: "tok-abc-123"
              }
            }
            """;
        var md = EmitMarkdown(source);
        var json = EmitJson(source);

        Assert.DoesNotContain("tok-abc-123", md, StringComparison.Ordinal);
        Assert.DoesNotContain("tok-abc-123", json, StringComparison.Ordinal);
        Assert.Contains("Token: [redacted]", md);
    }

    [Fact]
    public void UndeclaredSecretTag_StillRedacts()
    {
        // `@Secret` redacts by name even when its declaration is missing or
        // lives in an unseen module — the guarantee cannot depend on
        // declaration visibility.
        var source = """
            module Test.Undeclared

            shape Keys {
              @Secret
              Value: String

              example Standard {
                Value: "leak-me-not"
              }
            }
            """;
        Assert.DoesNotContain("leak-me-not", EmitMarkdown(source), StringComparison.Ordinal);
        Assert.DoesNotContain("leak-me-not", EmitJson(source), StringComparison.Ordinal);
    }

    /// <summary>
    /// A verify row's literal reads its tagged fields as the placeholder, in
    /// the Markdown and the JSON alike (ADR-0017, review N20): the row's
    /// input builds a `User` whose `Pin` carries `@Secret`, and a variant
    /// built by position puts the secret at its tagged field. The pages
    /// redacted an input by the parameter it binds only, so `987654` and
    /// `4111` were printed in the rows.
    /// </summary>
    [Fact]
    public void ARowsLiteral_ReadsItsTaggedFieldsAsThePlaceholder()
    {
        var source = """
            module Test.Fields

            tag Secret propagates redacts

            shape User {
              @Secret
              Pin: Integer
              N: Integer
            }

            union Payment {
              Card(@Secret Number: Integer)
              Cash
            }

            pure Login(u: User): Integer
            {
              return u.N

              verify "login" {
                (User { Pin: 987654, N: 20 }) == 20
              }
            }

            pure Paid(p: Payment): Boolean
            {
              return true

              verify "paid" {
                (Payment.Card(4111)) == true
              }
            }
            """;
        var md = EmitMarkdown(source);
        var json = EmitJson(source);

        Assert.DoesNotContain("987654", md, StringComparison.Ordinal);
        Assert.DoesNotContain("987654", json, StringComparison.Ordinal);
        Assert.DoesNotContain("4111", md, StringComparison.Ordinal);
        Assert.DoesNotContain("4111", json, StringComparison.Ordinal);
        Assert.Contains("`User { Pin: [redacted], N: 20 }` == 20", md, StringComparison.Ordinal);
        Assert.Contains("`Payment.Card([redacted])` == true", md, StringComparison.Ordinal);
    }

    /// <summary>
    /// A not-allowed row names its state from the redacted row (#1381
    /// review): the state <c>Blocked(4111)</c> carries a <c>@Secret</c>
    /// field, so the sentence and <c>notAllowed.state</c> read the
    /// placeholder, not the number.
    /// </summary>
    [Fact]
    public void ANotAllowedRow_NamesItsStateWithTheTaggedFieldsRedacted()
    {
        var source = """
            module Test.Pins

            tag Secret propagates redacts

            union Lock {
              Open
              Blocked(@Secret Pin: Integer)

              transitions {
                Make: init => Open
                Close: Open => Blocked(0)

                verify "r" {
                  Close(Blocked(4111)) rejects NotAllowed
                }
              }
            }
            """;
        Assert.DoesNotContain(SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics, d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error);
        var md = EmitMarkdown(source);
        var json = EmitJson(source);

        Assert.DoesNotContain("4111", md, StringComparison.Ordinal);
        Assert.DoesNotContain("4111", json, StringComparison.Ordinal);
        using var doc = JsonDocument.Parse(json);
        var notAllowed = doc.RootElement.GetProperty("modules")[0].GetProperty("unions")[0].GetProperty("transitionGraph")
            .GetProperty("verifications")[0].GetProperty("assertions")[0].GetProperty("notAllowed");
        Assert.Equal("Blocked([redacted])", notAllowed.GetProperty("state").GetString());
    }

    /// <summary>
    /// A tag use's text reads its tagged arguments as the placeholder (#1381
    /// review): <c>Mark</c>'s <c>Key</c> carries <c>@Secret</c>, so a use
    /// that passes it a literal writes <c>@Mark(Key: [redacted])</c>.
    /// </summary>
    [Fact]
    public void ATagUse_ReadsItsTaggedArgumentsAsThePlaceholder()
    {
        var source = """
            module Test.TagArgs

            tag Secret propagates redacts

            tag Mark {
              @Secret
              Key: String
            }

            shape Box {
              @Mark(Key: "s3cr3t")
              X: Integer
            }
            """;
        var md = EmitMarkdown(source);
        var json = EmitJson(source);

        Assert.DoesNotContain("s3cr3t", md, StringComparison.Ordinal);
        Assert.DoesNotContain("s3cr3t", json, StringComparison.Ordinal);
        Assert.Contains("\"@Mark(Key: [redacted])\"", json, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("User { Pin: 987654, N: 20 }.N", "User { Pin: [redacted], N: 20 }.N", 20)]
    [InlineData("User { Pin: 987654, N: 20 }.N + 1", "User { Pin: [redacted], N: 20 }.N + 1", 21)]
    [InlineData("1 + User { Pin: 987654, N: 20 }.N", "1 + User { Pin: [redacted], N: 20 }.N", 21)]
    [InlineData("-User { Pin: 987654, N: 20 }.N", "-User { Pin: [redacted], N: 20 }.N", -20)]
    [InlineData("Read(u: User { Pin: 987654, N: 20 })", "Read(u: User { Pin: [redacted], N: 20 })", 20)]
    [InlineData("Read(User { Pin: 987654, N: 20 })", "Read(User { Pin: [redacted], N: 20 })", 20)]
    [InlineData("[User { Pin: 987654, N: 20 }].sum(u => u.N)", "[User { Pin: [redacted], N: 20 }].sum(u => u.N)", 20)]
    [InlineData("[Team { Users: [User { Pin: 987654, N: 20 }] } with { Users[0].Pin: 987654 }].sum(t => t.Users.Length)",
        "[Team { Users: [User { Pin: [redacted], N: 20 }] } with { Users[0].Pin: [redacted] }].sum(t => t.Users.Length)", 1)]
    public void CompositeRows_RedactTaggedFields_InBothDocFormats(string input, string redacted, int expected)
    {
        var expectedText = expected.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var source = $$"""
            module Test.Fields
            tag Secret propagates redacts
            shape User {
              @Secret
              Pin: Integer
              N: Integer
            }
            pure Read(u: User): Integer
            {
              return u.N

              verify "read" { (User { Pin: 1, N: 20 }) == 20 }
            }
            pure Login(n: Integer): Integer
            {
              return n

              verify "login" { ({{input}}) == {{expectedText}} }
            }

            shape Team { Users: List<User> }
            """;
        var module = TrulicParser.Parse(source);
        Assert.DoesNotContain(SemanticAnalyzer.Analyze([module]).Diagnostics, d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error);
        var md = EmitMarkdown(source).ReplaceLineEndings("\n");
        Assert.Equal(["  - `User { Pin: [redacted], N: 20 }` == 20", "  - `" + redacted + "` == " + expectedText], md.Split('\n').Where(l => l.StartsWith("  - `", StringComparison.Ordinal)).ToArray());
        using var doc = JsonDocument.Parse(EmitJson(source));
        var login = doc.RootElement.GetProperty("modules")[0].GetProperty("functions").EnumerateArray().Single(f => f.GetProperty("name").GetString() == "Login");
        var row = login.GetProperty("verifications")[0].GetProperty("assertions")[0];
        Assert.Equal(JsonSerializer.Serialize(new
        {
            inputs = new[] { new { value = new { kind = "shown", text = redacted, type = "Integer" } } }, inputTypes = new[] { "Integer" },
            expected = new { kind = "compares", op = "==", value = new { kind = "shown", text = expectedText, type = "Integer" } },
            inferred = new[] { new { value = redacted, type = "Integer" } },
            example = UnrunExample(18),
            checks = new[] { new { path = "result", by = "value" } },
        }), JsonSerializer.Serialize(row));
        Assert.DoesNotContain("987654", md, StringComparison.Ordinal);
        Assert.DoesNotContain("987654", doc.RootElement.GetRawText(), StringComparison.Ordinal);
    }

    private static object UnrunExample(int line, int column = 20, string target = "Test.Fields.Login", string entry = "Login_login") =>
        new
        {
            reference = new { target, entry, kind = "row" },
            line,
            column,
            result = new { kind = "notRun" },
            execution = "unknown",
        };

    [Fact]
    public void APredicate_RedactsTaggedComposites()
    {
        const string literal = "User { Pin: 987654, N: 20 }.N";
        const string redacted = "User { Pin: [redacted], N: 20 }.N";
        var source = $$"""
            module Test.Fields
            tag Secret propagates redacts
            shape User {
              @Secret
              Pin: Integer
              N: Integer
            }
            pure Login(n: Integer): Integer
            {
              return n;

              verify "login" { (20) is { it(20) == {{literal}} } }
            }
            """;
        var module = TrulicParser.Parse(source);
        Assert.DoesNotContain(SemanticAnalyzer.Analyze([module]).Diagnostics, d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error);
        Assert.Equal(["  - `20` is { it(20) == " + redacted + " }"], EmitMarkdown(source).ReplaceLineEndings("\n").Split('\n').Where(l => l.StartsWith("  - `", StringComparison.Ordinal)).ToArray());
        var expectedPayload = "{\"kind\":\"matches\",\"items\":[{\"kind\":\"predicate\",\"condition\":{\"kind\":\"shown\",\"text\":\"it(20) == " + redacted + "\",\"type\":\"Boolean\"}}]}";
        using var expected = JsonDocument.Parse("{\"inputs\":[{\"value\":{\"kind\":\"shown\",\"text\":\"20\",\"type\":\"Integer\"}}],\"inputTypes\":[\"Integer\"],\"expected\":" + expectedPayload + ",\"example\":" + JsonSerializer.Serialize(UnrunExample(12)) + ",\"checks\":[{\"path\":\"result\",\"by\":\"predicate\"}]}");
        using var actual = JsonDocument.Parse(EmitJson(source));
        var row = actual.RootElement.GetProperty("modules")[0].GetProperty("functions")[0].GetProperty("verifications")[0].GetProperty("assertions")[0];
        Assert.Equal(JsonSerializer.Serialize(expected.RootElement), JsonSerializer.Serialize(row));
        Assert.DoesNotContain("987654", actual.RootElement.GetRawText(), StringComparison.Ordinal);
    }

    [Fact]
    public void CompositeJsonRow_RedactsItsCompletePayload()
    {
        const string source = """
            module Test.Fields
            tag Secret propagates redacts
            shape User {
              @Secret
              Pin: Integer
              N: Integer
            }
            pure Login(n: Integer): Integer
            {
              return n

              verify "login" { (User { Pin: 987654, N: 20 }.N) == 20 }
            }
            """;
        var module = TrulicParser.Parse(source);
        Assert.DoesNotContain(SemanticAnalyzer.Analyze([module]).Diagnostics, d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error);
        using var doc = JsonDocument.Parse(EmitJson(source));
        var row = doc.RootElement.GetProperty("modules")[0].GetProperty("functions")[0].GetProperty("verifications")[0].GetProperty("assertions")[0];
        Assert.Equal(JsonSerializer.Serialize(new
        {
            inputs = new[] { new { value = new { kind = "shown", text = "User { Pin: [redacted], N: 20 }.N", type = "Integer" } } }, inputTypes = new[] { "Integer" },
            expected = new { kind = "compares", op = "==", value = new { kind = "shown", text = "20", type = "Integer" } },
            inferred = new[] { new { value = "User { Pin: [redacted], N: 20 }.N", type = "Integer" } },
            example = UnrunExample(12),
            checks = new[] { new { path = "result", by = "value" } },
        }), JsonSerializer.Serialize(row));
    }

    [Fact]
    public void ErrorVariantFields_ArePartOfTheRedactingFieldPopulation()
    {
        const string source = """
            module Test.ErrorFields
            tag Secret propagates redacts
            error SecretError { Denied(@Secret Pin: Integer) }
            pure Login(n: @Secret Integer): Integer
              rejects SecretError
            {
              if (n > 0) { reject SecretError.Denied(n) }
              return 0

              verify "login" {
                (987654) rejects SecretError.Denied(987654)
                (0) == 0
              }
            }
            """;
        var module = TrulicParser.Parse(source);
        Assert.DoesNotContain(SemanticAnalyzer.Analyze([module]).Diagnostics, d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error);
        Assert.Equal(
            ["  - `[redacted]` rejects SecretError.Denied([redacted])", "  - `[redacted]` == 0"],
            EmitMarkdown(source).ReplaceLineEndings("\n").Split('\n').Where(l => l.StartsWith("  - `", StringComparison.Ordinal)).ToArray());
        using var doc = JsonDocument.Parse(EmitJson(source));
        var rows = doc.RootElement.GetProperty("modules")[0].GetProperty("functions")[0].GetProperty("verifications")[0].GetProperty("assertions");
        using var expected = JsonDocument.Parse("""
            [{"inputs":[{"value":{"kind":"redacted"}}],"inputTypes":["Integer"],"expected":{"kind":"rejects","value":{"kind":"shown","text":"SecretError.Denied([redacted])","type":"SecretError"}}},
             {"inputs":[{"value":{"kind":"redacted"}}],"inputTypes":["Integer"],"expected":{"kind":"compares","op":"==","value":{"kind":"shown","text":"0","type":"Integer"}}}]
            """);
        string[] checks = ["""[{"path":"rejection","by":"member"},{"path":"rejection.Pin","by":"value"}]""", """[{"path":"result","by":"value"}]"""];
        var expectedRows = System.Text.Json.Nodes.JsonNode.Parse(expected.RootElement.GetRawText())!.AsArray();
        for (var i = 0; i < expectedRows.Count; i++)
        {
            expectedRows[i]!["example"] = JsonSerializer.SerializeToNode(UnrunExample(11 + i, 5, "Test.ErrorFields.Login", $"Login_login_Case{i + 1}"));
            expectedRows[i]!["checks"] = System.Text.Json.Nodes.JsonNode.Parse(checks[i]);
        }
        Assert.Equal(expectedRows.ToJsonString(), JsonSerializer.Serialize(rows));
    }

    /// <summary>A tag protects the field it is on. A field or a case of another type reads the same whether or not it shares
    /// the name, and a protected value that lands in it stays hidden.</summary>
    [Fact]
    public void ANameSharedWithAProtectedField_HidesNothingMore()
    {
        const string source = """
            module Test.Names
            tag Secret propagates redacts

            shape Card { @Secret Number: Integer }
            union Grant { Open(@Secret Code: Integer), Shut(Code: Integer) }

            shape Line {
              NUMBER: Integer
              check NUMBER > 100 rejects Small
              example Usual { NUMBER: 101 }
            }
            shape Box<T> { NUMBER: T, Inner: Card }
            shape Order { Main: Line, Lines: List<Line>, Card: Card }
            union Door { OPEN(Code: Integer), Locked }
            union Mode { Idle, Busy }

            trait Numbered { @Secret Serial: Integer }
            shape Part : Numbered {
              Serial: Integer
              implement Numbered { Serial = Serial }
            }
            trait Coded { Code: Integer }
            shape Badge : Coded {
              @Secret Plate: Integer
              implement Coded { Code = Plate }
            }
            trait Shown { NUMBER: Integer }
            shape Ticket : Shown {
              NUMBER: Integer
              implement Shown { NUMBER = NUMBER }
            }
            pure ThroughTrait(shown: Shown): Line {
              return Line { NUMBER: shown.NUMBER == 121 ? 122 : 123 }
              verify "rows" { (Ticket { NUMBER: 121 }) == Line { NUMBER: 122 } }
            }

            pure Built(n: Integer): Line {
              return Line { NUMBER: 102 }
              verify "rows" { (1) == Line { NUMBER: 102 } }
            }
            pure Copied(order: Order): Order {
              return order with { Main.NUMBER: 103, Lines[0].NUMBER: 104, Card.Number: 666001 }
              verify "rows" {
                (Order { Main: Line { NUMBER: 105 }, Lines: [Line { NUMBER: 106 }], Card: Card { Number: 666002 } }) is { Main.NUMBER: 103, Card.Number: 666001 }
                (Order { Main: Line { NUMBER: 105 }, Lines: [Line { NUMBER: 106 }], Card: Card { Number: 666002 } }) is { Main.NUMBER: > 102, Card.Number: > 666000 }
              }
            }
            pure Matched(line: Line): Integer {
              return match line {
                { NUMBER: 107 } => 1
                _ => 0
              }
              verify "rows" {
                (Line { NUMBER: 107 }) == 1
                (Line { NUMBER: 108 }) == 0
              }
            }
            pure Boxed(box: Box<Integer>): Integer {
              return match box {
                { NUMBER: 109, Inner: { Number: 666003 } } => 1
                _ => 0
              }
              verify "rows" { (Box<Integer> { NUMBER: 110, Inner: Card { Number: 666004 } }) == 0 }
            }
            pure Opened(door: Door): Door {
              return match door {
                OPEN(111) => Door.OPEN(112)
                OPEN { Code: 120 } => Door.Locked
                _ => Door.Locked
              }
              verify "rows" { (Door.OPEN(111)) == Door.OPEN(112) }
            }
            pure Granted(n: Integer): Grant {
              return n > 113 ? Grant.Open(666005) : Grant.Shut(114)
              verify "rows" { (1) == Grant.Shut(114) }
            }
            pure Taken(card: Card): Line {
              return Line { NUMBER: card.Number }
              verify "rows" { (Card { Number: 666006 }) == Line { NUMBER: 666006 } }
            }
            pure Parts(n: Integer): Part {
              return Part { Serial: 666007 }
              verify "rows" { (1) == Part { Serial: 666007 } }
            }

            shape Flow {
              State: Mode
              NUMBER: Integer
              Card: Card
              transitions on State {
                init { State: Idle, NUMBER: 115, Card: Card { Number: 666008 } }
                Go {
                  Idle => Busy when self.NUMBER > 116 with { NUMBER: 117, Card.Number: 666009 }
                  Idle => Idle
                }
                Take(pin: @Secret Integer) {
                  Busy => Idle with { NUMBER: pin }
                }
                verify "rows" {
                  Go(Flow { State: Mode.Idle, NUMBER: 118, Card: Card { Number: 666010 } }) == Flow { State: Mode.Busy, NUMBER: 117, Card: Card { Number: 666009 } }
                  Take(Flow { State: Mode.Busy, NUMBER: 119, Card: Card { Number: 666011 } }, 666012) is { NUMBER: 666012 }
                }
              }
            }
            """;
        var shared = source.Replace("NUMBER", "Number", StringComparison.Ordinal).Replace("OPEN", "Open", StringComparison.Ordinal);
        var apart = source.Replace("NUMBER", "Amount", StringComparison.Ordinal).Replace("OPEN", "Wide", StringComparison.Ordinal);
        Assert.Empty(SemanticAnalyzer.Analyze([TrulicParser.Parse(shared)]).Diagnostics.Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error));

        var markdown = EmitMarkdown(shared);
        Assert.Equal(
            EmitMarkdown(apart).Replace("Amount", "Number", StringComparison.Ordinal).Replace("Wide", "Open", StringComparison.Ordinal),
            markdown);
        Assert.DoesNotContain("666", markdown, StringComparison.Ordinal);
        Assert.DoesNotContain("666", EmitJson(shared), StringComparison.Ordinal);
        for (var number = 101; number <= 123; number++)
            Assert.True(markdown.Contains(number.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal), $"{number} is hidden:\n{markdown}");
    }

    /// <summary>A value read from a protected field stays hidden in the result and in the rest of the rule, whatever form
    /// reads it: the field can have the tag, or its shape or its trait.</summary>
    [Fact]
    public void AValueReadFromAProtectedField_StaysHidden()
    {
        const string source = """
            module Test.Reads
            tag Secret redacts

            shape Card { @Secret Number: Integer, Level: Integer }
            type Pass: Card
            trait Sided { Right: Integer }
            shape Pair : Sided {
              @Secret Number: Integer
              Left: Integer
              Right: Integer
              implement Sided { Right = Left }
            }
            shape Holder { Card: Card, Level: Integer }
            shape Sealed { @Secret Card: Card, Level: Integer }
            @Secret shape Vault { Number: Integer }
            trait Numbered { @Secret Number: Integer }
            shape Part : Numbered {
              Number: Integer
              implement Numbered { Number = Number }
              example Usual { Number: 666001 }
            }
            trait Marked { Mark: Integer }
            shape Stamp : Marked {
              @Secret Mark: Integer
              implement Marked { Mark = Mark }
            }
            trait Identified { Id: Integer }
            shape Ticket : Identified {
              @Secret Serial: Integer
              implement Identified { Id = Serial }
            }
            trait Keyed { Key: Integer }
            shape Folder : Keyed {
              Card: Card
              implement Keyed { Key = Card.Number }
            }
            trait Coded { @Secret Code: Integer }
            shape Badge : Coded {
              Plate: Integer
              implement Coded { Code = Plate }
            }
            trait Stamped { @Secret Mark: Integer }
            shape Plate { Mark: Integer, Rank: Integer }
            shape Frame : Stamped {
              Plate: Plate
              implement Stamped { Mark = Plate.Mark }
            }
            shape Line { Number: Integer }
            union Slot { Held(Card: Card), Free }

            pure Bare(card: Card): Line {
              return match card { { Number: n } => Line { Number: n } }
              verify "rows" { (Card { Number: 666002, Level: 1 }) == Line { Number: 666002 } }
            }
            pure Aliased(pass: Pass): Line {
              return match pass { { Number: n } => Line { Number: n } }
              verify "rows" { (Card { Number: 666003, Level: 1 }) == Line { Number: 666003 } }
            }
            pure Dotted(held: Holder): Line {
              return match held { { Card.Number: n } => Line { Number: n } }
              verify "rows" { (Holder { Card: Card { Number: 666004, Level: 1 }, Level: 1 }) == Line { Number: 666004 } }
            }
            pure Nested(held: Holder): Line {
              return match held { Holder { Card: { Number: n } } => Line { Number: n } }
              verify "rows" { (Holder { Card: Card { Number: 666005, Level: 1 }, Level: 1 }) == Line { Number: 666005 } }
            }
            pure InCase(slot: Slot): Line {
              return match slot {
                Held({ Number: n }) => Line { Number: n }
                Free => Line { Number: 0 }
              }
              verify "rows" { (Slot.Held(Card { Number: 666006, Level: 1 })) == Line { Number: 666006 } }
            }
            pure InOption(card: Option<Card>): Line {
              return match card {
                Some({ Number: n }) => Line { Number: n }
                None => Line { Number: 0 }
              }
              verify "rows" { (Some(Card { Number: 666007, Level: 1 })) == Line { Number: 666007 } }
            }
            pure InTable(card: Card, n: Integer): Line {
              return match (card, n) { ({ Number: k }, _) => Line { Number: k } }
              verify "rows" { (Card { Number: 666008, Level: 1 }, 1) == Line { Number: 666008 } }
            }
            pure OfShape(vault: Vault): Line {
              return match vault {
                { Number: n } when n == 666009 => Line { Number: 0 }
                { Number: n } => Line { Number: n }
              }
              verify "rows" { (Vault { Number: 666010 }) == Line { Number: 666010 } }
            }
            pure OfTrait(part: Part): Line {
              return match part {
                { Number: n } when n == 666011 => Line { Number: 0 }
                { Number: n } => Line { Number: n }
              }
              verify "rows" { (Part { Number: 666012 }) == Line { Number: 666012 } }
            }
            pure Member(part: Part): Line {
              return Line { Number: part.Number }
              verify "rows" { (Part { Number: 666013 }) == Line { Number: 666013 } }
            }
            pure Copied(n: Integer): Integer {
              let line = Line { Number: n }
              return match line { { Number: copy } => copy }
              verify "rows" { (1) == 1 }
            }
            pure Rebuilt(card: Card): Line {
              return Line { Number: Copied(card.Number) }
              verify "rows" { (Card { Number: 666017, Level: 1 }) == Line { Number: 666017 } }
            }
            pure Built(card: Card): Line {
              let built = Card { Number: 1, Level: card.Number }
              return Line { Number: built.Level }
              verify "rows" { (Card { Number: 666021, Level: 1 }) == Line { Number: 666021 } }
            }
            pure BuiltSafe(card: Card): Line {
              let built = Card { Number: card.Number, Level: 103 }
              return Line { Number: built.Level }
              verify "rows" { (Card { Number: 666022, Level: 1 }) == Line { Number: 103 } }
            }
            pure ThroughTrait(numbered: Numbered): Line {
              return Line { Number: numbered.Number }
              verify "rows" { (Part { Number: 666018 }) == Line { Number: 666018 } }
            }
            pure ThroughPublicTrait(marked: Marked): Line {
              return Line { Number: marked.Mark }
              verify "rows" { (Stamp { Mark: 666019 }) == Line { Number: 666019 } }
            }
            pure Renamed(ticket: Identified): Line {
              return Line { Number: ticket.Id }
              verify "rows" { (Ticket { Serial: 666023 }) == Line { Number: 666023 } }
            }
            pure RenamedDecision(ticket: Identified): Line {
              return Line { Number: ticket.Id == 666024 ? 1 : 0 }
              verify "rows" { (Ticket { Serial: 1 }) == Line { Number: 0 } }
            }
            pure RenamedWithin(folder: Keyed): Line {
              return Line { Number: folder.Key }
              verify "rows" { (Folder { Card: Card { Number: 666025, Level: 1 } }) == Line { Number: 666025 } }
            }
            pure GivenToTrait(badge: Badge): Line {
              return Line { Number: badge.Plate }
              verify "rows" { (Badge { Plate: 666027 }) == Line { Number: 666027 } }
            }
            pure GivenToTraitWithin(frame: Frame): Line {
              return Line { Number: frame.Plate.Mark }
              verify "rows" { (Frame { Plate: Plate { Mark: 666033, Rank: 105 } }) == Line { Number: 666033 } }
            }
            pure BesideTheGivenField(frame: Frame): Line {
              return Line { Number: frame.Plate.Rank }
              verify "rows" { (Frame { Plate: Plate { Mark: 666034, Rank: 106 } }) == Line { Number: 106 } }
            }
            pure BuiltBeside(card: Card): Line {
              let built = Pair { Number: 1, Left: card.Number, Right: 104 }
              return Line { Number: built.Right }
              verify "rows" { (Card { Number: 666028, Level: 1 }) == Line { Number: 104 } }
            }
            pure BuiltAsTrait(card: Card): Line {
              let built: Sided = Pair { Number: 1, Left: card.Number, Right: 1 }
              return Line { Number: built.Right }
              verify "rows" { (Card { Number: 666026, Level: 1 }) == Line { Number: 666026 } }
            }
            pure Shadowed(cards: List<Card>): List<Integer> {
              let item = Line { Number: 1 }
              return cards.map(item => item.Number).add(item.Number)
              verify "rows" { ([Card { Number: 666029, Level: 1 }]) == [666029, 1] }
            }
            pure ShadowedPair(cards: List<Card>, pin: @Secret Integer): List<Integer> {
              let item = Holder { Card: Card { Number: 1, Level: 1 }, Level: pin }
              let pair = Pair { Number: 1, Left: 2, Right: 3 }
              return cards.map(pair => { return pair.Number }).add(item.Card.Level).add(pair.Left)
              verify "rows" { ([Card { Number: 666030, Level: 1 }], 666031) == [666030, 1, 2] }
            }
            pure ShadowedParameter(line: Line, cards: List<Card>): List<Integer> {
              return cards.map(line => line.Number).add(line.Number)
              verify "rows" { (Line { Number: 1 }, [Card { Number: 666032, Level: 1 }]) == [666032, 1] }
            }
            pure Decided(part: Part): Line {
              return Line { Number: ThroughTrait(part).Number == 666020 ? 1 : 0 }
              verify "rows" { (Part { Number: 1 }) == Line { Number: 0 } }
            }
            pure Below(held: Sealed): Integer {
              return match held {
                { Card.Number: 666014 } => 1
                { Card.Level: 666015, Level: 102 } => 2
                _ => 0
              }
              verify "rows" { (Sealed { Card: Card { Number: 1, Level: 1 }, Level: 1 }) == 0 }
            }
            pure Public(held: Holder): Line {
              return match held { { Card.Level: n } => Line { Number: n } }
              verify "rows" { (Holder { Card: Card { Number: 666016, Level: 101 }, Level: 1 }) == Line { Number: 101 } }
            }
            """;
        Assert.Empty(SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics.Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error));

        var markdown = EmitMarkdown(source);
        Assert.Equal([], System.Text.RegularExpressions.Regex.Matches(markdown + EmitJson(source), "6660[0-9]{2}").Select(match => match.Value));
        Assert.Contains("== Line { Number: 101 }", markdown, StringComparison.Ordinal);
        Assert.Contains("== Line { Number: 103 }", markdown, StringComparison.Ordinal);
        Assert.Contains("== Line { Number: 104 }", markdown, StringComparison.Ordinal);
        Assert.Contains("`Frame { Plate: Plate { Mark: [redacted], Rank: 106 } }` == Line { Number: 106 }", markdown, StringComparison.Ordinal);
        Assert.Contains("Level: 102", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void RedactingFieldCensus_CoversEveryFieldBearingSyntaxKind()
    {
        var kinds = typeof(SyntaxView).Assembly.GetTypes()
            .Where(t => typeof(SyntaxView).IsAssignableFrom(t)
                && !t.IsAbstract
                && !typeof(PatternSyntax).IsAssignableFrom(t)
                && t.GetProperty("Fields") is not null)
            .OrderBy(t => t.Name, StringComparer.Ordinal).ToArray();
        Assert.Equal(5, kinds.Length);
        var routes = 0;
        foreach (var kind in kinds)
        {
            Assert.Equal(typeof(IReadOnlyList<FieldDeclarationSyntax>), kind.GetProperty("Fields")!.PropertyType);
            var declarations = kind.Name switch
            {
                "ShapeDeclarationSyntax" => new[] { "shape Owner { @Secret Pin: Integer }" },
                "EntityDeclarationSyntax" => ["entity Owner { Id: Integer, @Secret Pin: Integer }"],
                "TraitDeclarationSyntax" => ["trait Owner { @Secret Pin: Integer }"],
                "TagDeclarationSyntax" => ["tag Owner { @Secret Pin: Integer }"],
                "UnionVariantSyntax" => ["union Owner { Value(@Secret Pin: Integer) }", "error Owner { Value(@Secret Pin: Integer) }"],
                _ => throw new InvalidOperationException("Unclassified field-bearing syntax kind: " + kind.Name),
            };
            foreach (var declaration in declarations)
            {
                var module = TrulicParser.Parse("module Test.Census\ntag Secret propagates redacts\n" + declaration);
                Assert.DoesNotContain(SemanticAnalyzer.Analyze([module]).Diagnostics, d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error);
                Assert.True(DocRedaction.ForBoundModules(HirBinder.Bind([module])).Fields.Contains("Pin"), kind.Name);
                routes++;
            }
        }
        Assert.Equal(6, routes);
    }

    [Fact]
    public void PiiWithoutRedacts_IsNotRedacted()
    {
        // ADR-0017: plain @PII renders as-is — redaction is driven by
        // `redacts`, not by the PII name.
        var source = """
            module Test.Pii

            tag PII propagates

            shape Person {
              @PII
              Email: String

              example Standard {
                Email: "bob@example.com"
              }
            }
            """;
        var md = EmitMarkdown(source);
        Assert.Contains("Email: \"bob@example.com\"", md);
        Assert.DoesNotContain("[redacted]", md, StringComparison.Ordinal);
    }

    /// <summary>
    /// A function whose return carries <c>@Secret</c> or another
    /// tag with <c>redacts</c> returns a value the docs never show (ADR-0017,
    /// #406): each row's expected result is redacted, in a comparison of any
    /// operator, a forall claim and a pattern, with the operator, the
    /// <c>is</c> spelling and the inferred types of its other values kept.
    /// A rejection is not a returned value, so its payload stays shown, and
    /// an <c>@PII</c> or untagged return stays shown.
    /// </summary>
    [Fact]
    public void ATaggedReturn_RedactsEachRowsExpectedResult_InEveryFormat()
    {
        const string source = """
            module Test.Returns
            tag Secret propagates redacts
            tag Vault propagates redacts
            tag PII propagates
            error E { Bad(Code: Integer) }
            shape Card {
              N: Integer
              M: Integer
            }
            pure Token(n: Integer): @Secret Integer
              rejects E
            {
              if (n == 0) { reject E.Bad(31337) }
              return n * 7919

              verify "token" {
                (1) == 7919
                (2) == 15838
                (3) != 4
                (0) rejects E.Bad(31337)
              }
              verify "bound" forall (n) where n > 0 && n < 100 {
                (n) >= 7919
                assert it(n) == n * 7919
              }
            }
            pure Sealed(n: Integer): @Vault Card
            {
              return Card { N: 4111, M: 4500 }

              verify "sealed" { (1) is { N: 4111, M: > 4000 } }
            }
            pure Codes(n: Integer): @Secret List<Integer>
            {
              return []

              verify "codes" { (0) == [] }
            }
            pure Mailed(n: Integer): @PII Integer
            {
              return 6007

              verify "mailed" { (1) == 6007 }
            }
            pure Plain(n: Integer): Integer
            {
              return 5003

              verify "plain" { (1) == 5003 }
              verify "constant" forall (n) { assert it(n) == it(n + 1) || it(n) == 0 }
            }
            """;
        var module = TrulicParser.Parse(source);
        var analysis = SemanticAnalyzer.Analyze([module]);
        Assert.DoesNotContain(analysis.Diagnostics, d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error);
        var markdown = DocRender.Markdown(module, config: null, out _, inferred: DocInferredTypes.From(analysis)).ReplaceLineEndings("\n");
        var json = DocRender.Json([module], analysis);
        var html = DocRender.Html([module], [new HtmlDocPage("m-Test.Returns", "Test.Returns", markdown, "Test.Returns")], null, "");

        foreach (var (name, text) in new[] { ("markdown", markdown), ("json", json), ("html", html) })
            foreach (var secret in new[] { "7919", "15838", "4111", "4000" })
                Assert.False(text.Contains(secret, StringComparison.Ordinal), $"{name} shows {secret}");

        Assert.Equal(
            [
                "  - `1` == [redacted]",
                "  - `2` == [redacted]",
                "  - `3` != [redacted]",
                "  - `0` rejects E.Bad(31337)",
                "  - `n` >= [redacted] — inferred: `n: Integer`",
                "  - `1` is { N: [redacted], [redacted] }",
                "  - `0` == [redacted]",
                "  - `1` == 6007",
                "  - `1` == 5003",
            ],
            markdown.Split('\n').Where(l => l.StartsWith("  - `", StringComparison.Ordinal)).ToArray());
        Assert.Contains("<li><code>1</code> == [redacted]</li>", html, StringComparison.Ordinal);
        Assert.Contains("<li><code>1</code> == 6007</li>", html, StringComparison.Ordinal);

        using var doc = JsonDocument.Parse(json);
        string Rows(string function) => string.Join("\n", doc.RootElement.GetProperty("modules")[0].GetProperty("functions").EnumerateArray()
            .Single(f => f.GetProperty("name").GetString() == function)
            .EnumerateObject().Where(p => p.Name is "verifications" or "forallClaims")
            .SelectMany(p => p.Value.EnumerateArray()).SelectMany(v => v.GetProperty("assertions").EnumerateArray())
            .Select(row => JsonSerializer.Serialize(new { expected = row.GetProperty("expected"), inferred = row.TryGetProperty("inferred", out var i) ? i : default(JsonElement?) }, Relaxed)));
        const string redacted = """{"kind":"redacted"}""";
        Assert.Equal(string.Join("\n",
            $$"""{"expected":{"kind":"compares","op":"==","value":{{redacted}}},"inferred":null}""",
            $$"""{"expected":{"kind":"compares","op":"==","value":{{redacted}}},"inferred":null}""",
            $$"""{"expected":{"kind":"compares","op":"!=","value":{{redacted}}},"inferred":null}""",
            """{"expected":{"kind":"rejects","value":{"kind":"shown","text":"E.Bad(31337)","type":"E"}},"inferred":null}""",
            $$"""{"expected":{"kind":"compares","op":">=","value":{{redacted}}},"inferred":[{"value":"n","type":"Integer"}]}""",
            $$"""{"expected":{"kind":"law","condition":{{redacted}}},"inferred":null}"""), Rows("Token"));
        Assert.Equal(
            $$"""{"expected":{"kind":"matches","items":[{"kind":"field","path":"N","value":{{redacted}}},{"kind":"predicate","condition":{{redacted}}}]},"inferred":null}""",
            Rows("Sealed"));
        Assert.Equal($$"""{"expected":{"kind":"compares","op":"==","value":{{redacted}}},"inferred":null}""", Rows("Codes"));
        Assert.Equal("""{"expected":{"kind":"compares","op":"==","value":{"kind":"shown","text":"6007","type":"Integer"}},"inferred":null}""", Rows("Mailed"));
        Assert.Equal(string.Join("\n",
            """{"expected":{"kind":"compares","op":"==","value":{"kind":"shown","text":"5003","type":"Integer"}},"inferred":null}""",
            """{"expected":{"kind":"law","condition":{"kind":"shown","text":"it(n) == it(n + 1) || it(n) == 0","type":"Boolean"}},"inferred":null}"""), Rows("Plain"));
        Assert.Equal(["  - law [redacted]", "  - law `it(n) == it(n + 1) || it(n) == 0`"],
            markdown.Split('\n').Where(l => l.StartsWith("  - law", StringComparison.Ordinal)).ToArray());
        Assert.Contains("<li>law <code>it(n) == it(n + 1) || it(n) == 0</code></li>", html, StringComparison.Ordinal);
        DocArtifactSchemaTests.AssertConformsToSchema(json);
    }

    /// <summary>
    /// An example's value can build a record whose own field carries a
    /// redacting tag: <c>Holder: User { Pin: 987654, N: 2 }</c> on a field
    /// that carries no tag. The value is shown, with the tagged field read as
    /// the placeholder, in every format (ADR-0017, review N20, #1392).
    /// </summary>
    [Fact]
    public void AnExampleValue_ReadsItsTaggedFieldsAsThePlaceholder()
    {
        const string source = """
            module Test.ExampleFields
            tag Secret propagates redacts
            shape User {
              @Secret
              Pin: Integer
              N: Integer
            }
            shape Account {
              Holder: User
              Label: String

              example Standard {
                Holder: User { Pin: 987654, N: 2 }
                Label: "main"
              }
            }
            """;
        var md = EmitMarkdown(source);
        var json = EmitJson(source);

        Assert.Contains("Holder: User { Pin: [redacted], N: 2 }\n", md, StringComparison.Ordinal);
        using var doc = JsonDocument.Parse(json);
        var account = doc.RootElement.GetProperty("modules")[0].GetProperty("shapes").EnumerateArray()
            .Single(s => s.GetProperty("name").GetString() == "Account");
        Assert.Equal(
            ["User { Pin: [redacted], N: 2 }", "\"main\""],
            account.GetProperty("examples")[0].GetProperty("assignments").EnumerateArray()
                .Select(a => a.GetProperty("value").GetProperty("text").GetString()));
        Assert.DoesNotContain("987654", md, StringComparison.Ordinal);
        Assert.DoesNotContain("987654", json, StringComparison.Ordinal);
    }

    /// <summary>A tag on a shape or an entity protects the value of each field, so the guide shows the rows, the
    /// examples and the constants that it shows with the tag on each field. A type without the tag stays visible.</summary>
    [Theory]
    [InlineData("@Vault", "")]
    [InlineData("", "@Vault")]
    public void ATagOnARecord_HidesEachFieldValue_AsATagOnTheFieldDoes(string onRecord, string onField)
    {
        var source = $$"""
            module Test.WholeRecord
            tag Vault redacts
            {{onRecord}}
            shape Card {
              {{onField}} Pin: Integer
              {{onField}} Limit: Integer

              example Standard { Pin: 987654, Limit: 987655 }
            }
            {{onRecord}}
            entity Account {
              {{onField}} Id: Integer
              {{onField}} Code: Integer

              example Open { Id: 987656, Code: 987657 }
            }
            shape Holder {
              Held: Card
              Seen: Integer

              example Main { Held: Card { Pin: 987654, Limit: 987655 }, Seen: 41 }
            }
            const Default: Card = Card { Pin: 987654, Limit: 987655 }
            const Shown: Holder = Holder { Held: Default, Seen: 42 }
            pure Read(card: Card, n: Integer): Integer {
              return card.Pin + n

              verify "read" { (Card { Pin: 987654, Limit: 987655 }, 43) == 987697 }
            }
            pure Keep(account: Account, holder: Holder): Holder {
              return holder

              verify "keep" {
                (Account { Id: 987656, Code: 987657 }, Holder.Main) == Holder { Held: Card { Pin: 987654, Limit: 987655 }, Seen: 41 }
              }
            }
            """;
        var module = TrulicParser.Parse(source);
        var analysis = SemanticAnalyzer.Analyze([module]);
        Assert.DoesNotContain(analysis.Diagnostics, d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error);
        var markdown = DocRender.Markdown(module).ReplaceLineEndings("\n");
        var json = DocRender.Json([module], analysis);

        Assert.DoesNotContain("9876", markdown, StringComparison.Ordinal);
        Assert.DoesNotContain("9876", json, StringComparison.Ordinal);
        Assert.Equal(
            [
                "  - `(Card { Pin: [redacted], Limit: [redacted] }, 43)` == [redacted]",
                "  - `(Account { Id: [redacted], Code: [redacted] }, Holder.Main)` == Holder { Held: Card { Pin: [redacted], Limit: [redacted] }, Seen: 41 }",
            ],
            markdown.Split('\n').Where(l => l.StartsWith("  - `", StringComparison.Ordinal)).ToArray());
        using var doc = JsonDocument.Parse(json);
        var documented = doc.RootElement.GetProperty("modules")[0];
        static string Shown(JsonElement value) =>
            value.GetProperty("kind").GetString() == "redacted" ? "hidden" : value.GetProperty("text").GetString()!;
        string[] Examples(string kind) => [.. documented.GetProperty(kind).EnumerateArray()
            .SelectMany(type => type.GetProperty("examples").EnumerateArray())
            .SelectMany(example => example.GetProperty("assignments").EnumerateArray())
            .Select(field => field.GetProperty("path").GetString() + " = " + Shown(field.GetProperty("value")))];
        Assert.Equal(["Pin = hidden", "Limit = hidden", "Held = Card { Pin: [redacted], Limit: [redacted] }", "Seen = 41"], Examples("shapes"));
        Assert.Equal(["Id = hidden", "Code = hidden"], Examples("entities"));
        Assert.Equal(
            ["Default = Card { Pin: [redacted], Limit: [redacted] }", "Shown = Holder { Held: Default, Seen: 42 }"],
            documented.GetProperty("constants").EnumerateArray()
                .Select(constant => constant.GetProperty("name").GetString() + " = " + Shown(constant.GetProperty("definition"))));
    }

    /// <summary>A rule that quotes a row shows the placeholder where the guide does, and keeps the other values.</summary>
    [Theory]
    [InlineData("(Account.Open) == Account { Id: 1, Pin: 987654 }", "TRULIC2222", "as in `is { Pin: [redacted] }`")]
    [InlineData("(Account { Id: 1, Pin: 987654 }) == it(Account { Id: 1, Pin: 987654 })", "TRULIC2188", "with `it(Account { Id: 1, Pin: [redacted] })`")]
    [InlineData("(Account.Open) is { Account { Id: 1, Pin: 987654 } == Account.Open }", "TRULIC2215", "`Account { Id: 1, Pin: [redacted] } == Account.Open`")]
    [InlineData("assert Account { Id: n, Pin: 987654 } == Account.Open", "TRULIC2216", "`Account { Id: n, Pin: [redacted] } == Account.Open`")]
    [InlineData("assert it(Account { Id: n, Pin: 987654 }) == it(Account { Id: n, Pin: 987654 })", "TRULIC2188", "`it(Account { Id: n, Pin: [redacted] })`")]
    public void ADiagnosticThatQuotesARow_HidesWhatTheGuideHides(string row, string code, string quoted)
    {
        var block = row.StartsWith("assert", StringComparison.Ordinal) ? "verify \"law\" forall (n: Integer)" : "verify \"row\"";
        var module = TrulicParser.Parse($$"""
            module Test.QuotedRow
            tag Vault redacts
            entity Account {
              Id: Integer
              @Vault
              Pin: Integer

              example Open { Id: 1, Pin: 987654 }
            }
            pure Same(account: Account): Account {
              return account

              {{block}} { {{row}} }
            }
            """);
        var error = Assert.Single(SemanticAnalyzer.Analyze([module]).Diagnostics, d => d.Code == code);
        Assert.Contains(quoted, error.Message + error.Help, StringComparison.Ordinal);
        Assert.DoesNotContain("987654", error.Message + error.Label + error.Help, StringComparison.Ordinal);
    }
}
