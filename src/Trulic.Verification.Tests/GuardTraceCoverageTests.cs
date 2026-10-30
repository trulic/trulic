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
/// #403 — guard outcomes on the runtime trace fingerprint.
/// <para>
/// A <c>match</c>-arm guard inflates TCC (<c>+1</c> for the guard, <c>+1</c>
/// per <c>&amp;&amp;</c>/<c>||</c> inside it), so the TCC-derived distinct-trace
/// obligation (TRULIC3005) can demand more fingerprints than arm-index
/// recording alone can ever produce: a 2-arm match yields 2 fingerprints
/// however many rows are written. Recording the guard's short-circuit outcome
/// path makes the demand satisfiable — rows that fail the guard at different
/// conjuncts now produce different fingerprints.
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

    // The issue's exact shape. TCC = 1 + 1 (second arm) + 1 (guard) + 6 (&&)
    // = 9 → 3 required distinct traces, against a 2-arm match.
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
    public void GuardHeavyMatch_ProducesEnoughDistinctTraces_ToSatisfyTRULIC3005()
    {
        var run = RunSource("GuardTrace.trulic", GuardHeavySource);
        var func = Function(run, "Pick");

        // The obligation side: unchanged by #403 — guards still count toward TCC.
        Assert.Equal(9, ComplexityAnalyzer.ComputeTCC(func));
        Assert.Equal(3, ComplexityAnalyzer.RequiredDistinctTraces(func));

        // The achievable side: 3 rows that differ only in *where the guard
        // failed* must produce 3 distinct fingerprints. Without guard
        // recording they collapse to 2 (one per arm) and no set of rows can
        // ever reach 3.
        Assert.Equal(3, DistinctFingerprints(run, "Test.GuardTrace.Pick"));

        var errors = Errors(run);
        Assert.True(errors.Count == 0, "Unexpected diagnostics:\n" + Render(errors));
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
    // plus one veto per conjunct. The static model says 8 are achievable; this
    // makes all 8 run.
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
    public void EveryGuardOutcomePath_ProducesItsOwnFingerprint()
    {
        // Round-trip check on the static model: BranchSites says 8 distinct
        // fingerprints are achievable for this shape, and the emitted code
        // produces exactly 8 when every path is exercised.
        var run = RunSource("GuardPaths.trulic", AllGuardPathsSource);
        var errors = Errors(run);
        Assert.True(errors.Count == 0, "Unexpected diagnostics:\n" + Render(errors));

        var func = Function(run, "Pick");
        Assert.Equal(8, BranchSites.AchievableDistinctTraces(func));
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
    public void ModelledLimit_IsReported_AsAPossibility_NotAnImpossibilityClaim()
    {
        // The blind spot #403 does not close: `&&` inside an `if` condition is
        // charged to TCC but never recorded. Eight of them make the function
        // owe 3 distinct traces while its single `if` records only 2, whatever
        // the rows do. Enough rows are present to clear the analyze-time count
        // precondition, so the runtime checker speaks.
        //
        // What it may NOT say is that no rows can satisfy the requirement:
        // AchievableDistinctTraces is a model of the recorded decision points,
        // not a bound on them (see
        // ModelledLimit_CanUndercount_WhatTheRuntimeActuallyRecords), so an
        // impossibility claim would sometimes tell an author to rewrite working
        // code. Nor may it name `if` conditions as the cause: the same shortfall
        // arises with no `if` in the function at all.
        var run = RunSource("Unreachable.trulic", """
            module Test.Unreachable

            pure Gate(a: Boolean, b: Boolean, c: Boolean, d: Boolean, e: Boolean, f: Boolean, g: Boolean, h: Boolean, i: Boolean): Integer
              verify "three rows, two recorded traces" {
                (true, true, true, true, true, true, true, true, true) == 1
                (false, true, true, true, true, true, true, true, true) == 0
                (true, false, true, true, true, true, true, true, true) == 0
              }
            {
              if (a && b && c && d && e && f && g && h && i) {
                return 1;
              }
              return 0;
            }
            """);

        var func = Function(run, "Gate");
        Assert.Equal(3, ComplexityAnalyzer.RequiredDistinctTraces(func));
        Assert.Equal(2, BranchSites.AchievableDistinctTraces(func));

        var diagnostic = Assert.Single(
            run.Diagnostics, d => d.Code == DiagnosticCodes.InsufficientHappyPathDistinctTraces);
        // The modelled limit is surfaced as the model's own count...
        Assert.Contains("account for 2 distinct trace(s)", diagnostic.Message, StringComparison.Ordinal);
        // ...hedged, never as a fact — and never as a bound, which "at most"
        // would claim just as surely as "no set of rows can satisfy".
        Assert.Contains("may not be reachable", diagnostic.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("no set of rows can satisfy", diagnostic.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("at most", diagnostic.Message, StringComparison.Ordinal);
        // ...without blaming a construct the checker never looked for...
        Assert.DoesNotContain("&&", diagnostic.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("condition", diagnostic.Message, StringComparison.Ordinal);
        // ...and the actionable advice survives.
        Assert.Contains("add row(s) that exercise different paths", diagnostic.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ModelledLimit_CanUndercount_WhatTheRuntimeActuallyRecords()
    {
        // Why the message may not claim impossibility: the model charges a
        // guarded arm only its guard's true/false paths, but a guarded arm with
        // a NON-TOTAL pattern also has a pattern-miss path that records nothing
        // from the guard — a reachable fingerprint the model never counts. Here
        // the requirement (4) exceeds the modelled count (3), yet four rows
        // really do produce four distinct traces and the function verifies
        // clean.
        var run = RunSource("Undercount.trulic", """
            module Test.Undercount

            pure Pick(n: Integer, z: Boolean, a: Boolean, b: Boolean, c: Boolean, d: Boolean, e: Boolean, f: Boolean, g: Boolean, h: Boolean, i: Boolean, j: Boolean, k: Boolean, l: Boolean): Integer
              verify "four reachable traces" {
                (0, true, true, true, true, true, true, true, true, true, true, true, true, true) == 1
                (0, false, true, true, true, true, true, true, true, true, true, true, true, true) == 2
                (5, true, true, true, true, true, true, true, true, true, true, true, true, true) == 2
                (5, true, false, true, true, true, true, true, true, true, true, true, true, true) == 3
              }
            {
              if (a && b && c && d && e && f && g && h && i && j && k && l) {
                return match n {
                  0 when z => 1
                  _ => 2
                };
              }
              return 3;
            }
            """);

        var func = Function(run, "Pick");
        Assert.Equal(15, ComplexityAnalyzer.ComputeTCC(func));
        Assert.Equal(4, ComplexityAnalyzer.RequiredDistinctTraces(func));
        Assert.Equal(3, BranchSites.AchievableDistinctTraces(func));

        // Four rows, four distinct fingerprints — the model undercounted.
        Assert.Equal(4, DistinctFingerprints(run, "Test.Undercount.Pick"));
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
