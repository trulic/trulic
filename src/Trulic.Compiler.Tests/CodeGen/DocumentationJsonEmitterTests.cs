using System.Text.Json;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Docs;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.CodeGen;

public class DocumentationJsonEmitterTests
{
    private static string EmitJson(string source)
    {
        var module = TrulicParser.Parse(source);
        var result = SemanticAnalyzer.Analyze([module]);
        return DocRender.Json([module], result);
    }

    private static string EmitJson(params string[] sources)
    {
        var modules = sources.Select(TrulicParser.Parse).ToList();
        var result = SemanticAnalyzer.Analyze(modules);
        return DocRender.Json(modules, result);
    }

    private static JsonDocument ParseJson(string json) =>
        JsonDocument.Parse(json);

    /// <summary>Find an error's variants array across all modules in the artifact.</summary>
    private static JsonElement FindErrorVariants(JsonDocument doc, string errorName)
    {
        foreach (var module in doc.RootElement.GetProperty("modules").EnumerateArray())
            foreach (var error in module.GetProperty("errors").EnumerateArray())
                if (error.GetProperty("name").GetString() == errorName)
                    return error.GetProperty("variants");
        throw new Xunit.Sdk.XunitException($"error '{errorName}' not found in artifact");
    }

    // =========================================================================
    // #380: codegen-injected error variants are surfaced in the artifact so the
    // documented error surface matches what a host must actually handle.
    // =========================================================================

    [Fact]
    public void ShapeTransitionGraph_OverAnImportedUnion_CarriesStartAndFinalStates()
    {
        // The governed union resolves through the module's imports, as the
        // generated IsTerminal resolves it.
        var json = EmitJson("""
            module Test.Shared

            union Status {
              Draft
              Shipped
            }
            """, """
            module Test.Orders

            import Test.Shared { Status }

            shape Order {
              State: Status
              transitions on State {
                Make: init => Draft
                Ship: Draft => Shipped
              }
            }
            """);
        using var doc = ParseJson(json);
        var order = doc.RootElement.GetProperty("modules").EnumerateArray()
            .Single(m => m.GetProperty("name").GetString() == "Test.Orders")
            .GetProperty("shapes").EnumerateArray().Single();
        var graph = order.GetProperty("transitionGraph");

        Assert.Equal(["Draft"], graph.GetProperty("startStates").EnumerateArray().Select(e => e.GetString()));
        Assert.Equal(["Shipped"], graph.GetProperty("finalStates").EnumerateArray().Select(e => e.GetString()));
    }

    [Fact]
    public void SharedErrorUnion_AcrossTwoExterns_SurfacesSingleInjectedUnexpected()
    {
        // UserError is rejected by two externs and also referenced by a
        // non-extern consumer in another module. Codegen injects exactly one
        // `Unexpected` variant; the artifact must show it (flagged injected),
        // and exactly once — not one per extern.
        using var doc = ParseJson(EmitJson(
            """
            extern module Ext.Users impl "U.impl.cs"

            error UserError {
              NotFound
            }

            public extern Get(id: String): Result<String, UserError>
            public extern Lookup(id: String): Result<String, UserError>
            """,
            """
            module App.Consumer
            import Ext.Users

            pure Check(id: String): String
              rejects UserError
              check id.Length > 0 rejects UserError.NotFound
            {
              return id;
            }
            """));

        var variants = FindErrorVariants(doc, "UserError");
        var names = variants.EnumerateArray()
            .Select(v => v.GetProperty("name").GetString())
            .ToList();

        // Declared variant present and NOT flagged injected.
        Assert.Contains("NotFound", names);
        var declared = variants.EnumerateArray().Single(v => v.GetProperty("name").GetString() == "NotFound");
        Assert.False(declared.TryGetProperty("injected", out _));

        // Injected Unexpected present exactly once, flagged injected.
        Assert.Equal(1, names.Count(n => n == "Unexpected"));
        var unexpected = variants.EnumerateArray().Single(v => v.GetProperty("name").GetString() == "Unexpected");
        Assert.True(unexpected.GetProperty("injected").GetBoolean());
    }

    [Fact]
    public void ErrorNotRejectedByAnyExtern_HasNoInjectedVariant()
    {
        using var doc = ParseJson(EmitJson("""
            module Test.Doc
            error PlainError {
              Bad
            }
            pure Fail(n: Integer): Integer
              rejects PlainError
              check n > 0 rejects PlainError.Bad
            { return n; }
            """));

        var variants = FindErrorVariants(doc, "PlainError");
        var names = variants.EnumerateArray().Select(v => v.GetProperty("name").GetString()).ToList();
        Assert.Equal(new[] { "Bad" }, names);
        Assert.DoesNotContain(variants.EnumerateArray(), v => v.TryGetProperty("injected", out _));
    }

    // =========================================================================
    // #306: emitNamespace on the module def
    // =========================================================================

    [Fact]
    public void VerificationStatus_SurfacedOnForallClaim_WhenProvided_OmittedOtherwise()
    {
        // #407: the JSON artifact carries a per-claim `status` so a compliance
        // consumer can distinguish a refused/unverified claim from a verified one.
        var src = """
            module Test.Doc
            pure Id(n: Integer): Integer
              verify "identity" forall (n) { (n) == n }
            { return n; }
            """;
        var module = TrulicParser.Parse(src);
        var result = SemanticAnalyzer.Analyze([module]);
        var proof = module.Declarations.OfType<FunctionDecl>().Single().ForallBlocks.Single();
        var key = DocVerificationStatus.KeyFor("Test.Doc.Id", DocVerificationStatus.Forall,
            proof.Location.Line, proof.Location.Column);
        var evidenceKey = DocVerificationStatus.EvidenceKeyFor(
            "Test.Doc.Id", DocVerificationStatus.Forall, proof.Location.Line, proof.Location.Column);

        // Omitted on an AST-only artifact.
        using (var plain = ParseJson(DocRender.Json([module], result)))
        {
            var p = plain.RootElement.GetProperty("modules")[0]
                .GetProperty("functions")[0].GetProperty("forallClaims")[0];
            Assert.False(p.TryGetProperty("status", out _));
            Assert.False(p.TryGetProperty("assumptionEvidence", out _));
        }

        // Present when the status map is supplied.
        var json = DocRender.Json([module], result,
            verificationStatus: new Dictionary<string, string>
            {
                [key] = DocVerificationStatus.Proven,
                [evidenceKey] = "obligation at line 3: bounded input at line 2",
            });
        using var doc = ParseJson(json);
        var proofJson = doc.RootElement.GetProperty("modules")[0]
            .GetProperty("functions")[0].GetProperty("forallClaims")[0];
        Assert.Equal("proven", proofJson.GetProperty("status").GetString());
        Assert.False(proofJson.TryGetProperty("sampleCount", out _));
        Assert.Equal(
            "obligation at line 3: bounded input at line 2",
            proofJson.GetProperty("assumptionEvidence").GetString());
    }

    [Fact]
    public void ASampledForallClaim_WritesTheSampledStatusAndItsCaseCount()
    {
        // #922: when Z3 refuses a forall claim and the sampler holds, the
        // badge is sampled(N). The artifact splits it into a status and a count.
        var module = TrulicParser.Parse("""
            module Test.Doc
            pure Id(n: Integer): Integer
              verify "identity" forall (n) { (n) == n }
            { return n; }
            """);
        var result = SemanticAnalyzer.Analyze([module]);
        var block = module.Declarations.OfType<FunctionDecl>().Single().ForallBlocks.Single();
        var key = DocVerificationStatus.KeyFor("Test.Doc.Id", DocVerificationStatus.Forall,
            block.Location.Line, block.Location.Column);

        using var doc = ParseJson(DocRender.Json([module], result,
            verificationStatus: new Dictionary<string, string> { [key] = DocVerificationStatus.Sampled(200) }));
        var claim = doc.RootElement.GetProperty("modules")[0]
            .GetProperty("functions")[0].GetProperty("forallClaims")[0];

        Assert.Equal("sampled", claim.GetProperty("status").GetString());
        Assert.Equal(200, claim.GetProperty("sampleCount").GetInt32());
    }

    [Fact]
    public void EmitNamespace_NoPrefix_Omitted()
    {
        var json = EmitJson("module Test.Plain");
        var module = ParseJson(json).RootElement.GetProperty("modules")[0];

        Assert.False(module.TryGetProperty("emitNamespace", out _),
            "emitNamespace must be absent when the resolved namespace equals the module name");
    }

    [Fact]
    public void EmitNamespace_ConfigPrefix_Surfaced()
    {
        var module = TrulicParser.Parse("module Test.Plain");
        var result = SemanticAnalyzer.Analyze([module]);
        var config = new Trulic.Compiler.Config.TrulicProjectConfig(
            new Dictionary<string, string>(),
            new Dictionary<string, Trulic.Compiler.Config.ConfigSeverityOverride>(),
            NamespacePrefix: "Acme");

        var json = DocRender.Json([module], result, config: config);
        var moduleJson = ParseJson(json).RootElement.GetProperty("modules")[0];

        Assert.Equal("Acme.Test.Plain", moduleJson.GetProperty("emitNamespace").GetString());
        Assert.Equal("Test.Plain", moduleJson.GetProperty("name").GetString());
    }

    // =========================================================================
    // ADR-0005: extern visibility + impl binding in the doc artifact
    // =========================================================================

    [Fact]
    public void ExternModule_ImplPaths_AndPerFunctionVisibility_Surface()
    {
        var json = EmitJson("""
            extern module Standard.Security impl "Security.impl.cs"

            public extern Sha256(data: Bytes): Bytes
            extern Helper(x: Integer): Integer
            """);
        var module = ParseJson(json).RootElement.GetProperty("modules")[0];

        var implPaths = module.GetProperty("implPaths");
        Assert.Equal("Security.impl.cs", implPaths[0].GetString());

        var functions = module.GetProperty("functions");
        var byName = functions.EnumerateArray().ToDictionary(f => f.GetProperty("name").GetString()!);
        Assert.Equal("public", byName["Sha256"].GetProperty("visibility").GetString());
        Assert.Equal("internal", byName["Helper"].GetProperty("visibility").GetString());
    }

    [Fact]
    public void ReachesExtern_SurfacesForExternReachingFunction_OmittedOtherwise()
    {
        var json = EmitJson("""
            extern module Lib.Crypto impl "Crypto.impl.cs"
            public extern Hash(data: Bytes): Bytes
            """, """
            module App.Core
            import Lib.Crypto
            pure Digest(d: Bytes): Bytes { return Hash(d); }
            pure Pure(x: Integer): Integer { return x + 1; }
            """);
        var modules = ParseJson(json).RootElement.GetProperty("modules");
        var app = modules.EnumerateArray().Single(m => m.GetProperty("name").GetString() == "App.Core");
        var byName = app.GetProperty("functions").EnumerateArray()
            .ToDictionary(f => f.GetProperty("name").GetString()!);

        Assert.True(byName["Digest"].GetProperty("reachesExtern").GetBoolean());
        Assert.False(byName["Pure"].TryGetProperty("reachesExtern", out _));
    }

    [Fact]
    public void NonExternFunction_IsPublicByDefault_AndModuleOmitsImplPaths()
    {
        var json = EmitJson("""
            module Test.App
            pure Add(a: Integer, b: Integer): Integer { return a + b; }
            """);
        var module = ParseJson(json).RootElement.GetProperty("modules")[0];

        Assert.False(module.TryGetProperty("implPaths", out _));
        var add = module.GetProperty("functions")[0];
        // Every function carries its visibility since 0.30 (#1247).
        Assert.Equal("public", add.GetProperty("visibility").GetString());
    }

    [Fact]
    public void ExternFunctions_SurfaceImplicitRejects()
    {
        var json = EmitJson("""
            extern module Standard.Encoding impl "Encoding.impl.cs"

            error EncodingError {
              InvalidHexCharacter
            }

            public extern ToHex(data: Bytes): String
            public extern FromHex(text: String): Result<Bytes, EncodingError>
            """);
        var functions = ParseJson(json).RootElement.GetProperty("modules")[0].GetProperty("functions");
        var byName = functions.EnumerateArray().ToDictionary(f => f.GetProperty("name").GetString()!);

        Assert.Equal("ExternFault", byName["ToHex"].GetProperty("rejects").GetString());
        Assert.Equal("EncodingError", byName["FromHex"].GetProperty("rejects").GetString());
    }

    // =========================================================================
    // Basic structure
    // =========================================================================

    [Fact]
    public void EmptyModule_ProducesMinimalJson()
    {
        var json = EmitJson("module Test.Empty");
        var doc = ParseJson(json);
        Assert.Equal(DocSystem.ArtifactVersion, doc.RootElement.GetProperty("version").GetString());
        Assert.True(doc.RootElement.TryGetProperty("modules", out var modules));
        Assert.Equal(1, modules.GetArrayLength());
        Assert.Equal("Test.Empty", modules[0].GetProperty("name").GetString());
    }

    [Fact]
    public void Module_WithRationale_IncludesRationale()
    {
        var json = EmitJson("""
            module Test.Rationale

            rationale {
              This module demonstrates rationale blocks.
            }
            """);
        var doc = ParseJson(json);
        var module = doc.RootElement.GetProperty("modules")[0];
        Assert.True(module.TryGetProperty("rationale", out var rationale));
        Assert.Contains("demonstrates rationale", rationale.GetString());
    }

    // =========================================================================
    // Types and shapes
    // =========================================================================

