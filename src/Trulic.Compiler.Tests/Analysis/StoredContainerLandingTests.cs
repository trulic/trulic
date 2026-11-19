using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// A stored container whose elements convert to an alias over a container
/// lands at that alias as a whole value (§3.3): the emitter converts the
/// container element by element and then builds the alias, running its
/// checks. So it is a landing of the alias like any other, which the
/// obligations count and the gate proves; an element that enters an alias
/// over a container is an element landing.
/// </summary>
public class StoredContainerLandingTests
{
    // The codes are spelled out, not read from DiagnosticCodes, so the file
    // states the contract on its own.
    private const string NeverRaised = "TRULIC3003";
    private const string MissingRow = "TRULIC3002";

    private const string Header = """
        module Sc.Sites

        error E { Bad }

        shape B { N: Integer }

        type BA: B

        type Prices: Map<String, BA>
          check value.Length > 1 rejects E.Bad

        type Few: Prices

        type Bare: Map<String, BA>

        type Rows: List<Prices>

        type Gate: List<BA>
          check value.Length > 1 rejects E.Bad

        shape Book { Items: Prices }

        pure Take(p: Prices): Prices
          verify "rows" { (Map { "a": B { N: 1 }, "b": B { N: 2 } }) == Map { "a": B { N: 1 }, "b": B { N: 2 } } }
        {
          return p;
        }

        """;

    private const string Sites = """
        pure Sites(m: Map<String, B>, flag: Boolean): List<Prices>
          verify "rows" { (Map { "a": B { N: 1 }, "b": B { N: 2 } }, true) == [] }
        {
          let annotated: Prices = m;
          let chained: Few = m;
          let bare: Bare = m;
          let boxed = Book { Items: m };
          let passed = Take(m);
          let some: Option<Prices> = Some(m);
          let branched: Prices = if (flag) { m } else { m };
          let compared = annotated.Length == m.Length;
          return [m];
        }
        """;

    private static (ModuleDecl Module, ModuleAnalysis Analysis) Build(string body)
    {
        var module = TrulicParser.Parse(Header + body);
        return (module, ModuleAnalysis.Build(module, [module]));
    }

    private static List<Diagnostic> Errors(string body, string code) =>
        SemanticAnalyzer.Analyze([TrulicParser.Parse(Header + body)]).Diagnostics
            .Where(d => d.Code == code)
            .ToList();

    /// <summary>The line and column of the <paramref name="skip"/>th value
    /// <c>m</c>, a name standing alone, on the line that holds
    /// <paramref name="line"/>.</summary>
    private static (int Line, int Column) ValueAt(string line, int skip = 0)
    {
        var lines = (Header + Sites).ReplaceLineEndings("\n").Split('\n');
        var number = Array.FindIndex(lines, l => l.Contains(line, StringComparison.Ordinal));
        var text = lines[number];
        var seen = 0;
        for (var i = 0; i < text.Length; i++)
        {
            var alone = text[i] == 'm'
                && (i == 0 || !char.IsLetterOrDigit(text[i - 1]))
                && (i + 1 == text.Length || !char.IsLetterOrDigit(text[i + 1]));
            if (alone && seen++ == skip)
                return (number + 1, i + 1);
        }
        throw new InvalidOperationException($"no value in `{line}`");
    }

    [Theory]
    [InlineData("let annotated: Prices = m;", 0)]
    [InlineData("let chained: Few = m;", 0)]
    [InlineData("let boxed = Book { Items: m };", 0)]
    [InlineData("let passed = Take(m);", 0)]
    [InlineData("let some: Option<Prices> = Some(m);", 0)]
    [InlineData("let branched: Prices = if (flag) { m } else { m };", 0)]
    [InlineData("let branched: Prices = if (flag) { m } else { m };", 1)]
    [InlineData("return [m];", 0)]
    public void AStoredContainer_LandsAtTheAliasOverItsContainer(string line, int skip)
    {
        var (module, analysis) = Build(Sites);
        var function = module.Declarations.OfType<FunctionDecl>().Single(f => f.Name == "Sites");
        var at = ValueAt(line, skip);

        var landing = Assert.Single(LandingSites.InFunction(function, analysis),
            l => (l.Node.Location.Line, l.Node.Location.Column) == at);
        Assert.Equal("Prices", landing.Type.Name);
    }

