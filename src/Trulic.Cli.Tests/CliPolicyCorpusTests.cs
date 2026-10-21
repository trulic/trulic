using System;
using System.IO;
using System.Linq;
using Trulic.Verification;
using Xunit;
using PolicyCachedState = Trulic.Cli.CliPolicy.CachedProofState;
using PolicyLoggerFormat = Trulic.Cli.CliPolicy.LoggerFormat;
using Trulic.Cli.ProofChecking;

namespace Trulic.Cli.Tests;

/// <summary>
/// The dogfooded <c>CliPolicy.trulic</c> module — the source of truth the
/// <c>--logger</c> validation and the <c>proof status</c> labels compile
/// against — must itself verify cleanly through the runtime it ships, with
/// every assertion Verified and full source coverage (the same bar
/// <c>VerificationPolicyCorpusTests</c> sets for the verification policy).
/// </summary>
public class CliPolicyCorpusTests
{
    private static string[] DogfoodFiles()
    {
        var files = Directory.GetFiles(
            Path.Combine(AppContext.BaseDirectory, "dogfood"), "*.trulic", SearchOption.AllDirectories);
        Assert.NotEmpty(files);
        return files;
    }

    [Fact]
    public void PolicyModule_Verifies_Every_Assertion()
    {
        var run = VerifyRunner.RunFiles(DogfoodFiles());

        var errors = run.Diagnostics
            .Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error)
            .Select(d => $"{d.Code}: {d.Message}")
            .ToList();
        Assert.True(errors.Count == 0,
            $"policy module produced {errors.Count} error diagnostic(s):\n  " + string.Join("\n  ", errors));

        Assert.NotEmpty(run.Results);
        var notVerified = run.Results
            .Where(r => r.State != VerificationState.Verified)
            .Select(r => $"{r.EntryName} [{r.State}] {r.Message}")
            .ToList();
        Assert.True(notVerified.Count == 0,
            $"policy module produced {notVerified.Count} non-verified result(s):\n  " + string.Join("\n  ", notVerified));
    }

    [Fact]
    public void PolicyModule_Has_Full_Source_Coverage()
    {
        // Every executable line and every decision outcome (table rows, match
        // arms) must be exercised by a verify row — a new rule without a row
        // that reaches it fails here.
        var run = VerifyRunner.RunFiles(DogfoodFiles());

        var coverage = Trulic.Verification.Coverage.TrulicCoverage.Compute(
            run.Modules, run.ModulePaths, run.Results, run.BranchTables);
        Assert.NotEmpty(coverage);

        var unhitLines = coverage
            .SelectMany(f => f.Lines.Where(l => l.Hits == 0).Select(l => $"{f.Target} line {l.Line}"))
            .ToList();
        var untakenOutcomes = coverage
            .SelectMany(f => f.Lines.Where(l => l.CoveredOutcomes < l.TotalOutcomes)
                .Select(l => $"{f.Target} line {l.Line} ({l.CoveredOutcomes}/{l.TotalOutcomes})"))
            .ToList();

        Assert.True(unhitLines.Count == 0,
            "policy module has unexecuted lines:\n  " + string.Join("\n  ", unhitLines));
        Assert.True(untakenOutcomes.Count == 0,
            "policy module has untaken decision outcomes:\n  " + string.Join("\n  ", untakenOutcomes));
    }
}

/// <summary>
/// The adapter in <see cref="CliPolicyAdapter"/> is pure vocabulary
/// translation; these tests pin its full N→M mappings (every input to its
/// output, per the mapping rule in AGENTS.md) so no value can silently
/// mis-bucket on the way into the policy module.
/// </summary>
public class CliPolicyAdapterTests
{
    [Fact]
    public void ToLoggerFormat_Maps_Every_Input_Shape()
    {
        Assert.Equal(PolicyLoggerFormat.NoLogger, CliPolicyAdapter.ToLoggerFormat(null));
        Assert.Equal(PolicyLoggerFormat.Trx, CliPolicyAdapter.ToLoggerFormat("trx"));
        Assert.Equal(PolicyLoggerFormat.Trx, CliPolicyAdapter.ToLoggerFormat("TRX"));
        Assert.Equal(PolicyLoggerFormat.Junit, CliPolicyAdapter.ToLoggerFormat("junit"));
        Assert.Equal(PolicyLoggerFormat.Junit, CliPolicyAdapter.ToLoggerFormat("JUnit"));
        Assert.Equal(PolicyLoggerFormat.Unknown, CliPolicyAdapter.ToLoggerFormat("nunit"));
        Assert.Equal(PolicyLoggerFormat.Unknown, CliPolicyAdapter.ToLoggerFormat(""));
    }

