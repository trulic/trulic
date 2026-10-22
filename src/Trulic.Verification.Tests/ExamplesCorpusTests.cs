using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using Trulic.Compiler.Config;
using Trulic.Compiler.Diagnostics;
using Xunit;

namespace Trulic.Verification.Tests;

/// <summary>
/// The shipped <c>examples/</c> corpus must verify cleanly through the
/// in-process runtime — <c>trulic compile</c> is the canonical adopter
/// command (ADR-0002), and the repository's own examples are part of the
/// system it verifies. Catches cross-module emission regressions that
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

        // The corpus contains a real decision table — Core.trulic's
        // `ShippingFee` (a String `ZipCode` + Money column with a `(_, _)`
        // catch-all, 4 rows). Scope the table-VC assertion to THAT target so a
        // future example adding another table doesn't break this, and pin exact
        // counts (AGENTS.md: full mapping WITH counts). Its COVERAGE verifies —
        // the catch-all makes it trivially total. Its per-row REACHABILITY now
        // verifies too: the `ZipCode` alias carries a `value.length == 5`
        // refinement, and the string-id hybrid states a literal's length, so the
        // four row literals (all five characters) are each reachable under it.
        // These four rows Refused until the length projection was added (#897),
        // which is the whole of the corpus move this change makes.
        const string shippingFee = "Examples.Core.ShippingFee";
        var shippingCoverage = run.Results
            .Where(r => r.TargetFunction == shippingFee && r.Claim == ModuleVcClaim.DecisionTableCoverage)
            .ToList();
        var shippingReachability = run.Results
            .Where(r => r.TargetFunction == shippingFee && r.Claim == ModuleVcClaim.DecisionTableReachability)
            .ToList();

        // Exactly one coverage VC, Verified (the `(_, _)` catch-all).
        var coverage = Assert.Single(shippingCoverage);
        Assert.Equal(VerificationState.Verified, coverage.State);

        // Exactly one reachability VC per row (4), each Verified: every row
        // literal is five characters, so none of them is dead under the alias.
        Assert.Equal(4, shippingReachability.Count);
        Assert.All(shippingReachability, r => Assert.Equal(VerificationState.Verified, r.State));
    }

    [Fact]
    public void Examples_Corpus_ProofEvidencePreservesEveryVerdict()
    {
        var files = ExampleFiles();
        var baseline = VerifyRunner.RunFiles(files);
        var optedIn = VerifyRunner.RunFiles(
            files,
            config: new TrulicProjectConfig(
                new Dictionary<string, string>(),
                new Dictionary<string, ConfigSeverityOverride>(),
                Verify: new VerifyConfig(CollectProofEvidence: true)));

        static string Identity(VerificationResult r) =>
            $"{r.SourceFile}|{r.EntryName}|{r.TargetFunction}|{r.Claim}";
        var baselineVerdicts = baseline.Results
            .OrderBy(Identity, StringComparer.Ordinal)
            .Select(r => (Identity(r), r.State, r.Reason))
            .ToArray();
        var optedInVerdicts = optedIn.Results
            .OrderBy(Identity, StringComparer.Ordinal)
            .Select(r => (Identity(r), r.State, r.Reason))
            .ToArray();

        Assert.Equal(baselineVerdicts.Length, optedInVerdicts.Length);
        Assert.Equal(155, baselineVerdicts.Length);
        Assert.Equal(baselineVerdicts, optedInVerdicts);
        var expectedCounts = new Dictionary<VerificationState, int>
        {
            [VerificationState.Verified] = 153,
            [VerificationState.Failed] = 0,
            [VerificationState.Unverified] = 0,
            [VerificationState.Refused] = 2,
        };
        foreach (var (state, expected) in expectedCounts)
        {
            Assert.Equal(expected, baseline.Results.Count(r => r.State == state));
            Assert.Equal(
                baseline.Results.Count(r => r.State == state),
                optedIn.Results.Count(r => r.State == state));
        }

        // Evidence comes from a Z3 proof only. Two forall claims in the
        // examples reached the sampler (TrustEntries, to show the trust
        // report): one it held, one it could not answer. Neither carries
        // evidence; every other forall claim is proven.
        Assert.Equal(
            [
                ("forall_Half_never_grows_a_non_negative_amount", VerificationState.Verified, true, true),
                ("forall_Greeting_is_never_empty", VerificationState.Refused, false, true),
            ],
            optedIn.Results.Where(r => r.SampledCases is not null)
                .Select(r => (r.EntryName, r.State, r.SampledCases > 0, r.ProofEvidence is null)));
        var verifiedProofs = optedIn.Results
            .Where(VerificationStatePolicy.IsProven)
            .ToArray();
        Assert.Equal(7, verifiedProofs.Length);
        Assert.All(verifiedProofs, r => Assert.NotNull(r.ProofEvidence));
        Assert.All(optedIn.Results.Except(verifiedProofs), r => Assert.Null(r.ProofEvidence));
    }

    [Fact]
    public void Examples_Corpus_ParallelDischarge_MatchesSequential_OrderAndVerdicts()
    {
        var files = ExampleFiles();
        var sequential = VerifyRunner.RunFiles(
            files,
            config: new TrulicProjectConfig(
                new Dictionary<string, string>(),
                new Dictionary<string, ConfigSeverityOverride>(),
                Verify: new VerifyConfig(MaxParallelSmt: 1)));
        var parallel = VerifyRunner.RunFiles(
            files,
            config: new TrulicProjectConfig(
                new Dictionary<string, string>(),
                new Dictionary<string, ConfigSeverityOverride>(),
                Verify: new VerifyConfig(MaxParallelSmt: 4)));

        Assert.Equal(sequential.Results, parallel.Results);
        Assert.Equal(sequential.Diagnostics, parallel.Diagnostics);
        Assert.Equal(155, sequential.Results.Count);
    }
}
