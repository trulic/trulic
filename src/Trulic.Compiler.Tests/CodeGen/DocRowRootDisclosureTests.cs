using System.Text.Json;
using System.Text.Json.Nodes;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Docs;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.CodeGen;

public class DocRowRootDisclosureTests
{
    [Fact]
    public void ATransitionHead_KeepsItsOwnParameterMetadata_InTheCompleteProjection()
    {
        var folder = Path.Combine(AppContext.BaseDirectory, "CodeGen/Fixtures");
        var module = TrulicParser.Parse(File.ReadAllText(Path.Combine(folder, "row-root.trulic")));
        var analysis = SemanticAnalyzer.Analyze([module]);
        Assert.Empty(analysis.Diagnostics);
        var docs = DocSystemBuilder.Build([module], analysis).System;
        var row = docs.Modules.Single().Unions.Single().TransitionGraph!.Verifications.Single().Assertions.Single();
        var expected = JsonNode.Parse("""
            {"inputs":[{"value":{"kind":"shown","text":"Take(Open, 9137)","type":"Seat"}}],
             "inputTypes":["Seat"],"expected":{"kind":"compares","op":"==","value":{"kind":"shown","text":"Shut(9137)","type":"Seat"}},
             "inferred":[{"value":"Take(Open, 9137)","type":"Seat"},{"value":"Shut(9137)","type":"Seat"}]}
            """)!;
        Assert.Equal(expected.ToJsonString(), JsonSerializer.SerializeToNode(row, DocJson.Options)!.ToJsonString());
        var page = DocumentationMarkdownEmitter.Emit(docs, docs.Modules.Single());
        var goldens = Path.Combine(GoldenFile.RepoRoot(), "src", "Trulic.Compiler.Tests", "CodeGen", "Fixtures");
        GoldenFile.AssertMatches(Path.Combine(goldens, "row-root.md"), page, "The complete row-root page differs.");
        GoldenFile.AssertMatches(Path.Combine(goldens, "row-root.html"), MarkdownHtml.Render(page, new(_ => null)), "The complete row-root HTML differs.");
    }
    public static IEnumerable<object[]> CoreCases() => RowRootDisclosureFixture.Cases();

    [Fact]
    public void CorePopulation_HasOnlyTheNamedLegalExclusions()
    {
        Assert.Equal(27, RowRootDisclosureFixture.Contexts.Length * RowRootDisclosureFixture.Routes.Length * RowRootDisclosureFixture.Payloads.Length);
        // A real call cannot resolve with no function in scope: three payload candidates.
        Assert.Equal(36, CoreCases().Count());
        Assert.Equal(24, CoreCases().Count(cell => !(bool)cell[3]));
        Assert.Equal(12, CoreCases().Count(cell => (bool)cell[3]));
    }

