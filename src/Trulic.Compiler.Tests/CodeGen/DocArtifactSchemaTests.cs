using System.Text.Json;
using System.Text.Json.Nodes;
using Json.Schema;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Docs;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Tests.CodeGen;

/// <summary>
/// Validates that the JSON artifact emitted by
/// <see cref="DocumentationJsonEmitter"/> conforms to the canonical schema
/// committed at <c>docs/spec/doc-artifact.schema.json</c>. Protects
/// downstream consumers from silent shape changes: any structural drift
/// between the emitter and the schema surfaces here as a test failure,
/// forcing the schema + <c>doc-artifact.CHANGELOG.md</c> to be updated
/// alongside the emitter.
/// </summary>
public class DocArtifactSchemaTests
{
    [Fact]
    public void NumericModel_IsExplicitInMachineAndReaderArtifacts()
    {
        var module = TrulicParser.Parse("""
            module ExactDocs
            pure Third(): Rational {
              return 1 / 3

              verify "third" { () == 1 / 3 }
            }
            """);
        var analysis = SemanticAnalyzer.Analyze([module]);
        using var json = JsonDocument.Parse(DocRender.Json([module], analysis));
        Assert.Equal("exact-rational-v1", json.RootElement.GetProperty("numericModel").GetString());
        // The index states the model once for the system; no module page repeats it (#1383).
        Assert.Equal(1, System.Text.RegularExpressions.Regex.Count(DocRender.Index([module], hasRequirements: false, hasGovernance: false),
            System.Text.RegularExpressions.Regex.Escape("_Numeric model: `exact-rational-v1` (language reference §4.8)._")));
        Assert.DoesNotContain("Numeric model", DocRender.Markdown(module), StringComparison.Ordinal);
        AssertConformsToSchema(json.RootElement.GetRawText());
    }

    private static readonly string SchemaPath =
        Path.Combine(AppContext.BaseDirectory, "spec", "doc-artifact.schema.json");

    private static readonly string ExamplesDir =
        Path.Combine(AppContext.BaseDirectory, "examples");

    private static readonly string StdlibDir =
        Path.Combine(AppContext.BaseDirectory, "stdlib");

    private static JsonSchema LoadSchema()
    {
        var text = File.ReadAllText(SchemaPath);
        return JsonSchema.FromText(text);
    }

    internal static void AssertConformsToSchema(string json)
    {
        var schema = LoadSchema();
        var node = JsonNode.Parse(json);
        var result = schema.Evaluate(node, new EvaluationOptions
        {
            OutputFormat = OutputFormat.List,
            // `format` keywords are annotation-only by default in
            // JSON Schema 2020-12; this turns their validation on.
            RequireFormatValidation = true,
        });

        if (result.IsValid) return;

        // Collect the full list of detail nodes with their evaluation paths
        // so a failing test is actually actionable.
        var messages = new List<string>();
        foreach (var detail in result.Details)
        {
            if (detail.IsValid) continue;
            if (detail.Errors is null) continue;
            foreach (var err in detail.Errors)
                messages.Add($"  {detail.InstanceLocation} ({err.Key}): {err.Value}");
        }
        Assert.Fail("doc-artifact JSON failed schema validation:\n" + string.Join("\n", messages));
    }

    [Fact]
    public void Schema_FileExists_AndParsesAsJsonSchema()
    {
        Assert.True(File.Exists(SchemaPath), $"schema not found at {SchemaPath}");
        var schema = LoadSchema();
        Assert.NotNull(schema);
    }

    [Fact]
    public void ExamplesArtifact_ConformsToSchema()
    {
        var modules = Directory.EnumerateFiles(ExamplesDir, "*.trulic", SearchOption.AllDirectories)
            .OrderBy(p => p, StringComparer.Ordinal)
            .Select(p => TrulicParser.Parse(File.ReadAllText(p)))
            .ToList();
        var result = SemanticAnalyzer.Analyze(modules);
        var json = DocRender.Json(modules, result);

        AssertConformsToSchema(json);
    }

    [Fact]
    public void StdlibArtifact_ConformsToSchema()
    {
        var modules = Directory.EnumerateFiles(StdlibDir, "*.trulic", SearchOption.AllDirectories)
            .OrderBy(p => p, StringComparer.Ordinal)
            .Select(p => TrulicParser.Parse(File.ReadAllText(p)))
            .ToList();
        var result = SemanticAnalyzer.Analyze(modules);
        var json = DocRender.Json(modules, result);

        AssertConformsToSchema(json);
    }