    [Fact]
    public void Shape_WithFields_IncludesFieldTypes()
    {
        var json = EmitJson("""
            module Test.Shapes

            shape Product {
              Name: String
              Price: Decimal
            }
            """);
        var doc = ParseJson(json);
        var module = doc.RootElement.GetProperty("modules")[0];
        var shapes = module.GetProperty("shapes");
        Assert.Equal(1, shapes.GetArrayLength());
        var product = shapes[0];
        Assert.Equal("Product", product.GetProperty("name").GetString());
        Assert.Equal(2, product.GetProperty("fields").GetArrayLength());
    }

    [Fact]
    public void Shape_WithTags_IncludesGovernanceMetadata()
    {
        var json = EmitJson("""
            module Test.Tags

            tag PII propagates

            shape User {
              @PII
              Email: String
            }
            """);
        var doc = ParseJson(json);
        var module = doc.RootElement.GetProperty("modules")[0];
        var shapes = module.GetProperty("shapes");
        var user = shapes[0];
        var fields = user.GetProperty("fields");
        var emailField = fields[0];
        Assert.True(emailField.TryGetProperty("tags", out var tags));
        Assert.True(tags.GetArrayLength() > 0);
    }

    // =========================================================================
    // Functions and verification
    // =========================================================================

    [Fact]
    public void Function_WithVerify_IncludesVerifications()
    {
        var json = EmitJson("""
            module Test.Verify

            pure Double(n: Integer): Integer
              verify "Doubles value" {
                (2) == 4
              }
            {
              return n + n;
            }
            """);
        var doc = ParseJson(json);
        var module = doc.RootElement.GetProperty("modules")[0];
        var functions = module.GetProperty("functions");
        Assert.Equal(1, functions.GetArrayLength());
        var func = functions[0];
        Assert.Equal("Double", func.GetProperty("name").GetString());
        Assert.True(func.TryGetProperty("verifications", out var verifications));
        Assert.True(verifications.GetArrayLength() > 0);
    }

    [Fact]
    public void Function_WithFulfills_IncludesRequirementLinks()
    {
        var json = EmitJson("""
            module Test.Fulfills

            pure Calculate(n: Integer): Integer
              fulfills("SPEC-101", "GH-42")
              verify "Basic calc" {
                (5) == 10
              }
            {
              return n + n;
            }
            """);
        var doc = ParseJson(json);
        var module = doc.RootElement.GetProperty("modules")[0];
        var func = module.GetProperty("functions")[0];
        Assert.True(func.TryGetProperty("fulfills", out var fulfills));
        Assert.Equal(2, fulfills.GetArrayLength());
        Assert.Equal("SPEC-101", fulfills[0].GetString());
    }

    // =========================================================================
    // Unions
    // =========================================================================

    [Fact]
    public void Union_WithVariants_IncludesAllVariants()
    {
        var json = EmitJson("""
            module Test.Unions

            union OrderStatus {
              Draft
              Active
              Shipped
            }
            """);
        var doc = ParseJson(json);
        var module = doc.RootElement.GetProperty("modules")[0];
        var unions = module.GetProperty("unions");
        Assert.Equal(1, unions.GetArrayLength());
        var orderStatus = unions[0];
        Assert.Equal(3, orderStatus.GetProperty("variants").GetArrayLength());
    }

    [Fact]
    public void Union_WithTypeCases_ListsEveryCaseByKind_InDeclarationOrder()
    {
        var json = EmitJson("""
            module Test.Unions

            shape Card {
              Number: Integer
            }

            union Tender(Card, List<Integer>) {
              Cash(Amount: Integer)
            }
            """);
        DocArtifactSchemaTests.AssertConformsToSchema(json);
        var doc = ParseJson(json);
        var tender = doc.RootElement.GetProperty("modules")[0].GetProperty("unions")[0];
        var cases = tender.GetProperty("cases").EnumerateArray()
            .Select(c => $"{c.GetProperty("name").GetString()}:{c.GetProperty("kind").GetString()}:"
                + (c.TryGetProperty("type", out var type) ? type.GetString() : "")
                + (c.TryGetProperty("fields", out var fields) ? fields.GetArrayLength().ToString(System.Globalization.CultureInfo.InvariantCulture) : ""))
            .ToList();
        Assert.Equal(["Card:type:Card", "List<Integer>:type:List<Integer>", "Cash:inline:1"], cases);
        Assert.Equal(1, tender.GetProperty("variants").GetArrayLength());
    }

    // =========================================================================
    // Transitions
    // =========================================================================

    [Fact]
    public void Transition_IncludesStateGraph()
    {
        var json = EmitJson("""
            module Test.Transitions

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
            """);
        var doc = ParseJson(json);
        var module = doc.RootElement.GetProperty("modules")[0];
        var shapes = module.GetProperty("shapes");
        var order = shapes[0];
        Assert.True(order.TryGetProperty("transitionGraph", out var graph));
        Assert.True(graph.TryGetProperty("transitions", out var transitions));
        Assert.True(transitions.GetArrayLength() > 0);
    }

    [Fact]
    public void NeverClaims_AndFinalStates_AreInTheGraph()
    {
        var json = EmitJson("""
            module Test.Transitions

            union Status {
              Draft
              Active
              Shipped
            }

            shape Order {
              Status: Status
              transitions on Status {
                Activate: Draft => Active
                Ship: Active => Shipped
                never Shipped => Draft because "No revert"
                never ever Shipped => Active
              }
            }
            """);
        var doc = ParseJson(json);
        var graph = doc.RootElement.GetProperty("modules")[0].GetProperty("shapes")[0].GetProperty("transitionGraph");
        Assert.Equal(
            """{"finalStates":["Shipped"],"transitions":[{"from":"Draft","to":"Active","name":"Activate"},"""
            + """{"from":"Active","to":"Shipped","name":"Ship"}],"never":[{"from":["Shipped"],"to":"Draft","ever":false,"reason":"No revert"},"""
            + """{"from":["Shipped"],"to":"Active","ever":true}],"states":["Draft","Active","Shipped"]}""",
            JsonSerializer.Serialize(graph));
    }

    [Fact]
    public void UnionBlock_WritesItsGraph_WithTheEntry_AndUnchangedArrows()
    {
        var json = EmitJson("""
            module Test.Transitions

            union Door {
              Open
              Closed

              transitions {
                Build: init => Closed
                Toggle: Closed => Open
                Touch: Open => unchanged
              }
            }
            """);
        var doc = ParseJson(json);
        var union = doc.RootElement.GetProperty("modules")[0].GetProperty("unions")[0];
        Assert.Equal(
            """{"startStates":["Closed"],"finalStates":["Open"],"transitions":[{"from":"init","to":"Closed","name":"Build"},"""
            + """{"from":"Closed","to":"Open","name":"Toggle"},{"from":"Open","to":"Open","unchanged":true,"name":"Touch"}],"never":[],"states":["Open","Closed"]}""",
            JsonSerializer.Serialize(union.GetProperty("transitionGraph")));
    }

    // =========================================================================
    // Tags
    // =========================================================================

    [Fact]
    public void Tag_WithPropagates_IncludesPropagationFlag()
    {
        var json = EmitJson("""
            module Test.Tags

            tag PII propagates
            tag Public
            """);
        var doc = ParseJson(json);
        var module = doc.RootElement.GetProperty("modules")[0];
        var tags = module.GetProperty("tags");
        Assert.Equal(2, tags.GetArrayLength());
        // Find the PII tag
        var pii = tags.EnumerateArray().First(t => t.GetProperty("name").GetString() == "PII");
        Assert.True(pii.GetProperty("propagates").GetBoolean());
        var pub = tags.EnumerateArray().First(t => t.GetProperty("name").GetString() == "Public");
        Assert.False(pub.GetProperty("propagates").GetBoolean());
    }

    [Fact]
    public void Tag_WithBlocks_IncludesBlockingInfo()
    {
        var json = EmitJson("""
            module Test.Tags

            tag Secret propagates blocks [Logging]
            """);
        var doc = ParseJson(json);
        var module = doc.RootElement.GetProperty("modules")[0];
        var tag = module.GetProperty("tags")[0];
        Assert.True(tag.TryGetProperty("blocks", out var blocks));
        Assert.True(blocks.GetArrayLength() > 0);
    }

    // =========================================================================
    // Examples
    // =========================================================================

    [Fact]
    public void Example_IncludedInJson()
    {
        var json = EmitJson("""
            module Test.Examples

            shape Product {
              Name: String
              Price: Decimal

              example Standard {
                Name: "Widget"
                Price: 9.99
              }
            }
            """);
        var doc = ParseJson(json);
        var shape = doc.RootElement.GetProperty("modules")[0].GetProperty("shapes")[0];
        Assert.True(shape.TryGetProperty("examples", out var examples));
        Assert.True(examples.GetArrayLength() > 0);
    }

    [Fact]
    public void NestedBlockDocs_ArePresentAtEveryNamedOwner()
    {
        var json = EmitJson("""
            module Test.NestedDocs
            union State {
              A
              B
            }
            shape Sample {
              Status: State
              /// The standard fixture.
              example Standard { Status: State.A }
              transitions on Status {
                /// Advances the state.
                Go() { A => B }
                /// Checks the transition.
                verify "go" { Go(Sample.Standard) is { Status: State.B } }
              }
            }
            pure Identity(n: Integer): Integer
              /// Checks the function.
              verify "identity" { (1) == 1 }
            { return n; }
            """);
        using var doc = ParseJson(json);
        var module = doc.RootElement.GetProperty("modules")[0];
        var shape = module.GetProperty("shapes")[0];

        var example = shape.GetProperty("examples")[0];
        Assert.Equal("The standard fixture.", example.GetProperty("docs").GetString());
        Assert.False(example.TryGetProperty("description", out _));
        var graph = shape.GetProperty("transitionGraph");
        Assert.Equal("Advances the state.", graph.GetProperty("transitions")[0].GetProperty("docs").GetString());
        Assert.Equal("Checks the transition.", graph.GetProperty("verifications")[0].GetProperty("docs").GetString());
        Assert.Equal("Checks the function.", module.GetProperty("functions")[0]
            .GetProperty("verifications")[0].GetProperty("docs").GetString());
    }

    // =========================================================================
    // #159/#160/#161 — doc comment coverage and trait emission
    // =========================================================================

    [Fact]
    public void Shape_FieldDocs_ArePresent()
    {
        var json = EmitJson("""
            module Test.FieldDocs

            /// A cart line item.
            shape LineItem {
              /// Stock keeping unit
              Sku: String
              /// Ordered quantity
              Quantity: Integer
            }
            """);
        var doc = ParseJson(json);
        var shape = doc.RootElement.GetProperty("modules")[0].GetProperty("shapes")[0];
        Assert.Equal("A cart line item.", shape.GetProperty("docs").GetString());
        var fields = shape.GetProperty("fields");
        Assert.Equal("Stock keeping unit", fields[0].GetProperty("docs").GetString());
        Assert.Equal("Ordered quantity", fields[1].GetProperty("docs").GetString());
    }

    [Fact]
    public void Union_VariantDocs_ArePresent()
    {
        var json = EmitJson("""
            module Test.VariantDocs

            /// All possible order statuses.
            union OrderStatus {
              /// Customer is still editing
              Draft
              /// Order has been confirmed
              Confirmed
            }
            """);
        var doc = ParseJson(json);
        var union = doc.RootElement.GetProperty("modules")[0].GetProperty("unions")[0];
        Assert.Equal("All possible order statuses.", union.GetProperty("docs").GetString());
        var variants = union.GetProperty("variants");
        Assert.Equal("Customer is still editing", variants[0].GetProperty("docs").GetString());
        Assert.Equal("Order has been confirmed", variants[1].GetProperty("docs").GetString());
    }

    [Fact]
    public void Traits_AreEmittedWithDocsAndFields()
    {
        var json = EmitJson("""
            module Test.Traits

            /// Anything that can be priced.
            trait Billable {
              Total: Decimal
            }
            """);
        var doc = ParseJson(json);
        var module = doc.RootElement.GetProperty("modules")[0];
        Assert.True(module.TryGetProperty("traits", out var traits));
        Assert.Equal(1, traits.GetArrayLength());
        var billable = traits[0];
        Assert.Equal("Billable", billable.GetProperty("name").GetString());
        Assert.Equal("Anything that can be priced.", billable.GetProperty("docs").GetString());
        Assert.Equal(1, billable.GetProperty("fields").GetArrayLength());
    }

    [Fact]
    public void Shape_ImplementingTrait_ListsTraitRef()
    {
        var json = EmitJson("""
            module Test.TraitImpl

            trait Billable {
              Total: Decimal
            }

            shape LineItem : Billable {
              Total: Decimal
            }
            """);
        var doc = ParseJson(json);
        var shape = doc.RootElement.GetProperty("modules")[0].GetProperty("shapes")[0];
        Assert.True(shape.TryGetProperty("traits", out var traits));
        Assert.Equal("Billable", traits[0].GetString());
    }

    [Fact]
    public void Function_Docs_ArePresent()
    {
        var json = EmitJson("""
            module Test.FuncDocs

            /// Doubles its input.
            pure Double(n: Integer): Integer
              verify "simple" { (2) == 4 }
            {
              return n + n;
            }
            """);
        var doc = ParseJson(json);
        var func = doc.RootElement.GetProperty("modules")[0].GetProperty("functions")[0];
        Assert.Equal("Doubles its input.", func.GetProperty("docs").GetString());
    }

