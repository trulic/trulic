using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.CoreIr.Evaluation;
using Trulic.Verification.Internal;
using Xunit;
using Xunit.Abstractions;

namespace Trulic.Verification.Tests.CoreEvaluation;

/// <summary>The evaluator against the emitted C# over a module written to reach each kind of evidence: rounding,
/// mod and rem, overflow, Rational and Decimal, unions, records and landings, with rows that fail and throw.</summary>
public sealed class CoreEvaluatorFixtureTests(ITestOutputHelper output)
{
    internal const string Fixture = """
        module Probe.Evidence

        error SizeError {
          TooSmall
        }

        error MathError {
          Zero
        }

        type Size: Integer
          check "at-least-one" value >= 1 rejects SizeError.TooSmall

        union Shape {
          Circle(Radius: Rational)
          Square(Side: Rational)
          Dot
        }

        shape Box {
          Width: Integer
          Height: Integer
        }

        pure Banker(value: Rational): Rational
          verify "rounding" {
            (2.5) == 2
            (3.5) == 4
            (2.5) == 3
          }
        {
          return value rounded HalfEven to 0;
        }

        pure Floors(value: Rational): Rational
          verify "floor and down" {
            (-2.5) == -3
          }
        {
          return value rounded Floor to 0;
        }

        pure Truncates(value: Rational): Rational
          verify "truncate and half down" {
            (-2.5) == -2
          }
        {
          return value rounded Truncate to 0;
        }

        pure HalfDowns(value: Rational): Rational
          verify "half down and away" {
            (2.5) == 2
            (-2.25) == -2.3
          }
        {
          return (value rounded HalfDown to 0) + (value rounded Away to 1) - (value rounded Away to 1);
        }

        pure Mod(value: Integer, divisor: Integer): Integer
          rejects MathError
          check divisor != 0 rejects MathError.Zero
          verify "mod" {
            (7, 0) rejects MathError.Zero
            (-7, 3) == 2
            (7, -3) == -2
          }
        {
          return value.mod(divisor);
        }

        pure Rem(value: Integer, divisor: Integer): Integer
          rejects MathError
          check divisor != 0 rejects MathError.Zero
          verify "rem" {
            (7, 0) rejects MathError.Zero
            (-7, 3) == -1
            (-7, 3) == 1
          }
        {
          return value.rem(divisor);
        }

        pure Grow(value: Integer): Integer
          verify "overflow" {
            (1) == 2
            (9223372036854775807) == 0
          }
        {
          return value + 1;
        }

        pure Share(part: Integer, whole: Integer): Rational
          rejects MathError
          check whole != 0 rejects MathError.Zero
          verify "rational" {
            (1, 0) rejects MathError.Zero
            (1, 3) == 1 / 3
            (1, 4) == 0.25
          }
        {
          return part / whole;
        }

        pure Scale(value: Decimal, factor: Decimal): Rational
          verify "decimal" {
            (1.25, 2.0) == 2.50
            (0.1, 0.2) == 0.03
          }
        {
          return value * factor;
        }

        pure Area(figure: Shape): Rational
          verify "unions" {
            (Shape.Square(3)) == 9
            (Shape.Dot) == 0
            (Shape.Circle(1)) == 4
          }
        {
          return match figure {
            Circle(r) => 3 * r * r
            Square(s) => s * s
            Dot => 0
          };
        }

        pure Surface(box: Box): Integer
          verify "records" {
            ({ Width: 2, Height: 3 }) == 6
            ({ Width: 2, Height: 3 }) == 5
          }
        {
          return box.Width * box.Height;
        }

        pure Shrink(value: Integer): Size
          verify "landings" {
            (5) == 4
            (1) == 1
          }
        {
          return value - 1;
        }
        """;

