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
}