    [Fact]
    public void EmptyModuleArtifact_ConformsToSchema()
    {
        // Sanity check for the minimum viable artifact — catches schema
        // mistakes where a field was mistakenly marked required.
        var module = TrulicParser.Parse("module Test.MinimumShape");
        var result = SemanticAnalyzer.Analyze([module]);
        var json = DocRender.Json([module], result);

        AssertConformsToSchema(json);
    }

    [Fact]
    public void ForallClaimArtifact_ConformsToSchema()
    {
        // This case keeps the schema entries for `forallClaims`,
        // `forallClaim`, `claimResult`, `forallBinding`, an ordering
        // `compares` expectation and a `law` honest, with each result a forall claim can
        // carry (#922, #1392).
        var module = TrulicParser.Parse("""
            module Test.PropertyBlocks

            pure ApplyDiscount(item: Decimal, rate: Decimal): Decimal
            {
              return item * (1.0 - rate)

              verify "discount never exceeds the input" forall (item, rate) where rate >= 0.0 {
                (item, rate) <= item
              }
              verify "fresh binding samples a domain" forall (x: Integer) {
                (item, rate) == item
              }
              verify "a law" forall (item) {
                assert it(item, 0.0) == item
              }
            }
            """);
        var result = SemanticAnalyzer.Analyze([module]);
        AssertConformsToSchema(DocRender.Json([module], result));

        var blocks = module.Declarations.OfType<FunctionDeclarationSyntax>().Single().ForallBlocks;
        string KeyOf(ForallBlockSyntax block) => DocVerificationStatus.KeyFor(
            "Test.PropertyBlocks.ApplyDiscount", DocVerificationStatus.Forall,
            block.Location.Line, block.Location.Column);
        foreach (var (first, second) in new (ClaimResult, ClaimResult)[]
                 {
                     (new ClaimResult.Proven("assumptions"), new ClaimResult.Sampled(200)),
                     (new ClaimResult.Failed(), new ClaimResult.Refused()),
                     (new ClaimResult.Unverified(), new ClaimResult.Sampled(0)),
                     (new ClaimResult.Skipped(), new ClaimResult.Proven(null)),
                 })
        {
            AssertConformsToSchema(DocRender.Json([module], result,
                claims: DocRender.Claims(new Dictionary<string, ClaimResult>
                {
                    [KeyOf(blocks[0])] = first,
                    [KeyOf(blocks[1])] = second,
                })));
        }
        // The second claim got no result, and a build that runs no claims runs none.
        AssertConformsToSchema(DocRender.Json([module], result,
            claims: DocRender.Claims(new Dictionary<string, ClaimResult> { [KeyOf(blocks[0])] = new ClaimResult.Proven(null) })));

        // A verify block never reads proven, sampled or skipped, and a forall claim never reads verified.
        foreach (var (path, wrong) in new[]
                 {
                     ("forallClaims", """{"kind":"verified"}"""),
                     ("forallClaims", """{"kind":"sampled"}"""),
                     ("forallClaims", """{"kind":"proven","cases":3}"""),
                     ("forallClaims", """{"kind":"maybe"}"""),
                 })
        {
            var node = JsonNode.Parse(DocRender.Json([module], result))!;
            node["modules"]![0]!["functions"]![0]![path]![0]!["result"] = JsonNode.Parse(wrong);
            Assert.False(Evaluate(node.ToJsonString()), wrong);
        }
    }