    // =========================================================================
    // #175 — generic type arguments preserved in emitted JSON
    // =========================================================================

    [Fact]
    public void Field_WithGenericType_PreservesTypeArguments()
    {
        var json = EmitJson("""
            module Test.Generics

            shape Audit {
              CreatedAt: Instant
              UpdatedAt: Option<Instant>
            }
            """);
        var doc = ParseJson(json);
        var fields = doc.RootElement.GetProperty("modules")[0].GetProperty("shapes")[0].GetProperty("fields");
        Assert.Equal("Instant", fields[0].GetProperty("type").GetString());
        Assert.Equal("Option<Instant>", fields[1].GetProperty("type").GetString());
    }

    [Fact]
    public void Field_WithNestedGenerics_PreservesFullShape()
    {
        var json = EmitJson("""
            module Test.NestedGenerics

            shape Index {
              Buckets: List<Map<String, Integer>>
            }
            """);
        var doc = ParseJson(json);
        var field = doc.RootElement.GetProperty("modules")[0]
            .GetProperty("shapes")[0].GetProperty("fields")[0];
        Assert.Equal("List<Map<String, Integer>>", field.GetProperty("type").GetString());
    }

    [Fact]
    public void Function_WithGenericReturnType_PreservesTypeArguments()
    {
        var json = EmitJson("""
            module Test.GenericReturn

            pure FindOne(id: Integer): Option<String>
              verify "miss" { (0) == None }
            {
              return None;
            }
            """);
        var doc = ParseJson(json);
        var func = doc.RootElement.GetProperty("modules")[0].GetProperty("functions")[0];
        Assert.Equal("Option<String>", func.GetProperty("returns").GetString());
    }

    [Fact]
    public void VariantField_WithGenericType_PreservesTypeArguments()
    {
        var json = EmitJson("""
            module Test.VariantGenerics

            union Maybe {
              Present(Items: List<Integer>)
              Absent
            }
            """);
        var doc = ParseJson(json);
        var fields = doc.RootElement.GetProperty("modules")[0]
            .GetProperty("unions")[0].GetProperty("variants")[0].GetProperty("fields");
        Assert.Equal("List<Integer>", fields[0].GetProperty("type").GetString());
    }

    // =========================================================================
    // Empty doc comments are not written as "docs": ""
    // =========================================================================

    [Fact]
    public void EmptyDocComment_DoesNotEmitDocsProperty()
    {
        // `///` followed by whitespace is parsed as a DocComment with empty/whitespace text.
        var json = EmitJson("""
            module Test.EmptyDoc

            ///
            shape Placeholder {
              Value: Integer
            }
            """);
        var doc = ParseJson(json);
        var shape = doc.RootElement.GetProperty("modules")[0].GetProperty("shapes")[0];
        Assert.False(shape.TryGetProperty("docs", out _), "Empty doc comments must not produce an empty 'docs' string");
    }

    // =========================================================================
    // Deterministic emission for committed docs/generated/ artifacts
    // =========================================================================

    [Fact]
    public void Emit_NeverWritesATimestamp()
    {
        var module = TrulicParser.Parse("module Test.Stable");
        var result = SemanticAnalyzer.Analyze([module]);
        var json = DocRender.Json([module], result);

        var doc = ParseJson(json);
        Assert.False(doc.RootElement.TryGetProperty("generatedAt", out _));
        Assert.Equal(DocSystem.ArtifactVersion, doc.RootElement.GetProperty("version").GetString());
    }

    [Fact]
    public void Emit_ProducesByteIdenticalOutput()
    {
        var module = TrulicParser.Parse("module Test.Stable");
        var result = SemanticAnalyzer.Analyze([module]);
        var first = DocRender.Json([module], result);
        var second = DocRender.Json([module], result);
        Assert.Equal(first, second);
    }

    // =========================================================================
    // #180 — type alias check clauses + rejects target
    // =========================================================================

    [Fact]
    public void TypeAlias_WithCheck_EmitsFormattedConditionAndRejects()
    {
        var json = EmitJson("""
            module Test.TypeChecks

            type Money: Decimal
              check value >= 0.0 rejects InvalidMoney("Money cannot be negative")
            """);
        var doc = ParseJson(json);
        var type = doc.RootElement.GetProperty("modules")[0].GetProperty("types")[0];
        Assert.Equal("Money", type.GetProperty("name").GetString());
        Assert.True(type.TryGetProperty("checks", out var checks));
        Assert.Equal(1, checks.GetArrayLength());
        var check = checks[0];
        Assert.Equal("value >= 0.0", check.GetProperty("condition").GetString());
        Assert.Contains("InvalidMoney", check.GetProperty("rejects").GetString());
    }

    // =========================================================================
    // #751 — an alias's rejection is scoped and carries a message; a rejects
    // clause of several channels lists each one.
    // =========================================================================

    [Fact]
    public void AliasCheck_CarriesItsScopedRejectionAndMessage()
    {
        var json = EmitJson("""
            module Test.AliasRejections

            error MathError {
              Overflow
            }

            type WireId: Integer
              check value >= 0 rejects OutOfRange("a wire id is not negative")
              check value <= 100 rejects MathError.Overflow
            """);
        var doc = ParseJson(json);
        var checks = doc.RootElement.GetProperty("modules")[0].GetProperty("types")[0].GetProperty("checks");
        Assert.Equal("WireId.OutOfRange", checks[0].GetProperty("rejection").GetString());
        Assert.Equal("a wire id is not negative", checks[0].GetProperty("message").GetString());
        Assert.Equal("MathError.Overflow", checks[1].GetProperty("rejection").GetString());
        Assert.False(checks[1].TryGetProperty("message", out _));
    }

    [Fact]
    public void ShapeAndEntityChecks_CarryTheirScopedRejectionAndMessage()
    {
        // Since 0.29 a shape's and an entity's check name their rejection as an
        // alias's does: scoped to the record when the name is its own.
        var json = EmitJson("""
            module Test.RecordRejections

            error MathError {
              Overflow
            }

            shape Account {
              Balance: Integer

              check Balance >= 0 rejects Negative("a balance is never negative")
              check Balance <= 1000 rejects MathError.Overflow
            }

            entity Ledger {
              Id: String
              Total: Integer

              check Total >= 0 rejects Overdrawn
            }
            """);
        var doc = ParseJson(json);
        var module = doc.RootElement.GetProperty("modules")[0];
        var shapeChecks = module.GetProperty("shapes")[0].GetProperty("checks");
        Assert.Equal("Account.Negative", shapeChecks[0].GetProperty("rejection").GetString());
        Assert.Equal("a balance is never negative", shapeChecks[0].GetProperty("message").GetString());
        Assert.Equal("MathError.Overflow", shapeChecks[1].GetProperty("rejection").GetString());
        Assert.False(shapeChecks[1].TryGetProperty("message", out _));

        var entityCheck = module.GetProperty("entities")[0].GetProperty("checks")[0];
        Assert.Equal("Ledger.Overdrawn", entityCheck.GetProperty("rejection").GetString());
        Assert.False(entityCheck.TryGetProperty("message", out _));
    }

    [Fact]
    public void FunctionChecks_CarryNoAliasRejection()
    {
        var json = EmitJson("""
            module Test.FunctionChecks

            error E {
              Bad
            }

            pure F(n: Integer): Integer
              rejects E
              check n > 0 rejects E.Bad
              verify "rows" {
                (1) == 1
                (0) rejects E.Bad
              }
            {
              return n;
            }
            """);
        var doc = ParseJson(json);
        var check = doc.RootElement.GetProperty("modules")[0].GetProperty("functions")[0].GetProperty("checks")[0];
        Assert.False(check.TryGetProperty("rejection", out _));
    }

    [Fact]
    public void RejectsClause_OfSeveralChannels_ListsEachChannel()
    {
        var json = EmitJson("""
            module Test.Channels

            error MathError {
              DivideByZero
            }

            type WireId: Integer
              check value >= 0 rejects OutOfRange("a wire id is not negative")

            pure Both(i: Integer, d: Integer): WireId
              rejects MathError.DivideByZero | WireId.OutOfRange
              verify "both" {
                (4, 2) == 2
                (4, 0) rejects MathError.DivideByZero
                (-4, 2) rejects WireId.OutOfRange
              }
            {
              if (d == 0) {
                reject MathError.DivideByZero;
              }
              let w: WireId = i - d;
              return w;
            }
            """);
        var doc = ParseJson(json);
        var func = doc.RootElement.GetProperty("modules")[0].GetProperty("functions")[0];
        Assert.Equal("MathError.DivideByZero | WireId.OutOfRange", func.GetProperty("rejects").GetString());
        Assert.Equal(
            new[] { "MathError.DivideByZero", "WireId.OutOfRange" },
            func.GetProperty("rejectsChannels").EnumerateArray().Select(c => c.GetString() ?? "").ToArray());
    }

    [Fact]
    public void TypeAlias_VerificationsEmitCompleteAssertions()
    {
        var json = EmitJson("""
            module Test.AliasDocs
            error Bad { Invalid }
            type Positive: Integer
              check value > 0 rejects Bad.Invalid
              verify "boundary" {
                (0) rejects Bad.Invalid
                (1) == 1
              }
            """);
        var type = ParseJson(json).RootElement
            .GetProperty("modules")[0].GetProperty("types")[0];
        var verification = Assert.Single(type.GetProperty("verifications").EnumerateArray());
        Assert.Equal("boundary", verification.GetProperty("name").GetString());
        var assertions = verification.GetProperty("assertions");
        Assert.Equal(2, assertions.GetArrayLength());
        Assert.Equal("rejects", assertions[0].GetProperty("expected").GetProperty("kind").GetString());
        Assert.Equal("equality", assertions[1].GetProperty("expected").GetProperty("kind").GetString());
    }

    // =========================================================================
    // #176 — example block field assignments
    // =========================================================================

    [Fact]
    public void ExampleBlock_EmitsAssignmentsWithPathAndValue()
    {
        var json = EmitJson("""
            module Test.Examples

            shape LineItem {
              Sku: String
              Quantity: Integer

              example Standard {
                Sku: "WIDGET-001"
                Quantity: 2
              }
            }
            """);
        var doc = ParseJson(json);
        var example = doc.RootElement.GetProperty("modules")[0]
            .GetProperty("shapes")[0].GetProperty("examples")[0];
        Assert.Equal("Standard", example.GetProperty("name").GetString());
        Assert.True(example.TryGetProperty("assignments", out var assignments));
        Assert.Equal(2, assignments.GetArrayLength());
        Assert.Equal("Sku", assignments[0].GetProperty("path").GetString());
        Assert.Equal("\"WIDGET-001\"", assignments[0].GetProperty("value").GetString());
        Assert.Equal("Quantity", assignments[1].GetProperty("path").GetString());
        Assert.Equal("2", assignments[1].GetProperty("value").GetString());
    }

    /// <summary>#700: a written example type is carried as written; an example
    /// without one carries no <c>type</c>.</summary>
    [Fact]
    public void ExampleBlock_EmitsItsWrittenTypeOnlyWhenWritten()
    {
        var json = EmitJson("""
            module Test.Examples

            shape Box<T> {
              Payload: T

              example One: Box<Integer> {
                Payload: 1
              }
            }

            shape Point {
              X: Integer

              example Origin {
                X: 0
              }
            }
            """);
        var shapes = ParseJson(json).RootElement.GetProperty("modules")[0].GetProperty("shapes");
        var spelled = shapes[0].GetProperty("examples")[0];
        var bare = shapes[1].GetProperty("examples")[0];
        Assert.Equal(["name", "type", "assignments"], spelled.EnumerateObject().Select(p => p.Name));
        Assert.Equal("Box<Integer>", spelled.GetProperty("type").GetString());
        Assert.Equal(["name", "assignments"], bare.EnumerateObject().Select(p => p.Name));
    }

    // =========================================================================
    // #179 — function params, rejects, capabilities
    // =========================================================================

    [Fact]
    public void Function_EmitsParamsWithTypes()
    {
        var json = EmitJson("""
            module Test.FuncParams

            pure Clamp(value: Integer, min: Integer, max: Integer): Integer
              verify "identity" { (5, 0, 10) == 5 }
            {
              return value;
            }
            """);
        var doc = ParseJson(json);
        var func = doc.RootElement.GetProperty("modules")[0].GetProperty("functions")[0];
        var parameters = func.GetProperty("params");
        Assert.Equal(3, parameters.GetArrayLength());
        Assert.Equal("value", parameters[0].GetProperty("name").GetString());
        Assert.Equal("Integer", parameters[0].GetProperty("type").GetString());
        Assert.Equal("max", parameters[2].GetProperty("name").GetString());
    }

    [Fact]
    public void Function_WithRejectsAndCapabilities_EmitsBoth()
    {
        var json = EmitJson("""
            module Test.FuncRejects

            error OrderError {
              Invalid(Reason: String)
            }

            shape Order {
              Id: Uuid
            }

            contextual SubmitOrder(order: Order): Order
              rejects OrderError
              using [Moment]
              verify "placeholder" { (Order.Sample) == Order.Sample }
            {
              return order;
            }

            shape OrderSample {
              Id: Uuid
              example Sample {
                Id: "00000000-0000-0000-0000-000000000000"
              }
            }
            """);
        var doc = ParseJson(json);
        var func = doc.RootElement.GetProperty("modules")[0].GetProperty("functions")[0];
        Assert.Equal("SubmitOrder", func.GetProperty("name").GetString());
        Assert.Equal("contextual", func.GetProperty("kind").GetString());
        Assert.Equal("OrderError", func.GetProperty("rejects").GetString());
        var capabilities = func.GetProperty("capabilities");
        Assert.Equal(1, capabilities.GetArrayLength());
        Assert.Equal("Moment", capabilities[0].GetString());
    }

