using System.Linq;
using Trulic.Verification.Internal;
using Xunit;

namespace Trulic.Verification.Tests.CoreEvaluation;

/// <summary>Forms the sampler needs the Core-IR evaluator to run: each row runs on the evaluator, with no refusal, and
/// gives the evidence the emitted C# gives.</summary>
public sealed class CoreEvaluatorSamplingFormsTests
{
    /// <summary>A type and a function can share a name: the alias row reads the type, not the function.</summary>
    [Fact]
    public void TypeAndFunctionWithOneName_RowsRunOnTheirOwnDeclaration() => AssertRunsAsEmitted("""
        module Probe.SameName

        type Pick: Integer
          check value > 0 rejects BadPick
          verify "boundary" {
            (0) rejects BadPick
            (1) == 1
          }

        pure Pick(n: Integer): Integer
        {
          return n

          verify "identity" {
            (1) == 1
          }
        }
        """);

    /// <summary>A record whose check rejects with a kind of its own: the row names that kind.</summary>
    [Fact]
    public void RecordCheckWithItsOwnKind_RejectsWithThatKind() => AssertRunsAsEmitted("""
        module Probe.RecordKind

        shape Positive {
          First: Integer
          check First > 0 rejects NonPositive
        }

        pure Make(first: Integer): Positive
          rejects Positive.NonPositive
        {
          return Positive { First: first }

          verify "construction" {
            (1) is { First: == 1 }
            (0) rejects Positive.NonPositive
          }
        }
        """);

    private static void AssertRunsAsEmitted(string source)
    {
        var (modules, paths) = CoreEvaluatorDifferentialTests.Analyze([("probe.trulic", source)]);
        var comparison = CoreEvaluatorParity.Compare(modules, paths, config: null);
        Assert.True(comparison.Ran, comparison.Report);
        Assert.True(comparison.Mismatches.Count == 0, comparison.Report);
        Assert.True(comparison.Refusals.Values.Sum() == 0, comparison.Report);
        Assert.True(comparison.Compared == comparison.Emitted, comparison.Report);
    }
}
