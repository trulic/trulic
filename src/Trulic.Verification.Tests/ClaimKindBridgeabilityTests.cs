using System;
using System.Linq;
using RuntimeClaimKind = Trulic.Runtime.Verification.ClaimKind;
using Xunit;

namespace Trulic.Verification.Tests;

/// <summary>
/// Pins that the Runtime's <see cref="RuntimeClaimKind"/> stays bridgeable
/// onto the <c>ClaimKind</c> union generated from
/// <c>VerificationPolicy.trulic</c>. The Runtime declares its own enum
/// because the manifest lands in the adopter's assembly, which references
/// only <c>Trulic.Runtime</c>; the bridge then translates, the way
/// <see cref="VerificationStatePolicy"/> translates every other vocabulary.
/// A member added on one side and not the other leaves the bridge with an
/// unmapped case, so this class fails first.
/// </summary>
public class ClaimKindBridgeabilityTests
{
    private static string[] Sorted(params string[] names) =>
        names.OrderBy(n => n, StringComparer.Ordinal).ToArray();

    [Fact]
    public void RuntimeEnum_And_PolicyUnion_DeclareTheSameClaimKinds()
    {
        var policyVariants = typeof(VerificationPolicy.ClaimKind)
            .GetNestedType("Variants")!
            .GetNestedTypes()
            .Select(t => t.Name);

        Assert.Equal(
            Sorted(policyVariants.ToArray()),
            Sorted(Enum.GetNames<RuntimeClaimKind>()));
    }

    [Fact]
    public void Bridge_Maps_Every_Runtime_Kind_To_Its_Namesake_Variant()
    {
        Assert.Equal(VerificationPolicy.ClaimKind.Verify, RuntimeClaimKind.Verify.ToPolicy());
        Assert.Equal(VerificationPolicy.ClaimKind.Proof, RuntimeClaimKind.Proof.ToPolicy());
        Assert.Equal(VerificationPolicy.ClaimKind.Conjecture, RuntimeClaimKind.Conjecture.ToPolicy());
        Assert.Equal(VerificationPolicy.ClaimKind.ModuleVc, RuntimeClaimKind.ModuleVc.ToPolicy());
        Assert.Equal(4, Enum.GetValues<RuntimeClaimKind>().Length);
    }

    [Fact]
    public void Bridge_RoundTrips_Every_Runtime_Kind()
    {
        foreach (var kind in Enum.GetValues<RuntimeClaimKind>())
        {
            Assert.Equal(kind, VerificationStatePolicy.FromPolicy(kind.ToPolicy()));
        }
    }
}