    // =========================================================================
    // #178 — read models (re-expressed from projections, #744, D5)
    // =========================================================================
    //
    // A read model is its shape's `transitions` block, so the artifact carries
    // it in that shape's `transitionGraph`: its `handles` groups, its seed and
    // its rows. Retired with the `projections` array (schema 0.27):
    // ProjectionHandler_SingleReturnStatement_ReportsSizeOne, a handler's
    // statement count, which a fact (an arrow) does not have.

    [Fact]
    public void ReadModel_EmitsItsHandlesGroup()
    {
        var json = EmitJson("""
            module Test.Projection

            union OrderEvent {
              Submitted(Id: Uuid)
              Paid(Id: Uuid, Amount: Decimal)
            }

            shape Dashboard {
              Count: Integer
              Total: Decimal

              transitions {
                init {
                  Count: 0,
                  Total: 0.00
                }

                OrderEvent {
                  Submitted evt: _ => with { Count: Count + 1 }
                  Paid evt: _ => with { Total: Total + evt.Amount }
                }
              }
            }
            """);
        var doc = ParseJson(json);
        var graph = doc.RootElement.GetProperty("modules")[0].GetProperty("shapes")[0].GetProperty("transitionGraph");
        var handles = graph.GetProperty("handles");
        Assert.Equal(1, handles.GetArrayLength());
        var group = handles[0];
        Assert.Equal("OrderEvent", group.GetProperty("union").GetString());
        Assert.Equal(["Submitted", "Paid"], group.GetProperty("facts").EnumerateArray().Select(e => e.GetString()));
        // #370: a total group declares no error channel, so the key is absent
        // rather than null — consumers distinguish "total" from "rejects null".
        Assert.False(group.TryGetProperty("rejects", out _));
    }

    // #370: the declared error channel surfaces in the artifact.
    [Fact]
    public void ReadModel_RejectsContract_EmitsRejectsKey()
    {
        var json = EmitJson("""
            module Test.Projection

            error LedgerError {
              Overdrawn(Attempted: Integer)
            }

            union LedgerEvent {
              Withdrawn(Amount: Integer)
            }

            shape Ledger {
              Balance: Integer

              transitions {
                init { Balance: 0 }

                LedgerEvent {
                  Withdrawn evt: _ => with { Balance: Balance - evt.Amount }
                    check evt.Amount <= Balance rejects LedgerError.Overdrawn(evt.Amount)
                }
              }
            }
            """);
        var doc = ParseJson(json);
        var group = doc.RootElement.GetProperty("modules")[0].GetProperty("shapes")[0]
            .GetProperty("transitionGraph").GetProperty("handles")[0];
        Assert.Equal("LedgerEvent", group.GetProperty("union").GetString());
        Assert.Equal("LedgerError", group.GetProperty("rejects").GetString());
    }

    // A read model's facts are its members, as the Markdown page lists them
    // (Codex P1 on #1269): each with its binding and its arrows, and each
    // arrow with the states it is taken from, its target or none, its guard,
    // its `with` updates and its checks. The variant names alone told a
    // whole-record read model's reader nothing about what a fact does.
    [Fact]
    public void ReadModel_Members_CarryTheirArrows_AsTheMarkdownRowsDo()
    {
        var json = EmitJson("""
            module Test.Members

            error LedgerError {
              Overdrawn(Attempted: Integer)
            }

            union LedgerEvent {
              Deposited(Amount: Integer)
              Withdrawn(Amount: Integer)
              Audited
            }

            shape Ledger {
              Balance: Integer
              Audits: Integer

              transitions {
                init { Balance: 0, Audits: 0 }

                LedgerEvent {
                  Deposited evt: _ => with { Balance: Balance + evt.Amount }
                  Withdrawn evt: _ => with { Balance: Balance - evt.Amount } when evt.Amount > 0
                    check evt.Amount <= Balance rejects LedgerError.Overdrawn(evt.Amount)
                  Withdrawn: _ => unchanged
                  Audited: _ => with { Audits: Audits + 1 }
                }
              }
            }

            union LockResult {
              Locked
              LockFailed
            }

            union Booking {
              AwaitingLock
              Locked
              Failed

              transitions {
                init AwaitingLock
                Cancel: [AwaitingLock, Locked] => Failed
                LockResult {
                  Locked: AwaitingLock => Locked
                  Locked: _ => unchanged
                  LockFailed: AwaitingLock => Failed
                  LockFailed: _ => unchanged
                }
              }
            }
            """);
        DocArtifactSchemaTests.AssertConformsToSchema(json);
        var doc = ParseJson(json);
        var module = doc.RootElement.GetProperty("modules")[0];

        static string Render(JsonElement member) =>
            (member.TryGetProperty("binding", out var binding) ? $"{member.GetProperty("name").GetString()}({binding.GetString()})" : member.GetProperty("name").GetString())
            + ": " + string.Join(" | ", member.GetProperty("arrows").EnumerateArray().Select(arrow =>
                "[" + string.Join(", ", arrow.GetProperty("from").EnumerateArray().Select(from => from.GetString())) + "]"
                + (arrow.TryGetProperty("any", out var any) && any.GetBoolean() ? " any" : "")
                + (arrow.TryGetProperty("to", out var to) ? " => " + to.GetString() : "")
                + (arrow.TryGetProperty("unchanged", out var unchanged) && unchanged.GetBoolean() ? " => unchanged" : "")
                + (arrow.TryGetProperty("with", out var with)
                    ? " with { " + string.Join(", ", with.EnumerateArray().Select(u => $"{u.GetProperty("path").GetString()}: {u.GetProperty("value").GetString()}")) + " }"
                    : "")
                + (arrow.TryGetProperty("when", out var when) ? " when " + when.GetString() : "")
                + (arrow.TryGetProperty("checks", out var checks)
                    ? string.Concat(checks.EnumerateArray().Select(c => $" check {c.GetProperty("condition").GetString()} rejects {c.GetProperty("rejects").GetString()}"))
                    : "")));

        var ledger = module.GetProperty("shapes").EnumerateArray().Single(s => s.GetProperty("name").GetString() == "Ledger")
            .GetProperty("transitionGraph").GetProperty("handles")[0];
        Assert.Equal(
            [
                "Deposited(evt): [_] any with { Balance: Balance + evt.Amount }",
                "Withdrawn(evt): [_] any with { Balance: Balance - evt.Amount } when evt.Amount > 0 check evt.Amount <= Balance rejects LedgerError.Overdrawn(evt.Amount)",
                "Withdrawn: [_] any => unchanged",
                "Audited: [_] any with { Audits: Audits + 1 }",
            ],
            ledger.GetProperty("members").EnumerateArray().Select(Render));
        // The variant names stay where 0.26 put them.
        Assert.Equal(["Deposited", "Withdrawn", "Audited"], ledger.GetProperty("facts").EnumerateArray().Select(e => e.GetString()));

        // On a block with states, an arrow lists the states it is taken
        // from: a `_` after `AwaitingLock => …` is taken from the others.
        var booking = module.GetProperty("unions").EnumerateArray().Single(u => u.GetProperty("name").GetString() == "Booking")
            .GetProperty("transitionGraph").GetProperty("handles")[0];
        Assert.Equal(
            [
                "Locked: [AwaitingLock] => Locked",
                "Locked: [Locked, Failed] any => unchanged",
                "LockFailed: [AwaitingLock] => Failed",
                "LockFailed: [Locked, Failed] any => unchanged",
            ],
            booking.GetProperty("members").EnumerateArray().Select(Render));
    }

    [Fact]
    public void ReadModel_Rows_EmitTheVerificationsArray()
    {
        var json = EmitJson("""
            module Test.ProjectionVerify

            union OrderEvent {
              Submitted(Id: Uuid)
            }

            shape Dashboard {
              Count: Integer

              transitions {
                init { Count: 0 }

                OrderEvent {
                  Submitted evt: _ => with { Count: Count + 1 }
                }

                verify "counts submissions" {
                  [ OrderEvent.Submitted { Id: "aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa" } ] is { Count: 1 }
                }
              }
            }
            """);
        var doc = ParseJson(json);
        var verifications = doc.RootElement.GetProperty("modules")[0].GetProperty("shapes")[0]
            .GetProperty("transitionGraph").GetProperty("verifications");
        Assert.Equal(1, verifications.GetArrayLength());
        var v = verifications[0];
        Assert.Equal("counts submissions", v.GetProperty("name").GetString());
        var assertions = v.GetProperty("assertions");
        Assert.Equal(1, assertions.GetArrayLength());
        var assertion = assertions[0];
        Assert.Equal("pattern", assertion.GetProperty("expected").GetProperty("kind").GetString());
    }

    [Fact]
    public void ReadModel_NoRows_OmitsTheVerificationsArray()
    {
        var json = EmitJson("""
            module Test.NoVerify

            union Evt { A }

            shape State {
              Count: Integer

              transitions {
                init { Count: 0 }

                Evt {
                  A: _ => unchanged
                }
              }
            }
            """);
        var doc = ParseJson(json);
        var graph = doc.RootElement.GetProperty("modules")[0].GetProperty("shapes")[0]
            .GetProperty("transitionGraph");
        // A `transitions` block carries `verifications` only when it has rows,
        // so a read model with none carries no empty array.
        Assert.False(graph.TryGetProperty("verifications", out _));
    }

    [Fact]
    public void ReadModel_InitRecord_EmitsItsAssignments()
    {
        // The record a block's `init { ... }` seeds is the read model's first
        // state, which the artifact carries as a projection's `init` did.
        var json = EmitJson("""
            module Test.InitFields

            union Evt { A(Id: Uuid) }

            shape State {
              Count: Integer
              Total: Decimal

              transitions {
                init {
                  Count: 0,
                  Total: 0.00
                }

                Evt {
                  A evt: _ => with { Count: Count + 1 }
                }
              }
            }
            """);
        var doc = ParseJson(json);
        var init = doc.RootElement.GetProperty("modules")[0].GetProperty("shapes")[0]
            .GetProperty("transitionGraph").GetProperty("init");
        Assert.Equal(2, init.GetArrayLength());
        Assert.Equal("Count", init[0].GetProperty("path").GetString());
        Assert.Equal("0", init[0].GetProperty("value").GetString());
        Assert.Equal("Total", init[1].GetProperty("path").GetString());
        Assert.Equal("0.00", init[1].GetProperty("value").GetString());
    }

    // =========================================================================
    // #181 — typed tag parameters
    // =========================================================================

    [Fact]
    public void TagDecl_WithFields_EmitsTypedParameters()
    {
        var json = EmitJson("""
            module Test.TypedTag

            tag Owner {
              Name: String
              Team: String
            }
            """);
        var doc = ParseJson(json);
        var tag = doc.RootElement.GetProperty("modules")[0].GetProperty("tags")[0];
        Assert.Equal("Owner", tag.GetProperty("name").GetString());
        var fields = tag.GetProperty("fields");
        Assert.Equal(2, fields.GetArrayLength());
        Assert.Equal("Name", fields[0].GetProperty("name").GetString());
        Assert.Equal("String", fields[0].GetProperty("type").GetString());
        Assert.Equal("Team", fields[1].GetProperty("name").GetString());
    }

    // =========================================================================
    // TrulicExpressionFormatter — operator precedence preservation
    // The parser discards parentheses; the formatter must reconstruct them
    // from the AST shape to avoid silently changing semantics.
    // =========================================================================

    private static string CheckCondition(string source)
    {
        var json = EmitJson(source);
        var doc = ParseJson(json);
        return doc.RootElement.GetProperty("modules")[0]
            .GetProperty("types")[0]
            .GetProperty("checks")[0]
            .GetProperty("condition").GetString() ?? "";
    }

    [Fact]
    public void Precedence_LowerInsideHigher_LeftChild_Wraps()
    {
        // (value + 1) * 2 must NOT render as `value + 1 * 2`
        var condition = CheckCondition("""
            module Test.Prec1

            type Thing: Integer
              check (value + 1) * 2 > 0 rejects InvalidThing("nope")
            """);
        Assert.Equal("(value + 1) * 2 > 0", condition);
    }

    [Fact]
    public void Precedence_LowerInsideHigher_RightChild_Wraps()
    {
        // value * (value + 1) must NOT render as `value * value + 1`
        var condition = CheckCondition("""
            module Test.Prec2

            type Thing: Integer
              check value * (value + 1) > 0 rejects InvalidThing("nope")
            """);
        Assert.Equal("value * (value + 1) > 0", condition);
    }

    [Fact]
    public void Precedence_SamePrecedence_RightChild_WrapsForLeftAssociativity()
    {
        // value - (value - 1) must NOT render as `value - value - 1`
        var condition = CheckCondition("""
            module Test.Prec3

            type Thing: Integer
              check value - (value - 1) > 0 rejects InvalidThing("nope")
            """);
        Assert.Equal("value - (value - 1) > 0", condition);
    }