    [Fact]
    public void GenericDeclarationsArtifact_EmitTypeParams_AndConformToSchema()
    {
        // #399: generic shape / entity / union declarations surface their type
        // parameters in the artifact. Non-generic
        // declarations omit the field entirely.
        var module = TrulicParser.Parse("""
            module Test.Generics

            shape Page<T> {
              Items: List<T>
              PageNumber: Integer
            }

            union AsyncState<T> {
              Idle
              Loaded(Data: T)
            }

            entity Cursor<T> {
              Id: Integer
              Value: T
            }

            shape Plain {
              Name: String
            }
            """);
        var result = SemanticAnalyzer.Analyze([module]);
        var json = DocRender.Json([module], result);

        AssertConformsToSchema(json);

        var root = JsonNode.Parse(json)!;
        var mod = root["modules"]!.AsArray()[0]!;

        var page = mod["shapes"]!.AsArray().First(s => (string?)s!["name"] == "Page")!;
        Assert.Equal(new[] { "T" }, page["typeParams"]!.AsArray().Select(n => (string?)n).ToArray());

        var asyncState = mod["unions"]!.AsArray().First(u => (string?)u!["name"] == "AsyncState")!;
        Assert.Equal(new[] { "T" }, asyncState["typeParams"]!.AsArray().Select(n => (string?)n).ToArray());

        var cursor = mod["entities"]!.AsArray().First(e => (string?)e!["name"] == "Cursor")!;
        Assert.Equal(new[] { "T" }, cursor["typeParams"]!.AsArray().Select(n => (string?)n).ToArray());

        // A non-generic shape omits the field entirely.
        var plain = mod["shapes"]!.AsArray().First(s => (string?)s!["name"] == "Plain")!;
        Assert.Null(plain["typeParams"]);
    }

    [Fact]
    public void NamespacePrefixedArtifact_ConformsToSchema()
    {
        // #306: a module resolved under a trulic.json namespace prefix carries
        // the optional `emitNamespace` field — the schema must accept it
        // (additionalProperties is false, so a missing schema entry rejects
        // the artifact outright).
        var module = TrulicParser.Parse("""
            module Test.Prefixed

            shape Item {
              Id: String
            }
            """);
        var result = SemanticAnalyzer.Analyze([module]);
        var config = new Trulic.Compiler.Config.TrulicProjectConfig(
            new Dictionary<string, string>(),
            new Dictionary<string, Trulic.Compiler.Config.ConfigSeverityOverride>(),
            NamespacePrefix: "Acme.Billing");
        var json = DocRender.Json([module], result, config: config);

        AssertConformsToSchema(json);
    }

    [Fact]
    public void DeclassificationArtifact_ConformsToSchema()
    {
        // #117: return-type tags, negated tag expectations, and tagged variant
        // fields are new artifact surfaces. The schema sets
        // additionalProperties: false, so a missing schema entry for any of
        // them rejects the artifact outright.
        var module = TrulicParser.Parse("""
            module Test.Declassification

            tag PII propagates
            tag Public

            union AuditEvent {
              UserSeen(@PII Email: String)
            }

            pure Anonymize(input: @PII String): @Public String
            {
              return "REDACTED"

              verify "Declassification" {
                ("sensitive") is "REDACTED" not tagged [@PII]
              }
            }
            """);
        var result = SemanticAnalyzer.Analyze([module]);
        var json = DocRender.Json([module], result);

        AssertConformsToSchema(json);
    }

    [Fact]
    public void PatternPredicateArtifact_ConformsToSchema()
    {
        // Boolean predicate items inside `is { ... }` emit as `{ predicate }`
        // objects rather than `{ path, value }` pairs. The schema's
        // `verifyPatternItem` oneOf must admit both forms in one array.
        var module = TrulicParser.Parse("""
            module Test.PatternPredicate

            shape Order {
              Total: Decimal
              Status: String
              Items: List<String>

              example Sample {
                Total: 60.00
                Status: "Submitted"
                Items: ["widget"]
              }
            }

            pure Build(o: Order): Order
            {
              return o

              verify "constraints" {
                (Order.Sample) is {
                  Total > 50.00,
                  Status: "Submitted",
                  Items.contains("widget"),
                }
              }
            }
            """);
        var result = SemanticAnalyzer.Analyze([module]);
        var json = DocRender.Json([module], result);

        AssertConformsToSchema(json);
    }

    [Fact]
    public void VerifyPatternItem_AcceptsEitherForm_RejectsMixed()
    {
        // A pattern item is a field or a predicate, told apart by `kind`; each
        // branch admits no other key, so a mixed object matches neither.
        var item = Definition("patternItem");

        Assert.True(item.Evaluate(JsonNode.Parse("""{"kind":"field","path":"Total","value":{"kind":"shown","text":"60.00"}}""")).IsValid);
        Assert.True(item.Evaluate(JsonNode.Parse("""{"kind":"field","path":"Pin","value":{"kind":"redacted"}}""")).IsValid);
        Assert.True(item.Evaluate(JsonNode.Parse("""{"kind":"predicate","condition":{"kind":"shown","text":"Total > 50.00","type":"Boolean"}}""")).IsValid);

        Assert.False(item.Evaluate(JsonNode.Parse("""{"kind":"predicate","condition":{"kind":"redacted"},"value":{"kind":"redacted"}}""")).IsValid);
        Assert.False(item.Evaluate(JsonNode.Parse("""{"kind":"field","path":"Total"}""")).IsValid);
        Assert.False(item.Evaluate(JsonNode.Parse("""{"kind":"field","path":"Total","value":"60.00"}""")).IsValid);
        Assert.False(item.Evaluate(JsonNode.Parse("""{"path":"Total","value":{"kind":"shown","text":"60.00"}}""")).IsValid);
        Assert.False(item.Evaluate(JsonNode.Parse("{}")).IsValid);
    }

