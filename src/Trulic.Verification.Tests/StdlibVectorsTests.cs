using System;
using System.IO;
using System.Linq;
using Trulic.Compiler.Diagnostics;
using Xunit;

namespace Trulic.Verification.Tests;

/// <summary>
/// #280 deliverable C: every <c>public extern</c> in <c>Standard.Security</c>
/// and <c>Standard.Encoding</c> carries canonical (NIST/FIPS/RFC) <c>verify</c>
/// vectors that execute against the bundled implementation, and the stdlib is
/// TRULIC3014-clean. This runs each module through the full
/// <see cref="VerifyRunner"/> pipeline from its copied-to-output source.
/// </summary>
public class StdlibVectorsTests
{
    private static readonly string StdlibDir = Path.Combine(AppContext.BaseDirectory, "stdlib");

    private static VerifyRun RunModule(string trulicName)
    {
        var path = Path.Combine(StdlibDir, trulicName);
        // Use a per-module cacheRoot in temp to avoid writing into the output dir.
        var cacheRoot = Path.Combine(Path.GetTempPath(), "trulic-stdvec-" + Guid.NewGuid().ToString("N"));
        try
        {
            return VerifyRunner.RunFiles(new[] { path }, cacheRoot: cacheRoot);
        }
        finally
        {
            // Best-effort cleanup so repeated runs don't leak temp directories.
            try { Directory.Delete(cacheRoot, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    [Theory]
    [InlineData("Security.trulic")]
    [InlineData("Encoding.trulic")]
    public void StdlibModule_VectorsExecuteAndPass_AndIsTRULIC3014Clean(string trulicName)
    {
        var run = RunModule(trulicName);

        var errors = run.Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .Select(d => $"{d.Code}: {d.Message}")
            .ToList();
        Assert.True(errors.Count == 0, "Unexpected errors:\n" + string.Join("\n", errors));

        // Every public extern carries vectors → no missing-vectors warning.
        Assert.DoesNotContain(run.Diagnostics, d => d.Code == DiagnosticCodes.ExternMissingTestVectors);

        // Vectors actually executed, and none failed or went unverified.
        Assert.NotEmpty(run.Results);
        var bad = run.Results
            .Where(r => r.State is VerificationState.Failed or VerificationState.Unverified)
            .Select(r => $"{r.EntryName} [{r.State}]: {r.Message}")
            .ToList();
        Assert.True(bad.Count == 0, "Vectors did not pass:\n" + string.Join("\n", bad));
    }
}