    [Fact]
    public void Precedence_HigherInsideLower_NoParensAdded()
    {
        // `value >= 0 && value <= 10` should stay unparenthesized — the `&&`
        // has lower precedence than the relational operators on both sides.
        var condition = CheckCondition("""
            module Test.Prec4

            type Thing: Integer
              check value >= 0 && value <= 10 rejects InvalidThing("nope")
            """);
        Assert.Equal("value >= 0 && value <= 10", condition);
    }

    [Fact]
    public void Precedence_UnaryOverBinary_WrapsOperand()
    {
        // !(value > 10) must NOT collapse to !value > 10
        var condition = CheckCondition("""
            module Test.Prec5

            type Thing: Integer
              check !(value > 10) rejects InvalidThing("nope")
            """);
        Assert.Equal("!(value > 10)", condition);
    }

    // =========================================================================
    // TrulicExpressionFormatter — string literal escaping
    // =========================================================================

    [Fact]
    public void StringLiteral_WithEmbeddedQuote_IsReEscapedInOutput()
    {
        // The lexer stores the string token value unescaped ("a\"b" becomes
        // the 3-char sequence a " b). The formatter must escape it back
        // before re-wrapping, otherwise the output is unbalanced.
        var json = EmitJson("""
            module Test.StringEscape

            shape Note {
              Msg: String
              example Quoted {
                Msg: "a\"b"
              }
            }
            """);
        var doc = ParseJson(json);
        var example = doc.RootElement.GetProperty("modules")[0]
            .GetProperty("shapes")[0].GetProperty("examples")[0];
        var value = example.GetProperty("assignments")[0].GetProperty("value").GetString();
        // Parser unescaped the source `"a\"b"` into the three-character value `a"b`;
        // the formatter must re-escape the inner quote so the output stays
        // valid Trulic source.
        Assert.Equal("\"a\\\"b\"", value);
    }

    [Fact]
    public void StringLiteral_WithEmbeddedBackslash_IsReEscapedInOutput()
    {
        var json = EmitJson("""
            module Test.BackslashEscape

            shape Note {
              Msg: String
              example Slash {
                Msg: "a\\b"
              }
            }
            """);
        var doc = ParseJson(json);
        var value = doc.RootElement.GetProperty("modules")[0]
            .GetProperty("shapes")[0].GetProperty("examples")[0]
            .GetProperty("assignments")[0].GetProperty("value").GetString();
        // Source `"a\\b"` → parser value `a\b` → formatter value `"a\\b"`.
        Assert.Equal("\"a\\\\b\"", value);
    }

    // =========================================================================
    // #173 — parameterized variant targets resolve to their constructor name
    // =========================================================================

    [Fact]
    public void Transition_ParameterizedVariantTarget_ResolvesName()
    {
        var json = EmitJson("""
            module Test.ParamVariant

            union Status {
              Active
              Cancelled(Reason: String)
            }

            shape Task {
              Status: Status
              transitions on Status {
                Cancel(reason: String) {
                  Active => Cancelled("abandoned")
                }
              }
            }
            """);
        var doc = ParseJson(json);
        var shape = doc.RootElement.GetProperty("modules")[0].GetProperty("shapes")[0];
        var graph = shape.GetProperty("transitionGraph");
        var transitions = graph.GetProperty("transitions");
        Assert.Equal(1, transitions.GetArrayLength());
        var transition = transitions[0];
        Assert.Equal("Active", transition.GetProperty("from").GetString());
        Assert.Equal("Cancelled", transition.GetProperty("to").GetString());
    }

    // =========================================================================
    // #172 — rationale raw-text preservation
    // =========================================================================

    [Fact]
    public void Rationale_WithPunctuation_RoundTripsVerbatim()
    {
        // Regression: the previous parser space-joined tokens, producing
        // " , " around commas and spaces before hyphens / colons. The lexer
        // now captures the block body verbatim so punctuation spacing is
        // preserved exactly.
        var json = EmitJson("""
            module Test.RationaleRaw

            rationale {
              Shared aliases used across examples, avoiding repetition —
              end-to-end documentation of data/flow relationships.
            }
            """);
        var doc = ParseJson(json);
        var rationale = doc.RootElement.GetProperty("modules")[0]
            .GetProperty("rationale").GetString();
        Assert.NotNull(rationale);
        Assert.Contains("examples, avoiding repetition", rationale);
        Assert.Contains("end-to-end", rationale);
        Assert.Contains("data/flow", rationale);
        Assert.DoesNotContain(" , ", rationale);
        Assert.DoesNotContain(" - ", rationale);
    }

    [Fact]
    public void Rationale_MultiLine_PreservesCommonDedent()
    {
        // Indented source text should render with its common leading-
        // whitespace prefix stripped (so the rendered rationale is left-
        // justified) but internal relative indentation preserved if any
        // line is deeper than the common prefix.
        var json = EmitJson("""
            module Test.RationaleDedent

            rationale {
              Line one.
              Line two.
            }
            """);
        var doc = ParseJson(json);
        var rationale = doc.RootElement.GetProperty("modules")[0]
            .GetProperty("rationale").GetString();
        Assert.Equal("Line one.\nLine two.", rationale);
    }

    // =========================================================================
    // #163 — shape/entity top-level checks + transition arrow checks
    // =========================================================================

    [Fact]
    public void ShapeInvariant_WithBecause_AppearsInChecksArray()
    {
        var json = EmitJson("""
            module Test.ShapeInvariant

            shape Order {
              Total: Decimal
              check Total >= 0.0 rejects InvalidOrder("negative") because "orders can't be negative"
            }
            """);
        var doc = ParseJson(json);
        var shape = doc.RootElement.GetProperty("modules")[0].GetProperty("shapes")[0];
        Assert.True(shape.TryGetProperty("checks", out var checks));
        Assert.Equal(1, checks.GetArrayLength());
        var check = checks[0];
        Assert.Contains(">= 0.0", check.GetProperty("condition").GetString());
        Assert.Contains("InvalidOrder", check.GetProperty("rejects").GetString());
        Assert.Equal("orders can't be negative", check.GetProperty("because").GetString());
    }

    // =========================================================================
    // #162 — full verification content
    // =========================================================================

    [Fact]
    public void Verifications_EqualityAssertion_EmitsFullContent()
    {
        var json = EmitJson("""
            module Test.VerifyEq

            pure Double(n: Integer): Integer
              verify "positive path" {
                (2) == 4
                (3) == 6
              }
            {
              return n + n;
            }
            """);
        var doc = ParseJson(json);
        var assertions = doc.RootElement.GetProperty("modules")[0]
            .GetProperty("functions")[0]
            .GetProperty("verifications")[0]
            .GetProperty("assertions");
        Assert.Equal(2, assertions.GetArrayLength());

        var first = assertions[0];
        var firstInputs = first.GetProperty("inputs");
        Assert.Equal(1, firstInputs.GetArrayLength());
        Assert.Equal("2", firstInputs[0].GetString());
        Assert.Equal("equality", first.GetProperty("expected").GetProperty("kind").GetString());
        Assert.Equal("4", first.GetProperty("expected").GetProperty("value").GetString());
    }

    [Fact]
    public void Verifications_PatternAssertion_EmitsPatternFields()
    {
        // The `is { ... }` shape-match expectation is used across the
        // examples (e.g. `Order.Draft is { Flags.Priority: true }`). Ensure
        // the pattern fields round-trip as `{ path, value }` pairs.
        var json = EmitJson("""
            module Test.VerifyPattern

            shape State {
              Count: Integer
              Name: String

              example Zero {
                Count: 0
                Name: ""
              }
            }

            pure Identity(s: State): State
              verify "is match" {
                (State.Zero) is { Count: 0, Name: "" }
              }
            {
              return s;
            }
            """);
        var doc = ParseJson(json);
        var expected = doc.RootElement.GetProperty("modules")[0]
            .GetProperty("functions")[0]
            .GetProperty("verifications")[0]
            .GetProperty("assertions")[0]
            .GetProperty("expected");
        Assert.Equal("pattern", expected.GetProperty("kind").GetString());
        var fields = expected.GetProperty("fields");
        Assert.Equal(2, fields.GetArrayLength());
        Assert.Equal("Count", fields[0].GetProperty("path").GetString());
        Assert.Equal("0", fields[0].GetProperty("value").GetString());
        Assert.Equal("Name", fields[1].GetProperty("path").GetString());
    }

    [Fact]
    public void Verifications_PatternAssertion_EmitsPredicateItems()
    {
        // A Boolean predicate inside `is { ... }` round-trips as a single
        // `{ predicate }` object, mixing freely with `{ path, value }` items.
        var json = EmitJson("""
            module Test.VerifyPredicate

            shape State {
              Count: Integer

              example Zero {
                Count: 0
              }
            }

            pure Identity(s: State): State
              verify "is match" {
                (State.Zero) is { Count >= 0, Count: 0 }
              }
            {
              return s;
            }
            """);
        var doc = ParseJson(json);
        var fields = doc.RootElement.GetProperty("modules")[0]
            .GetProperty("functions")[0]
            .GetProperty("verifications")[0]
            .GetProperty("assertions")[0]
            .GetProperty("expected")
            .GetProperty("fields");
        Assert.Equal(2, fields.GetArrayLength());
        Assert.Equal("Count >= 0", fields[0].GetProperty("predicate").GetString());
        Assert.False(fields[0].TryGetProperty("path", out _));
        Assert.Equal("Count", fields[1].GetProperty("path").GetString());
    }

    [Fact]
    public void Verifications_RejectsAssertion_EmitsRejectsValue()
    {
        var json = EmitJson("""
            module Test.VerifyRejects

            error BadInput {
              Invalid(Reason: String)
            }

            pure Check(n: Integer): Integer
              rejects BadInput
              verify "rejects path" {
                (-1) rejects BadInput.Invalid("negative")
              }
            {
              return n;
            }
            """);
        var doc = ParseJson(json);
        var expected = doc.RootElement.GetProperty("modules")[0]
            .GetProperty("functions")[0]
            .GetProperty("verifications")[0]
            .GetProperty("assertions")[0]
            .GetProperty("expected");
        Assert.Equal("rejects", expected.GetProperty("kind").GetString());
        Assert.Contains("BadInput.Invalid", expected.GetProperty("value").GetString());
    }

    [Fact]
    public void Verifications_NoBlocks_EmitsEmptyArray()
    {
        // Covers the function-without-verify branch in the XML doc emitter
        // and the JSON path that skips the verifications loop body.
        var json = EmitJson("""
            module Test.NoVerify

            pure Plain(n: Integer): Integer {
              return n;
            }
            """);
        var doc = ParseJson(json);
        var func = doc.RootElement.GetProperty("modules")[0].GetProperty("functions")[0];
        Assert.True(func.TryGetProperty("verifications", out var verifications));
        Assert.Equal(0, verifications.GetArrayLength());
    }

    // =========================================================================
    // Verify expectation sidecars — emits / taggedWith
    // Regression coverage for the `expected.kind` primary + sidecar design:
    // compound forms like `== value emits [...]` and `is value tagged with
    // @Tag` must surface both halves in the JSON artifact instead of
    // dropping the sidecar.
    // =========================================================================

    [Fact]
    public void Verifications_EmitsSidecar_IsPreservedAlongsideEqualityKind()
    {
        // `== value emits [...]` sets both EqualityValue and EmitsValues on
        // the same VerifyExpectation. The emitter must pick equality as
        // the primary `kind` and still emit the `emits` sidecar so consumers
        // see the event list the verify block declares.
        var json = EmitJson("""
            module Test.EmitsSidecar

            union Evt {
              Ticked(Count: Integer)
            }

            shape State {
              Count: Integer
              example Zero {
                Count: 0
              }
            }

            contextual Tick(state: State): State
              verify "emits" {
                (State.Zero)
                  == State.Zero with { Count: 1 }
                  emits [Evt.Ticked(1)]
              }
            {
              return state;
            }
            """);
        var doc = ParseJson(json);

        var expectation = doc.RootElement.GetProperty("modules")[0]
            .GetProperty("functions")[0]
            .GetProperty("verifications")[0]
            .GetProperty("assertions")[0]
            .GetProperty("expected");

        Assert.Equal("equality", expectation.GetProperty("kind").GetString());
        Assert.True(expectation.TryGetProperty("emits", out var emits),
            "expected equality assertion to carry an `emits` sidecar for `== x emits [...]`");
        Assert.Equal(1, emits.GetArrayLength());
        Assert.Contains("Ticked", emits[0].GetString());
    }

    [Fact]
    public void Verifications_TaggedWithSidecar_AppearsOnIsValueTaggedForm()
    {
        // `is value tagged [@Tag]` parses as EqualityValue + TaggedWith.
        // The sidecar must round-trip even though the primary kind is
        // equality. Uses the shared TagApplication formatter so a plain tag
        // serializes as `@Name`.
        var json = EmitJson("""
            module Test.TaggedSidecar

            tag Owner propagates

            shape Doc {
              Body: String
              example Sample {
                Body: "hi"
              }
            }

            pure Classify(d: Doc): Doc
              verify "tag propagates" {
                (Doc.Sample) is Doc.Sample tagged [@Owner]
              }
            {
              return d;
            }
            """);
        var doc = ParseJson(json);
        var expectation = doc.RootElement.GetProperty("modules")[0]
            .GetProperty("functions")[0]
            .GetProperty("verifications")[0]
            .GetProperty("assertions")[0]
            .GetProperty("expected");

        Assert.Equal("equality", expectation.GetProperty("kind").GetString());
        Assert.True(expectation.TryGetProperty("taggedWith", out var taggedWith));
        Assert.Equal(1, taggedWith.GetArrayLength());
        Assert.Equal("@Owner", taggedWith[0].GetString());
        // Positive `tagged [...]` keeps the artifact unchanged: no notTagged key.
        Assert.False(expectation.TryGetProperty("notTagged", out _));
    }