    /// <summary>
    /// Each closed set of the model (#1392) is one definition whose
    /// <c>oneOf</c> branches the <c>kind</c> discriminator tells apart, and
    /// each branch names exactly one kind: the schema's kinds are the
    /// record's cases, counted from the record and not from the schema.
    /// </summary>
    [Theory]
    [InlineData("claimResult", typeof(ClaimResult), 9)]
    [InlineData("value", typeof(DocValue), 2)]
    [InlineData("expected", typeof(DocExpected), 4)]
    [InlineData("patternItem", typeof(DocPatternItem), 2)]
    public void ClosedSet_IsOneOfItsKinds(string definition, Type set, int cases)
    {
        using var schema = JsonDocument.Parse(File.ReadAllText(SchemaPath));
        var branches = schema.RootElement.GetProperty("$defs").GetProperty(definition).GetProperty("oneOf").EnumerateArray().ToList();
        var kinds = branches.Select(branch => branch.GetProperty("properties").GetProperty("kind").GetProperty("const").GetString()).ToList();
        var nested = set.GetNestedTypes().Where(type => type.IsSubclassOf(set))
            .Select(type => JsonNamingPolicy.CamelCase.ConvertName(type.Name)).ToList();

        Assert.Equal(cases, nested.Count);
        Assert.Equal(nested.Order(StringComparer.Ordinal), kinds.Order(StringComparer.Ordinal));
        Assert.All(branches, branch => Assert.Contains("kind", branch.GetProperty("required").EnumerateArray().Select(r => r.GetString())));
        Assert.All(branches, branch => Assert.False(branch.GetProperty("additionalProperties").GetBoolean()));
    }

    [Fact]
    public void Expected_AdmitsTheFormsARowWrites_AndNoOther()
    {
        var expected = Definition("expected");
        const string value = """{"kind":"shown","text":"1"}""";

        foreach (var valid in new[]
                 {
                     $$$"""{"kind":"compares","op":"==","value":{{{value}}}}""",
                     $$$"""{"kind":"compares","op":"==","value":{{{value}}},"spelledIs":true}""",
                     $$$"""{"kind":"compares","op":"!=","value":{{{value}}},"spelledIs":true}""",
                     $$$"""{"kind":"compares","op":"<=","value":{{{value}}}}""",
                     $$$"""{"kind":"compares","op":"==","value":{{{value}}},"emits":["Paid"]}""",
                     $$$"""{"kind":"compares","op":"==","value":{{{value}}},"spelledIs":true,"tagged":{"tags":["@T"]}}""",
                     $$$"""{"kind":"compares","op":"==","value":{{{value}}},"spelledIs":true,"tagged":{"tags":["@T"],"not":true}}""",
                     """{"kind":"compares","op":"==","value":{"kind":"redacted"}}""",
                     """{"kind":"matches","items":[{"kind":"predicate","condition":{"kind":"redacted"}}]}""",
                     $$$"""{"kind":"rejects","value":{{{value}}}}""",
                 })
            Assert.True(expected.Evaluate(JsonNode.Parse(valid)).IsValid, valid);

        foreach (var invalid in new[]
                 {
                     // `is` spells `==` or `!=` only.
                     $$$"""{"kind":"compares","op":"<","value":{{{value}}},"spelledIs":true}""",
                     // `emits` follows `==`, never `is`.
                     $$$"""{"kind":"compares","op":"==","value":{{{value}}},"spelledIs":true,"emits":["Paid"]}""",
                     $$$"""{"kind":"compares","op":"!=","value":{{{value}}},"emits":["Paid"]}""",
                     // `tagged` follows `is`.
                     $$$"""{"kind":"compares","op":"==","value":{{{value}}},"tagged":{"tags":["@T"]}}""",
                     $$$"""{"kind":"rejects","value":{{{value}}},"emits":["Paid"]}""",
                     """{"kind":"compares","op":"==","value":"1"}""",
                     """{"kind":"unknown"}""",
                     """{"kind":"equality","value":"1"}""",
                 })
            Assert.False(expected.Evaluate(JsonNode.Parse(invalid)).IsValid, invalid);
    }