    [Theory]
    // An alias without a check runs nothing.
    [InlineData("let bare: Bare = m;")]
    // An operand reads the base value and builds no alias value.
    [InlineData("let compared = annotated.Length == m.Length;")]
    public void AStoredContainer_ThatRunsNoCheck_IsNoLanding(string line)
    {
        var (module, analysis) = Build(Sites);
        var function = module.Declarations.OfType<FunctionDecl>().Single(f => f.Name == "Sites");
        var number = ValueAt(line).Line;

        Assert.DoesNotContain(LandingSites.InFunction(function, analysis), l => l.Node.Location.Line == number);
    }

    [Fact]
    public void AnElementAliasOverAContainer_IsAnElementLanding()
    {
        var (module, analysis) = Build("""
            pure Nest(ms: List<Map<String, B>>): Rows
              verify "rows" { ([]) == [] }
            {
              return ms;
            }
            """);
        var function = module.Declarations.OfType<FunctionDecl>().Single(f => f.Name == "Nest");
        var value = ((ReturnStatement)function.Body!.Statements[0]).Value;

        var element = Assert.Single(LandingSites.StoredContainerLandingsAt(value, analysis));
        Assert.Equal("Prices", element.Alias.Name);
        Assert.DoesNotContain(LandingSites.InFunction(function, analysis), l => ReferenceEquals(l.Node, value));
    }

    [Fact]
    public void ACarriedContainerRejection_IsRaised_AndNeedsItsRow()
    {
        const string body = """
            pure Open(m: Map<String, B>): Prices
              rejects E.Bad
              verify "rows" { (Map { "a": B { N: 1 }, "b": B { N: 2 } }) == Map { "a": B { N: 1 }, "b": B { N: 2 } } }
            {
              return m;
            }
            """;

        Assert.Empty(Errors(body, NeverRaised));
        var missing = Assert.Single(Errors(body, MissingRow));
        Assert.Equal("Rejection 'E.Bad' is used in function 'Open' but has no verification", missing.Message);
    }

    [Fact]
    public void ACarriedContainerRejection_WithItsRow_IsClean()
    {
        const string body = """
            pure Open(m: Map<String, B>): Prices
              rejects E.Bad
              verify "rows" {
                (Map { "a": B { N: 1 }, "b": B { N: 2 } }) == Map { "a": B { N: 1 }, "b": B { N: 2 } }
                (Map { "a": B { N: 1 } }) rejects E.Bad
              }
            {
              return m;
            }
            """;

        Assert.Empty(Errors(body, NeverRaised));
        Assert.Empty(Errors(body, MissingRow));
    }

