namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// What <c>state</c> reaches in a projection <c>verify</c> row, measured through
/// the same classifier the probe corpus uses.
/// <para>
/// The <c>init</c> block is settled: it binds no accumulator, and
/// <c>probes/619-state-in-init</c> records the refusal. A ROW is a different
/// position with a different owner.
/// <c>UndefinedReferenceAnalyzer.CollectQualifiedHeads</c> seeds <c>state</c>
/// into the module-wide admission set, and a row's value is walked against that
/// set, so a BARE <c>state</c> in a row is admitted and reaches Roslyn. The
/// MEMBER form is refused, which is why the member surface declines by position
/// rather than by "the receiver has no type".
/// </para>
/// <para>
/// These two cases are the committed reproduction for the deferred finding. The
/// bare case belongs in <c>probes/</c>, and it cannot go there yet:
/// <c>probes/README.md</c> refuses a manifest that cites an unrelated issue, and
/// citing #619 would make the corpus expect a flip when #619 closes. The probe
/// lands once the finding has a number of its own.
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
        }

        projection Box handles Ev {
          init {
            Count: 0,
          }

          when Tick(evt) {
            return state with { Count: state.Count + 1 };
          }

          verify "a row naming state bare" {
            [ Ev.Tick ] is { Count: state }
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
        }

        projection Box handles Ev {
          init {
            Count: 0,
          }

          when Tick(evt) {
            return state with { Count: state.Count + 1 };
          }

          verify "a row naming a member of state" {
            [ Ev.Tick ] is { Count: state.Count }
          }
        }
        """;

    [Fact]
    public void BareStateInAProjectionVerifyRow_IsAnalysisCleanAndFailsRoslyn()
    {
        var outcome = InvariantClassifier.ClassifySources([("RowStateBare.trulic", BareState)]);

        Assert.Equal("invariant-violation [CS0103]", outcome.Render());
    }

    [Fact]
    public void StateMemberInAProjectionVerifyRow_IsRefusedAtAnalysis()
    {
        var outcome = InvariantClassifier.ClassifySources([("RowStateMember.trulic", StateMember)]);

        Assert.Equal("rejected [TRULIC2123]", outcome.Render());
    }
}