    [Fact]
    public void AModuleOfEveryKindOfEvidence_GivesTheEmittedEvidence_IncludingRowsThatFailAndThrow()
    {
        var (modules, paths) = CoreEvaluatorDifferentialTests.Analyze([("probe-evidence.trulic", Fixture)]);
        var comparison = CoreEvaluatorParity.Compare(modules, paths, config: null);
        output.WriteLine(comparison.Report);
        Assert.True(comparison.Ran, comparison.Report);
        Assert.True(comparison.Mismatches.Count == 0, comparison.Report);
        Assert.True(comparison.Refusals.Count == 0, comparison.Report);

        // The rows reach what the comparison has to see: failures with their values and a trace, an overflow, and a
        // value an alias's check throws on.
        var results = Evaluated(out _);
        Assert.Contains(results, result => result.State == VerificationState.Failed && result.Actual is not null && result.Trace is { Branches.Count: > 0 });
        Assert.Contains(results, result => result.Message?.Contains("overflow", StringComparison.OrdinalIgnoreCase) == true);
        Assert.Contains(results, result => result.ThrownValidation is { OwnerName: var owner } && owner == "Size");
    }

    /// <summary>Each field the comparison reads makes a difference when only that field changes.</summary>
    [Fact]
    public void EachFieldTheComparisonReads_ShowsADifference_WhenOnlyThatFieldChanges()
    {
        var results = Evaluated(out var tables);
        var changes = new (string Field, Func<VerificationResult, VerificationResult?> Change)[]
        {
            ("State", r => r with { State = r.State == VerificationState.Verified ? VerificationState.Failed : VerificationState.Verified }),
            ("Message", r => r.Message is null ? null : r with { Message = r.Message + "!" }),
            ("Actual", r => r.Actual is null ? null : r with { Actual = r.Actual + "!" }),
            ("Expected", r => r.Expected is null ? null : r with { Expected = r.Expected + "!" }),
            ("TargetFunction", r => r with { TargetFunction = r.TargetFunction + "!" }),
            ("Reason", r => r with { Reason = r.Reason is null ? VerificationFailureReason.InvariantViolated : null }),
            ("Subject", r => r.Subject is null ? null : r with { Subject = r.Subject with { To = r.Subject.To + 1 } }),
            ("ThrownValidation", r => r.ThrownValidation is null ? null : r with { ThrownValidation = r.ThrownValidation with { RejectionKind = "Other" } }),
            ("TraceHashes.Count", r => r with { TraceHashes = [.. r.TraceHashes ?? [], 1UL] }),
            ("BranchPath", r => r.BranchPath is not { Count: > 0 } path ? null : r with { BranchPath = [.. path.Take(path.Count - 1)] }),
            ("Trace.Branches", r => r.Trace is not { Branches.Count: > 0 } trace ? null : r with { Trace = trace with { Branches = [.. trace.Branches.Skip(1)] } }),
            ("Trace.Bindings", r => r.Trace is not { Bindings.Count: > 0 } trace ? null : r with { Trace = trace with { Bindings = [.. trace.Bindings.Skip(1)] } }),
            ("Calls", r => r.Calls is not { Count: > 0 } calls ? null : r with { Calls = [.. calls.Take(calls.Count - 1)] }),
        };
        foreach (var (field, change) in changes)
        {
            var pair = results.Select(result => (Result: result, Changed: change(result))).FirstOrDefault(each => each.Changed is not null);
            Assert.True(pair.Changed is not null, $"no row of the fixture carries {field}");
            Assert.Empty(CoreEvaluatorParity.Differences(pair.Result, tables, pair.Result, tables));
            var differences = CoreEvaluatorParity.Differences(pair.Result, tables, pair.Changed!, tables);
            Assert.True(
                differences.Any(line => line.StartsWith(field + ":", StringComparison.Ordinal)),
                $"{field} changed but the comparison reports: {string.Join("; ", differences)}");
        }
    }

