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
/// #659, at run time. A <c>table</c> inside a lambda body now charges its
/// distinct outcomes to TRULIC3005. The emitter records the table's rows
/// inside the lambda, so rows that reach different outcomes satisfy the
/// obligation, and rows that reach one outcome fail it after execution.
/// </summary>
public class LambdaBodyTraceCoverageTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("trulic-lambda-trace-").FullName;

    public void Dispose()
    {
        Directory.Delete(_dir, recursive: true);
        GC.SuppressFinalize(this);
    }

    private VerifyRun Run(params string[] rows)
    {
        var path = Path.Combine(_dir, "LambdaTrace.trulic");
        File.WriteAllText(path,
            "module Test.LambdaTrace\n\n"
            + "pure Pick(xs: List<Integer>): List<Integer>\n"
            + "  verify \"rows\" {\n"
            + string.Concat(rows.Select(r => "    " + r + "\n"))
            + "  }\n"
            + "{\n"
            + "  return xs.map(x => table (x) {\n"
            + "    (> 5) => x - 5\n"
            + "    (> 0) => x\n"
            + "    (_) => 0 - x\n"
            + "  });\n"
            + "}\n");
        return VerifyRunner.RunFiles(new[] { path });
    }

    /// <summary>A verified `verify` row of Pick; module VCs share the target but are not rows.</summary>
    private static bool IsVerifiedRow(VerificationResult r) =>
        r.TargetFunction == "Test.LambdaTrace.Pick" && r.Claim == ModuleVcClaim.None
        && r.State == VerificationState.Verified;

    private static int DistinctFingerprints(VerifyRun run) =>
        run.Results
            .Where(r => IsVerifiedRow(r))
            .Select(r => string.Join("|", r.TraceHashes ?? (IReadOnlyList<ulong>)Array.Empty<ulong>()))
            .Distinct(StringComparer.Ordinal)
            .Count();

    private static string[] ErrorCodes(VerifyRun run) =>
        run.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Code).ToArray();

    private static int VerifiedRows(VerifyRun run) =>
        run.Results.Count(r => IsVerifiedRow(r));

    [Fact]
    public void RowsThatReachEachOutcome_SatisfyTheObligation()
    {
        var run = Run("([6]) == [1]", "([1]) == [1]", "([0]) == [0]");

        var func = run.Modules.SelectMany(m => m.Declarations).OfType<FunctionDecl>().Single(f => f.Name == "Pick");
        Assert.Equal(3, ComplexityAnalyzer.RequiredDistinctTraces(func));
        Assert.Equal(3, VerifiedRows(run));
        Assert.Equal(3, DistinctFingerprints(run));
        Assert.Equal(Array.Empty<string>(), ErrorCodes(run));
    }

    [Fact]
    public void RowsThatReachOneOutcome_FailTheObligationAtRunTime()
    {
        var run = Run("([6]) == [1]", "([7]) == [2]", "([8]) == [3]");

        Assert.Equal(3, VerifiedRows(run));
        Assert.Equal(1, DistinctFingerprints(run));
        Assert.Equal(new[] { DiagnosticCodes.InsufficientHappyPathDistinctTraces }, ErrorCodes(run));
    }
}
