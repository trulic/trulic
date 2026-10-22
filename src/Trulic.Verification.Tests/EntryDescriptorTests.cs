using Xunit;

namespace Trulic.Verification.Tests;

public class EntryDescriptorTests
{
    [Fact]
    public void Claim_DefaultsToNone_ForNonModuleVcKinds()
    {
        var descriptor = new EntryDescriptor(
            Name: "calculateTax_HappyPath",
            SourceFile: "tax.trulic",
            Line: 10,
            Column: 1,
            TargetFunction: "Tax.calculateTax",
            Kind: EntryKind.Verify,
            Tier: VcTier.Instant,
            LogicHash: 0xDEADBEEFUL);

        Assert.Equal(ModuleVcClaim.None, descriptor.Claim);
    }

    [Fact]
    public void Equality_IsValueBased_AcrossAllFields()
    {
        var a = new EntryDescriptor(
            "f", "f.trulic", 1, 1, "M.f",
            EntryKind.Forall, VcTier.Fast, 0x1234UL,
            ModuleVcClaim.RejectionCompleteness);
        var b = new EntryDescriptor(
            "f", "f.trulic", 1, 1, "M.f",
            EntryKind.Forall, VcTier.Fast, 0x1234UL,
            ModuleVcClaim.RejectionCompleteness);

        Assert.Equal(a, b);
        Assert.Equal(a.GetHashCode(), b.GetHashCode());
    }

    [Fact]
    public void Equality_DiffersWhen_LogicHashDiffers()
    {
        var a = new EntryDescriptor(
            "f", "f.trulic", 1, 1, "M.f",
            EntryKind.Verify, VcTier.Instant, 0x1UL);
        var b = a with { LogicHash = 0x2UL };

        Assert.NotEqual(a, b);
    }

    [Fact]
    public void Equality_DiffersWhen_TierDiffers()
    {
        var a = new EntryDescriptor(
            "f", "f.trulic", 1, 1, "M.f",
            EntryKind.Forall, VcTier.Fast, 0x1UL);
        var b = a with { Tier = VcTier.Background };

        Assert.NotEqual(a, b);
    }
}
