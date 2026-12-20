using System;
using System.IO;
using System.Linq;
using Trulic.Compiler.Diagnostics;
using Trulic.Verification.Internal;
using Trulic.Verification.Tests.CoreEvaluation;
using Xunit;

namespace Trulic.Verification.Tests;

/// <summary>A statement evaluates the operands and arguments it reaches once, left to right, and stops at the first
/// rejection or defect (ADR-0072). The emitted C#, the Core-IR evaluator and the proof tier all follow that order.</summary>
public sealed class SourceOrderTests
{
    private const string Rows = """
        module Check.SourceOrder

        error Fault {
          Halt
          Stop
        }

        type Small: Integer
          check value < 3 rejects SmallTooBig("small is below three")

        type Medium: Integer
          check value < 5 rejects MediumTooBig("medium is below five")

        union Pair {
          Both(Low: Small, High: Medium)
        }

        pure First(n: Integer): Integer
          rejects Fault.Halt
          check n < 5 && n != 3 rejects Fault.Halt
        {
          return n

          verify "below five" {
            (1) == 1
            (5) rejects Fault.Halt
          }
        }

        pure Second(n: Integer): Integer
          rejects Fault.Stop
          check n < 5 && n != 2 rejects Fault.Stop
        {
          return n

          verify "below five" {
            (1) == 1
            (5) rejects Fault.Stop
          }
        }

        pure Wrap(a: Small, b: Integer): Integer
        {
          return a.Value + b

          verify "adds" {
            (1, 2) == 3
          }
        }

        pure LandingFirst(n: Integer): Integer
          rejects Small.SmallTooBig | Fault.Halt
        {
          return Wrap(n, First(n))

          verify "the landing on the left rejects first" {
            (1) == 2
            (4) rejects Small.SmallTooBig
            (6) rejects Small.SmallTooBig
          }
        }

        pure OverflowFirst(n: Integer): Integer
          rejects Fault.Halt
        {
          return n + 9223372036854775800 - First(n)

          verify "the overflow on the left fails first" {
            (1) == 9223372036854775800
            (6) rejects Fault.Halt
            (8) rejects Fault.Halt
          }
        }

        pure HaltFirst(n: Integer): Integer
          rejects Fault
        {
          return First(n) + Second(n)

          verify "the left call rejects first" {
            (1) == 2
            (2) rejects Fault.Stop
            (3) rejects Fault.Halt
            (6) rejects Fault.Halt
          }
        }

        pure StopFirst(n: Integer): Integer
          rejects Fault
        {
          return Second(n) + First(n)

          verify "the left call rejects first" {
            (1) == 2
            (2) rejects Fault.Stop
            (3) rejects Fault.Halt
            (6) rejects Fault.Stop
          }
        }

        pure HighFirst(n: Integer): Integer
          rejects Small.SmallTooBig | Medium.MediumTooBig
        {
          let _pair = Pair.Both { High: n, Low: n }
          return n

          verify "the payload runs in written order" {
            (1) == 1
            (4) rejects Small.SmallTooBig
            (6) rejects Medium.MediumTooBig
          }
        }
        """;

    /// <summary>Each row sees the first failure in source order: a landing, an overflow or a call on the left wins
    /// over a call on the right, and a case built by name runs its payload as written. The emitted C# and the Core-IR
    /// evaluator give the same result for every row.</summary>
    [Fact]
    public void Rows_SeeTheFirstFailureInSourceOrder_OnTheEmittedCSharpAndTheEvaluator()
    {
        var run = Verify(Rows);
        string[] subjects = ["LandingFirst", "OverflowFirst", "HaltFirst", "StopFirst", "HighFirst"];
        var rows = run.Results
            .Where(result => subjects.Any(subject => result.EntryName.StartsWith(subject + "_", StringComparison.Ordinal)))
            .ToList();
        Assert.Equal(17, rows.Count);
        var failed = rows.Where(result => result.State != VerificationState.Verified).ToList();
        Assert.Equal(
            [("OverflowFirst_the_overflow_on_the_left_fails_first_Case3", VerificationState.Unverified)],
            failed.Select(result => (result.EntryName, result.State)));
        Assert.Contains("overflow", failed[0].Message, StringComparison.Ordinal);

        var (modules, paths) = CoreEvaluatorDifferentialTests.Analyze([("Rows.trulic", Rows)]);
        var comparison = CoreEvaluatorParity.Compare(modules, paths, config: null);
        Assert.True(comparison.Ran, comparison.Report);
        Assert.True(comparison.Mismatches.Count == 0, comparison.Report);
        Assert.True(comparison.Refusals.Count == 0, comparison.Report);
        Assert.Equal(comparison.Emitted, comparison.Compared);
    }

