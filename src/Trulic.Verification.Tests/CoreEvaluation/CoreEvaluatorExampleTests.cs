using System.Linq;
using Trulic.Compiler.CoreIr.Evaluation;
using Trulic.Verification.Internal;
using Xunit;
using Xunit.Abstractions;

namespace Trulic.Verification.Tests.CoreEvaluation;

public sealed class CoreEvaluatorExampleTests(ITestOutputHelper output)
{
    internal const string Fixture = """
        module Probe.Examples

        error SizeError {
          TooSmall
          Heavy
        }

        type Size: Integer
          check value >= 1 rejects SizeError.TooSmall

        shape Item {
          Label: String
          Count: Size

          check Count <= 9 rejects SizeError.Heavy

          example One {
            Label: "one"
            Count: Double(1)
          }
        }

        shape Parcel {
          Items: List<Item>
          Weight: Size
          Twice: Integer

          check Weight <= 50 rejects SizeError.Heavy

          example Small {
            Items: [Item.One, Item.One]
            Weight: 3
            Twice: Double(2)
          }
        }

        pure Double(value: Integer): Integer
        {
          return value * 2

          verify "doubles" {
            (2) == 4
          }
        }

        pure Twice(parcel: Parcel): Integer
        {
          return parcel.Twice

          verify "reads the example" {
            (Parcel.Small) == 4
            (Parcel.Small) == 5
            (Parcel { Items: [Item.One], Weight: 4, Twice: 1 }) == 1
          }
        }
        """;

    [Fact]
    public void EachRowRecordsTheFirstReadOfEachExample()
    {
        var (modules, paths) = CoreEvaluatorDifferentialTests.Analyze([("probe-examples.trulic", Fixture)]);
        var comparison = CoreEvaluatorParity.Compare(modules, paths, config: null);
        output.WriteLine(comparison.Report);
        Assert.True(comparison.Ran, comparison.Report);
        Assert.True(comparison.Mismatches.Count == 0, comparison.Report);
        Assert.True(comparison.Refusals.Count == 0, comparison.Report);
        Assert.True(comparison.Compared == comparison.Emitted, comparison.Report);

        var evaluator = CoreEvaluator.Build(modules, paths, config: null);
        var rows = CoreEvaluatorParity.Run(evaluator, filter: null, default)
            .Select(row => row.Result!)
            .Where(result => result.TargetFunction == "Probe.Examples.Twice")
            .ToList();
        Assert.Equal(3, rows.Count);
        Assert.Equal(new[] { 2, 2, 1 }, rows.Select(row => row.Calls!.Count(call => call.Function == "Probe.Examples.Double")));
        Assert.Equal(VerificationState.Failed, rows[1].State);
    }
}
