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

    /// <summary>
    /// Runs the WHOLE stdlib. The stdlib is one library: `Standard.Security`
    /// returns the fixed-length aliases `Standard.Digests` declares, and an
    /// extern module may declare no alias of its own (ADR-0001). The named
    /// module selects which results a cell reads — see <see cref="Of"/>.
    /// </summary>
    private static VerifyRun RunModule()
    {
        var paths = Directory.GetFiles(StdlibDir, "*.trulic")
            .OrderBy(p => p, StringComparer.Ordinal)
            .ToArray();
        // Use a per-module cacheRoot in temp to avoid writing into the output dir.
        var cacheRoot = Path.Combine(Path.GetTempPath(), "trulic-stdvec-" + Guid.NewGuid().ToString("N"));
        try
        {
            return VerifyRunner.RunFiles(paths, cacheRoot: cacheRoot);
        }
        finally
        {
            // Best-effort cleanup so repeated runs don't leak temp directories.
            // A run that failed before the cache was written leaves nothing to
            // delete, and throwing here would replace the real failure with
            // this one.
            try { Directory.Delete(cacheRoot, recursive: true); }
            catch (DirectoryNotFoundException) { }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    /// <summary>
    /// The module each cell judges. A cell reads only its own module's
    /// RESULTS, so the axis separates the two: a vector that fails in
    /// `Standard.Security` cannot be hidden by `Standard.Encoding` passing,
    /// and the run that carries both stays one compilation.
    /// <para>
    /// Diagnostics stay unscoped on purpose. An analysis error in either module
    /// aborts the verify phase for both, so a cell that read only its own
    /// module's diagnostics would report green on a run that executed nothing.
    /// </para>
    /// </summary>
    private static string Of(string trulicName) =>
        "Standard." + Path.GetFileNameWithoutExtension(trulicName);

    [Theory]
    [InlineData("Security.trulic")]
    [InlineData("Encoding.trulic")]
    public void StdlibModule_VectorsExecuteAndPass_AndIsTRULIC3014And3019Clean(string trulicName)
    {
        var run = RunModule();
        var module = Of(trulicName);

        var errors = run.Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .Select(d => $"{d.Code}: {d.Message}")
            .ToList();
        Assert.True(errors.Count == 0, "Unexpected errors:\n" + string.Join("\n", errors));

        // Every public extern carries vectors → no missing-vectors warning.
        Assert.DoesNotContain(run.Diagnostics, d => d.Code == DiagnosticCodes.ExternMissingTestVectors);
        // Every public extern states its justification (#1046).
        Assert.DoesNotContain(run.Diagnostics, d => d.Code == DiagnosticCodes.ExternMissingJustification);

        // Vectors actually executed for THIS module, and none failed or went
        // unverified.
        var results = run.Results
            .Where(r => r.TargetFunction.StartsWith(module + ".", StringComparison.Ordinal))
            .ToList();
        Assert.NotEmpty(results);
        var bad = results
            .Where(r => r.State is VerificationState.Failed or VerificationState.Unverified)
            .Select(r => $"{r.EntryName} [{r.State}]: {r.Message}")
            .ToList();
        Assert.True(bad.Count == 0, "Vectors did not pass:\n" + string.Join("\n", bad));
    }

    [Fact]
    public void SecurityPbkdf2_ParameterFloors_HaveExecutingRejectionVectors()
    {
        // #436: Pbkdf2/Pbkdf2Bytes enforce salt >= 8 bytes and
        // iterations >= 100_000 via check clauses, each exercised by a
        // "parameter floors reject" block with one WeakSalt and one
        // WeakIterations row. Entry names follow VerifyEntryNaming:
        // {fn}_{sanitized block name}_Case{n}.
        var run = RunModule();

        foreach (var fn in new[] { "Pbkdf2", "Pbkdf2Bytes" })
        {
            foreach (var caseIndex in new[] { 1, 2 })
            {
                var entryName = $"{fn}_parameter_floors_reject_Case{caseIndex}";
                var row = run.Results.SingleOrDefault(r => r.EntryName == entryName);
                Assert.True(row is not null,
                    $"Expected rejection vector entry '{entryName}'; found none.");
                Assert.Equal(VerificationState.Verified, row!.State);
            }
        }
    }
}