    private static JsonSchema Definition(string name)
    {
        SchemaRegistry.Global.Register(LoadSchema());
        return JsonSchema.FromText($"{{\"$ref\": \"https://trulic.dev/spec/doc-artifact.schema.json#/$defs/{name}\"}}");
    }

    private static bool Evaluate(string json) => LoadSchema().Evaluate(JsonNode.Parse(json)).IsValid;

    [Fact]
    public void UnionCase_IsATypeCaseWithItsType_OrAnInlineCaseWithItsFields()
    {
        // #1241, D8: a type case carries the type it holds and no fields; an
        // inline case carries no type.
        var schema = LoadSchema();
        SchemaRegistry.Global.Register(schema);
        var item = JsonSchema.FromText(
            "{\"$ref\": \"https://trulic.dev/spec/doc-artifact.schema.json#/$defs/unionCase\"}");

        Assert.True(item.Evaluate(JsonNode.Parse("{\"name\":\"Card\",\"kind\":\"type\",\"type\":\"Card\"}")).IsValid);
        Assert.True(item.Evaluate(JsonNode.Parse("{\"name\":\"Cash\",\"kind\":\"inline\",\"fields\":[{\"name\":\"Amount\",\"type\":\"Integer\"}]}")).IsValid);
        Assert.True(item.Evaluate(JsonNode.Parse("{\"name\":\"Pending\",\"kind\":\"inline\"}")).IsValid);

        Assert.False(item.Evaluate(JsonNode.Parse("{\"name\":\"Card\",\"kind\":\"type\"}")).IsValid);
        Assert.False(item.Evaluate(JsonNode.Parse("{\"name\":\"Card\",\"kind\":\"type\",\"type\":\"Card\",\"fields\":[]}")).IsValid);
        Assert.False(item.Evaluate(JsonNode.Parse("{\"name\":\"Cash\",\"kind\":\"inline\",\"type\":\"Cash\"}")).IsValid);
        Assert.False(item.Evaluate(JsonNode.Parse("{\"name\":\"Cash\",\"kind\":\"other\"}")).IsValid);
    }

    [Fact]
    public void TransitionVerifies_TagsAndImplementBlocks_Redaction_ConformToSchema()
    {
        // #504 / #408 / #406: transition-level verify blocks and the
        // transitions block's `using [...]` clause, shape/entity-level tags,
        // `implement` blocks, and the `{ path, redacted: true }` example
        // assignment form are all new artifact surfaces. The schema sets
        // additionalProperties: false, so a missing schema entry for any of
        // them rejects the artifact outright.
        var module = TrulicParser.Parse("""
            module Test.DocSurfaceSchema

            tag Secret propagates redacts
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
              @Secret
              ApiKey: String

              example Standard {
                Owner: "alice"
                ApiKey: "sk-super-secret"
              }
            }

            @DataOwner(Team: "Billing")
            entity Job : Billable {
              Id: Uuid
              Status: Status
              GrandTotal: Decimal

              implement Billable {
                Total = GrandTotal
              }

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
                GrandTotal: 10.00
              }
            }
            """);
        var result = SemanticAnalyzer.Analyze([module]);
        var json = DocRender.Json([module], result);

        AssertConformsToSchema(json);
    }

