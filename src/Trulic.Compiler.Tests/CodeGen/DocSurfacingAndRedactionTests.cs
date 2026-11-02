using System.Text.Json;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.CodeGen;

/// <summary>
/// Doc-emitter surfacing and disclosure tests for the launch-blocker set:
/// <list type="bullet">
/// <item>#504 — transition-level <c>verify</c> blocks and the transitions
/// block's <c>using [...]</c> capability clause appear in both emitters.</item>
/// <item>#408 — shape/entity-level tag applications and <c>implement</c>
/// blocks appear in both emitters.</item>
/// <item>#406 / ADR-0017 — <c>@Secret</c> (and any <c>blocks [...]</c>-bearing
/// tag) sample values and verify literals are always redacted in both
/// emitters; <c>@PII</c> renders as-is.</item>
/// </list>
/// </summary>
public class DocSurfacingAndRedactionTests
{
    /// <summary>One fixture exercising every surface under test. The
    /// `sk-super-secret` literal is the canary: it must never appear in any
    /// emitted artifact.</summary>
    private const string Source = """
        module Test.DocSurface

        tag Secret propagates blocks [Logging]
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
          verify "key check" {
            ("sk-super-secret") == true
          }
        {
          return true;
        }
        """;

    private static string EmitJson(string source)
    {
        var module = TrulicParser.Parse(source);
        var result = SemanticAnalyzer.Analyze([module]);
        return DocumentationJsonEmitter.Emit([module], result);
    }

    private static string EmitMarkdown(string source) =>
        DocumentationMarkdownEmitter.Emit(TrulicParser.Parse(source));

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
            assertions[0].GetProperty("inputs").EnumerateArray().Select(i => i.GetString()).ToList());
        Assert.Equal("pattern", assertions[0].GetProperty("expected").GetProperty("kind").GetString());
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
            { return values.sort(value => value, Collation); }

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
            .Select(t => t.GetString()).ToList();
        Assert.Equal(["@DataOwner(Team: \"Compliance\")"], tags);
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
            .Select(t => t.GetString()).ToList();
        Assert.Equal(["@DataOwner(Team: \"Billing\")"], tags);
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

        Assert.Equal("Owner", assignments[0].GetProperty("path").GetString());
        Assert.Equal("\"alice\"", assignments[0].GetProperty("value").GetString());
        Assert.False(assignments[0].TryGetProperty("redacted", out _));

        Assert.Equal("Email", assignments[1].GetProperty("path").GetString());
        Assert.Equal("\"alice@example.com\"", assignments[1].GetProperty("value").GetString());
        Assert.False(assignments[1].TryGetProperty("redacted", out _));

        Assert.Equal("ApiKey", assignments[2].GetProperty("path").GetString());
        Assert.True(assignments[2].GetProperty("redacted").GetBoolean());
        Assert.False(assignments[2].TryGetProperty("value", out _));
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
            .Select(i => i.GetString()).ToList();
        Assert.Equal(["[redacted]"], inputs);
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
    public void BlocksBearingTag_OtherThanSecret_AlsoRedacts()
    {
        // Any `blocks [...]`-bearing tag redacts, not just the name `Secret`.
        var source = """
            module Test.Blocks

            tag Credential propagates blocks [Logging, Docs]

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

            tag Secret propagates blocks [Logging]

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
              verify "login" {
                (User { Pin: 987654, N: 20 }) == 20
              }
            {
              return u.N;
            }

            pure Paid(p: Payment): Boolean
              verify "paid" {
                (Payment.Card(4111)) == true
              }
            {
              return true;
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

    [Fact]
    public void PiiWithoutBlocks_IsNotRedacted()
    {
        // ADR-0017: plain @PII renders as-is — redaction is driven by
        // `blocks [...]`, not by the PII name.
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
}