    [Theory]
    [MemberData(nameof(CoreCases))]
    public void RootContext_AndNestedProtection_HaveIndependentOwners(string context, string route, string payload, bool hidden)
    {
        var modules = RowRootDisclosureFixture.Sources(context, route, payload, hidden).Select(TrulicParser.Parse).ToList();
        var analysis = SemanticAnalyzer.Analyze(modules);
        Assert.Empty(analysis.Diagnostics);
        var docs = DocSystemBuilder.Build(modules, analysis).System;
        var module = docs.Modules.Single(m => m.Name == "Probe.Use");
        var row = context == "transition"
            ? module.Unions.Single().TransitionGraph!.Verifications.Single().Assertions.Single()
            : module.Functions.Single(f => f.Name == "Subject").Verifications.Single().Assertions[0];
        var nested = RowRootDisclosureFixture.Payload(payload, hidden);
        var input = context switch
        {
            "transition" => "Take(Open, " + nested + ")",
            "rejection" => "0",
            _ => "Take([redacted], [redacted])",
        };
        Assert.Equal(new DocValue.Shown(input, context == "transition" ? "Seat" : "Integer"), Assert.Single(row.Inputs).Value);
        Assert.Equal(new[] { context == "transition" ? "Seat" : "Integer" }, row.InputTypes);
        if (context == "rejection")
            Assert.Equal(new DocValue.Shown("Take(" + nested + ")", "Fault"), Assert.IsType<DocExpected.Rejects>(row.Expected).Value);
        else
            Assert.Equal(new DocValue.Shown(context == "transition" ? "Shut(" + (payload == "literal" ? "9137" : "1") + ")" : "1", context == "transition" ? "Seat" : "Integer"), Assert.IsType<DocExpected.Compares>(row.Expected).Value);
    }
    [Theory]
    [InlineData("union")]
    [InlineData("shape")]
    [InlineData("entity")]
    public void TransitionOwnership_ReachesVerifyAndForall(string kind)
    {
        var id = kind == "entity" ? "Id: 1, " : "";
        var receiver = kind == "union" ? "Door.Open" : $"Seat {{ {id}Status: Door.Open, N: 0 }}";
        var result = kind == "union" ? "Door.Shut" : $"Seat {{ {id}Status: Door.Shut, N: n }}";
        var rows = "verify \"row\" { Take(" + receiver + ", 9137) "
            + (kind == "union" ? "== Door.Shut" : "is { N: 9137 }") + " }\n"
            + "verify \"all\" forall (n: Integer) { Take(" + receiver + ", n) == " + result + " }";
        var owner = kind == "union"
            ? "union Door { Open\n Shut\n transitions { init Open\n Take(n: Integer): Open => Shut\n" + rows + "\n} }"
            : "union Door { Open\n Shut }\n" + kind + " Seat {\n" + (kind == "entity" ? "Id: Integer\n" : "")
                + "Status: Door\n N: Integer\n transitions on Status { Take(n: Integer): Open => Shut with { N: n }\n" + rows + "\n} }";
        var module = TrulicParser.Parse("module Probe.Owners\ntag Secret propagates blocks [Logging]\n"
            + "pure Take(a: Integer, n: @Secret Integer): Integer verify \"own\" { (a: 0, n: 1) == 1 } { return 1; }\n" + owner);
        var analysis = SemanticAnalyzer.Analyze([module]);
        Assert.Empty(analysis.Diagnostics);
        var doc = DocSystemBuilder.Build([module], analysis).System.Modules.Single();
        var graph = kind == "union" ? doc.Unions.Single().TransitionGraph!
            : kind == "shape" ? doc.Shapes.Single().TransitionGraph! : doc.Entities.Single().TransitionGraph!;
        Assert.Equal(new DocValue.Shown("Take(" + receiver + ", 9137)", kind == "union" ? "Door" : "Seat"),
            Assert.Single(Assert.Single(graph.Verifications).Assertions).Inputs[0].Value);
        var quantified = Assert.Single(Assert.Single(graph.ForallClaims).Assertions);
        Assert.Equal(new DocValue.Shown("Take(" + receiver + ", n)", kind == "union" ? "Door" : "Seat"), quantified.Inputs[0].Value);
        Assert.Null(quantified.Taken);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RejectionFields_KeepTheirOwnProtection(bool tagged)
    {
        var module = TrulicParser.Parse("module Probe.Fields\ntag Secret propagates blocks [Logging]\nerror Fault { Take("
            + (tagged ? "@Secret " : "") + "N: Integer) }\n"
            + "pure Subject(n: Integer): Integer rejects Fault\n verify \"row\" { (0) rejects Fault.Take(9137)\n (1) == 1 }\n"
            + "{ if (n > 0) { return 1; } reject Fault.Take(9137); }");
        var analysis = SemanticAnalyzer.Analyze([module]);
        Assert.Empty(analysis.Diagnostics);
        var function = DocSystemBuilder.Build([module], analysis).System.Modules.Single().Functions.Single();
        var expected = Assert.IsType<DocExpected.Rejects>(function.Verifications.Single().Assertions[0].Expected);
        Assert.Equal(new DocValue.Shown("Fault.Take(" + (tagged ? "[redacted]" : "9137") + ")", "Fault"), expected.Value);
    }

    [Fact]
    public void PayloadOnlyMembership_UsesTheOriginalNodeIdentity()
    {
        var module = TrulicParser.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "CodeGen/Fixtures/row-root.trulic")));
        var row = module.Declarations.OfType<Trulic.Compiler.Ast.UnionDecl>().Single().Transitions!.VerifyBlocks.Single().Assertions.Single();
        var root = Assert.IsType<Trulic.Compiler.Ast.CallExpr>(row.Inputs[0]);
        var classify = DocRowDisclosure.ProtectedArguments(row, true, ModuleAnalysis.Build(module), new[] { "Secret" });
        Assert.Null(classify(root));
        Assert.Equal(new[] { 1 }, classify(root with { }));
    }

    [Fact]
    public void ARejectionForm_KeepsItsMemberType_InTheCompleteProjection()
    {
        var modules = RowRootDisclosureFixture.RejectionSources("local", false, "positional").Select(TrulicParser.Parse).ToList();
        var analysis = SemanticAnalyzer.Analyze(modules);
        Assert.Empty(analysis.Diagnostics);
        var docs = DocSystemBuilder.Build(modules, analysis).System;
        var module = docs.Modules.Single(m => m.Name == "Probe.Use");
        var row = module.Functions.Single(f => f.Name == "Subject").Verifications.Single().Assertions[0];
        var expected = JsonNode.Parse("""
            {"inputs":[{"value":{"kind":"shown","text":"0","type":"Integer"}}],
             "inputTypes":["Integer"],"expected":{"kind":"rejects","value":{"kind":"shown","text":"Take(9137)","type":"Fault"}},
             "inferred":[{"value":"Take(9137)","type":"Fault"}]}
            """)!;
        Assert.Equal(expected.ToJsonString(), JsonSerializer.SerializeToNode(row, DocJson.Options)!.ToJsonString());
        var page = DocumentationMarkdownEmitter.Emit(docs, module);
        var folder = Path.Combine(GoldenFile.RepoRoot(), "src/Trulic.Compiler.Tests/CodeGen/Fixtures");
        GoldenFile.AssertMatches(Path.Combine(folder, "rejection-root.md"), page, "The rejection page must retain its declared member type.");
        GoldenFile.AssertMatches(Path.Combine(folder, "rejection-root.html"), MarkdownHtml.Render(page, new(_ => null)), "The HTML page must retain its declared member type.");
    }
}
