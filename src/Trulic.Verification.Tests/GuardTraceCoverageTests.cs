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