    [Fact]
    public void Function_ReturnTags_EmittedInArtifact()
    {
        var json = EmitJson("""
            module Test.ReturnTags

            tag PII propagates
            tag Public

            pure Anonymize(input: @PII String): @Public String
            {
              return "REDACTED";
            }
            """);
        var doc = ParseJson(json);
        var func = doc.RootElement.GetProperty("modules")[0].GetProperty("functions")[0];

        Assert.True(func.TryGetProperty("returnTags", out var returnTags));
        Assert.Equal(1, returnTags.GetArrayLength());
        Assert.Equal("Public", returnTags[0].GetProperty("name").GetString());
        Assert.Equal("@Public", returnTags[0].GetProperty("text").GetString());
    }

    [Fact]
    public void Function_NoReturnTags_OmitsReturnTagsKey()
    {
        var json = EmitJson("""
            module Test.NoReturnTags

            pure Identity(x: String): String
            {
              return x;
            }
            """);
        var doc = ParseJson(json);
        var func = doc.RootElement.GetProperty("modules")[0].GetProperty("functions")[0];

        Assert.False(func.TryGetProperty("returnTags", out _));
    }

    [Fact]
    public void TagGovernance_ReturnTagApplicationSite_Appears()
    {
        var json = EmitJson("""
            module Test.GovReturn

            tag PII propagates
            tag Public

            pure Anonymize(input: @PII String): @Public String
            {
              return "REDACTED";
            }
            """);
        var doc = ParseJson(json);
        var governance = doc.RootElement.GetProperty("tagGovernance");

        JsonElement? publicEntry = null;
        for (var i = 0; i < governance.GetArrayLength(); i++)
        {
            if (governance[i].GetProperty("name").GetString() == "Public")
                publicEntry = governance[i];
        }
        Assert.NotNull(publicEntry);

        var sites = publicEntry.Value.GetProperty("appliedTo");
        var foundReturnSite = false;
        for (var i = 0; i < sites.GetArrayLength(); i++)
        {
            if (sites[i].GetProperty("target").GetString() == "return" &&
                sites[i].GetProperty("owner").GetString() == "Anonymize")
                foundReturnSite = true;
        }
        Assert.True(foundReturnSite, "expected a 'return' application site owned by 'Anonymize'");
    }

    [Fact]
    public void TagGovernance_VariantFieldSite_HasVariantFieldKind()
    {
        var json = EmitJson("""
            module Test.GovVariant

            tag PII propagates

            union AuditEvent {
              UserSeen(OrderId: String, @PII Email: String)
            }
            """);
        var doc = ParseJson(json);
        var governance = doc.RootElement.GetProperty("tagGovernance");

        JsonElement? piiEntry = null;
        for (var i = 0; i < governance.GetArrayLength(); i++)
        {
            if (governance[i].GetProperty("name").GetString() == "PII")
                piiEntry = governance[i];
        }
        Assert.NotNull(piiEntry);

        var sites = piiEntry.Value.GetProperty("appliedTo");
        var foundVariantFieldSite = false;
        for (var i = 0; i < sites.GetArrayLength(); i++)
        {
            // Variant fields get their own target kind (distinct from shape/
            // entity `field` sites) with the field located as Variant.Field.
            if (sites[i].GetProperty("target").GetString() == "variantField" &&
                sites[i].GetProperty("owner").GetString() == "AuditEvent" &&
                sites[i].GetProperty("field").GetString() == "UserSeen.Email")
                foundVariantFieldSite = true;
        }
        Assert.True(foundVariantFieldSite, "expected a 'variantField' application site for AuditEvent UserSeen.Email");
    }

    [Fact]
    public void Verifications_NotTaggedExpectation_EmitsNotTaggedFlag()
    {
        // `is value not tagged [@Tag]` asserts the absence of a tag. The JSON
        // artifact must distinguish it from the positive form or consumers
        // would read a declassification assertion as a propagation assertion.
        var json = EmitJson("""
            module Test.NotTagged

            tag PII propagates
            tag Public

            pure Anonymize(input: @PII String): @Public String
              verify "Declassification" {
                ("sensitive") is "REDACTED" not tagged [@PII]
              }
            {
              return "REDACTED";
            }
            """);
        var doc = ParseJson(json);
        var expectation = doc.RootElement.GetProperty("modules")[0]
            .GetProperty("functions")[0]
            .GetProperty("verifications")[0]
            .GetProperty("assertions")[0]
            .GetProperty("expected");

        Assert.True(expectation.TryGetProperty("taggedWith", out var taggedWith));
        Assert.Equal(1, taggedWith.GetArrayLength());
        Assert.Equal("@PII", taggedWith[0].GetString());
        Assert.True(expectation.TryGetProperty("notTagged", out var notTagged));
        Assert.True(notTagged.GetBoolean());
    }

    [Fact]
    public void Verifications_TaggedWithSidecar_PreservesTagArguments()
    {
        // `@Owner(Team: "Platform")` on a verify-tagged expectation must
        // round-trip with the argument list
        // intact. The shared TrulicExpressionFormatter.FormatTag helper
        // renders the full `@Name(Field: value, ...)` form.
        var json = EmitJson("""
            module Test.TaggedArgs

            tag Owner {
              Team: String
            }

            shape Doc {
              Body: String
              example Sample {
                Body: "hi"
              }
            }

            pure Classify(d: Doc): Doc
              verify "parameterized tag" {
                (Doc.Sample) is Doc.Sample tagged [@Owner(Team: "Platform")]
              }
            {
              return d;
            }
            """);
        var doc = ParseJson(json);
        var taggedWith = doc.RootElement.GetProperty("modules")[0]
            .GetProperty("functions")[0]
            .GetProperty("verifications")[0]
            .GetProperty("assertions")[0]
            .GetProperty("expected")
            .GetProperty("taggedWith");

        Assert.Equal(1, taggedWith.GetArrayLength());
        // Full `@Name(arg)` rendering — args must not be dropped.
        Assert.Equal("@Owner(Team: \"Platform\")", taggedWith[0].GetString());
    }

    // =========================================================================
    // Rationale lexing — comments between `rationale` and `{` must be skipped
    // so users can annotate the block in-source.
    // =========================================================================

    [Fact]
    public void Rationale_WithInterveningBlockComment_StillParses()
    {
        // The main lexer treats `/* */` as whitespace. The rationale
        // pre-`{` scan must do the same so `rationale /* note */ { ... }`
        // still reaches the raw-text capture instead of falling back to
        // normal tokenization.
        var json = EmitJson("""
            module Test.RationaleComment

            rationale /* aside */ {
              Body text with punctuation.
            }
            """);
        var doc = ParseJson(json);
        var rationale = doc.RootElement.GetProperty("modules")[0]
            .GetProperty("rationale").GetString();
        Assert.Equal("Body text with punctuation.", rationale);
    }

    [Fact]
    public void Rationale_WithInterveningLineComment_StillParses()
    {
        var json = EmitJson("""
            module Test.RationaleLineComment

            rationale
              // explanatory aside
              {
                Body text.
              }
            """);
        var doc = ParseJson(json);
        var rationale = doc.RootElement.GetProperty("modules")[0]
            .GetProperty("rationale").GetString();
        Assert.Equal("Body text.", rationale);
    }

    // =========================================================================
    // XML escaping in C# remarks — regression for doc comments that contain
    // characters XML treats as markup (`<`, `>`, `&`).
    // =========================================================================

    [Fact]
    public void XmlSummary_EscapesAngleBracketsAndAmpersandsInDocText()
    {
        // Covers the EmitFunctionXmlDoc summary-escape path. The doc text
        // carries `List<T>` which, if emitted verbatim, would break the
        // host C# compile. After escaping, the host XML parser accepts the
        // output.
        const string source = """
            module Test.XmlEscape

            /// Returns a List<T> of all even numbers &amp; shared state.
            pure Evens(xs: List<Integer>): List<Integer>
              verify "empty" { (List.Empty) == List.Empty }
            {
              return xs;
            }
            """;

        var module = TrulicParser.Parse(source);
        // Use CommonEmitter directly so we test the XML-doc path without
        // depending on the full C# code-gen pipeline.
        var func = module.Declarations.OfType<FunctionDecl>().Single();
        var xml = Trulic.Compiler.CodeGen.CommonEmitter.EmitFunctionXmlDoc(
            func.Doc, indent: "    ");

        Assert.DoesNotContain("List<T>", xml);
        Assert.Contains("List&lt;T&gt;", xml);
        // `&amp;` is already an escape sequence in the source, but it still
        // contains a `&` that must re-escape to `&amp;amp;` in the output
        // (XML escaping is not idempotent on purpose — we always escape).
        Assert.Contains("&amp;amp;", xml);
    }

    // =========================================================================
    // Cross-module graph — issue #166
    // =========================================================================

    [Fact]
    public void Imports_EmittedPerModule_WithAliasAndSymbols()
    {
        var json = EmitJson("""
            module Examples.Core
            import Examples.Shared
            import Other.Utils as U
            import Foo.Bar { Alpha, Beta }
            """);
        var doc = ParseJson(json);
        var imports = doc.RootElement.GetProperty("modules")[0].GetProperty("imports");

        Assert.Equal(3, imports.GetArrayLength());

        Assert.Equal("Examples.Shared", imports[0].GetProperty("module").GetString());
        Assert.False(imports[0].TryGetProperty("alias", out _));
        Assert.False(imports[0].TryGetProperty("symbols", out _));

        Assert.Equal("Other.Utils", imports[1].GetProperty("module").GetString());
        Assert.Equal("U", imports[1].GetProperty("alias").GetString());

        Assert.Equal("Foo.Bar", imports[2].GetProperty("module").GetString());
        var symbols = imports[2].GetProperty("symbols");
        Assert.Equal(2, symbols.GetArrayLength());
        Assert.Equal("Alpha", symbols[0].GetString());
        Assert.Equal("Beta", symbols[1].GetString());
    }

    [Fact]
    public void Imports_EmptyArray_WhenModuleHasNoImports()
    {
        var json = EmitJson("module Test.Empty");
        var doc = ParseJson(json);
        var imports = doc.RootElement.GetProperty("modules")[0].GetProperty("imports");
        Assert.Equal(0, imports.GetArrayLength());
    }

    [Fact]
    public void ReferenceIndex_EmittedAsTopLevelArray_EvenWhenEmpty()
    {
        var json = EmitJson("module Test.Empty");
        var doc = ParseJson(json);
        var index = doc.RootElement.GetProperty("referenceIndex");
        Assert.Equal(0, index.GetArrayLength());
    }

    [Fact]
    public void ReferenceIndex_ResolvesCrossModuleTypeReferences()
    {
        // Two-module chain: Core references a type defined in Shared.
        // The index should surface one edge:
        // Shared.Tier → referenced by Core.
        var json = EmitJson(
            """
            module Demo.Shared
            union Tier {
              Free
              Pro
            }
            """,
            """
            module Demo.Core
            import Demo.Shared

            shape Customer {
              Level: Tier
            }
            """);
        var doc = ParseJson(json);
        var index = doc.RootElement.GetProperty("referenceIndex");
        Assert.Equal(1, index.GetArrayLength());

        var edge = index[0];
        Assert.Equal("Demo.Shared", edge.GetProperty("module").GetString());
        Assert.Equal("Tier", edge.GetProperty("name").GetString());
        var referrers = edge.GetProperty("referencedBy");
        Assert.Equal(1, referrers.GetArrayLength());
        Assert.Equal("Demo.Core", referrers[0].GetString());
    }

    [Fact]
    public void ReferenceIndex_ResolvesTheUnionAReadModelHandles()
    {
        // A read model's `handles` group names the event union it folds
        // (#744). That is the reference a retired `projection` carried, so
        // the shape that folds another module's events is its referrer.
        var json = EmitJson(
            """
            module Demo.Events
            union OrderEvent {
              Placed(Amount: Integer)
            }
            """,
            """
            module Demo.Views
            import Demo.Events

            shape Dashboard {
              Total: Integer
              transitions {
                init { Total: 0 }
                OrderEvent {
                  Placed evt: _ => with { Total: Total + evt.Amount }
                }
              }
            }
            """);
        var doc = ParseJson(json);
        var index = doc.RootElement.GetProperty("referenceIndex");
        Assert.Equal(1, index.GetArrayLength());

        var edge = index[0];
        Assert.Equal("Demo.Events", edge.GetProperty("module").GetString());
        Assert.Equal("OrderEvent", edge.GetProperty("name").GetString());
        Assert.Equal("Demo.Views", edge.GetProperty("referencedBy")[0].GetString());
    }

