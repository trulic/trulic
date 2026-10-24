using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// <see cref="CodeRoot.Kind"/> maps every enumerated root to its POSITION in
/// the declaration. This is an N-position → M-kind mapping, so it is asserted
/// as the FULL mapping with exact counts over a fixture that lowers every
/// kind — an existence check would pass with a mis-kinded root falling into a
/// neighbouring bucket, and the one consumer whose semantics hang on the kind
/// (the mutation generator's rejection-position rule) would silently mutate
/// the wrong positions.
/// </summary>
public class CodeRootKindTests
{
    private const string Fixture = """
        module Probe.RootKinds

        error KindError {
          Nope(Reason: String)
        }

        type Positive: Integer
          check "alias-check" value > 0 rejects KindError.Nope("must be positive")

        union Phase {
          Started
          Stopped
        }

        pure Run(n: Integer): Integer
          rejects KindError
          check "function-check" n < 100 rejects KindError.Nope("too large")
        {
          return n;
        }

        shape Machine {
          Phase: Phase
          Count: Integer

          check "shape-check" Count >= 0 rejects KindError.Nope("negative count")

          transitions on Phase {
            init { Phase: Started, Count: 0 }
            Stop(final: Integer) {
              Started => Stopped when final != 1
                check "transition-check" final >= 0 rejects KindError.Nope("negative final")
                with { Count: final }
              otherwise rejects KindError.Nope("one is not final")
            }
          }
        }

        union Tick {
          Ticked(N: Integer)
        }

        projection Counter handles Tick {
          init {
            Total: 0,
          }

          when Ticked(evt) {
            return state with { Total: state.Total + evt.N };
          }
        }
        """;

    [Fact]
    public void EveryRootKind_IsAssigned_WithExactCounts()
    {
        var module = TrulicParser.Parse(Fixture);
        var byKind = new Dictionary<CodeRootKind, int>();
        var total = 0;
        foreach (var root in CodeRootEnumerator.Enumerate(module))
        {
            total++;
            byKind[root.Kind] = byKind.TryGetValue(root.Kind, out var n) ? n + 1 : 1;
        }

        // The full mapping: function body; four check surfaces (alias,
        // function, shape decl, transition arrow) each lowering a condition
        // AND a rejection payload; the arrow's guard, target and with-update;
        // the transition's `otherwise` payload (#744); the two values of the
        // block's `init { … }` record (#744); the projection's init and one
        // handler.
        Assert.Equal(1, byKind[CodeRootKind.FunctionBody]);
        Assert.Equal(4, byKind[CodeRootKind.CheckCondition]);
        Assert.Equal(5, byKind[CodeRootKind.RejectionPayload]);
        Assert.Equal(1, byKind[CodeRootKind.TransitionGuard]);
        Assert.Equal(1, byKind[CodeRootKind.TransitionTarget]);
        Assert.Equal(1, byKind[CodeRootKind.TransitionWithUpdate]);
        Assert.Equal(2, byKind[CodeRootKind.TransitionInit]);
        Assert.Equal(1, byKind[CodeRootKind.ProjectionInit]);
        Assert.Equal(1, byKind[CodeRootKind.ProjectionHandler]);
        Assert.Equal(
            ["alias-check", "function-check", "shape-check", "transition-check"],
            CodeRootEnumerator.Enumerate(module)
                .Where(root => root.Kind == CodeRootKind.CheckCondition)
                .Select(root => root.CheckLabel)
                .OrderBy(label => label, StringComparer.Ordinal));
        Assert.All(
            CodeRootEnumerator.Enumerate(module)
                .Where(root => root.Kind != CodeRootKind.CheckCondition),
            root => Assert.Null(root.CheckLabel));
        // Cross-consistency: the buckets partition the enumeration — no root
        // carries a kind outside the nine, none is double-counted.
        Assert.Equal(total, byKind.Values.Sum());
        Assert.Equal(17, total);
        // The enum itself is fully exercised by this fixture: every declared
        // kind appears at least once, so a new kind cannot ship untested here.
        foreach (var kind in Enum.GetValues<CodeRootKind>())
            Assert.True(byKind.ContainsKey(kind), $"fixture lowers no {kind} root");
    }

    /// <summary>
    /// #619 — `init` is the fold's identity element, so it binds nothing, while
    /// a handler binds the accumulator and its event payload. The init root
    /// keeps its kind and its empty guard set, so no verification condition
    /// moves. <c>probes/619-state-in-init</c> records the emitted CS0103 the
    /// bound name produced.
    /// </summary>
    [Fact]
    public void ProjectionRoots_BindStateInAHandlerOnly()
    {
        var module = TrulicParser.Parse(Fixture);
        var roots = CodeRootEnumerator.Enumerate(module).ToList();

        var init = Assert.Single(roots, root => root.Kind == CodeRootKind.ProjectionInit);
        Assert.Empty(init.Scope);
        Assert.Empty(init.InitialGuards);

        var handler = Assert.Single(roots, root => root.Kind == CodeRootKind.ProjectionHandler);
        Assert.Equal(
            ["evt", "state"],
            handler.Scope.Keys.OrderBy(name => name, StringComparer.Ordinal));
        Assert.Equal("Counter", handler.Scope["state"]);
    }
}
