using System;
using RuntimeClaimKind = Trulic.Runtime.Verification.ClaimKind;
using PolicyState = Trulic.Verification.VerificationPolicy.VerificationState;

namespace Trulic.Verification;

/// <summary>
/// Bridges the executor's C# vocabulary onto the policy functions compiled
/// from <c>VerificationPolicy.trulic</c> — the verified single source of
/// truth for outcome folding, export mapping, diagnostic selection, and the
/// exit-code decision. These methods translate representations only; every
/// decision lives in the Trulic module.
/// <para>
/// The vocabularies that name a Roslyn or Z3 type live in
/// <c>VerificationDischargePolicy</c>, which stays in
/// <c>Trulic.Verification</c> (ADR-0023).
/// </para>
/// </summary>
public static class VerificationStatePolicy
{
    public static PolicyState ToPolicy(this VerificationState state) => state switch
    {
        VerificationState.Verified => PolicyState.Verified,
        VerificationState.Failed => PolicyState.Failed,
        VerificationState.Unverified => PolicyState.Unverified,
        VerificationState.Refused => PolicyState.Refused,
        _ => throw new ArgumentOutOfRangeException(nameof(state), state, "unmapped verification state"),
    };

    public static VerificationState FromPolicy(PolicyState state) => state switch
    {
        PolicyState.Variants.Verified => VerificationState.Verified,
        PolicyState.Variants.Failed => VerificationState.Failed,
        PolicyState.Variants.Unverified => VerificationState.Unverified,
        PolicyState.Variants.Refused => VerificationState.Refused,
        _ => throw new ArgumentOutOfRangeException(nameof(state), state, "unmapped policy state"),
    };

    /// <summary>
    /// The manifest's claim kind as the policy module names it. The manifest
    /// lands in the adopter's assembly, which references only
    /// <c>Trulic.Runtime</c>, so the ABI declares its own enum and this
    /// bridge translates it (ADR-0024).
    /// </summary>
    public static VerificationPolicy.ClaimKind ToPolicy(this RuntimeClaimKind kind) => kind switch
    {
        RuntimeClaimKind.Verify => VerificationPolicy.ClaimKind.Verify,
        RuntimeClaimKind.Forall => VerificationPolicy.ClaimKind.Forall,
        RuntimeClaimKind.ModuleVc => VerificationPolicy.ClaimKind.ModuleVc,
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "unmapped runtime claim kind"),
    };

    public static RuntimeClaimKind FromPolicy(VerificationPolicy.ClaimKind kind) => kind switch
    {
        VerificationPolicy.ClaimKind.Variants.Verify => RuntimeClaimKind.Verify,
        VerificationPolicy.ClaimKind.Variants.Forall => RuntimeClaimKind.Forall,
        VerificationPolicy.ClaimKind.Variants.ModuleVc => RuntimeClaimKind.ModuleVc,
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "unmapped policy claim kind"),
    };

    /// <summary>
    /// The policy claim kind of a result row: module-VC rows are flagged by
    /// <see cref="VerificationResult.Claim"/>; forall rows by their manifest
    /// entry-name prefix; everything else is a verify row.
    /// </summary>
    public static VerificationPolicy.ClaimKind ClaimKindOf(VerificationResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        if (result.Claim != ModuleVcClaim.None) return VerificationPolicy.ClaimKind.ModuleVc;
        if (result.EntryName.StartsWith("forall_", StringComparison.Ordinal)) return VerificationPolicy.ClaimKind.Forall;
        return VerificationPolicy.ClaimKind.Verify;
    }

    /// <summary>True for a <c>verify … forall</c> result row.</summary>
    public static bool IsForall(VerificationResult result) =>
        ClaimKindOf(result) == VerificationPolicy.ClaimKind.Forall;

    /// <summary>
    /// True for a forall row Z3 proved. A sampled row is Verified too, but the
    /// sampler held over finitely many cases, so it is no proof: it never
    /// becomes an axiom for another claim (ADR-0003 §Proofs as axioms).
    /// </summary>
    public static bool IsProven(VerificationResult result) =>
        IsForall(result)
        && result.State == VerificationState.Verified
        && result.SampledCases is null;
}
