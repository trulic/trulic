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
          check value > 0 rejects KindError.Nope("must be positive")

        union Phase {
          Started
          Stopped
        }

        pure Run(n: Integer): Integer
          rejects KindError
          check n < 100 rejects KindError.Nope("too large")
        {
          return n;
        }

        shape Machine {
          Phase: Phase
          Count: Integer

          check Count >= 0 rejects KindError.Nope("negative count")

          transitions on Phase {
            Stop(final: Integer) {
              Started => Stopped
                check final >= 0 rejects KindError.Nope("negative final")
                with { Count: final }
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
        // AND a rejection payload; the arrow's target and with-update; the
        // projection's init and one handler.
        Assert.Equal(1, byKind[CodeRootKind.FunctionBody]);
        Assert.Equal(4, byKind[CodeRootKind.CheckCondition]);
        Assert.Equal(4, byKind[CodeRootKind.RejectionPayload]);
        Assert.Equal(1, byKind[CodeRootKind.TransitionTarget]);
        Assert.Equal(1, byKind[CodeRootKind.TransitionWithUpdate]);
        Assert.Equal(1, byKind[CodeRootKind.ProjectionInit]);
        Assert.Equal(1, byKind[CodeRootKind.ProjectionHandler]);
        // Cross-consistency: the buckets partition the enumeration — no root
        // carries a kind outside the seven, none is double-counted.
        Assert.Equal(total, byKind.Values.Sum());
        Assert.Equal(13, total);
        // The enum itself is fully exercised by this fixture: every declared
        // kind appears at least once, so a new kind cannot ship untested here.
        foreach (var kind in Enum.GetValues<CodeRootKind>())
            Assert.True(byKind.ContainsKey(kind), $"fixture lowers no {kind} root");
    }
}
