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
          verify "states the clock at an offset" {
            ("2026-03-01T00:00:00Z", Moment: "2026-03-01T02:00:00+01:00") == true
            ("2026-03-01T00:00:00Z", Moment: "2026-03-01T00:30:00+01:00") == true
          }
          verify "leaves the clock to the run" {
            ("2000-01-01T00:00:00Z") == true
          }
        {
          return Moment > deadline;
        }

        contextual Stamp(label: String, after: Instant): String
          using [Moment, CauseId]
          verify "passes its clock on" {
            ("a", "2026-01-01T00:00:00Z", Moment: "2026-03-01T00:00:00Z", CauseId: "10000000-0000-0000-0000-000000000001") == "a"
            ("b", "2026-06-01T00:00:00Z", Moment: "2026-03-01T00:00:00Z", CauseId: "10000000-0000-0000-0000-000000000001") == "b"
            ("c", "2000-01-01T00:00:00Z") == Name("c")
          }
        {
          if (Later(after)) {
            return label;
          }
          return "";
        }

        pure Name(label: String): String
          verify "names" {
            ("x") == "x"
          }
        {
          return label;
        }
        """;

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
