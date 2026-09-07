using Trulic.Compiler.Analysis;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// Tests for <see cref="CallGraph"/>'s two adjacency sets and for the
/// positions its walk reads as call sites. <c>Edges</c> covers every context a
/// call executes from — a body, a check clause, and the construction edges
/// that reach a constrained type's check node; <c>BodyEdges</c> covers a
/// function's own body and checks. Neither carries a <c>verify</c> row. A
/// consumer picks the one its question needs, so the split is pinned here
/// rather than inside each consumer's tests.
/// </summary>
public class CallGraphTests
{
    private static CallGraph Build(params string[] sources) =>
        CallGraph.Build(sources.Select(TrulicParser.Parse).ToList());

    [Fact]
    public void AVerifyRowCall_IsInNeitherGraph()
    {
        var graph = Build("""
            module Test.Graph
            pure Double(n: Integer): Integer
              verify "via Half" { (Half(4)) == 4 }
            {
              return n * 2;
            }
            pure Half(n: Integer): Integer
            {
              return n / 2 rounded Floor to 0;
            }
            """);

        Assert.DoesNotContain("Test.Graph.Half", graph.Edges["Test.Graph.Double"]);
        Assert.DoesNotContain("Test.Graph.Half", graph.BodyEdges["Test.Graph.Double"]);
    }

    /// <summary>
    /// Constructing a constrained type re-runs its checks, so the edge to the
    /// type's check node is executable and stays in <c>Edges</c> (#432). It is
    /// not a body edge of the constructing function, so <c>BodyEdges</c> keeps
    /// its own narrower shape.
    /// </summary>
    [Fact]
    public void AConstructionEdge_IsAnEdge_AndNotABodyEdge()
    {
        var graph = Build("""
            module Test.Graph
            error E { TooSmall }
            shape Positive {
              Value: Integer
              check Value > 0 rejects E.TooSmall
            }
            pure Make(n: Integer): Positive
            {
              return Positive { Value: n };
            }
            """);

        Assert.Contains("check:Test.Graph.Positive", graph.Edges["Test.Graph.Make"]);
        Assert.DoesNotContain("check:Test.Graph.Positive", graph.BodyEdges["Test.Graph.Make"]);
    }

    [Fact]
    public void ABodyCall_IsInBothGraphs()
    {
        var graph = Build("""
            module Test.Graph
            pure Add(a: Integer, b: Integer): Integer { return a + b; }
            pure Twice(n: Integer): Integer { return Add(n, n); }
            """);

        Assert.Contains("Test.Graph.Add", graph.Edges["Test.Graph.Twice"]);
        Assert.Contains("Test.Graph.Add", graph.BodyEdges["Test.Graph.Twice"]);
    }

    [Fact]
    public void ACheckClauseCall_IsInBothGraphs()
    {
        var graph = Build("""
            module Test.Graph
            pure Positive(n: Integer): Boolean { return n > 0; }
            pure Take(n: Integer): Integer
              check Positive(n) rejects MathError.DivideByZero
            {
              return n;
            }
            """);

        Assert.Contains("Test.Graph.Positive", graph.Edges["Test.Graph.Take"]);
        Assert.Contains("Test.Graph.Positive", graph.BodyEdges["Test.Graph.Take"]);
    }

    /// <summary>
    /// A pattern head is a binder. `Ready(a) =&gt;` parses as a call over
    /// `Ready`, and the walk must not read it as one — in either graph, and in
    /// either pattern position.
    /// </summary>
    [Theory]
    [InlineData("match", """
        return match s {
          Ready(a) => a
          Idle => 0.0
        };
        """)]
    [InlineData("table", """
        return table (s) {
          (Ready(a)) => a
          (_) => 0.0
        };
        """)]
    public void APatternHead_IsNotACallSite(string position, string body)
    {
        var graph = Build($$"""
            module Test.Graph
            union Signal {
              Idle
              Ready(Amount: Decimal)
            }
            pure Ready(s: Signal): Decimal
            {
              {{body}}
            }
            """);

        Assert.True(graph.Edges["Test.Graph.Ready"].Count == 0,
            $"A `{position}` pattern head spelled like the function is a binder, so it "
            + "yields no edge. Read: " + string.Join(", ", graph.Edges["Test.Graph.Ready"]));
    }

    /// <summary>
    /// An arm BODY is evaluated code, so the same spelling there is a call in
    /// both graphs. Without this the row above could pass by reading nothing
    /// at all.
    /// </summary>
    [Fact]
    public void AnArmBodyCall_IsACallSite()
    {
        var graph = Build("""
            module Test.Graph
            union Signal {
              Idle
              Ready(Amount: Decimal)
            }
            pure Ready(s: Signal): Decimal
            {
              return match s {
                Ready(a) => a
                Idle => Ready(s)
              };
            }
            """);

        Assert.Contains("Test.Graph.Ready", graph.Edges["Test.Graph.Ready"]);
        Assert.Contains("Test.Graph.Ready", graph.BodyEdges["Test.Graph.Ready"]);
    }
}
