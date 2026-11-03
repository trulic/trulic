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
/// #659, at run time. A <c>table</c> inside a lambda body is a decision of the
/// function, and the emitter records its rows inside the lambda, so the
/// outcome obligation (TRULIC3005, #302) applies to them: rows that take each
/// row of the table pass, and each table row no row takes is named.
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

    private static string[] Errors(VerifyRun run) =>
        run.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)
            .Select(d => $"{d.Code} ({d.Location.Line},{d.Location.Column}): {d.Message}").ToArray();

    private static int VerifiedRows(VerifyRun run) =>
        run.Results.Count(r => IsVerifiedRow(r));

    [Fact]
    public void RowsThatTakeEachTableRow_MeetTheObligation()
    {
        var run = Run("([6]) == [1]", "([1]) == [1]", "([0]) == [0]");

        Assert.Equal(3, VerifiedRows(run));
        Assert.Equal(Array.Empty<string>(), Errors(run));
    }

    [Fact]
    public void RowsThatTakeOneTableRow_NameTheTwoNoRowTakes()
    {
        var run = Run("([6]) == [1]", "([7]) == [2]", "([8]) == [3]");

        Assert.Equal(3, VerifiedRows(run));
        Assert.Equal(new[]
        {
            "TRULIC3005 (12,5): Pick: table row `(> 0) => x` (line 12) is reached by no verify row. The verifier could not name inputs a row can write that reach it, so no row is suggested",
            "TRULIC3005 (13,5): Pick: table row `(_) => 0 - x` (line 13) is reached by no verify row. The verifier could not name inputs a row can write that reach it, so no row is suggested",
        }, Errors(run));
    }
}
