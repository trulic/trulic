using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Testing;

namespace Trulic.Compiler.Tests.Analysis;

public class ListBuilderLandingTests
{
    public static IEnumerable<object[]> Cells =>
        from route in ListLandingFixture.Routes
        from form in ListLandingFixture.Forms
        from checks in ListLandingFixture.Checks
        select new object[] { route, form, checks };

    public static IEnumerable<object[]> PartConversions =>
        from form in ListLandingFixture.Forms
        from types in new[] { (Source: "Other", Target: "BA", Lands: false), (Source: "String", Target: "BA", Lands: false), (Source: "Integer", Target: "Decimal", Lands: true), (Source: "Decimal", Target: "Integer", Lands: false) }
        select new object[] { form, types.Source, types.Target, types.Lands };

    [Fact]
    public void Population()
    {
        Assert.Equal(189, Cells.Count());
        Assert.Equal(36, PartConversions.Count());
        Assert.Equal(9, PartConversions.Count(c => (bool)c[3]));
        Assert.Equal(27, PartConversions.Count(c => !(bool)c[3]));
    }

    private static IEnumerable<AstNode> Nodes(AstNode node) =>
        new[] { node }.Concat(AstWalk.EvaluatedChildren(node).SelectMany(Nodes));

    [Theory]
    [MemberData(nameof(Cells))]
    public void OnlyCompletedBuildersLand_AndElementsKeepTheirOwnSlots(string route, string form, string checks)
    {
        var module = TrulicParser.Parse(ListLandingFixture.Source(route, form, checks));
        Assert.DoesNotContain(SemanticAnalyzer.Analyze([module]).Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        var analysis = ModuleAnalysis.Build(module, [module]);
        var fn = module.Declarations.OfType<FunctionDecl>().Single();
        var nodes = Nodes(fn.Body!).ToArray();
        var direct = LandingSites.InFunction(fn, analysis);
        var outer = direct.Where(l => l.Type.Name == "Prices").ToArray();
        var parts = direct.Where(l => l.Type.Name == "BA").ToArray();
        Assert.Equal(checks is "outer" or "both" ? (form == "branch" ? 2 : 1) : 0, outer.Length);
        Assert.Equal(checks is "element" or "both" ? ListLandingFixture.Parts(form) : 0, parts.Length);
        var stored = nodes.SelectMany(n => LandingSites.StoredContainerLandingsAt(n, analysis)).ToArray();
        Assert.Equal(checks is "element" or "both" && form is "stored" or "parameter-add" or "mixed-receiver" ? 1 : 0, stored.Length);
        foreach (var call in nodes.OfType<CallExpr>().Where(c => ListBuilders.AddedTo(c) is not null))
        {
            var receiver = ((MemberAccessExpr)call.Target).Object;
            Assert.Equal("List<BA>", (analysis.Typed.SlotAt(receiver) ?? analysis.Typed.MisfitSlotAt(receiver))?.Type.Format());
            Assert.Equal("BA", analysis.Typed.SlotAt(call.Arguments[0])?.Type.Format());
            Assert.Equal("B", analysis.Typed.TypeOf(call.Arguments[0])?.Type.Format());
        }
        Assert.Equal(outer.Length, outer.Select(l => (l.Node.Location.Line, l.Node.Location.Column)).Distinct().Count());
    }

    [Theory]
    [InlineData("literal")]
    [InlineData("chain")]
    [InlineData("branch-receiver")]
    public void AliasChains_LandInOrder_OnlyAtTheCompletedValue(string form)
    {
        var source = ListLandingFixture.Source("context", form, "outer")
            .Replace("union Box", "type Outer: Prices check value.Length > 1 rejects E.Bad\nunion Box", System.StringComparison.Ordinal)
            .Replace("Box<Prices>", "Box<Outer>", System.StringComparison.Ordinal);
        var module = TrulicParser.Parse(source);
        var analysis = ModuleAnalysis.Build(module, [module]);
        var fn = module.Declarations.OfType<FunctionDecl>().Single();
        var landings = LandingSites.InFunction(fn, analysis);
        Assert.Equal(new[] { "Prices", "Outer" }, landings.Select(l => l.Type.Name));
        Assert.Same(landings[0].Node, landings[1].Node);
    }

    [Theory]
    [MemberData(nameof(PartConversions))]
    public void PartConversions_ControlTheCompletedOuterLanding(string form, string sourceType, string targetType, bool lands)
    {
        var module = TrulicParser.Parse($$"""
            module Test.RefusedList
            error E { Bad }
            shape B { N: Integer }
            type BA: B
            type Other: B
            type Prices: List<{{targetType}}> check value.Length > 1 rejects E.Bad
            union Box<T> { Full(V: T) }
            private pure F(b: {{sourceType}}, c: {{sourceType}}, xs: List<{{sourceType}}>, flag: Boolean): Integer
            { let h: Box<Prices> = Box.Full({{ListLandingFixture.Expression(form)}}); return 0; }
            """);
        var analysis = ModuleAnalysis.Build(module, [module]);
        var fn = module.Declarations.OfType<FunctionDecl>().Single();
        var call = (CallExpr)((LetStatement)fn.Body!.Statements[0]).Value;
        var value = call.Arguments[0];
        Assert.Equal($"List<{sourceType}>", analysis.Typed.TypeOf(value)!.Type.Format());
        Assert.Equal("Prices", analysis.Typed.MisfitSlotAt(value)?.Type.Format());
        Assert.Equal(Enumerable.Repeat("Prices", lands ? form == "branch" ? 2 : 1 : 0),
            LandingSites.InFunction(fn, analysis).Select(landing => landing.Type.Name));
        if (lands)
        {
            Assert.True(ConversionLattice.StoredLands(
                analysis.BindType(TrulicParser.ParseTypeRef($"List<{sourceType}>"))!,
                analysis.BindType(TrulicParser.ParseTypeRef($"List<{targetType}>"))!, analysis));
            var error = Assert.Single(SemanticAnalyzer.Analyze([module]).Diagnostics,
                d => d.Severity == DiagnosticSeverity.Error);
            Assert.Equal("TRULIC2146", error.Code);
            Assert.Equal($"A value of type `List<{sourceType}>` cannot fill the `Prices` slot required here by payload field 'V' of variant 'Box.Full': "
                + "its type arguments do not permit this stored container landing. Pass a value of type `Prices`.", error.Message);
            Assert.Equal(value.Location, error.Location);
        }
    }

    [Fact]
    public void AnAlreadyCheckedList_AndMappedResults_DoNotLandAgain()
    {
        var module = TrulicParser.Parse("""
            module Test.ListControls
            error E { Bad }
            shape B { N: Integer }
            type BA: B
            type Prices: List<BA> check value.Length > 1 rejects E.Bad
            union Box<T> { Full(V: T) }
            pure Same(p: Prices): Box<Prices> { return Box.Full(p); }
            pure Mapped(xs: List<B>): List<Prices> { return xs.map(x => [x, x]); }
            """);
        var analysis = ModuleAnalysis.Build(module, [module]);
        var same = module.Declarations.OfType<FunctionDecl>().Single(f => f.Name == "Same");
        Assert.Empty(LandingSites.InFunction(same, analysis));
        var mapped = module.Declarations.OfType<FunctionDecl>().Single(f => f.Name == "Mapped");
        var call = (CallExpr)((ReturnStatement)mapped.Body!.Statements[0]).Value;
        var body = ((LambdaExpr)call.Arguments[0]).Body;
        Assert.True(analysis.Typed.IsMappedResult(body));
        Assert.Empty(LandingSites.LandingsAt(body, analysis));
        Assert.Equal(new[] { "Prices" }, LandingSites.StoredContainerLandingsAt(call, analysis).Select(l => l.Alias.Name));
    }

    [Theory]
    [InlineData("literal")]
    [InlineData("add")]
    [InlineData("chain")]
    [InlineData("branch-receiver")]
    public void LaterArgumentRecheck_KeepsTheSameLandingAndSyntaxLimit(string form)
    {
        var expression = ListLandingFixture.Expression(form);
        var source = ListLandingFixture.Source("inferred", form, "outer")
            .Replace($"Later.Full {{ Seed: p, V: {expression} }}", $"Later.Full(p, {expression})", System.StringComparison.Ordinal);
        var module = TrulicParser.Parse(source);
        Assert.Equal(new[] { "TRULIC2067" }, SemanticAnalyzer.Analyze([module]).Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Code));
        var analysis = ModuleAnalysis.Build(module, [module]);
        var fn = module.Declarations.OfType<FunctionDecl>().Single();
        var call = (CallExpr)((LetStatement)fn.Body!.Statements[0]).Value;
        var landing = Assert.Single(LandingSites.InFunction(fn, analysis));
        Assert.Equal("Prices", landing.Type.Name);
        Assert.Same(call.Arguments[1], landing.Node);
        Assert.Null(analysis.Typed.SlotAt(landing.Node));
        Assert.Equal("Prices", analysis.Typed.MisfitSlotAt(landing.Node)?.Type.Format());
    }

    [Fact]
    public void AFunctionReceiver_KeepsItsDeclaredAliasSlot()
    {
        var module = TrulicParser.Parse("""
            module Test.ReceiverContract
            error E { Bad }
            type Prices: List<Integer> check value.Length > 0 rejects E.Bad
            pure Consume(xs: Prices): Integer { return xs.Length; }
            pure F(): Integer { let xs: List<Integer> = []; return xs.Consume(); }
            """);
        var analysis = ModuleAnalysis.Build(module, [module]);
        var fn = module.Declarations.OfType<FunctionDecl>().Single(f => f.Name == "F");
        Assert.Equal("Prices", Assert.Single(LandingSites.InFunction(fn, analysis)).Type.Name);
    }
}