    [Fact]
    public void ExampleAssignment_AcceptsValueOrRedacted_RejectsMixed()
    {
        // An assignment's value is shown or redacted (#406, ADR-0017, #1392):
        // a redacted value has no text and no type, and nothing else marks it.
        var item = Definition("exampleAssignment");

        Assert.True(item.Evaluate(JsonNode.Parse("""{"path":"Owner","value":{"kind":"shown","text":"\"alice\"","type":"String"}}""")).IsValid);
        Assert.True(item.Evaluate(JsonNode.Parse("""{"path":"Age","value":{"kind":"shown","text":"5"},"inferredType":"Integer"}""")).IsValid);
        Assert.True(item.Evaluate(JsonNode.Parse("""{"path":"ApiKey","value":{"kind":"redacted"}}""")).IsValid);

        Assert.False(item.Evaluate(JsonNode.Parse("""{"path":"ApiKey","value":{"kind":"redacted","text":"x"}}""")).IsValid);
        Assert.False(item.Evaluate(JsonNode.Parse("""{"path":"ApiKey","value":{"kind":"redacted"},"inferredType":"String"}""")).IsValid);
        Assert.False(item.Evaluate(JsonNode.Parse("""{"path":"ApiKey","redacted":true}""")).IsValid);
        Assert.False(item.Evaluate(JsonNode.Parse("""{"path":"ApiKey","value":"x"}""")).IsValid);
        Assert.False(item.Evaluate(JsonNode.Parse("""{"path":"ApiKey"}""")).IsValid);
        Assert.False(item.Evaluate(JsonNode.Parse("{}")).IsValid);
    }

    [Fact]
    public void Example_AcceptsDocs_RejectsLegacyDescription()
    {
        var schema = LoadSchema();
        SchemaRegistry.Global.Register(schema);
        var item = JsonSchema.FromText(
            "{\"$ref\": \"https://trulic.dev/spec/doc-artifact.schema.json#/$defs/example\"}");

        Assert.True(item.Evaluate(JsonNode.Parse("{\"name\":\"Standard\",\"docs\":\"Canonical fixture.\"}")).IsValid);
        Assert.False(item.Evaluate(JsonNode.Parse("{\"name\":\"Standard\",\"description\":\"Legacy fixture.\"}")).IsValid);
    }

    [Fact]
    public void SchemaVersion_IsTheModelVersionAndHeadsTheChangelog()
    {
        // The schema pins the version DocSystem.ArtifactVersion writes, and
        // the newest CHANGELOG entry is that version's: a bump without an
        // entry, or an entry without a bump, goes red here.
        var version = JsonDocument.Parse(File.ReadAllText(SchemaPath)).RootElement
            .GetProperty("properties")
            .GetProperty("version");
        Assert.Equal(DocSystem.ArtifactVersion, version.GetProperty("const").GetString());

        var changelog = Path.Combine(GoldenFile.RepoRoot(), "docs", "spec", "doc-artifact.CHANGELOG.md");
        var newest = File.ReadLines(changelog).First(line => line.StartsWith("## ", StringComparison.Ordinal));
        Assert.StartsWith($"## {DocSystem.ArtifactVersion} — ", newest);
    }

    [Fact]
    public void BuildStatusSchema_RejectsFailureFieldsOnPassed_AndEnforcesBlockedByOnUnavailable()
    {
        var schema = LoadSchema();
        SchemaRegistry.Global.Register(schema);
        var buildSchema = JsonSchema.FromText(
            "{\"$ref\": \"https://trulic.dev/spec/doc-artifact.schema.json#/$defs/buildStatus\"}");
        var unavailableSchema = JsonSchema.FromText(
            "{\"$ref\": \"https://trulic.dev/spec/doc-artifact.schema.json#/$defs/unavailableModule\"}");

        Assert.True(buildSchema.Evaluate(JsonNode.Parse("""{"outcome":"passed"}""")).IsValid);
        Assert.False(buildSchema.Evaluate(JsonNode.Parse("""{"outcome":"passed","reasons":["x"]}""")).IsValid);
        Assert.True(buildSchema.Evaluate(JsonNode.Parse("""{"outcome":"failed","reasons":["1 module(s) failed to compile"]}""")).IsValid);

        Assert.True(unavailableSchema.Evaluate(JsonNode.Parse("""{"name":"Demo.Core","kind":"invalid","file":"Core.trulic"}""")).IsValid);
        Assert.False(unavailableSchema.Evaluate(JsonNode.Parse("""{"name":"Demo.Core","kind":"invalid","blockedBy":["X"]}""")).IsValid);
        Assert.True(unavailableSchema.Evaluate(JsonNode.Parse("""{"name":"Demo.Dep","kind":"blocked","blockedBy":["Demo.Core"]}""")).IsValid);
        Assert.False(unavailableSchema.Evaluate(JsonNode.Parse("""{"name":"Demo.Dep","kind":"blocked"}""")).IsValid);
        Assert.False(unavailableSchema.Evaluate(JsonNode.Parse("""{"name":"Demo.Dep","kind":"blocked","blockedBy":[]}""")).IsValid);
    }
}