    [Fact]
    public void ToCachedProofState_Maps_Every_State_And_Null()
    {
        Assert.Equal(PolicyCachedState.Verified, CliPolicyAdapter.ToCachedProofState(VerificationState.Verified));
        Assert.Equal(PolicyCachedState.Failed, CliPolicyAdapter.ToCachedProofState(VerificationState.Failed));
        Assert.Equal(PolicyCachedState.Unverified, CliPolicyAdapter.ToCachedProofState(VerificationState.Unverified));
        Assert.Equal(PolicyCachedState.Refused, CliPolicyAdapter.ToCachedProofState(VerificationState.Refused));
        Assert.Equal(PolicyCachedState.Uncached, CliPolicyAdapter.ToCachedProofState(null));
        // The nullable state has exactly 4 non-null values; a fifth would need
        // an explicit policy mapping.
        Assert.Equal(4, Enum.GetValues<VerificationState>().Length);
    }

    [Fact]
    public void ProofArtifactIsChecked_MapsEveryWorkerStatus()
    {
        var actual = Enum.GetValues<ProofLogGenerationStatus>()
            .ToDictionary(status => status, CliPolicyAdapter.ProofArtifactIsChecked);

        Assert.Equal(6, actual.Count);
        Assert.False(actual[ProofLogGenerationStatus.Generated]);
        Assert.True(actual[ProofLogGenerationStatus.GeneratedAndChecked]);
        Assert.False(actual[ProofLogGenerationStatus.ArtifactPathCollision]);
        Assert.False(actual[ProofLogGenerationStatus.GenerationRejected]);
        Assert.False(actual[ProofLogGenerationStatus.ProofRejected]);
        Assert.False(actual[ProofLogGenerationStatus.TimedOut]);
        Assert.Single(actual, pair => pair.Value);
    }

    [Fact]
    public void FailOnSet_Population_IsBoundedByTheUnion()
    {
        // The values of every cell are asserted once, by the verify block in
        // CliPolicy.trulic, which PolicyModule_Verifies_Every_Assertion runs.
        // This test asserts only the population that block folds over,
        // derived from the union rather than from a list written here: a
        // fifth FailOnSet fails here before it can become a case the block
        // never covers.
        Assert.Equal(4, typeof(Trulic.Cli.CliPolicy.FailOnSet.Variants).GetNestedTypes().Length);
    }

    [Fact]
    public void FailOnSelection_AnswersTheCombinationTheCommandLineCannotProduce()
    {
        // `none` belongs to the flag that carries it, so "none requested with
        // neither flag" is unreachable through ResolveFailOn. The claim is
        // documented in CliPolicy.trulic; this asserts the answer the module
        // gives anyway, so the eighth combination is not merely asserted to be
        // impossible.
        Assert.Equal(
            Trulic.Cli.CliPolicy.FailOnMode.Select(Trulic.Cli.CliPolicy.FailOnSet.Default),
            Trulic.Cli.CliPolicy.CliPolicyFunctions.FailOnSelection(
                hasAdditive: false, hasReplacing: false, noneRequested: true));
    }

    [Fact]
    public void StatusLabelOf_Maps_Every_Row_Shape()
    {
        static ProofStatus.StatusRow Row(
            VerificationState? state, bool isStale = false, VerificationFailureReason? reason = null,
            int? sampledCases = null) =>
            new("forall_F_p", "M.F", "f.trulic", state, isStale, reason, SampledCases: sampledCases);

        // Full mapping, exact labels: stale dominates, extern taint renders
        // distinctly, then the four cached states plus uncached. A Verified
        // claim is proven or sampled, and a sampled one names its count.
        Assert.Equal("stale", CliPolicyAdapter.StatusLabelOf(Row(VerificationState.Verified, isStale: true)));
        Assert.Equal("stale", CliPolicyAdapter.StatusLabelOf(
            Row(VerificationState.Unverified, isStale: true, reason: VerificationFailureReason.ExternTaint)));
        Assert.Equal("tainted-by-extern", CliPolicyAdapter.StatusLabelOf(
            Row(VerificationState.Unverified, reason: VerificationFailureReason.ExternTaint)));
        Assert.Equal("proven", CliPolicyAdapter.StatusLabelOf(Row(VerificationState.Verified)));
        Assert.Equal("sampled(200)", CliPolicyAdapter.StatusLabelOf(Row(VerificationState.Verified, sampledCases: 200)));
        Assert.Equal("sampled(0)", CliPolicyAdapter.StatusLabelOf(Row(VerificationState.Verified, sampledCases: 0)));
        Assert.Equal("stale", CliPolicyAdapter.StatusLabelOf(Row(VerificationState.Verified, isStale: true, sampledCases: 200)));
        Assert.Equal("refused", CliPolicyAdapter.StatusLabelOf(Row(VerificationState.Refused, sampledCases: 0)));
        Assert.Equal("failed", CliPolicyAdapter.StatusLabelOf(Row(VerificationState.Failed)));
        Assert.Equal("unverified", CliPolicyAdapter.StatusLabelOf(Row(VerificationState.Unverified)));
        Assert.Equal("refused", CliPolicyAdapter.StatusLabelOf(Row(VerificationState.Refused)));
        Assert.Equal("uncached", CliPolicyAdapter.StatusLabelOf(Row(state: null)));
    }
}
