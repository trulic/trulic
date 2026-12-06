using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Testing;

namespace Trulic.Compiler.Tests.Analysis;

public class MapReceiverLandingTests
{
    public static IEnumerable<object[]> Cells =>
        from route in new[] { "context", "holder", "let" }
        from form in MapReceiverFixture.Forms
        from checks in ListLandingFixture.Checks
        select new object[] { route, form, checks };
    [Fact]
    public void Population() => Assert.Equal(54, Cells.Count());
    internal static IEnumerable<AstNode> Nodes(AstNode node) => new[] { node }.Concat(AstWalk.EvaluatedChildren(node).SelectMany(Nodes));
    [Theory]
    [MemberData(nameof(Cells))]
    public void WrittenReceiver_IsNotAConversionDestination(string route, string form, string checks)
    {
        var module = TrulicParser.Parse(MapReceiverFixture.Source(route, form, checks));
        Assert.DoesNotContain(SemanticAnalyzer.Analyze([module]).Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        var analysis = ModuleAnalysis.Build(module, [module]);
        var fn = module.Declarations.OfType<FunctionDecl>().Single();
        var nodes = Nodes(fn.Body!).ToArray();
        var written = nodes.OfType<ConstructExpr>().Where(n => n.Type is { Name: "Map", TypeArgs.Count: > 0 }).ToArray();
        Assert.Equal(form is "if" or "match" or "table" ? 2 : 1, written.Length);
        foreach (var leaf in written)
        {
            Assert.Equal("Map<String, B>", analysis.Typed.TypeOf(leaf)?.Type.Format());
            Assert.Null(analysis.Typed.SlotAt(leaf));
            Assert.Equal(form == "mixed" ? "Map<String, BA>" : null, analysis.Typed.MisfitSlotAt(leaf)?.Type.Format());
            Assert.Equal(form == "mixed" ? "Map<String, BA>" : null, analysis.Typed.MisfitSlotAt(leaf with { })?.Type.Format());
        }
        var calls = nodes.OfType<CallExpr>().Where(c => c.Target is MemberAccessExpr { MemberName: "set" }).ToArray();
        Assert.Equal(form == "chain" ? 2 : 1, calls.Length);
        var direct = LandingSites.InFunction(fn, analysis);
        var outer = direct.Where(l => l.Type.Name == "Prices").ToArray();
        Assert.Equal(checks is "outer" or "both" ? 1 : 0, outer.Length);
        Assert.All(outer, l => Assert.Same(calls[0], l.Node));
        Assert.Equal(checks is "element" or "both" && form == "mixed" ? 2 : 0, direct.Count(l => l.Type.Name == "BA"));
        var elements = nodes.SelectMany(n => LandingSites.StoredContainerLandingsAt(n, analysis).Select(l => (Node: n, l.Alias))).ToArray();
        Assert.Equal(checks is "element" or "both" ? calls.Length : 0, elements.Length);
        Assert.All(elements, l => { Assert.Equal("BA", l.Alias.Name); if (form == "mixed") Assert.Contains(l.Node, written); else Assert.Contains(l.Node, calls); });
    }
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void WrittenKeyValueAndUserArguments_KeepTheirRealDestination(bool key, bool function)
    {
        const string inner = "Map<String, B> { \"a\": b, \"b\": c }";
        var value = function ? $"Take({inner})" : inner;
        var source = $$"""
            module Test.RealMapSlot
            error E { Bad, Element }
            shape B { N: Integer }
            type BA: B check value.N >= 0 rejects E.Element
            type Prices: Map<String, BA> check value.Length > 1 rejects E.Bad
            type Outer: Prices
            type Whole: {{(key ? "Map<Outer, Integer>" : "Map<String, Outer>")}} check value.Length > 1 rejects E.Bad
            pure Take(p: Prices): Prices { return p; }
            pure F(b: B, c: B, p: Prices): Integer {
              let result: Whole = {{(key ? $"Map<Prices, Integer> {{ {value}: 1 }}.set(p, 2)" : $"Map<String, Prices> {{ \"first\": {value} }}.set(\"second\", p)")}};
              return result.Length;
            }
            """;
        var module = TrulicParser.Parse(source);
        var analysis = ModuleAnalysis.Build(module, [module]);
        var fn = module.Declarations.OfType<FunctionDecl>().Single(f => f.Name == "F");
        var written = Nodes(fn.Body!).OfType<ConstructExpr>().Single(n => n.Type.TypeArgs.Count == 2 && n.Type.TypeArgs[1].Name == "B");
        Assert.Equal("Prices", analysis.Typed.MisfitSlotAt(written)?.Type.Format());
        Assert.Contains(LandingSites.InFunction(fn, analysis), l => ReferenceEquals(l.Node, written) && l.Type.Name == "Prices");
        Assert.Equal("BA", Assert.Single(LandingSites.StoredContainerLandingsAt(written, analysis)).Alias.Name);
    }
    [Fact]
    public void WrittenLiteralSlots_KeepTheReceiverSignature()
    {
        var module = TrulicParser.Parse("""
            module Test.MapLiterals
            error E { Bad }
            type Key: String
            type Money: Decimal
            type Prices: Map<String, Money> check value.Length > 1 rejects E.Bad
            pure F(): Integer {
              let p: Prices = Map<Key, Decimal> { "a": 1 }.set("b", 2);
              return p.Length;
            }
            """);
        var analysis = ModuleAnalysis.Build(module, [module]);
        var fn = module.Declarations.OfType<FunctionDecl>().Single();
        var written = Nodes(fn.Body!).OfType<ConstructExpr>().Single();
        Assert.Equal("Key", analysis.Typed.SlotAt(written.Assignments[0].Key!)?.Type.Format());
        Assert.Equal("Decimal", analysis.Typed.SlotAt(written.Assignments[0].Value)?.Type.Format());
        var call = Nodes(fn.Body!).OfType<CallExpr>().Single();
        Assert.Equal("Key", analysis.Typed.SlotAt(call.Arguments[0])?.Type.Format());
        Assert.Equal("Decimal", analysis.Typed.SlotAt(call.Arguments[1])?.Type.Format());
    }
    [Fact]
    public void RecheckedReceiver_ClearsNodeAndLocationMisfits()
    {
        var module = TrulicParser.Parse("""
            module Test.RecheckMap
            error E { Bad }
            shape B { N: Integer }
            type BA: B
            type Prices: Map<String, BA> check value.Length > 1 rejects E.Bad
            union Later<T> { Full(Seed: T, V: T) }
            pure F(p: Prices, b: B, c: B): Integer {
              let h = Later.Full { Seed: p, V: Map<String, B> { "a": b }.set("b", c) };
              return 0;
            }
            """);
        var analysis = ModuleAnalysis.Build(module, [module]);
        var fn = module.Declarations.OfType<FunctionDecl>().Single();
        var leaf = Nodes(fn.Body!).OfType<ConstructExpr>().Single(n => n.Type.Name == "Map");
        Assert.Null(analysis.Typed.SlotAt(leaf));
        Assert.Null(analysis.Typed.MisfitSlotAt(leaf));
        Assert.Null(analysis.Typed.MisfitSlotAt(leaf with { }));
        Assert.IsType<CallExpr>(Assert.Single(LandingSites.InFunction(fn, analysis)).Node);
    }

    [Theory]
    [InlineData("outer")]
    [InlineData("element")]
    [InlineData("both")]
    public void BlockResult_ProjectsOnlyItsTrailingReceiver(string checks)
    {
        var module = TrulicParser.Parse(MapReceiverFixture.Source("let", "direct", checks));
        var fn = module.Declarations.OfType<FunctionDecl>().Single();
        var binding = (LetStatement)fn.Body!.Statements[0];
        var call = (CallExpr)binding.Value;
        var member = (MemberAccessExpr)call.Target;
        var leaf = (ConstructExpr)member.Object;
        var block = new Block([], leaf, leaf.Location) { End = leaf.End };
        var changed = fn with { Body = fn.Body with { Statements = [binding with { Value = call with { Target = member with { Object = block } } }, .. fn.Body.Statements.Skip(1)] } };
        module = module with { Declarations = module.Declarations.Select(d => ReferenceEquals(d, fn) ? changed : d).ToArray() };
        var analysis = ModuleAnalysis.Build(module, [module]);
        Assert.Null(analysis.Typed.MisfitSlotAt(leaf));
        Assert.Null(analysis.Typed.MisfitSlotAt(leaf with { }));
        Assert.Empty(LandingSites.LandingsAt(leaf, analysis));
        Assert.Empty(LandingSites.StoredContainerLandingsAt(leaf, analysis));
    }
    [Theory]
    [InlineData("open")]
    [InlineData("stored")]
    [InlineData("exact")]
    public void BaseSharedReceiverSlots_RemainSeparateControls(string kind)
    {
        var source = MapReceiverFixture.Source("let", "direct", "outer");
        source = kind switch
        {
            "open" => source.Replace("Map<String, B> { \"a\": b }", "Map { \"a\": b }", System.StringComparison.Ordinal),
            "stored" => source.Replace("xs: List<B>", "xs: Map<String, B>", System.StringComparison.Ordinal).Replace("Map<String, B> { \"a\": b }", "xs", System.StringComparison.Ordinal),
            _ => source.Replace("Map<String, B> { \"a\": b }", "Map<String, BA> { \"a\": BA(b) }", System.StringComparison.Ordinal).Replace(".set(\"b\", c)", ".set(\"b\", BA(c))", System.StringComparison.Ordinal),
        };
        var module = TrulicParser.Parse(source);
        var analysis = ModuleAnalysis.Build(module, [module]);
        var fn = module.Declarations.OfType<FunctionDecl>().Single();
        Assert.Single(LandingSites.InFunction(fn, analysis));
    }
    [Fact]
    public void SetOnAnAliasProducesABaseMapThatLandsAtItsDestination()
    {
        var module = TrulicParser.Parse(MapReceiverFixture.SiblingReceivers);
        Assert.DoesNotContain(SemanticAnalyzer.Analyze([module]).Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        var analysis = ModuleAnalysis.Build(module, [module]);
        var functions = module.Declarations.OfType<FunctionDecl>().ToArray();
        Assert.Equal(2, functions.Length);
        foreach (var function in functions)
        {
            var call = Assert.Single(Nodes(function.Body!).OfType<CallExpr>());
            var receiver = ((MemberAccessExpr)call.Target).Object;
            var leaves = ResultFlow.Leaves(receiver).ToArray();
            Assert.Equal(function.Name == "Direct" ? 1 : 2, leaves.Length);
            Assert.All(leaves, leaf => Assert.Equal("Other", analysis.Typed.TypeOf(leaf)?.Type.Format()));
            Assert.Equal("Map<String, Integer>", analysis.Typed.TypeOf(call)?.Type.Format());
            var landing = Assert.Single(LandingSites.InFunction(function, analysis));
            Assert.Equal("Prices", landing.Type.Name);
            Assert.Same(call, landing.Node);
        }
    }

    public static IEnumerable<object[]> BranchCells =>
        from pair in new[] { "written/open", "open/open", "stored/stored", "written/written" }
        from branch in new[] { "if", "match", "table" }
        from chain in new[] { false, true }
        select new object[] { pair, branch, chain };
    [Fact]
    public void BranchPopulation() => Assert.Equal(24, BranchCells.Count());
    [Theory]
    [MemberData(nameof(BranchCells))]
    public void BranchReceiversLandOnlyAtFinalCall(string pair, string branch, bool chain)
    {
        var forms = pair.Split('/');
        string Leaf(string form, string name) => form == "stored" ? name : $"Map{(form == "written" ? "<String, Integer>" : "")} {{ \"a\": 1 }}";
        var left = Leaf(forms[0], "a");
        var right = Leaf(forms[1], "b");
        var receiver = branch switch {
            "if" => $"if (flag) {{ {left} }} else {{ {right} }}",
            "match" => $"match flag {{ true => {left}, false => {right} }}",
            _ => $"table (flag) {{ (true) => {left}, (false) => {right} }}"
        };
        var module = TrulicParser.Parse($$"""
            module Test.MapBranches
            error E { Bad }
            type Prices: Map<String, Integer> check value.Length > 1 rejects E.Bad
            pure F(a: Map<String, Integer>, b: Map<String, Integer>, flag: Boolean): Prices
              verify "ok" { (Map { "a": 1 }, Map { "a": 1 }, true) == Map { "a": 1, "b": 2{{(chain ? ", \"c\": 3" : "")}} } }
            {
              return ({{receiver}}).set("b", 2){{(chain ? ".set(\"c\", 3)" : "")}};
            }
            """);
        var analysis = ModuleAnalysis.Build(module, [module]);
        var fn = module.Declarations.OfType<FunctionDecl>().Single();
        Assert.DoesNotContain(SemanticAnalyzer.Analyze([module]).Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        var call = Nodes(fn.Body!).OfType<CallExpr>().First();
        Assert.Equal("Map<String, Integer>", analysis.Typed.TypeOf(((MemberAccessExpr)call.Target).Object)?.Type.Format());
        var landing = Assert.Single(LandingSites.InFunction(fn, analysis));
        Assert.Equal("Prices", landing.Type.Name);
        Assert.Same(call, landing.Node);
    }
}