    private const string NestedPrelude = """

        error Fault {
          Middle
          Later
        }

        type Small: Integer
          check value < 3 rejects SmallTooBig("small is below three")

        type Medium: Integer
          check value < 5 rejects MediumTooBig("medium is below five")

        shape Inner {
          X: Integer
          Y: Integer
        }

        shape Outer {
          A: Inner
          B: Integer
        }

        shape Limits {
          X: Integer
          Y: Medium
        }

        shape Guarded {
          A: Limits
          S: Small
        }

        shape Rows {
          L: List<Inner>
        }

        pure G(n: Integer): Integer
          rejects Fault.Middle
          check n < 5 rejects Fault.Middle
        {
          return n

          verify "below five" {
            (1) == 1
            (5) rejects Fault.Middle
          }
        }

        pure H(n: Integer): Integer
          rejects Fault.Later
          check n < 5 rejects Fault.Later
        {
          return n

          verify "below five" {
            (1) == 1
            (5) rejects Fault.Later
          }
        }
        """;

    private const string NestedCalls = """
        pure Calls(n: Integer): Integer
          rejects Fault
        {
          let start = Outer { A: Inner { X: 0, Y: 0 }, B: 0 }
          let o = start with { A.X: n, B: G(n), A.Y: H(n) }
          return o.B

          verify "the call written first rejects first" {
            (1) == 1
            (9) rejects Fault.Middle
          }
        }
        """;

    private const string NestedLandings = """
        pure Landings(n: Integer): Integer
          rejects Small.SmallTooBig | Medium.MediumTooBig
        {
          let start = Guarded { A: Limits { X: 0, Y: 0 }, S: 0 }
          let g = start with { A.X: n, S: n, A.Y: n + 3 }
          return g.A.X

          verify "the landing written first rejects first" {
            (1) == 1
            (2) rejects Medium.MediumTooBig
            (4) rejects Small.SmallTooBig
          }
        }
        """;

    private const string NestedBranch = """
        pure Branch(n: Integer): Integer
          rejects Small.SmallTooBig | Medium.MediumTooBig
        {
          let start = Guarded { A: Limits { X: 0, Y: 0 }, S: 0 }
          return n > 100 ? 0 : (start with { A.X: n, S: n, A.Y: n + 3 }).A.X

          verify "the landing written first rejects first" {
            (1) == 1
            (2) rejects Medium.MediumTooBig
            (4) rejects Small.SmallTooBig
            (200) == 0
          }
        }
        """;

    private const string NestedIndexed = """
        pure Indexed(n: Integer): Integer
          rejects Fault
        {
          let start = Rows { L: [Inner { X: 0, Y: 0 }, Inner { X: 0, Y: 0 }] }
          let _rows = start with { L[0].X: G(n), L[1].X: H(n), L[0].Y: 0 }
          return n

          verify "the call written first rejects first" {
            (1) == 1
            (9) rejects Fault.Middle
          }
        }
        """;