    /// <summary>
    /// A fold seed that does not take the slot accumulates at its own type,
    /// and only the fold's result enters the slot, as the emitter lowers it.
    /// So the seed is no landing, for a stored container and for the alias's
    /// own container alike; the sampler reads the same <c>LandingsAt</c>.
    /// </summary>
    [Fact]
    public void AFoldSeedThatAccumulatesAtItsOwnType_IsNoLanding()
    {
        var (module, analysis) = Build("""
            pure Folded(ms: List<B>, m: List<B>, ns: List<BA>, n: List<BA>): Gate
              verify "rows" { ([], [B { N: 1 }, B { N: 2 }], [], [B { N: 1 }, B { N: 2 }]) == [B { N: 1 }, B { N: 2 }] }
            {
              let stored: Gate = ms.fold(m, acc => x => acc.add(x));
              return ns.fold(n, acc => x => acc.add(x));
            }
            """);
        var function = module.Declarations.OfType<FunctionDecl>().Single(f => f.Name == "Folded");
        var folds = new[]
        {
            (CallExpr)((LetStatement)function.Body!.Statements[0]).Value,
            (CallExpr)((ReturnStatement)function.Body.Statements[1]).Value,
        };
        var landings = LandingSites.InFunction(function, analysis);

        foreach (var fold in folds)
        {
            Assert.Empty(LandingSites.LandingsAt(fold.Arguments[0], analysis));
            Assert.Empty(LandingSites.StoredContainerLandingsAt(fold.Arguments[0], analysis));
            Assert.DoesNotContain(landings, l => ReferenceEquals(l.Node, fold.Arguments[0]));
            Assert.Equal("Gate", Assert.Single(landings, l => ReferenceEquals(l.Node, fold)).Type.Name);
        }
    }

    /// <summary>
    /// No part of such a seed is typed at the fold's slot: a branch result
    /// and a <c>Some</c> payload are no landings either.
    /// </summary>
    [Fact]
    public void ThePartsOfAFoldSeedThatAccumulatesAtItsOwnType_AreNoLandings()
    {
        var (module, analysis) = Build("""
            pure Parts(f: Boolean, ms: List<B>, m: List<B>, n: List<B>): Gate
              verify "rows" { (f: true, ms: [B { N: 1 }, B { N: 2 }], m: [], n: []) == [B { N: 1 }, B { N: 2 }] }
            {
              let wrapped: Option<Gate> = ms.fold(Some(m), acc => x => Some([x, x]));
              return ms.fold(if (f) { m } else { n }, acc => x => acc.add(x));
            }
            """);
        var function = module.Declarations.OfType<FunctionDecl>().Single(f => f.Name == "Parts");
        var some = (SomeExpr)((CallExpr)((LetStatement)function.Body!.Statements[0]).Value).Arguments[0];
        var branch = (IfExpr)((CallExpr)((ReturnStatement)function.Body.Statements[1]).Value).Arguments[0];
        var parts = new[] { some.Value }.Concat(Trulic.Compiler.Analysis.Binding.ResultFlow.Leaves(branch))
            .ToList();
        Assert.Equal(3, parts.Count);
        var landings = LandingSites.InFunction(function, analysis);

        foreach (var part in parts)
        {
            Assert.Empty(LandingSites.LandingsAt(part, analysis));
            Assert.Empty(LandingSites.StoredContainerLandingsAt(part, analysis));
            Assert.DoesNotContain(landings, l => ReferenceEquals(l.Node, part));
        }
    }

    /// <summary>
    /// A <c>map</c> callback's stored result is no landing: the emitter writes
    /// it as it is and converts the list the call returns, so the call holds
    /// the element landing. The twin's result, typed at the alias, converts in
    /// the lambda and lands there.
    /// </summary>
    [Fact]
    public void AMapCallbacksStoredResult_IsNoLanding_TheCallIs()
    {
        var (module, analysis) = Build("""
            pure Mapped(ms: List<List<B>>, ns: List<List<BA>>): List<Gate>
              verify "rows" { ([], []) == [] }
            {
              let stored: List<Gate> = ms.map(x => x);
              return ns.map(y => y);
            }
            """);
        var function = module.Declarations.OfType<FunctionDecl>().Single(f => f.Name == "Mapped");
        var stored = (CallExpr)((LetStatement)function.Body!.Statements[0]).Value;
        var twin = (CallExpr)((ReturnStatement)function.Body.Statements[1]).Value;
        var x = ((LambdaExpr)stored.Arguments[0]).Body;
        var y = ((LambdaExpr)twin.Arguments[0]).Body;

        Assert.Empty(LandingSites.LandingsAt(x, analysis));
        Assert.Empty(LandingSites.StoredContainerLandingsAt(x, analysis));
        Assert.Equal("Gate", Assert.Single(LandingSites.StoredContainerLandingsAt(stored, analysis)).Alias.Name);
        Assert.Equal("Gate", Assert.Single(LandingSites.LandingsAt(y, analysis)).Alias.Name);
    }

