using Trulic.Compiler.Analysis;
using Trulic.Compiler.CoreIr.Evaluation;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Verification;
using Trulic.Verification.Internal;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>A <c>match</c> over several inputs runs its first matching row in the emitted C# and on the Core-IR evaluator
/// alike (ADR-0081): a rejecting row rejects with its kind and payload, a success row above it wins where both match, and
/// a signed literal or a module constant in a comparison pattern is the boundary it states.</summary>
public sealed class MatchOverInputsE2ETests
{
    private const string Source = """
        module Test.Decide

        error ShipError {
          Unsupported(Zip: String)
          Heavy
        }

        shape Order {
          Zip: String
          Kg: Integer
        }

        pure Ship(o: Order): Integer
          rejects ShipError
        {
          return match (o.Zip, o.Kg) {
            ("10001", _) => 5
            ("00000", _) => reject ShipError.Unsupported(o.Zip)
            (_, > 100) => reject ShipError.Heavy
            (_, < -1) => 0
            (_, _) => 9
          }

          verify "rows" {
            (Order { Zip: "10001", Kg: 500 }) == 5
            (Order { Zip: "00000", Kg: 500 }) rejects ShipError.Unsupported
            (Order { Zip: "12345", Kg: 500 }) rejects ShipError.Heavy
            (Order { Zip: "12345", Kg: -2 }) == 0
            (Order { Zip: "12345", Kg: -1 }) == 9
          }
        }

        pure ShipPlusOne(o: Order): Integer
          rejects ShipError
        {
          let fee = match (o.Zip, o.Kg) {
            ("00000", _) => reject ShipError.Unsupported(o.Zip)
            (_, > 100) => reject ShipError.Heavy
            (_, _) => o.Kg
          }
          return fee + 1

          verify "rows" {
            (Order { Zip: "00000", Kg: 500 }) rejects ShipError.Unsupported
            (Order { Zip: "12345", Kg: 500 }) rejects ShipError.Heavy
            (Order { Zip: "12345", Kg: 3 }) == 4
          }
        }

        pure Why(o: Order): String
        {
          return match Ship(o) {
            Unsupported(zip) => zip
            Heavy => "heavy"
            _fee => "ok"
          }

          verify "rows" {
            (Order { Zip: "00000", Kg: 500 }) == "00000"
            (Order { Zip: "12345", Kg: 500 }) == "heavy"
            (Order { Zip: "10001", Kg: 500 }) == "ok"
          }
        }

        pure Rate(d: Decimal): Integer
        {
          return match d {
            < -0.5 => 1
            >= -0.5 => 2
          }

          verify "rows" {
            (-0.6) == 1
            (-0.5) == 2
          }
        }

        const Floor: Decimal = -0.5

        pure RateNamed(d: Decimal): Integer
        {
          return match d {
            < Floor => 1
            >= Floor => 2
          }

          verify "rows" {
            (-0.6) == 1
            (-0.5) == 2
          }
        }
        """;

    [Fact]
    public void TheFirstMatchingRowDecides_InTheEmittedCSharp_AndOnTheEvaluator()
    {
        var analysis = SemanticAnalyzer.Analyze([TrulicParser.Parse(Source)]);
        Assert.Empty(analysis.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error));
        var modules = analysis.Modules.ToList();
        string[] paths = ["decide.trulic"];

        var emitted = ExecutionStage.Run(modules, paths, null, VerificationPipeline.BuildReferences(), null, default);
        Assert.Empty(emitted.Diagnostics);
        Assert.Equal(15, emitted.Results.Count);
        Assert.All(emitted.Results, row => Assert.Equal(VerificationState.Verified, row.State));

        var evaluator = CoreEvaluator.Build(modules, paths, config: null);
        var comparison = CoreEvaluatorParity.Compare(emitted.Results, emitted.BranchTables, evaluator,
            CoreEvaluatorParity.Run(evaluator, filter: null, default));
        Assert.True(comparison.Compared == 15 && comparison.Mismatches.Count == 0, comparison.Report);
    }

    [Theory]
    [InlineData("(Order { Zip: \"00000\", Kg: 500 }) == \"heavy\"")]
    [InlineData("(Order { Zip: \"10001\", Kg: 500 }) == \"heavy\"")]
    [InlineData("(Order { Zip: \"00000\", Kg: 500 }) == \"ok\"")]
    public void AWrongFirstRow_FailsInBothEngines(string row)
    {
        var source = Source.Replace("    (Order { Zip: \"12345\", Kg: 500 }) == \"heavy\"\n", "    " + row + "\n", StringComparison.Ordinal);
        Assert.NotEqual(Source, source);
        var analysis = SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]);
        var modules = analysis.Modules.ToList();
        string[] paths = ["decide.trulic"];

        var emitted = ExecutionStage.Run(modules, paths, null, VerificationPipeline.BuildReferences(), null, default);
        Assert.Equal(1, emitted.Results.Count(r => r.State == VerificationState.Failed));
        var evaluator = CoreEvaluator.Build(modules, paths, config: null);
        var comparison = CoreEvaluatorParity.Compare(emitted.Results, emitted.BranchTables, evaluator,
            CoreEvaluatorParity.Run(evaluator, filter: null, default));
        Assert.True(comparison.Compared == 15 && comparison.Mismatches.Count == 0, comparison.Report);
    }
}
