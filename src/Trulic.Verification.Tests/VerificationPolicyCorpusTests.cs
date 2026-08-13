using System;
using System.IO;
using System.Linq;
using Trulic.Verification.VerificationPolicy;
using Xunit;
using PolicySeverity = Trulic.Verification.VerificationPolicy.DiagnosticSeverity;
using PolicyState = Trulic.Verification.VerificationPolicy.VerificationState;

namespace Trulic.Verification.Tests;

/// <summary>
/// The dogfooded <c>VerificationPolicy.trulic</c> module — the source of
/// truth the exporters, diagnostic converters, and the CLI exit-code
/// decision compile against — must itself verify cleanly through the
/// runtime it governs, with every assertion Verified (a Refused row in the
/// policy module would mean its own rules are only partially checked).
/// </summary>
public class VerificationPolicyCorpusTests
{
    [Fact]
    public void PolicyModule_Verifies_Every_Assertion()
    {
        var files = Directory.GetFiles(
            Path.Combine(AppContext.BaseDirectory, "dogfood"), "*.trulic", SearchOption.AllDirectories);
        Assert.NotEmpty(files);

        var run = VerifyRunner.RunFiles(files);

        var errors = run.Diagnostics
            .Where(d => d.Severity == Compiler.Diagnostics.DiagnosticSeverity.Error)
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
        // The dogfooded policy rules must be exhaustively exercised: every
        // executable line and every decision outcome (match arms, table rows,
        // if branches). A new function or arm without a verify row that
        // reaches it fails here — the same bar the repository's C# coverage
        // gate sets, measured at the Trulic source level.
        var files = Directory.GetFiles(
            Path.Combine(AppContext.BaseDirectory, "dogfood"), "*.trulic", SearchOption.AllDirectories);
        var run = VerifyRunner.RunFiles(files);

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
/// The adapter in <see cref="VerificationStatePolicy"/> is pure vocabulary
/// translation; these tests pin its full N→M mappings (every input state to
/// its output, per the mapping rule in AGENTS.md) so no state can silently
/// mis-bucket on the way into or out of the policy module.
/// </summary>
public class VerificationStatePolicyTests
{
    [Fact]
    public void ToPolicy_FromPolicy_RoundTrips_Every_State()
    {
        foreach (var state in Enum.GetValues<VerificationState>())
        {
            Assert.Equal(state, VerificationStatePolicy.FromPolicy(state.ToPolicy()));
        }
        Assert.Equal(4, Enum.GetValues<VerificationState>().Length);
    }

    [Fact]
    public void ToPolicy_Maps_Each_State_To_Its_Namesake_Variant()
    {
        Assert.Equal(PolicyState.Verified, VerificationState.Verified.ToPolicy());
        Assert.Equal(PolicyState.Failed, VerificationState.Failed.ToPolicy());
        Assert.Equal(PolicyState.Unverified, VerificationState.Unverified.ToPolicy());
        Assert.Equal(PolicyState.Refused, VerificationState.Refused.ToPolicy());
    }

    [Fact]
    public void FromPolicy_Severity_Maps_Both_Variants()
    {
        Assert.Equal(Compiler.Diagnostics.DiagnosticSeverity.Warning,
            VerificationDischargePolicy.FromPolicy(PolicySeverity.Warning));
        Assert.Equal(Compiler.Diagnostics.DiagnosticSeverity.Error,
            VerificationDischargePolicy.FromPolicy(PolicySeverity.Error));
    }

    [Fact]
    public void ClaimKindOf_Maps_Every_Row_Shape()
    {
        static VerificationResult Row(string entryName, ModuleVcClaim claim = ModuleVcClaim.None) =>
            new(entryName, "f.trulic", 1, 1, VerificationState.Verified, Claim: claim);

        Assert.Equal(ClaimKind.Proof, VerificationStatePolicy.ClaimKindOf(Row("proof_F_p")));
        Assert.Equal(ClaimKind.Conjecture, VerificationStatePolicy.ClaimKindOf(Row("conjecture_F_c")));
        Assert.Equal(ClaimKind.Verify, VerificationStatePolicy.ClaimKindOf(Row("F_basic")));
        // Module-VC rows win over any entry-name prefix.
        Assert.Equal(ClaimKind.ModuleVc,
            VerificationStatePolicy.ClaimKindOf(Row("proof_F_p", ModuleVcClaim.RejectionCompleteness)));
    }
}