    /// <summary>A <c>with</c> rebuilds a nested or indexed path in one place, but it runs its values in written
    /// order: <c>B</c> runs before <c>A.Y</c>, <c>S</c> lands before <c>A.Y</c>, also in a branch that no statement
    /// prelude reaches, and <c>L[0].X</c> runs before <c>L[1].X</c>. The emitted C# and the Core-IR evaluator give the
    /// same result for every row.</summary>
    [Theory]
    [InlineData("Calls", NestedCalls, 2)]
    [InlineData("Landings", NestedLandings, 3)]
    [InlineData("Branch", NestedBranch, 4)]
    [InlineData("Indexed", NestedIndexed, 2)]
    public void NestedUpdates_RunTheirValuesInWrittenOrder_OnTheEmittedCSharpAndTheEvaluator(string subject, string function, int count)
    {
        var source = $"module Check.Nested{subject}\n\n{NestedPrelude}\n\n{function}";
        var run = Verify(source);
        var rows = run.Results.Where(result => result.EntryName.StartsWith(subject + "_", StringComparison.Ordinal)).ToList();
        Assert.Equal(
            Enumerable.Repeat((VerificationState.Verified, ""), count),
            rows.Select(result => (result.State, result.State == VerificationState.Verified ? "" : result.EntryName + ": " + result.Message)));

        var (modules, paths) = CoreEvaluatorDifferentialTests.Analyze([(subject + ".trulic", source)]);
        var comparison = CoreEvaluatorParity.Compare(modules, paths, config: null);
        Assert.True(comparison.Ran, comparison.Report);
        Assert.True(comparison.Mismatches.Count == 0, comparison.Report);
        Assert.True(comparison.Refusals.Count == 0, comparison.Report);
        Assert.Equal(comparison.Emitted, comparison.Compared);
    }

    private const string Arrow = """
        module Check.Arrow

        shape Inner {
          X: Integer
          Y: Integer
        }

        shape Box {
          A: Inner
          Xs: List<Integer>
          B: Integer

          transitions {
            Bump(n: Integer): _ => with { A.X: 0, B: n + 9223372036854775800, A.Y: Xs.set(n, 5).Length }

            verify "bump" {
              Bump(Box { A: Inner { X: 0, Y: 0 }, Xs: [4, 5], B: 0 }, 1) == Box { A: Inner { X: 0, Y: 2 }, Xs: [4, 5], B: 9223372036854775801 }
              Bump(Box { A: Inner { X: 0, Y: 0 }, Xs: [4], B: 0 }, 8) == Box { A: Inner { X: 0, Y: 0 }, Xs: [4], B: 0 }
            }
          }
        }
        """;

    /// <summary>A transition arrow's <c>with</c> runs its values in written order too: at 8 the sum written before
    /// <c>A.Y</c> overflows, and the out-of-bounds update of <c>Xs</c> does not run.</summary>
    [Fact]
    public void AnArrowUpdate_RunsItsValuesInWrittenOrder_OnTheEmittedCSharpAndTheEvaluator()
    {
        var run = Verify(Arrow);
        var rows = run.Results.Where(result => result.EntryName.StartsWith("Box_bump_", StringComparison.Ordinal)).ToList();
        Assert.Equal(
            [("Box_bump_Case1", VerificationState.Verified), ("Box_bump_Case2", VerificationState.Unverified)],
            rows.Select(result => (result.EntryName, result.State)));
        Assert.Contains("overflow", rows[1].Message, StringComparison.Ordinal);

        var (modules, paths) = CoreEvaluatorDifferentialTests.Analyze([("Arrow.trulic", Arrow)]);
        var comparison = CoreEvaluatorParity.Compare(modules, paths, config: null);
        Assert.True(comparison.Ran, comparison.Report);
        Assert.True(comparison.Mismatches.Count == 0, comparison.Report);
        Assert.True(comparison.Refusals.Count == 0, comparison.Report);
        Assert.Equal(comparison.Emitted, comparison.Compared);
    }

    /// <summary>The proof tier reads a body's operands in source order, so a callee's check covers only what runs
    /// after the call. With the overflow on the left, Z3 finds it and the run confirms it. With the call on the left,
    /// its check excludes every input that would overflow, and Z3 proves the claim.</summary>
    [Theory]
    [InlineData("n + 9223372036854775800 - First(n)", VerificationState.Failed)]
    [InlineData("0 - First(n) + (n + 9223372036854775800)", VerificationState.Verified)]
    public void TheProofReadsABodyInSourceOrder(string body, VerificationState expected)
    {
        var run = Verify($$"""
            module Check.Body
            error Fault { Halt }
            pure First(n: Integer): Integer
              rejects Fault.Halt
              check n < 5 rejects Fault.Halt
            {
              return n

              verify "below five" {
                (1) == 1
                (5) rejects Fault.Halt
              }
            }
            pure Left(n: Integer): Integer
              rejects Fault.Halt
            {
              return {{body}}

              verify "rows" {
                (1) == 9223372036854775800
                (6) rejects Fault.Halt
              }
              verify "claim" forall (n) where n >= 0 && n <= 10 {
                (n) >= 0
              }
            }
            """);

        AssertProof(run, "forall_Left_claim", expected);
    }