    /// <summary>
    /// A branching callback leaves its results as they are too, so the call
    /// holds the element landing however the callback branches; no result of
    /// the branch lands.
    /// </summary>
    [Fact]
    public void AMapCallbackThatBranches_LeavesTheLandingAtTheCall()
    {
        var (module, analysis) = Build("""
            pure Branched(ms: List<List<B>>, flag: Boolean): List<Gate>
              verify "rows" { ([], true) == [] }
            {
              return ms.map(x => if (flag) { x } else { x });
            }
            """);
        var function = module.Declarations.OfType<FunctionDecl>().Single(f => f.Name == "Branched");
        var call = (CallExpr)((ReturnStatement)function.Body!.Statements[0]).Value;
        var branch = ((LambdaExpr)call.Arguments[0]).Body;
        var leaves = Trulic.Compiler.Analysis.Binding.ResultFlow.Leaves(branch).ToList();

        Assert.Equal(2, leaves.Count);
        Assert.Equal("Gate", Assert.Single(LandingSites.StoredContainerLandingsAt(call, analysis)).Alias.Name);
        foreach (var leaf in leaves)
        {
            Assert.Empty(LandingSites.LandingsAt(leaf, analysis));
            Assert.Empty(LandingSites.StoredContainerLandingsAt(leaf, analysis));
        }
    }

    /// <summary>
    /// A callback that wraps its branch in a <c>Some</c> or a list literal
    /// leaves the wrapper and everything in it as it is, in a stored source and
    /// in the base twin alike, whose <c>Option&lt;List&lt;BA&gt;&gt;</c> does not
    /// fill the <c>Option&lt;Gate&gt;</c> either: the emitter converts the list
    /// the call returns, so the call holds the landing and no node of the
    /// callback's result does.
    /// </summary>
    [Theory]
    [InlineData("List<List<B>>", "Option", "Some(if (flag) { x } else { x })")]
    [InlineData("List<List<BA>>", "Option", "Some(if (flag) { x } else { x })")]
    [InlineData("List<List<B>>", "List", "[if (flag) { x } else { x }]")]
    [InlineData("List<List<BA>>", "List", "[if (flag) { x } else { x }]")]
    public void AMapCallbackThatWrapsItsBranch_LeavesTheLandingAtTheCall(string items, string wrapper, string body)
    {
        var (module, analysis) = Build($$"""
            pure Wrapped(ms: {{items}}, flag: Boolean): List<{{wrapper}}<Gate>>
              verify "rows" { ([], true) == [] }
            {
              return ms.map(x => {{body}});
            }
            """);
        var function = module.Declarations.OfType<FunctionDecl>().Single(f => f.Name == "Wrapped");
        var call = (CallExpr)((ReturnStatement)function.Body!.Statements[0]).Value;
        var wrapped = ((LambdaExpr)call.Arguments[0]).Body;
        var branch = wrapped is SomeExpr some ? some.Value : Assert.Single(((ListExpr)wrapped).Elements);
        var leaves = Trulic.Compiler.Analysis.Binding.ResultFlow.Leaves(branch).ToList();

        Assert.Equal(2, leaves.Count);
        Assert.Equal("Gate", Assert.Single(LandingSites.StoredContainerLandingsAt(call, analysis)).Alias.Name);
        foreach (var node in leaves.Prepend(branch).Prepend(wrapped))
        {
            Assert.Empty(LandingSites.LandingsAt(node, analysis));
            Assert.Empty(LandingSites.StoredContainerLandingsAt(node, analysis));
        }
    }
}