    [Fact]
    public void ReferenceIndex_FollowsEveryRejectsChannel_AndAnAliasCheckThatNamesADeclaredMember()
    {
        // A second channel of a `rejects` clause and a check that rejects with
        // another module's error member are references to that error (#751).
        var json = EmitJson(
            """
            module Demo.Errors
            error MathError {
              Negative
            }
            error LookupError {
              Missing
            }
            """,
            """
            module Demo.Money
            import Demo.Errors

            type Money: Decimal
              check value >= 0.0 rejects MathError.Negative
            """,
            """
            module Demo.Find
            import Demo.Errors

            type WireId: Integer
              check value >= 0 rejects OutOfRange("a wire id is not negative")

            pure Find(i: Integer): Integer
              rejects WireId.OutOfRange | LookupError
              verify "finds" {
                (1) == 1
              }
            {
              let w: WireId = i;
              return w.Value;
            }
            """);
        var doc = ParseJson(json);
        var edges = doc.RootElement.GetProperty("referenceIndex").EnumerateArray()
            .Select(e => $"{e.GetProperty("module").GetString()}.{e.GetProperty("name").GetString()} <- "
                + string.Join(",", e.GetProperty("referencedBy").EnumerateArray().Select(r => r.GetString())))
            .ToList();
        Assert.Equal(
            ["Demo.Errors.LookupError <- Demo.Find", "Demo.Errors.MathError <- Demo.Money"],
            edges);
    }

    [Fact]
    public void ReferenceIndex_IntraModuleReferences_NotSurfaced()
    {
        // A field referencing a type defined in the same module is not a
        // cross-module edge and should not appear in the index — the
        // feature's whole point is navigating *between* modules.
        var json = EmitJson("""
            module Demo.Solo

            union Tier {
              Free
              Pro
            }

            shape Customer {
              Level: Tier
            }
            """);
        var doc = ParseJson(json);
        var index = doc.RootElement.GetProperty("referenceIndex");
        Assert.Equal(0, index.GetArrayLength());
    }

    [Fact]
    public void ReferenceIndex_EdgesDoNotDependOnModuleOrder()
    {
        // Regression: `SemanticAnalyzer.Analyze` returns only the first
        // module's symbol table, so a reference-index implementation
        // that relied on `result.SymbolTable` would silently drop every
        // edge whose defining module is not transitively imported by
        // the first module in input order. Here Demo.Alpha (first) is a
        // leaf with no imports — the *only* cross-module edges in the
        // repo live downstream of it (Gamma → Beta). If ordering leaks
        // into the graph, those edges disappear.
        var json = EmitJson(
            """
            module Demo.Alpha
            shape Root {
              Value: Integer
            }
            """,
            """
            module Demo.Beta
            union Tier { Free }
            """,
            """
            module Demo.Gamma
            import Demo.Beta
            shape Customer {
              Level: Tier
            }
            """);
        var doc = ParseJson(json);
        var index = doc.RootElement.GetProperty("referenceIndex");
        Assert.Equal(1, index.GetArrayLength());

        var edge = index[0];
        Assert.Equal("Demo.Beta", edge.GetProperty("module").GetString());
        Assert.Equal("Tier", edge.GetProperty("name").GetString());
        Assert.Equal("Demo.Gamma", edge.GetProperty("referencedBy")[0].GetString());
    }

    [Fact]
    public void ReferenceIndex_ResolvesTraitsViaImplementBlocks()
    {
        // `implement Trait { ... }` blocks name the trait as a bare
        // identifier that isn't captured by a TypeRef, so the graph
        // needs its own path to collect them. Regression test for the
        // case where a shape satisfies a cross-module trait only via
        // the long-form implement block.
        var json = EmitJson(
            """
            module Demo.Shared
            trait Taxable {
              Total: Decimal
            }
            """,
            """
            module Demo.Core
            import Demo.Shared
            shape Order {
              Amount: Decimal
              implement Taxable {
                Total = Amount
              }
            }
            """);
        var doc = ParseJson(json);
        var index = doc.RootElement.GetProperty("referenceIndex");
        Assert.Equal(1, index.GetArrayLength());

        var edge = index[0];
        Assert.Equal("Demo.Shared", edge.GetProperty("module").GetString());
        Assert.Equal("Taxable", edge.GetProperty("name").GetString());
        Assert.Equal("Demo.Core", edge.GetProperty("referencedBy")[0].GetString());
    }

    [Fact]
    public void ReferenceIndex_DeduplicatesAndSortsReferrers()
    {
        // If one module refers to the same imported type from multiple
        // declarations, it should appear in `referencedBy` only once.
        // Across modules, the referrer list must be sorted so the
        // artifact is byte-stable for the committed docs.
        var json = EmitJson(
            """
            module Demo.Shared
            union Tier {
              Free
            }
            """,
            """
            module Demo.Zeta
            import Demo.Shared
            shape A { Lvl: Tier }
            shape B { Lvl: Tier }
            """,
            """
            module Demo.Alpha
            import Demo.Shared
            shape C { Lvl: Tier }
            """);
        var doc = ParseJson(json);
        var index = doc.RootElement.GetProperty("referenceIndex");
        Assert.Equal(1, index.GetArrayLength());

        var referrers = index[0].GetProperty("referencedBy");
        Assert.Equal(2, referrers.GetArrayLength());
        // Ordinal-sorted: Alpha before Zeta, each module appearing once
        // even though Zeta references Tier twice.
        Assert.Equal("Demo.Alpha", referrers[0].GetString());
        Assert.Equal("Demo.Zeta", referrers[1].GetString());
    }

    // =========================================================================
    // Requirements + Tag Governance — issue #167
    // =========================================================================

    [Fact]
    public void Requirements_EmittedAsEmptyArray_WhenNoFulfils()
    {
        var json = EmitJson("module Test.Empty");
        var doc = ParseJson(json);
        Assert.Equal(0, doc.RootElement.GetProperty("requirements").GetArrayLength());
    }

    [Fact]
    public void TagGovernance_EmittedAsEmptyArray_WhenNoTags()
    {
        var json = EmitJson("module Test.Empty");
        var doc = ParseJson(json);
        Assert.Equal(0, doc.RootElement.GetProperty("tagGovernance").GetArrayLength());
    }

    [Fact]
    public void Requirements_AggregatesFulfilsFromForallClaims()
    {
        // REQ-501 is fulfilled by a forall claim on a function in module A
        // and by another on a function in module B. Both surface in
        // requirements[] as `verification` anchors that name the block,
        // the kind a `verify` block without `forall` already uses (#922).
        var json = EmitJson(
            """
            module Demo.A

            pure Encode(data: Integer): Integer
              verify "roundtrip" fulfills("REQ-501") forall (raw: Integer) {
                (raw) == raw
              }
            {
              return data;
            }
            """,
            """
            module Demo.B

            pure Decode(data: Integer): Integer
              verify "inverse" fulfills("REQ-501") forall (raw: Integer) {
                (raw) == raw
              }
            {
              return data;
            }
            """);
        var doc = ParseJson(json);
        var reqs = doc.RootElement.GetProperty("requirements");
        Assert.Equal(1, reqs.GetArrayLength());

        var req = reqs[0];
        Assert.Equal("REQ-501", req.GetProperty("id").GetString());
        var sites = req.GetProperty("fulfilledBy");
        Assert.Equal(2, sites.GetArrayLength());

        Assert.Equal("Demo.A", sites[0].GetProperty("module").GetString());
        Assert.Equal("verification", sites[0].GetProperty("kind").GetString());
        Assert.Equal("Encode", sites[0].GetProperty("function").GetString());
        Assert.Equal("roundtrip", sites[0].GetProperty("verification").GetString());

        Assert.Equal("Demo.B", sites[1].GetProperty("module").GetString());
        Assert.Equal("verification", sites[1].GetProperty("kind").GetString());
        Assert.Equal("Decode", sites[1].GetProperty("function").GetString());
        Assert.Equal("inverse", sites[1].GetProperty("verification").GetString());
    }

    [Fact]
    public void Requirements_NameATypeAliasOwnerAndTheBlockOutcome()
    {
        // A type alias's verify block links a requirement as a verification
        // anchor that names the alias in `typeAlias`, and only there. Its
        // `status` is the block's own outcome, absent when the build ran
        // no claims.
        var module = TrulicParser.Parse("""
            module Demo.Alias

            error PositiveError { NotPositive }

            type Positive: Integer
              check value > 0 rejects PositiveError.NotPositive
              verify "bounds" fulfills("REQ-9") {
                (1) == 1
              }
            """);
        var result = SemanticAnalyzer.Analyze([module]);
        var block = module.Declarations.OfType<TypeAliasDecl>().Single().VerifyBlocks.Single();
        var key = DocVerificationStatus.KeyFor(CheckOwners.CheckTarget("Demo.Alias", "Positive"),
            DocVerificationStatus.Verify, block.Location.Line, block.Location.Column);

        using (var plain = ParseJson(DocRender.Json([module], result)))
        {
            var site = Assert.Single(plain.RootElement.GetProperty("requirements")[0].GetProperty("fulfilledBy").EnumerateArray());
            Assert.Equal("verification", site.GetProperty("kind").GetString());
            Assert.Equal("bounds", site.GetProperty("verification").GetString());
            Assert.Equal("Positive", site.GetProperty("typeAlias").GetString());
            Assert.False(site.TryGetProperty("function", out _));
            Assert.False(site.TryGetProperty("shape", out _));
            Assert.False(site.TryGetProperty("status", out _));
        }

        using var doc = ParseJson(DocRender.Json([module], result,
            verificationStatus: new Dictionary<string, string> { [key] = "verified" }));
        var anchor = doc.RootElement.GetProperty("requirements")[0].GetProperty("fulfilledBy")[0];
        Assert.Equal("verified", anchor.GetProperty("status").GetString());
    }

    [Fact]
    public void Requirements_AggregatesFulfilsAcrossModulesAndKinds()
    {
        // REQ-7 is fulfilled by a function and its verify block in module
        // A, and by a transition arrow, a transitions-block verify and a
        // read model's row block in module B (a projection's verify until
        // #744 retired it, D5). The view surfaces one entry that
        // lists every site, sorted by (module, kind, owner).
        var json = EmitJson(
            """
            module Demo.A

            pure Double(n: Integer): Integer
              fulfills("REQ-7")
              verify "Basic" fulfills("REQ-7") {
                (2) == 4
              }
            {
              return n + n;
            }
            """,
            """
            module Demo.B

            union Status {
              Draft
              Active
            }

            shape Order {
              Status: Status
              transitions on Status {
                Activate {
                  Draft => Active fulfills("REQ-7")
                }

                verify "activates" fulfills("REQ-7") {
                  Activate(Order.Draft) == Order.Draft with { Status: Status.Active }
                }
              }
            }

            union OrderEvent {
              Placed(Id: Integer)
            }

            shape Count {
              Total: Integer

              transitions {
                init {
                  Total: 0
                }

                OrderEvent {
                  Placed evt: _ => with { Total: Total + 1 }
                }

                verify "counts" fulfills("REQ-7") {
                  [OrderEvent.Placed { Id: 1 }] is { Total: 1 }
                }
              }
            }
            """);
        var doc = ParseJson(json);
        var reqs = doc.RootElement.GetProperty("requirements");
        Assert.Equal(1, reqs.GetArrayLength());

        var req = reqs[0];
        Assert.Equal("REQ-7", req.GetProperty("id").GetString());
        var sites = req.GetProperty("fulfilledBy");
        Assert.Equal(5, sites.GetArrayLength());

        Assert.Equal("Demo.A", sites[0].GetProperty("module").GetString());
        Assert.Equal("function", sites[0].GetProperty("kind").GetString());
        Assert.Equal("Double", sites[0].GetProperty("function").GetString());

        Assert.Equal("Demo.A", sites[1].GetProperty("module").GetString());
        Assert.Equal("verification", sites[1].GetProperty("kind").GetString());
        Assert.Equal("Double", sites[1].GetProperty("function").GetString());
        Assert.Equal("Basic", sites[1].GetProperty("verification").GetString());

        Assert.Equal("Demo.B", sites[2].GetProperty("module").GetString());
        Assert.Equal("transition", sites[2].GetProperty("kind").GetString());
        Assert.Equal("Order", sites[2].GetProperty("shape").GetString());
        Assert.Equal("Activate: Draft -> Active", sites[2].GetProperty("transition").GetString());

        // The two owner-less verifications sort by block name; each names
        // exactly one owner.
        Assert.Equal("Demo.B", sites[3].GetProperty("module").GetString());
        Assert.Equal("verification", sites[3].GetProperty("kind").GetString());
        Assert.Equal("activates", sites[3].GetProperty("verification").GetString());
        Assert.Equal("Order", sites[3].GetProperty("shape").GetString());
        Assert.False(sites[3].TryGetProperty("function", out _));
        Assert.False(sites[3].TryGetProperty("projection", out _));

        Assert.Equal("Demo.B", sites[4].GetProperty("module").GetString());
        Assert.Equal("verification", sites[4].GetProperty("kind").GetString());
        Assert.Equal("counts", sites[4].GetProperty("verification").GetString());
        Assert.Equal("Count", sites[4].GetProperty("shape").GetString());
        Assert.False(sites[4].TryGetProperty("function", out _));
        Assert.False(sites[4].TryGetProperty("projection", out _));
    }

