namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// What <c>state</c> reaches in a row of facts (#744), measured through the
/// same classifier the probe corpus uses. Re-expressed from a projection
/// <c>verify</c> row (D5): a read model binds no <c>state</c> anywhere, so a
/// row that names it names nothing.
/// <para>
/// Both spellings are refused at analysis: the bare name as undefined
/// (TRULIC2002), and the member form as undefined and as a member read the
/// receiver cannot answer (TRULIC2123).
/// </para>
/// </summary>
public class VerifyRowStateScopeTests
{
    private const string BareState = """
        module Probe.RowStateBare

        union Ev {
          Tick
        }

        shape Box {
          Count: Integer

          transitions {
            init { Count: 0 }

            handles Ev {
              Tick: _ => with { Count: Count + 1 }
            }

            verify "a row naming state bare" {
              [ Ev.Tick ] is { Count: state }
            }
          }
        }
        """;

    private const string StateMember = """
        module Probe.RowStateMember

        union Ev {
          Tick
        }

        shape Box {
          Count: Integer

          transitions {
            init { Count: 0 }

            handles Ev {
              Tick: _ => with { Count: Count + 1 }
            }

            verify "a row naming a member of state" {
              [ Ev.Tick ] is { Count: state.Count }
            }
          }
        }
        """;

    [Fact]
    public void BareStateInARowOfFacts_IsRefusedAtAnalysis()
    {
        var outcome = InvariantClassifier.ClassifySources([("RowStateBare.trulic", BareState)]);

        Assert.Equal("rejected [TRULIC2002]", outcome.Render());
    }

    [Fact]
    public void StateMemberInARowOfFacts_IsRefusedAtAnalysis()
    {
        var outcome = InvariantClassifier.ClassifySources([("RowStateMember.trulic", StateMember)]);

        Assert.Equal("rejected [TRULIC2002, TRULIC2123]", outcome.Render());
    }
}
