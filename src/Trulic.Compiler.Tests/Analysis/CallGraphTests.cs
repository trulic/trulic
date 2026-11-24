using Trulic.Compiler.Analysis;
using Trulic.Compiler.Docs;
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

    private const string PrivateNamesakeLib = """
        module P.A

        private pure F(x: Integer): Integer {
          return x + 100;
        }

        /// Reaches its private F.
        pure UseA(x: Integer): Integer
          verify "uses" {
            (1) == 101
          }
        {
          return F(x);
        }
        """;

    private static string PrivateNamesakeCaller(string call) => $$"""
        module P.C

        import P.A{{Alias(call)}}
        import P.B{{Alias(call)}}

        /// Calls the public F.
        pure Go(n: Integer): Integer
          verify "go" {
            (1) == 11
          }
        {
          return {{call}};
        }
        """;

    private static string Alias(string call) => call.StartsWith("X.", StringComparison.Ordinal) ? " as X" : "";

    /// <summary>
    /// Another module's private function is no callee
    /// (<see cref="ImportBindings.Brings"/>): beside a public namesake, the
    /// edge, <see cref="CallGraph.Resolve"/> (which extern taint and mutation
    /// equivalence ask) and the documentation's calls and callers name the
    /// public function, with the caller's file first or last, also where both
    /// imports take one alias (<c>X.F(n)</c>). The private
    /// function's file comes before the public one's in both, where a
    /// first-wins walk of the module list meets it first. The module that
    /// declares the private function keeps its edge to it.
    /// </summary>
    [Theory]
    [InlineData("F(n)", null, false)]
    [InlineData("F(n)", null, true)]
    [InlineData("n.F()", null, false)]
    [InlineData("n.F()", null, true)]
    [InlineData("B.F(n)", "B", false)]
    [InlineData("B.F(n)", "B", true)]
    [InlineData("X.F(n)", "X", false)]
    [InlineData("X.F(n)", "X", true)]
    public void APrivateNamesake_IsNoCallee_ThePublicFunctionIs(string call, string? qualifier, bool callerFirst)
    {
        var sources = new[]
        {
            PrivateNamesakeLib,
            "module P.B\n\n/// Adds ten.\npure F(x: Integer): Integer\n  verify \"f\" {\n    (1) == 11\n  }\n{\n  return x + 10;\n}\n",
            PrivateNamesakeCaller(call),
        };
        var modules = (callerFirst ? [sources[2], sources[0], sources[1]] : sources).Select(TrulicParser.Parse).ToList();
        Assert.Empty(SemanticAnalyzer.Analyze(modules).Diagnostics
            .Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error).Select(d => $"{d.Code} {d.Message}"));
        var graph = CallGraph.Build(modules);

        Assert.Equal(["P.B.F"], graph.Edges["P.C.Go"]);
        Assert.Equal(["P.B.F"], graph.BodyEdges["P.C.Go"]);
        Assert.Equal(["P.A.F"], graph.Edges["P.A.UseA"]);
        Assert.Equal("P.B.F", graph.Resolve(qualifier, "F", "P.C"));
        var links = DocSystemBuilder.Build(modules).System.Modules.SelectMany(m => m.DeclarationLinks).ToArray();
        Assert.Equal(["P.A.UseA->P.A.F", "P.C.Go->P.B.F"], links
            .SelectMany(d => d.Calls.Select(t => $"{d.Target.Module}.{d.Target.Name}->{t.Module}.{t.Name}"))
            .OrderBy(e => e, StringComparer.Ordinal));
        Assert.Equal(["P.A.F<-P.A.UseA", "P.B.F<-P.C.Go"], links
            .SelectMany(d => d.CalledBy.Select(t => $"{d.Target.Module}.{d.Target.Name}<-{t.Module}.{t.Name}"))
            .OrderBy(e => e, StringComparer.Ordinal));
    }

    /// <summary>A public extern beside another module's private namesake: a
    /// call of the name reaches the extern, so extern taint holds, with the
    /// caller's file first or last.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void APrivateNamesake_DoesNotHideThePublicExtern_FromTaint(bool callerFirst)
    {
        var sources = new[]
        {
            PrivateNamesakeLib,
            "extern module P.B\n\n/// Adds ten on the host.\nextern F(x: Integer): Integer\n",
            PrivateNamesakeCaller("F(n)"),
        };
        var modules = (callerFirst ? [sources[2], sources[0], sources[1]] : sources).Select(TrulicParser.Parse).ToList();
        var taint = ExternTaintAnalyzer.Analyze(modules);

        Assert.True(taint.CallReachesExtern(null, "F", "P.C", out var extern_));
        Assert.Equal("P.B.F", extern_);
        Assert.Equal(["P.B.F"], CallGraph.Build(modules).BodyEdges["P.C.Go"]);
    }

    private const string ListedLib = """
        module P.A

        /// Adds a hundred.
        pure F(x: Integer): Integer
          verify "f" {
            (1) == 101
          }
        {
          return x + 100;
        }

        /// Doubles.
        pure G(x: Integer): Integer
          verify "g" {
            (1) == 2
          }
        {
          return x * 2;
        }
        """;

    private const string ListedCaller = """
        module P.C

        import P.A { G }
        import P.B

        /// Calls B's F and A's G.
        pure Go(n: Integer): Integer
          verify "go" {
            (1) == 13
          }
        {
          return F(n) + G(n);
        }
        """;

    /// <summary>
    /// A public function an import's list leaves out is no callee either
    /// (<see cref="ImportBindings.Brings"/>): with <c>import P.A { G }</c> and
    /// <c>import P.B</c>, a bare <c>F(n)</c> is B's, also where A's file comes
    /// first and a first-wins walk of the module list meets A's <c>F</c>
    /// first. The edges, <see cref="CallGraph.Resolve"/> and the
    /// documentation's calls and callers name it.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AFunctionTheListLeavesOut_IsNoCallee(bool callerFirst)
    {
        var sources = new[]
        {
            ListedLib,
            "module P.B\n\n/// Adds ten.\npure F(x: Integer): Integer\n  verify \"f\" {\n    (1) == 11\n  }\n{\n  return x + 10;\n}\n",
            ListedCaller,
        };
        var modules = (callerFirst ? [sources[2], sources[0], sources[1]] : sources).Select(TrulicParser.Parse).ToList();
        Assert.Empty(SemanticAnalyzer.Analyze(modules).Diagnostics
            .Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error).Select(d => $"{d.Code} {d.Message}"));
        var graph = CallGraph.Build(modules);

        Assert.Equal(["P.A.G", "P.B.F"], graph.Edges["P.C.Go"].OrderBy(e => e, StringComparer.Ordinal));
        Assert.Equal(["P.A.G", "P.B.F"], graph.BodyEdges["P.C.Go"].OrderBy(e => e, StringComparer.Ordinal));
        Assert.Equal("P.B.F", graph.Resolve(null, "F", "P.C"));
        var links = DocSystemBuilder.Build(modules).System.Modules.SelectMany(m => m.DeclarationLinks).ToArray();
        Assert.Equal(["P.C.Go->P.A.G", "P.C.Go->P.B.F"], links
            .SelectMany(d => d.Calls.Select(t => $"{d.Target.Module}.{d.Target.Name}->{t.Module}.{t.Name}"))
            .OrderBy(e => e, StringComparer.Ordinal));
        Assert.Equal(["P.A.G<-P.C.Go", "P.B.F<-P.C.Go"], links
            .SelectMany(d => d.CalledBy.Select(t => $"{d.Target.Module}.{d.Target.Name}<-{t.Module}.{t.Name}"))
            .OrderBy(e => e, StringComparer.Ordinal));
    }

    /// <summary>The same list beside a public extern <c>F</c>: the call
    /// reaches the extern, so extern taint holds.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AFunctionTheListLeavesOut_DoesNotHideThePublicExtern_FromTaint(bool callerFirst)
    {
        var sources = new[]
        {
            ListedLib,
            "extern module P.B\n\n/// Adds ten on the host.\nextern F(x: Integer): Integer\n",
            ListedCaller,
        };
        var modules = (callerFirst ? [sources[2], sources[0], sources[1]] : sources).Select(TrulicParser.Parse).ToList();
        var taint = ExternTaintAnalyzer.Analyze(modules);

        Assert.True(taint.CallReachesExtern(null, "F", "P.C", out var extern_));
        Assert.Equal("P.B.F", extern_);
        Assert.Equal(["P.A.G", "P.B.F"], CallGraph.Build(modules).BodyEdges["P.C.Go"].OrderBy(e => e, StringComparer.Ordinal));
    }
}
