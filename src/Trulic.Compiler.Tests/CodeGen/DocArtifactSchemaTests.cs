using System.Text.Json;
using System.Text.Json.Nodes;
using Json.Schema;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;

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
            pure Third(): Rational verify "third" { () == 1 / 3 } { return 1 / 3; }
            """);
        var analysis = SemanticAnalyzer.Analyze([module]);
        using var json = JsonDocument.Parse(DocumentationJsonEmitter.Emit([module], analysis));
        Assert.Equal("exact-rational-v1", json.RootElement.GetProperty("numericModel").GetString());
        Assert.Contains("_Numeric model: `exact-rational-v1` (language reference §4.8)._", DocumentationMarkdownEmitter.Emit(module), StringComparison.Ordinal);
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
        var json = DocumentationJsonEmitter.Emit(modules, result);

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
        var json = DocumentationJsonEmitter.Emit(modules, result);

        AssertConformsToSchema(json);
    }

    [Fact]
    public void EmptyModuleArtifact_ConformsToSchema()
    {
        // Sanity check for the minimum viable artifact — catches schema
        // mistakes where a field was mistakenly marked required.
        var module = TrulicParser.Parse("module Test.MinimumShape");
        var result = SemanticAnalyzer.Analyze([module]);
        var json = DocumentationJsonEmitter.Emit([module], result);

        AssertConformsToSchema(json);
    }

    [Fact]
    public void ForallClaimArtifact_ConformsToSchema()
    {
        // This case keeps the schema entries for `forallClaims`,
        // `forallClaim`, `forallStatus`, `sampleCount`, `forallBinding`,
        // and the `comparisonOp` field honest, with each badge a forall
        // claim can carry (#922).
        var module = TrulicParser.Parse("""
            module Test.PropertyBlocks

            pure ApplyDiscount(item: Decimal, rate: Decimal): Decimal
              verify "discount never exceeds the input" forall (item, rate) where rate >= 0.0 {
                (item, rate) <= item
              }
              verify "fresh binding samples a domain" forall (x: Integer) {
                (item, rate) == item
              }
            {
              return item * (1.0 - rate);
            }
            """);
        var result = SemanticAnalyzer.Analyze([module]);
        AssertConformsToSchema(DocumentationJsonEmitter.Emit([module], result));

        var blocks = module.Declarations.OfType<FunctionDecl>().Single().ForallBlocks;
        string KeyOf(ForallBlock block) => DocVerificationStatus.KeyFor(
            "Test.PropertyBlocks.ApplyDiscount", DocVerificationStatus.Forall,
            block.Location.Line, block.Location.Column);
        foreach (var (first, second) in new[]
                 {
                     (DocVerificationStatus.Proven, DocVerificationStatus.Sampled(200)),
                     ("failed", "refused"),
                     ("unverified", DocVerificationStatus.Sampled(0)),
                     (DocVerificationStatus.Skipped, DocVerificationStatus.Proven),
                 })
        {
            AssertConformsToSchema(DocumentationJsonEmitter.Emit([module], result,
                verificationStatus: new Dictionary<string, string>
                {
                    [KeyOf(blocks[0])] = first,
                    [KeyOf(blocks[1])] = second,
                }));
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
        var json = DocumentationJsonEmitter.Emit([module], result);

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
        var json = DocumentationJsonEmitter.Emit([module], result, config: config);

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
              verify "Declassification" {
                ("sensitive") is "REDACTED" not tagged [@PII]
              }
            {
              return "REDACTED";
            }
            """);
        var result = SemanticAnalyzer.Analyze([module]);
        var json = DocumentationJsonEmitter.Emit([module], result);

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
              verify "constraints" {
                (Order.Sample) is {
                  Total > 50.00,
                  Status: "Submitted",
                  Items.contains("widget"),
                }
              }
            {
              return o;
            }
            """);
        var result = SemanticAnalyzer.Analyze([module]);
        var json = DocumentationJsonEmitter.Emit([module], result);

        AssertConformsToSchema(json);
    }

    [Fact]
    public void VerifyPatternItem_AcceptsEitherForm_RejectsMixed()
    {
        // `verifyPatternItem` is strictly either a `{ path, value }` equality or
        // a `{ predicate }` item. The oneOf branches each forbid the other's
        // keys, so a mixed object (which would otherwise slip through a oneOf
        // that only constrains `required`) matches neither branch.
        var schema = LoadSchema();
        SchemaRegistry.Global.Register(schema);
        var item = JsonSchema.FromText(
            "{\"$ref\": \"https://trulic.dev/spec/doc-artifact.schema.json#/$defs/verifyPatternItem\"}");

        Assert.True(item.Evaluate(JsonNode.Parse("{\"path\":\"Total\",\"value\":\"60.00\"}")).IsValid);
        Assert.True(item.Evaluate(JsonNode.Parse("{\"predicate\":\"Total > 50.00\"}")).IsValid);

        Assert.False(item.Evaluate(JsonNode.Parse("{\"predicate\":\"Total > 50.00\",\"value\":\"60.00\"}")).IsValid);
        Assert.False(item.Evaluate(JsonNode.Parse("{\"path\":\"Total\"}")).IsValid);
        Assert.False(item.Evaluate(JsonNode.Parse("{}")).IsValid);
    }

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

            tag Secret propagates blocks [Logging]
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
        var json = DocumentationJsonEmitter.Emit([module], result);

        AssertConformsToSchema(json);
    }

    [Fact]
    public void ExampleAssignment_AcceptsValueOrRedacted_RejectsMixed()
    {
        // `exampleAssignment` is strictly either the `{ path, value }` pair or
        // the `{ path, redacted: true }` redaction marker (#406 / ADR-0017).
        // Each oneOf branch forbids the other's keys, so a mixed object or a
        // `redacted: false` never validates.
        var schema = LoadSchema();
        SchemaRegistry.Global.Register(schema);
        var item = JsonSchema.FromText(
            "{\"$ref\": \"https://trulic.dev/spec/doc-artifact.schema.json#/$defs/exampleAssignment\"}");

        Assert.True(item.Evaluate(JsonNode.Parse("{\"path\":\"Owner\",\"value\":\"\\\"alice\\\"\"}")).IsValid);
        Assert.True(item.Evaluate(JsonNode.Parse("{\"path\":\"ApiKey\",\"redacted\":true}")).IsValid);

        Assert.False(item.Evaluate(JsonNode.Parse("{\"path\":\"ApiKey\",\"value\":\"x\",\"redacted\":true}")).IsValid);
        Assert.False(item.Evaluate(JsonNode.Parse("{\"path\":\"ApiKey\",\"redacted\":false}")).IsValid);
        Assert.False(item.Evaluate(JsonNode.Parse("{\"path\":\"ApiKey\"}")).IsValid);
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
    public void SchemaVersion_MatchesEmitterVersion()
    {
        // Force a test failure when the version constant in the emitter is
        // bumped without updating the CHANGELOG entry. The test doesn't
        // directly read the emitter constant (it's internal), but it pins
        // the schema's top-level `version` property so a change in either
        // side is visible in code review.
        var schemaText = File.ReadAllText(SchemaPath);
        var parsed = JsonDocument.Parse(schemaText);
        var version = parsed.RootElement
            .GetProperty("properties")
            .GetProperty("version");
        Assert.Equal("0.33", version.GetProperty("const").GetString());
    }
}
