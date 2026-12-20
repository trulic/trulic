using System.Linq;
using Trulic.Compiler.CoreIr.Evaluation;
using Trulic.Verification.Internal;
using Xunit;
using Xunit.Abstractions;

namespace Trulic.Verification.Tests.CoreEvaluation;

/// <summary>The evaluator against the emitted C# over contextual functions: a capability a row states at an offset the
/// body normalizes, one the run gives, one a function passes on to the function it calls, a row's call in an expected
/// value, and rows that fail.</summary>
public sealed class CoreEvaluatorCapabilityTests(ITestOutputHelper output)
{
    internal const string Fixture = """
        module Probe.Capabilities

        contextual Later(deadline: Instant): Boolean
          using [Moment]
        {
          return Moment > deadline

          verify "states the clock at an offset" {
            ("2026-03-01T00:00:00Z", Moment: "2026-03-01T02:00:00+01:00") == true
            ("2026-03-01T00:00:00Z", Moment: "2026-03-01T00:30:00+01:00") == true
          }
          verify "leaves the clock to the run" {
            ("2000-01-01T00:00:00Z") == true
          }
        }

        contextual Stamp(label: String, after: Instant): String
          using [Moment, CauseId]
        {
          if (Later(after)) {
            return label
          }
          return ""

          verify "passes its clock on" {
            ("a", "2026-01-01T00:00:00Z", Moment: "2026-03-01T00:00:00Z", CauseId: "10000000-0000-0000-0000-000000000001") == "a"
            ("b", "2026-06-01T00:00:00Z", Moment: "2026-03-01T00:00:00Z", CauseId: "10000000-0000-0000-0000-000000000001") == "b"
            ("c", "2000-01-01T00:00:00Z") == Name("c")
          }
        }

        pure Name(label: String): String
        {
          return label

          verify "names" {
            ("x") == "x"
          }
        }
        """;

    [Fact]
    public void ExpectationUsesTheRowsClock()
    {
        const string source = """
            module Probe.Clock

            contextual Due(fixedDate: Boolean): Instant using [Moment] {
              if (fixedDate) {
                return "2026-02-01T10:00:00Z"
              }
              return Moment

              verify "the deadline is now" {
                (true, Moment: "2026-02-01T10:00:00Z") == it(false)
                (true, Moment: "2026-03-01T10:00:00Z") == it(false)
                (true) == it(false)
                (true, Moment: "2026-02-01T10:00:00Z") == Due(false)
                (true, Moment: "2026-03-01T10:00:00Z") == false.Due()
              }
            }
            """;
        CheckRows(source, VerificationState.Verified, VerificationState.Failed, VerificationState.Failed,
            VerificationState.Verified, VerificationState.Failed);
    }

    [Fact]
    public void TransitionFieldChecksUseTheRowsClock()
    {
        const string source = """
            module Probe.Transition
            contextual Clock(): Instant using [Moment] {
              return Moment
              verify "default" { () == "2026-01-01T00:00:00Z" }
            }
            union Phase {
              Draft
              Active
            }
            shape Ticket {
              Status: Phase
              Seen: Option<Instant>
              transitions on Status {
                using [Moment]
                Activate: Draft => Active with { Seen: Some(Moment) }
                verify "activation" {
                  Activate(Ticket { Status: Phase.Draft, Seen: None }, Moment: "2026-02-01T10:00:00Z") is { Seen: Some(Clock()) }
                  Activate(Ticket { Status: Phase.Draft, Seen: None }, Moment: "2026-02-01T10:00:00Z") is { Seen: Some("2026-01-01T00:00:00Z") }
                }
              }
            }
            """;
        CheckRows(source, VerificationState.Verified, VerificationState.Verified, VerificationState.Failed);
    }

