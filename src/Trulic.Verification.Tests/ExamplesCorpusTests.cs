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
        // ShippingFee) with a string + Money column and a wildcard catch-all, so
        // the table-VC families must actually fire end-to-end and every one of
        // their rows verify. Asserting their presence (not just "no failures")
        // pins that the generator reaches real examples, not only unit inputs.
        var tableVcs = run.Results
            .Where(r => r.Claim is ModuleVcClaim.DecisionTableCoverage or ModuleVcClaim.DecisionTableReachability)
            .ToList();
        Assert.NotEmpty(tableVcs);
        Assert.All(tableVcs, r => Assert.Equal(VerificationState.Verified, r.State));
    }
}
