using System;
using System.IO;
using System.Linq;
using Trulic.Verification;
using Xunit;
using ReportKind = Trulic.Cli.CliPolicy.ReportKind;
using Trulic.Cli.ProofChecking;

namespace Trulic.Cli.Tests;

/// <summary>
/// The dogfooded <c>CliPolicy.trulic</c> module — the source of truth the
/// <c>--report</c> kinds and the proof artifact check compile against — must
/// itself verify cleanly through the runtime it ships, with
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
    public void ReportKindOf_MapsEveryKindName_AndNothingElse()
    {
        var kinds = new[] { "junit", "trx", "cobertura", "proofs" }
            .ToDictionary(name => name, Trulic.Cli.CliPolicy.CliPolicyFunctions.ReportKindOf);

        Assert.Equal(ReportKind.Junit, kinds["junit"]);
        Assert.Equal(ReportKind.Trx, kinds["trx"]);
        Assert.Equal(ReportKind.Cobertura, kinds["cobertura"]);
        Assert.Equal(ReportKind.Proofs, kinds["proofs"]);
        // Four names, four kinds, and Unknown for the rest: the union bounds
        // the population, so a fifth kind fails here until it gets a name.
        Assert.Equal(5, typeof(ReportKind.Variants).GetNestedTypes().Length);
        Assert.Equal(ReportKind.Unknown, Trulic.Cli.CliPolicy.CliPolicyFunctions.ReportKindOf("JUnit"));
        Assert.Equal(ReportKind.Unknown, Trulic.Cli.CliPolicy.CliPolicyFunctions.ReportKindOf(""));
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
}
