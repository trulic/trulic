using System;
using RuntimeClaimKind = Trulic.Runtime.Internal.Verification.ClaimKind;
using PolicyState = Trulic.Verification.VerificationPolicy.VerificationState;

namespace Trulic.Verification;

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

    public static VerificationPolicy.ClaimKind ClaimKindOf(VerificationResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        if (result.ClaimKind is { } explicitKind) return explicitKind.ToPolicy();
        if (result.Claim != ModuleVcClaim.None) return VerificationPolicy.ClaimKind.ModuleVc;
        if (result.EntryName.StartsWith("forall_", StringComparison.Ordinal)) return VerificationPolicy.ClaimKind.Forall;
        return VerificationPolicy.ClaimKind.Verify;
    }

    public static bool IsForall(VerificationResult result) =>
        ClaimKindOf(result) == VerificationPolicy.ClaimKind.Forall;

    public static bool IsProven(VerificationResult result) =>
        IsForall(result)
        && result.State == VerificationState.Verified
        && result.SampledCases is null;
}
