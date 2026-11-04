using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Xunit;

namespace Trulic.Verification.Tests;

/// <summary>
/// #403 — guard outcomes on the runtime branch path.
/// <para>
/// A <c>match</c>-arm guard is a decision of its own: each leaf of its
/// <c>&amp;&amp;</c>/<c>||</c> chain has a false and a true side, and the
/// outcome obligation (TRULIC3005, #302) asks a row for each side a row can
/// take. Recording the guard's short-circuit outcome path is what lets rows
/// that fail the guard at different leaves take different outcomes.
/// </para>
/// </summary>
public class GuardTraceCoverageTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("trulic-guard-trace-").FullName;

    public void Dispose()
    {
        Directory.Delete(_dir, recursive: true);
        GC.SuppressFinalize(this);
    }

    private VerifyRun RunSource(string fileName, string source)
    {
        var path = Path.Combine(_dir, fileName);
        File.WriteAllText(path, source);
        return VerifyRunner.RunFiles(new[] { path });
    }

    private static FunctionDecl Function(VerifyRun run, string name) =>
        run.Modules.SelectMany(m => m.Declarations).OfType<FunctionDecl>().Single(f => f.Name == name);

    /// <summary>Distinct trace fingerprints the executed rows of one target produced.</summary>
    private static int DistinctFingerprints(VerifyRun run, string targetFunction) =>
        run.Results
            .Where(r => r.TargetFunction == targetFunction && r.State == VerificationState.Verified)
            .Select(r => string.Join("|", r.TraceHashes ?? (IReadOnlyList<ulong>)Array.Empty<ulong>()))
            .Distinct(StringComparer.Ordinal)
            .Count();

    private static List<Diagnostic> Errors(VerifyRun run) =>
        run.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).ToList();

    private static string Render(IEnumerable<Diagnostic> diagnostics) =>
        string.Join("\n", diagnostics.Select(d => $"  {d.Code}: {d.Message}"));

    private static string[] Rendered(IEnumerable<Diagnostic> diagnostics) =>
        [.. diagnostics.Select(d => $"{d.Code} ({d.Location.Line},{d.Location.Column}): {d.Message}")];

    // The #403 shape: a 2-arm match whose first arm carries a seven-leaf
    // guard, and three rows that veto the guard at `a`, at `b`, or not at all.
    private const string GuardHeavySource = """
        module Test.GuardTrace

        pure Pick(a: Boolean, b: Boolean, c: Boolean, d: Boolean, e: Boolean, f: Boolean, g: Boolean): Integer
          verify "guard outcome paths" {
            (true, true, true, true, true, true, true) == 1
            (false, true, true, true, true, true, true) == 0
            (true, false, true, true, true, true, true) == 0
          }
        {
          return match a {
            _ when a && b && c && d && e && f && g => 1
            _ => 0
          };
        }
        """;

    [Fact]
    public void GuardHeavyMatch_NamesEachGuardLeafSide_NoRowTakes()
    {
        var run = RunSource("GuardTrace.trulic", GuardHeavySource);

        // Both arms, both sides of `a` and `b`, and the true side of every
        // other leaf are taken; the false sides of `c` to `g` are not.
        Assert.Equal(new[]
        {
            "TRULIC3005 (11,22): Pick: the false side of guard `c` (line 11) is reached by no verify row. The inputs (a = true, b = true, c = false, d = false, e = false, f = false, g = false) reach it: `trulic compile fix` adds the row `(true, true, false, false, false, false, false) == ___`, and the expected value is yours to state",
            "TRULIC3005 (11,27): Pick: the false side of guard `d` (line 11) is reached by no verify row. The inputs (a = true, b = true, c = true, d = false, e = false, f = false, g = false) reach it: `trulic compile fix` adds the row `(true, true, true, false, false, false, false) == ___`, and the expected value is yours to state",
            "TRULIC3005 (11,32): Pick: the false side of guard `e` (line 11) is reached by no verify row. The inputs (a = true, b = true, c = true, d = true, e = false, f = false, g = false) reach it: `trulic compile fix` adds the row `(true, true, true, true, false, false, false) == ___`, and the expected value is yours to state",
            "TRULIC3005 (11,37): Pick: the false side of guard `f` (line 11) is reached by no verify row. The inputs (a = true, b = true, c = true, d = true, e = true, f = false, g = false) reach it: `trulic compile fix` adds the row `(true, true, true, true, true, false, false) == ___`, and the expected value is yours to state",
            "TRULIC3005 (11,42): Pick: the false side of guard `g` (line 11) is reached by no verify row. The inputs (a = true, b = true, c = true, d = true, e = true, f = true, g = false) reach it: `trulic compile fix` adds the row `(true, true, true, true, true, true, false) == ___`, and the expected value is yours to state",
        }, Rendered(Errors(run)));
    }

    [Fact]
    public void GuardOutcomes_Distinguish_RowsThatTakeTheSameArm()
    {
        var run = RunSource("GuardTrace.trulic", GuardHeavySource);

        // Rows 2 and 3 both land on the wildcard arm; they differ only in the
        // conjunct that vetoed the guard (`a` vs `b`), so their recorded
        // branch paths must differ.
        var rows = run.Results
            .Where(r => r.TargetFunction == "Test.GuardTrace.Pick")
            .OrderBy(r => r.Line).ThenBy(r => r.Column)
            .ToList();
        Assert.Equal(3, rows.Count);

        static string Path(VerificationResult r) => string.Join(
            ",", (r.BranchPath ?? (IReadOnlyList<BranchStep>)Array.Empty<BranchStep>())
                .Select(s => $"{s.BranchId}:{s.OutcomeId}"));

        Assert.NotEqual(Path(rows[1]), Path(rows[2]));
        Assert.Equal(3, rows.Select(Path).Distinct(StringComparer.Ordinal).Count());
    }

    // Every outcome path of the same guard, one row each: the all-true path
    // plus one veto per conjunct.
    private const string AllGuardPathsSource = """
        module Test.GuardPaths

        pure Pick(a: Boolean, b: Boolean, c: Boolean, d: Boolean, e: Boolean, f: Boolean, g: Boolean): Integer
          verify "every guard outcome path" {
            (true, true, true, true, true, true, true) == 1
            (false, true, true, true, true, true, true) == 0
            (true, false, true, true, true, true, true) == 0
            (true, true, false, true, true, true, true) == 0
            (true, true, true, false, true, true, true) == 0
            (true, true, true, true, false, true, true) == 0
            (true, true, true, true, true, false, true) == 0
            (true, true, true, true, true, true, false) == 0
          }
        {
          return match a {
            _ when a && b && c && d && e && f && g => 1
            _ => 0
          };
        }
        """;

    [Fact]
    public void EveryGuardOutcomePath_MeetsTheObligation()
    {
        // One row per veto and the all-true row take every side of every leaf.
        var run = RunSource("GuardPaths.trulic", AllGuardPathsSource);
        var errors = Errors(run);
        Assert.True(errors.Count == 0, "Unexpected diagnostics:\n" + Render(errors));
        Assert.Equal(8, DistinctFingerprints(run, "Test.GuardPaths.Pick"));
    }

    [Fact]
    public void GuardSite_IsRecorded_InTheBranchTable()
    {
        var run = RunSource("GuardTrace.trulic", GuardHeavySource);

        var sites = run.BranchTables["Test.GuardTrace.Pick"];
        Assert.Equal(2, sites.Count);

        var match = sites.Single(s => s.Kind == Trulic.Compiler.CodeGen.BranchSiteKind.Match);
        Assert.Equal(0, match.BranchId);
        Assert.Equal(new[] { 0, 1 }, match.Outcomes.Select(o => o.OutcomeId));

        // One site for the guard, two outcomes per short-circuit leaf
        // (false = 2i, true = 2i+1) over the guard's seven operands.
        var guard = sites.Single(s => s.Kind == Trulic.Compiler.CodeGen.BranchSiteKind.Guard);
        Assert.Equal(1, guard.BranchId);
        Assert.Equal(Enumerable.Range(0, 14), guard.Outcomes.Select(o => o.OutcomeId));
    }

    [Fact]
    public void AndOperatorsInAnIfCondition_OweEveryLeafSide()
    {
        var run = RunSource("IfCondition.trulic", """
            module Test.IfCondition

            pure Gate(a: Boolean, b: Boolean, c: Boolean, d: Boolean, e: Boolean, f: Boolean, g: Boolean, h: Boolean, i: Boolean): Integer
              verify "both sides" {
                (true, true, true, true, true, true, true, true, true) == 1
                (false, true, true, true, true, true, true, true, true) == 0
              }
            {
              if (a && b && c && d && e && f && g && h && i) {
                return 1;
              }
              return 0;
            }
            """);

        Assert.Equal(
            new[] { "b", "c", "d", "e", "f", "g", "h", "i" }
                .Select(name => $"TRULIC3005: Gate: the false side of condition `{name}` (line 9) is reached by no verify row"),
            OutcomeObligationRule.Check(run.Modules, Trulic.Verification.Coverage.TrulicCoverage.Compute(run))
                .Select(f => $"{f.Diagnostic.Code}: {f.Diagnostic.Message}"));
    }

    [Fact]
    public void APatternMiss_TakesTheNextArm_AndOwesNoOutcomeOfItsOwn()
    {
        // A guarded arm with a non-total pattern can be left by a pattern miss
        // that records nothing from the guard. The miss takes the next arm,
        // which is an outcome; it is not an outcome of the guard. Five rows
        // take every arm, every guard side and each condition leaf side.
        var run = RunSource("PatternMiss.trulic", """
            module Test.PatternMiss

            pure Pick(n: Integer, z: Boolean, a: Boolean, b: Boolean): Integer
              verify "every outcome" {
                (0, true, true, true) == 1
                (0, false, true, true) == 2
                (5, true, true, true) == 2
                (5, true, false, true) == 3
                (5, true, true, false) == 3
              }
            {
              if (a && b) {
                return match n {
                  0 when z => 1
                  _ => 2
                };
              }
              return 3;
            }
            """);

        var errors = Errors(run);
        Assert.True(errors.Count == 0, "Unexpected diagnostics:\n" + Render(errors));
    }

    // Regression: a match with no guards keeps the arm-index-only fingerprint —
    // one recorded step per row, at the match's own branch id.
    private const string UnguardedSource = """
        module Test.UnguardedTrace

        pure Classify(n: Integer): String
          verify "arms" {
            (10) == "big"
            (1) == "small"
            (-1) == "negative"
          }
        {
          return match n {
            >= 10 => "big"
            >= 0 => "small"
            _ => "negative"
          };
        }
        """;

    [Fact]
    public void UnguardedMatch_KeepsArmIndexOnlyFingerprints()
    {
        var run = RunSource("Unguarded.trulic", UnguardedSource);
        var errors = Errors(run);
        Assert.True(errors.Count == 0, "Unexpected diagnostics:\n" + Render(errors));

        var rows = run.Results
            .Where(r => r.TargetFunction == "Test.UnguardedTrace.Classify")
            .OrderBy(r => r.Line).ThenBy(r => r.Column)
            .ToList();
        Assert.Equal(3, rows.Count);

        // Exactly one step per row — the match arm index — at branch id 0.
        var paths = rows
            .Select(r => (r.BranchPath ?? (IReadOnlyList<BranchStep>)Array.Empty<BranchStep>()).ToList())
            .ToList();
        Assert.All(paths, p => Assert.Single(p));
        Assert.All(paths, p => Assert.Equal(0, p[0].BranchId));
        Assert.Equal(new[] { 0, 1, 2 }, paths.Select(p => p[0].OutcomeId));
        Assert.Equal(3, DistinctFingerprints(run, "Test.UnguardedTrace.Classify"));
    }
}