    [Fact]
    public void VerifyHeaderFulfills_AppearsOnEveryVerificationSite()
    {
        var json = EmitJson("""
            module Test.VerifyFulfills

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

                verify "activates" fulfills("JIRA-42") {
                  Activate(Order.Draft) == Order.Draft with { Status: Status.Active }
                }
              }
            }

            pure Double(n: Integer): Integer
              verify "Basic" fulfills("SPEC-104-B", "GH-123") {
                (2) == 4
              }
            {
              return n + n;
            }

            union OrderEvent {
              Placed(Id: Integer)
            }

            shape Count {
              Total: Integer

              transitions {
                init {
                  Total: 0
                }

                OrderEvent {
                  Placed evt: _ => with { Total: Total + 1 }
                }

                verify "counts" fulfills("REQ-9") {
                  [OrderEvent.Placed { Id: 1 }] is { Total: 1 }
                }
              }
            }
            """);
        var module = ParseJson(json).RootElement.GetProperty("modules")[0];

        var function = module.GetProperty("functions")[0].GetProperty("verifications")[0];
        Assert.Equal(["SPEC-104-B", "GH-123"], function.GetProperty("fulfills").EnumerateArray().Select(e => e.GetString()));

        var shape = module.GetProperty("shapes")[0].GetProperty("transitionGraph").GetProperty("verifications")[0];
        Assert.Equal(["JIRA-42"], shape.GetProperty("fulfills").EnumerateArray().Select(e => e.GetString()));

        // A read model's row block (a projection's verify until #744, D5).
        var readModel = module.GetProperty("shapes")[1].GetProperty("transitionGraph").GetProperty("verifications")[0];
        Assert.Equal(["REQ-9"], readModel.GetProperty("fulfills").EnumerateArray().Select(e => e.GetString()));
    }

    [Fact]
    public void TagGovernance_RecordsDeclarationApplicationAndPropagation()
    {
        // A propagating tag declared in one module, applied to a field
        // in another module, and flowing through a function parameter
        // in a third should be fully represented: the declaration
        // captured with its `propagates` flag, the field application
        // captured with target=field, and the function captured in
        // propagatesThrough.
        var json = EmitJson(
            """
            module Demo.Gov

            tag PII propagates
            """,
            """
            module Demo.Shapes

            shape Customer {
              @PII
              Name: String
            }
            """,
            """
            module Demo.Fns

            pure Scrub(x: @PII String): String {
              return x;
            }
            """);
        var doc = ParseJson(json);
        var tags = doc.RootElement.GetProperty("tagGovernance");
        Assert.Equal(1, tags.GetArrayLength());

        var tag = tags[0];
        Assert.Equal("PII", tag.GetProperty("name").GetString());

        var decls = tag.GetProperty("declaredIn");
        Assert.Equal(1, decls.GetArrayLength());
        Assert.Equal("Demo.Gov", decls[0].GetProperty("module").GetString());
        Assert.True(decls[0].GetProperty("propagates").GetBoolean());

        var applied = tag.GetProperty("appliedTo");
        // Field application + param application = 2 sites.
        Assert.Equal(2, applied.GetArrayLength());
        // Ordinally sorted: Demo.Fns (param) before Demo.Shapes (field).
        Assert.Equal("Demo.Fns", applied[0].GetProperty("module").GetString());
        Assert.Equal("param", applied[0].GetProperty("target").GetString());
        Assert.Equal("Scrub", applied[0].GetProperty("owner").GetString());
        Assert.Equal("x", applied[0].GetProperty("field").GetString());

        Assert.Equal("Demo.Shapes", applied[1].GetProperty("module").GetString());
        Assert.Equal("field", applied[1].GetProperty("target").GetString());
        Assert.Equal("Customer", applied[1].GetProperty("owner").GetString());
        Assert.Equal("Name", applied[1].GetProperty("field").GetString());

        var propagates = tag.GetProperty("propagatesThrough");
        Assert.Equal(1, propagates.GetArrayLength());
        Assert.Equal("Demo.Fns.Scrub", propagates[0].GetString());
    }

    [Fact]
    public void TagGovernance_RecordsBlocksCapabilityList()
    {
        // A tag's `blocks { ... }` clause lists the capabilities it
        // forbids at call sites. That contract surface is part of the
        // governance model and must round-trip through the view so
        // reviewers can audit it without re-reading source.
        var json = EmitJson("""
            module Demo.Gov

            tag Secret propagates blocks [Log, Emit]
            """);
        var doc = ParseJson(json);
        var blocks = doc.RootElement.GetProperty("tagGovernance")[0]
            .GetProperty("declaredIn")[0]
            .GetProperty("blocks");

        Assert.Equal(2, blocks.GetArrayLength());
        // Sorted ordinally so the output is byte-stable.
        Assert.Equal("Emit", blocks[0].GetString());
        Assert.Equal("Log", blocks[1].GetString());
    }

    // =========================================================================
    // #200 / #303 / #922 — forall claims surface in the artifact
    // =========================================================================

    [Fact]
    public void Function_WithForallClaims_EmitsForallClaimsArrayWithBindingsAndAssertions()
    {
        var json = EmitJson("""
            module Test.ForallClaims

            pure ApplyDiscount(item: Decimal, rate: Decimal): Decimal
              verify "zero rate is identity" forall (item) {
                (item, 0.0) == item
              }
              verify "discount never exceeds the input" forall (item, rate) where rate >= 0.0 {
                (item, rate) <= item
              }
            {
              return item * (1.0 - rate);
            }
            """);
        var doc = ParseJson(json);
        var func = doc.RootElement.GetProperty("modules")[0].GetProperty("functions")[0];
        Assert.True(func.TryGetProperty("forallClaims", out var proofs));
        Assert.Equal(2, proofs.GetArrayLength());

        var identity = proofs[0];
        Assert.Equal("zero rate is identity", identity.GetProperty("name").GetString());
        var bindings = identity.GetProperty("bindings");
        Assert.Equal(1, bindings.GetArrayLength());
        Assert.Equal("item", bindings[0].GetProperty("name").GetString());
        // Bindings that inherit the enclosing parameter's type omit `type`.
        Assert.False(bindings[0].TryGetProperty("type", out _));
        // The first proof has no `where` clause, so the field is absent.
        Assert.False(identity.TryGetProperty("where", out _));
        var firstAssertion = identity.GetProperty("assertions")[0];
        Assert.Equal("equality", firstAssertion.GetProperty("expected").GetProperty("kind").GetString());
        Assert.Equal("item", firstAssertion.GetProperty("expected").GetProperty("value").GetString());
        // Default `==` operator is omitted so artifacts stay byte-identical
        // for verify-only callers.
        Assert.False(firstAssertion.GetProperty("expected").TryGetProperty("comparisonOp", out _));

        var bounded = proofs[1];
        Assert.Equal("discount never exceeds the input", bounded.GetProperty("name").GetString());
        Assert.Equal(2, bounded.GetProperty("bindings").GetArrayLength());
        Assert.Contains(">= 0.0", bounded.GetProperty("where").GetString());
        var boundedExpected = bounded.GetProperty("assertions")[0].GetProperty("expected");
        Assert.Equal("equality", boundedExpected.GetProperty("kind").GetString());
        // Ordering operators on forall rows surface via `comparisonOp`.
        Assert.Equal("<=", boundedExpected.GetProperty("comparisonOp").GetString());
        Assert.Equal("item", boundedExpected.GetProperty("value").GetString());
    }

    [Fact]
    public void Function_WithAnOrderingForallClaim_SurfacesTheComparisonOperator()
    {
        var json = EmitJson("""
            module Test.OrderingClaim

            pure Square(n: Integer): Integer
              verify "always non-negative" forall (n) {
                (n) >= 0
              }
            {
              return n * n;
            }
            """);
        var doc = ParseJson(json);
        var func = doc.RootElement.GetProperty("modules")[0].GetProperty("functions")[0];
        Assert.True(func.TryGetProperty("forallClaims", out var conjectures));
        Assert.Equal(1, conjectures.GetArrayLength());

        var c = conjectures[0];
        Assert.Equal("always non-negative", c.GetProperty("name").GetString());
        var expected = c.GetProperty("assertions")[0].GetProperty("expected");
        Assert.Equal(">=", expected.GetProperty("comparisonOp").GetString());
        Assert.Equal("0", expected.GetProperty("value").GetString());
    }

    [Fact]
    public void Function_WithoutForallClaims_OmitsTheArray()
    {
        // Existing verify-only functions must not gain new fields — the
        // 0.6 byte-stable contract guarantees additive optional fields
        // appear only when the source uses them.
        var json = EmitJson("""
            module Test.PlainVerify

            pure Identity(n: Integer): Integer
              verify "trivial" { (1) == 1 }
            {
              return n;
            }
            """);
        var doc = ParseJson(json);
        var func = doc.RootElement.GetProperty("modules")[0].GetProperty("functions")[0];
        Assert.False(func.TryGetProperty("forallClaims", out _));
        Assert.False(func.TryGetProperty("proofs", out _));
        Assert.False(func.TryGetProperty("conjectures", out _));
    }

    [Fact]
    public void Function_FunctionLevelFulfills_AppearAlongsideProof()
    {
        // A `fulfills(...)` clause at the function level still surfaces
        // even when the function also declares `verify … forall`
        // blocks, so governance views keep working under the new shape.
        var json = EmitJson("""
            module Test.ProofFulfills

            pure Doubler(n: Integer): Integer
              fulfills("REQ-501")
              verify "is double" forall (n) {
                (n) == n + n
              }
            {
              return n + n;
            }
            """);
        var doc = ParseJson(json);
        var func = doc.RootElement.GetProperty("modules")[0].GetProperty("functions")[0];
        var fulfills = func.GetProperty("fulfills");
        Assert.Equal(1, fulfills.GetArrayLength());
        Assert.Equal("REQ-501", fulfills[0].GetString());

        // The governance view should pick the claim up via `requirements[]`.
        var requirements = doc.RootElement.GetProperty("requirements");
        Assert.Equal(1, requirements.GetArrayLength());
        Assert.Equal("REQ-501", requirements[0].GetProperty("id").GetString());
    }

    [Fact]
    public void Function_TypedForallBinding_EmitsTypeField()
    {
        // Fresh `forall (x: T)` bindings (not matching an enclosing
        // parameter) must serialize their explicit type annotation.
        var json = EmitJson("""
            module Test.TypedBinding

            pure Constant(): Integer
              verify "any integer round-trips" forall (x: Integer) {
                () == 0
              }
            {
              return 0;
            }
            """);
        var doc = ParseJson(json);
        var binding = doc.RootElement.GetProperty("modules")[0]
            .GetProperty("functions")[0]
            .GetProperty("forallClaims")[0]
            .GetProperty("bindings")[0];
        Assert.Equal("x", binding.GetProperty("name").GetString());
        Assert.Equal("Integer", binding.GetProperty("type").GetString());
    }

    [Fact]
    public void TagGovernance_SurfacesAppliedTagsEvenWhenUndeclared()
    {
        // Tags applied without a matching declaration are a governance
        // smell — possibly a typo, possibly drift between a governance
        // module and downstream code. The view must surface them (with
        // empty `declaredIn`) rather than silently dropping them.
        var json = EmitJson("""
            module Demo.Shapes

            shape Customer {
              @PII
              Ssn: String
            }
            """);
        var doc = ParseJson(json);
        var tags = doc.RootElement.GetProperty("tagGovernance");
        Assert.Equal(1, tags.GetArrayLength());

        var tag = tags[0];
        Assert.Equal("PII", tag.GetProperty("name").GetString());
        Assert.Equal(0, tag.GetProperty("declaredIn").GetArrayLength());
        Assert.Equal(1, tag.GetProperty("appliedTo").GetArrayLength());
    }

    // =========================================================================
    // #210 — check labels and stable anchors
    // =========================================================================

    [Fact]
    public void LabelledCheck_EmitsLabelAndLabelAnchor()
    {
        var json = EmitJson("""
            module Demo.Labels

            type Age: Integer
              check "at-least-18" value >= 18 rejects InvalidAge
            """);
        var doc = ParseJson(json);
        var check = doc.RootElement.GetProperty("modules")[0]
            .GetProperty("types")[0].GetProperty("checks")[0];

        Assert.Equal("at-least-18", check.GetProperty("label").GetString());
        Assert.Equal("#/types/Age/check/at-least-18", check.GetProperty("anchor").GetString());
    }

    [Fact]
    public void UnlabelledCheck_OmitsLabel_AndAnchorsPositionally()
    {
        var json = EmitJson("""
            module Demo.Labels

            type Age: Integer
              check value >= 18 rejects InvalidAge
              check value <= 130 rejects InvalidAge
            """);
        var doc = ParseJson(json);
        var checks = doc.RootElement.GetProperty("modules")[0]
            .GetProperty("types")[0].GetProperty("checks");

        Assert.False(checks[0].TryGetProperty("label", out _));
        Assert.Equal("#/types/Age/check/0", checks[0].GetProperty("anchor").GetString());
        Assert.Equal("#/types/Age/check/1", checks[1].GetProperty("anchor").GetString());
    }

    [Fact]
    public void CheckAnchor_UsesSurfaceSpecificBase_PerDeclarationKind()
    {
        var json = EmitJson("""
            module Demo.Labels

            shape Order {
              Items: List
              check "non-empty" Items.Length > 0 rejects EmptyOrder
            }

            pure AddItem(order: String): String
              rejects OrderError
              check "within-cap" order.Length < 10 rejects OrderError.TooMany
            {
              return order;
            }
            """);
        var doc = ParseJson(json);
        var module = doc.RootElement.GetProperty("modules")[0];
        var shapeCheck = module.GetProperty("shapes")[0].GetProperty("checks")[0];
        var funcCheck = module.GetProperty("functions")[0].GetProperty("checks")[0];

        Assert.Equal("#/shapes/Order/check/non-empty", shapeCheck.GetProperty("anchor").GetString());
        Assert.Equal("#/functions/AddItem/check/within-cap", funcCheck.GetProperty("anchor").GetString());
    }
}