    [Fact]
    public void ARunPastItsStepBudget_IsRefused_NotJudged()
    {
        var (modules, paths) = CoreEvaluatorDifferentialTests.Analyze([("probe-evidence.trulic", Fixture)]);
        var evaluator = CoreEvaluator.Build(modules, paths, config: null, new CoreEvaluationBudget(maxSteps: 3));
        var rows = CoreEvaluatorParity.Run(evaluator, filter: null, default);
        Assert.NotEmpty(rows);
        Assert.All(rows, row => Assert.Contains("budget of 3 steps", row.Refusal ?? "judged: " + row.Result?.State, StringComparison.Ordinal));
    }

    [Fact]
    public void ARunPastItsCallDepthBudget_IsRefused_NotJudged()
    {
        const string calls = """
            module Probe.Depth

            pure Inner(value: Integer): Integer
              verify "inner" {
                (2) == 3
              }
            {
              return value + 1;
            }

            pure Outer(value: Integer): Integer
              verify "depth" {
                (1) == 2
              }
            {
              return Inner(value);
            }
            """;
        var (modules, paths) = CoreEvaluatorDifferentialTests.Analyze([("probe-depth.trulic", calls)]);

        static bool OfOuter(CoreRowEntry row) => row.Entry.TargetFunction == "Probe.Depth.Outer";
        var shallow = CoreEvaluatorParity.Run(CoreEvaluator.Build(modules, paths, config: null, new CoreEvaluationBudget(maxCallDepth: 1)), OfOuter, default);
        var deep = CoreEvaluatorParity.Run(CoreEvaluator.Build(modules, paths, config: null, new CoreEvaluationBudget(maxCallDepth: 2)), OfOuter, default);

        var refused = Assert.Single(shallow);
        Assert.Contains("call-depth budget of 1", refused.Refusal ?? "judged: " + refused.Result?.State, StringComparison.Ordinal);
        var judged = Assert.Single(deep);
        Assert.Null(judged.Refusal);
        Assert.Equal(VerificationState.Verified, judged.Result!.State);
    }

    [Fact]
    public void ACallWhoseRunIsCancelled_EndsCancelled_NotRefused()
    {
        var (modules, paths) = CoreEvaluatorDifferentialTests.Analyze([("probe-evidence.trulic", Fixture)]);
        var evaluator = CoreEvaluator.Build(modules, paths, config: null);
        using var cancellation = new System.Threading.CancellationTokenSource();

        Assert.Equal(2L, evaluator.Call("Probe.Evidence", "Grow", [1L], cancellation.Token));
        cancellation.Cancel();
        Assert.Throws<OperationCanceledException>(() => evaluator.Call("Probe.Evidence", "Grow", [1L], cancellation.Token));
    }

    [Fact]
    public void ACoreFormTheLowererCouldNotResolve_IsRefused_NotJudged()
    {
        // Not a checked program: the name resolves to nothing, so the lowerer leaves a CoreUnresolved in the body.
        const string unresolved = """
            module Probe.Unresolved

            pure Broken(value: Integer): Integer
              verify "broken" {
                (1) == 2
              }
            {
              return missing + value;
            }
            """;
        var (module, _) = Trulic.Compiler.Syntax.TrulicParser.TryParse(unresolved);
        var evaluator = CoreEvaluator.Build([module!], ["probe-unresolved.trulic"], config: null);

        var row = Assert.Single(CoreEvaluatorParity.Run(evaluator, filter: null, default));
        Assert.Contains("the core IR has no form", row.Refusal ?? "judged: " + row.Result?.State, StringComparison.Ordinal);
    }

    private static List<VerificationResult> Evaluated(
        out IReadOnlyDictionary<string, IReadOnlyList<Trulic.Compiler.Lowering.EmittedBranchSite>> tables)
    {
        var (modules, paths) = CoreEvaluatorDifferentialTests.Analyze([("probe-evidence.trulic", Fixture)]);
        var evaluator = Trulic.Compiler.CoreIr.Evaluation.CoreEvaluator.Build(modules, paths, config: null);
        tables = evaluator.BranchTables;
        return CoreEvaluatorParity.Run(evaluator, filter: null, default).Select(row => row.Result!).ToList();
    }
}