    [Fact]
    public void OnlyTheNamedCapabilityChangesForOneCall()
    {
        const string source = """
            module Probe.Overrides

            contextual Matches(expected: Uuid): Boolean using [CauseId] {
              return CauseId == expected

              verify "default" { ("00000000-0000-0000-0000-000000000001") == true }
            }

            contextual Ready(fixedValue: Boolean): Boolean using [Moment, CauseId] {
              if (fixedValue) {
                return true
              }
              let deadline: Instant = "2026-02-01T10:00:00Z"
              return Moment == deadline && Matches("10000000-0000-0000-0000-000000000001")

              verify "the second call inherits the clock" {
                (true, Moment: "2026-02-01T10:00:00Z") == it(false, CauseId: "10000000-0000-0000-0000-000000000001")
                (true, Moment: "2026-03-01T10:00:00Z") == it(false, CauseId: "10000000-0000-0000-0000-000000000001")
                (true, CauseId: "10000000-0000-0000-0000-000000000001") == Matches("10000000-0000-0000-0000-000000000001")
                (true) == Matches("10000000-0000-0000-0000-000000000001")
                (false, Moment: "2026-02-01T10:00:00Z") == it(false, CauseId: "10000000-0000-0000-0000-000000000001")
              }
            }
            """;
        CheckRows(source, VerificationState.Verified, VerificationState.Verified, VerificationState.Failed, VerificationState.Verified,
            VerificationState.Failed, VerificationState.Failed);
    }

    [Fact]
    public void CollationLivesThroughTheExpectationAndAnOverrideEndsWithItsCall()
    {
        const string source = """
            module Probe.Sort

            contextual Rank(fixedOrder: Boolean): List<String> using [Collation] {
              if (fixedOrder) {
                return ["Åke", "Zed"]
              }
              return ["Zed", "Åke"].sort(value => value, Collation)

              verify "English and ordinal" {
                (true, Collation: "en") == it(false)
                (true, Collation: "en") == it(false, Collation: "sv-SE")
                (true) == it(false)
                (true) == it(false, Collation: "en")
              }
            }
            """;
        CheckRows(source, VerificationState.Verified, VerificationState.Failed, VerificationState.Failed, VerificationState.Verified);
    }

    private void CheckRows(string source, params VerificationState[] states)
    {
        var (modules, paths) = CoreEvaluatorDifferentialTests.Analyze([("rows.trulic", source)]);
        var comparison = CoreEvaluatorParity.Compare(modules, paths, config: null);
        output.WriteLine(comparison.Report);
        Assert.True(comparison.Ran, comparison.Report);
        Assert.Empty(comparison.Refusals);
        Assert.Empty(comparison.Mismatches);
        Assert.Equal(states.Length, comparison.Compared);
        var evaluator = CoreEvaluator.Build(modules, paths, config: null);
        Assert.Equal(states, CoreEvaluatorParity.Run(evaluator, filter: null, default).Select(row => row.Result!.State));
    }

    [Fact]
    public void ContextualFunctions_GiveTheEmittedEvidence_WithTheirCapabilities()
    {
        var (modules, paths) = CoreEvaluatorDifferentialTests.Analyze([("probe-capabilities.trulic", Fixture)]);
        var comparison = CoreEvaluatorParity.Compare(modules, paths, config: null);
        output.WriteLine(comparison.Report);
        Assert.True(comparison.Ran, comparison.Report);
        Assert.True(comparison.Mismatches.Count == 0, comparison.Report);
        Assert.True(comparison.Refusals.Count == 0, comparison.Report);
        Assert.True(comparison.Compared == comparison.Emitted, comparison.Report);

        var evaluator = CoreEvaluator.Build(modules, paths, config: null);
        var results = CoreEvaluatorParity.Run(evaluator, filter: null, default).Select(row => row.Result!).ToList();
        Assert.Contains(results, result => result.TargetFunction == "Probe.Capabilities.Later" && result.State == VerificationState.Failed);
        Assert.Contains(results, result => result.TargetFunction == "Probe.Capabilities.Stamp" && result.State == VerificationState.Failed);
        Assert.Contains(results, result => result.TargetFunction == "Probe.Capabilities.Stamp" && result.State == VerificationState.Verified);
    }
}
