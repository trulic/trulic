using System;
using System.IO;
using System.Linq;
using Trulic.Compiler.Diagnostics;
using Xunit;

namespace Trulic.Verification.Tests;

/// <summary>
/// The shipped <c>examples/</c> corpus must verify cleanly through the
/// in-process runtime — <c>compile verify --input examples</c> is the
/// canonical adopter command (ADR-0002), and the repository's own examples
/// are its reference input. Catches cross-module emission regressions that
/// per-pair compilation tests miss.
/// </summary>
public class ExamplesCorpusTests
{
    private static string[] ExampleFiles() =>
        Directory.GetFiles(
            Path.Combine(AppContext.BaseDirectory, "examples"), "*.trulic", SearchOption.AllDirectories);

    [Fact]
    public void Examples_Corpus_Verifies_Without_Errors()
    {
        var files = ExampleFiles();
        Assert.NotEmpty(files);

        var run = VerifyRunner.RunFiles(files);

        var errors = run.Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .Select(d => $"{d.Code}: {d.Message}")
            .ToList();
        Assert.True(errors.Count == 0,
            $"examples/ corpus produced {errors.Count} error diagnostic(s):\n  " + string.Join("\n  ", errors));

        Assert.NotEmpty(run.Results);

        var notVerified = run.Results
            .Where(r => r.State is VerificationState.Failed or VerificationState.Unverified)
            .Select(r => $"{r.EntryName} [{r.State}] {r.Message}")
            .ToList();
        Assert.True(notVerified.Count == 0,
            $"examples/ corpus produced {notVerified.Count} failed/unverified result(s):\n  " + string.Join("\n  ", notVerified));

        // #394: the corpus contains a real decision table (Core.trulic's
        // ShippingFee, a String ZipCode + Money column with a wildcard catch-all),
        // so the table-VC families fire end-to-end. Its COVERAGE verifies — the
        // `(_, _)` catch-all makes it trivially total (certified before any
        // refinement handling). Its per-row REACHABILITY Refuses: the `ZipCode`
        // alias carries a `value.length == 5` refinement the string-id hybrid
        // cannot model, so the discharge refuses rather than silently discharge
        // over an unencodable check (#394 review — never ignore a refinement).
        // Both are non-error states (Refused is warning-level), so the corpus
        // still verifies without errors; asserting the split pins that the
        // generator reaches real examples and applies the four-state contract.
        var coverageVcs = run.Results
            .Where(r => r.Claim == ModuleVcClaim.DecisionTableCoverage).ToList();
        var reachabilityVcs = run.Results
            .Where(r => r.Claim == ModuleVcClaim.DecisionTableReachability).ToList();
        Assert.NotEmpty(coverageVcs);
        Assert.All(coverageVcs, r => Assert.Equal(VerificationState.Verified, r.State));
        Assert.NotEmpty(reachabilityVcs);
        Assert.All(reachabilityVcs, r => Assert.Equal(VerificationState.Refused, r.State));
    }
}