    /// <summary>A <c>with</c> update runs its values in written order, not in the order the shape declares its
    /// fields. <c>B</c> comes first in the shape, so a tier that reads declared order lets <c>First</c>'s check hide
    /// the overflow written before it.</summary>
    [Theory]
    [InlineData("A: n + 9223372036854775800, B: First(n)", VerificationState.Failed)]
    [InlineData("B: First(n), A: n + 9223372036854775800", VerificationState.Verified)]
    public void TheProofReadsAWithUpdateInSourceOrder(string updates, VerificationState expected)
    {
        var run = Verify($$"""
            module Check.With
            error Fault { Halt }
            shape Box {
              B: Integer
              A: Integer
            }
            pure First(n: Integer): Integer
              rejects Fault.Halt
              check n < 5 rejects Fault.Halt
            {
              return n

              verify "below five" {
                (1) == 1
                (5) rejects Fault.Halt
              }
            }
            pure Update(n: Integer): Integer
              rejects Fault.Halt
            {
              let start = Box { B: 0, A: 0 }
              let box = start with { {{updates}} }
              return box.B

              verify "rows" {
                (1) == 1
                (6) rejects Fault.Halt
              }
              verify "claim" forall (n) where n >= 0 && n <= 10 {
                (n) >= 0
              }
            }
            """);

        AssertProof(run, "forall_Update_claim", expected);
    }

    /// <summary>A check's payload runs in source order too, so the tier reads two calls in one part of it without a
    /// refusal. With <c>Quiet</c> on the left, its check stops the input that overflows <c>Loud</c>. With
    /// <c>Loud</c> on the left, the overflow runs first.</summary>
    [Theory]
    [InlineData("Quiet(n) + Loud(n)", VerificationState.Verified)]
    [InlineData("Loud(n) + Quiet(n)", VerificationState.Failed)]
    public void TheProofReadsACheckPayloadInSourceOrder(string payload, VerificationState expected)
    {
        var run = Verify($$"""
            module Check.Payload
            error Fault { Halt(Value: Integer) }
            pure Quiet(n: Integer): Integer
              rejects Fault.Halt
              check n != 7 rejects Fault.Halt(0)
            {
              return 0

              verify "quiet" {
                (6) == 0
                (7) rejects Fault.Halt
              }
            }
            pure Loud(n: Integer): Integer
            {
              return n + 9223372036854775801

              verify "loud" {
                (6) == 9223372036854775807
              }
            }
            pure Pick(n: Integer): Integer
              rejects Fault
              check n < 2 rejects Fault.Halt({{payload}})
            {
              return n

              verify "pick" {
                (1) == 1
                (2) rejects Fault.Halt
              }
              verify "claim" forall (n) where n >= 0 && n <= 7 {
                (n) == n
              }
            }
            """);

        AssertProof(run, "forall_Pick_claim", expected);
    }

    private static void AssertProof(VerifyRun run, string claimName, VerificationState expected)
    {
        var claim = Assert.Single(run.Results, result => result.EntryName == claimName);
        Assert.Equal((expected, false), (claim.State, claim.SampledCases is not null));
        if (expected == VerificationState.Failed)
        {
            Assert.Contains("overflow", claim.Message, StringComparison.Ordinal);
            Assert.Equal(CrossCheckKind.Confirmed, claim.CrossCheck?.Kind);
        }
    }

    private static VerifyRun Verify(string source)
    {
        var directory = Path.Combine(Path.GetTempPath(), "trulic-order-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var file = Path.Combine(directory, "Module.trulic");
            File.WriteAllText(file, source.ReplaceLineEndings("\n"));
            var run = VerifyRunner.RunFiles([file]);
            var errors = Trulic.Compiler.Analysis.SemanticAnalyzer.Analyze(run.Modules).Diagnostics
                .Where(d => d.Severity == DiagnosticSeverity.Error)
                .Select(d => d.Code + " " + d.Message)
                .ToList();
            Assert.True(errors.Count == 0, "the fixture is not analysis-clean:\n  " + string.Join("\n  ", errors));
            return run;
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
