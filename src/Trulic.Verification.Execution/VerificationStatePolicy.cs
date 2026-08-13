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
        RuntimeClaimKind.Proof => VerificationPolicy.ClaimKind.Proof,
        RuntimeClaimKind.Conjecture => VerificationPolicy.ClaimKind.Conjecture,
        RuntimeClaimKind.ModuleVc => VerificationPolicy.ClaimKind.ModuleVc,
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "unmapped runtime claim kind"),
    };

    public static RuntimeClaimKind FromPolicy(VerificationPolicy.ClaimKind kind) => kind switch
    {
        VerificationPolicy.ClaimKind.Variants.Verify => RuntimeClaimKind.Verify,
        VerificationPolicy.ClaimKind.Variants.Proof => RuntimeClaimKind.Proof,
        VerificationPolicy.ClaimKind.Variants.Conjecture => RuntimeClaimKind.Conjecture,
        VerificationPolicy.ClaimKind.Variants.ModuleVc => RuntimeClaimKind.ModuleVc,
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "unmapped policy claim kind"),
    };

    /// <summary>
    /// The policy claim kind of a result row: module-VC rows are flagged by
    /// <see cref="VerificationResult.Claim"/>; proof and conjecture rows by
    /// their manifest entry-name prefix; everything else is a verify row.
    /// </summary>
    public static VerificationPolicy.ClaimKind ClaimKindOf(VerificationResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        if (result.Claim != ModuleVcClaim.None) return VerificationPolicy.ClaimKind.ModuleVc;
        if (result.EntryName.StartsWith("proof_", StringComparison.Ordinal)) return VerificationPolicy.ClaimKind.Proof;
        if (result.EntryName.StartsWith("conjecture_", StringComparison.Ordinal)) return VerificationPolicy.ClaimKind.Conjecture;
        return VerificationPolicy.ClaimKind.Verify;
    }
}
