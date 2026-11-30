using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;
using Trulic.Testing;

namespace Trulic.Compiler.Tests.Analysis;

public class TypedContainerLandingTests
{
    // Argument-inferred cases are outside this grid, which isolates slots known before the payload walk.
    public static IEnumerable<object[]> Cells =>
        from route in ListLandingFixture.Routes.Where(r => r != "inferred")
        from form in new[] { "map", "empty-map", "empty-list" }
        from checks in ListLandingFixture.Checks
        select new object[] { route, form, checks, "direct" };
    public static IEnumerable<object[]> Flows =>
        from route in new[] { "context", "holder", "let" }
        from checks in ListLandingFixture.Checks
        from flow in new[] { "branch", "nested" }
        select new object[] { route, "map", checks, flow };
    [Fact]
    public void Population() { Assert.Equal(54, Cells.Count()); Assert.Equal(18, Flows.Count()); }
    [Theory]
    [MemberData(nameof(Cells))]
    [MemberData(nameof(Flows))]
    public void WrittenEntries_KeepStoredOuterAndElementOwners(string route, string form, string checks, string flow)
    {
        var module = TrulicParser.Parse(TypedContainerFixture.Source(route, form, checks, flow: flow));
        if (form == "map")
            Assert.DoesNotContain(SemanticAnalyzer.Analyze([module]).Diagnostics,
                d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error);
        var analysis = ModuleAnalysis.Build(module, [module]);
        var fn = module.Declarations.OfType<FunctionDecl>().Single();
        var nodes = Nodes(fn.Body!).ToArray();
        var constructions = nodes.OfType<ConstructExpr>().Where(n => n.Type.Name is "Map" or "List" && n.Type.TypeArgs.Count > 0).ToArray();
        Assert.Equal(flow == "branch" ? 2 : 1, constructions.Length);
        var outer = LandingSites.InFunction(fn, analysis);
        Assert.Equal(checks is "outer" or "both" ? constructions.Length : 0, outer.Count);
        Assert.All(outer, l => { Assert.Equal("Prices", l.Type.Name); Assert.Contains(l.Node, constructions); });
        Assert.Equal<AstNode>(checks is "outer" or "both" ? constructions : [], outer.Select(l => l.Node));
        var elements = nodes.SelectMany(n => LandingSites.StoredContainerLandingsAt(n, analysis).Select(l => (Node: n, l.Alias))).ToArray();
        Assert.Equal(checks is "element" or "both" ? constructions.Length : 0, elements.Length);
        Assert.All(elements, l => { Assert.Equal("BA", l.Alias.Name); Assert.Contains(l.Node, constructions); });
        Assert.Equal<AstNode>(checks is "element" or "both" ? constructions : [], elements.Select(l => l.Node));
        foreach (var node in constructions)
        {
            Assert.Equal(form == "empty-list" ? "List<B>" : "Map<String, B>", analysis.Typed.TypeOf(node)!.Type.Format());
            Assert.Null(analysis.Typed.SlotAt(node));
            Assert.Equal("Prices", analysis.Typed.MisfitSlotAt(node)?.Type.Format());
        }
    }
    private static IEnumerable<AstNode> Nodes(AstNode node) => new[] { node }.Concat(AstWalk.EvaluatedChildren(node).SelectMany(Nodes));
    [Theory]
    [InlineData("context", "add")]
    [InlineData("holder", "add")]
    [InlineData("let", "add")]
    [InlineData("context", "chain")]
    [InlineData("holder", "chain")]
    [InlineData("let", "chain")]
    public void ExactElementBuilder_LandsOnlyItsCompletedValue(string route, string form)
    {
        var module = TrulicParser.Parse(ListLandingFixture.Source(route, form, "outer").Replace("b: B, c: B", "b: BA, c: BA", System.StringComparison.Ordinal));
        var analysis = ModuleAnalysis.Build(module, [module]);
        var fn = module.Declarations.OfType<FunctionDecl>().Single();
        var landing = Assert.Single(LandingSites.InFunction(fn, analysis));
        Assert.Equal("Prices", landing.Type.Name);
        var added = Nodes(fn.Body!).OfType<CallExpr>().Where(c => Trulic.Compiler.Analysis.Binding.ListBuilders.AddedTo(c) is not null).ToArray();
        Assert.Same(added[0], landing.Node);
        Assert.All(added, c => Assert.Equal("List<BA>", (analysis.Typed.SlotAt(((MemberAccessExpr)c.Target).Object) ?? analysis.Typed.MisfitSlotAt(((MemberAccessExpr)c.Target).Object))?.Type.Format()));
    }
    [Fact]
    public void ExactWrittenElements_DoNotAcquireStoredElementChecks()
    {
        var source = TypedContainerFixture.Source("context", "empty-map", "both")
            .Replace("Map<String, B> { }", "Map<String, BA> { }", System.StringComparison.Ordinal);
        var module = TrulicParser.Parse(source);
        var analysis = ModuleAnalysis.Build(module, [module]);
        var fn = module.Declarations.OfType<FunctionDecl>().Single();
        Assert.Equal("Prices", Assert.Single(LandingSites.InFunction(fn, analysis)).Type.Name);
        Assert.Empty(Nodes(fn.Body!).SelectMany(n => LandingSites.StoredContainerLandingsAt(n, analysis)));
    }    [Theory]
    [InlineData("context")]
    [InlineData("holder")]
    [InlineData("let")]
    public void ContextualMap_KeepsItsEntryChecksWithoutStoredDuplicates(string route)
    {
        var source = TypedContainerFixture.Source(route, "map", "both")
            .Replace("Map<String, B>", "Map", System.StringComparison.Ordinal);
        var module = TrulicParser.Parse(source);
        Assert.DoesNotContain(SemanticAnalyzer.Analyze([module]).Diagnostics,
            d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error);
        var analysis = ModuleAnalysis.Build(module, [module]);
        var fn = module.Declarations.OfType<FunctionDecl>().Single();
        var direct = LandingSites.InFunction(fn, analysis);
        Assert.Equal(3, direct.Count);
        Assert.Equal(1, direct.Count(l => l.Type.Name == "Prices"));
        Assert.Equal(2, direct.Count(l => l.Type.Name == "BA"));
        Assert.Empty(Nodes(fn.Body!).SelectMany(n => LandingSites.StoredContainerLandingsAt(n, analysis)));
    }}
