using System.Collections.Generic;
using Xunit;

namespace Trulic.Verification.Tests;

public class VerificationResultTests
{
    [Fact]
    public void Equals_ReturnsTrue_WhenTraceHashesAreSequenceEqual_InDifferentInstances()
    {
        // The whole point of the override: two results carrying identical
        // trace-hash sequences in separate list instances must compare equal.
        // The compiler-generated record equality would fall back to reference
        // equality on the lists and incorrectly report inequality.
        var a = new VerificationResult(
            "F.entry", "F.trulic", 10, 1,
            VerificationState.Verified,
            TraceHashes: new ulong[] { 1, 2, 3 });
        var b = new VerificationResult(
            "F.entry", "F.trulic", 10, 1,
            VerificationState.Verified,
            TraceHashes: new ulong[] { 1, 2, 3 });

        Assert.Equal(a, b);
        Assert.Equal(a.GetHashCode(), b.GetHashCode());
    }

    [Fact]
    public void Equals_ReturnsFalse_WhenTraceHashesDiffer()
    {
        var a = new VerificationResult(
            "F.entry", "F.trulic", 10, 1,
            VerificationState.Verified,
            TraceHashes: new ulong[] { 1, 2, 3 });
        var b = new VerificationResult(
            "F.entry", "F.trulic", 10, 1,
            VerificationState.Verified,
            TraceHashes: new ulong[] { 1, 2, 4 });

        Assert.NotEqual(a, b);
    }

    [Fact]
    public void Equals_HandlesNullTraceHashes_OnBothSides()
    {
        var a = new VerificationResult(
            "F.entry", "F.trulic", 10, 1, VerificationState.Verified);
        var b = new VerificationResult(
            "F.entry", "F.trulic", 10, 1, VerificationState.Verified);

        Assert.Equal(a, b);
        Assert.Equal(a.GetHashCode(), b.GetHashCode());
    }

    [Fact]
    public void Equals_ReturnsFalse_WhenOneSideHasTraceHashesAndOtherDoesNot()
    {
        var a = new VerificationResult(
            "F.entry", "F.trulic", 10, 1,
            VerificationState.Verified,
            TraceHashes: new ulong[] { 1 });
        var b = new VerificationResult(
            "F.entry", "F.trulic", 10, 1, VerificationState.Verified);

        Assert.NotEqual(a, b);
    }

    [Fact]
    public void Equals_RespectsOtherProperties()
    {
        var a = new VerificationResult(
            "F.entry", "F.trulic", 10, 1, VerificationState.Verified);
        var stateDiff = a with { State = VerificationState.Failed };

        Assert.NotEqual(a, stateDiff);
    }

    // ADR-0003 §Counter-example payload — module-VC schema extensions
    // must follow the same element-wise-equality discipline TraceHashes
    // established. If we miss the override, #207's cache deduplication
    // breaks silently the first time two VCs produce identical
    // ConsumedSymbols sets in different list instances.

    [Fact]
    public void Equals_IsTrue_WhenConsumedSymbolsAreSequenceEqual_InDifferentInstances()
    {
        var refsA = new[] { new ConsumedRef("Money.Add", 0xdeadbeefUL) };
        var refsB = new[] { new ConsumedRef("Money.Add", 0xdeadbeefUL) };
        var a = new VerificationResult(
            "vc.check.Money", "Money.trulic", 5, 1,
            VerificationState.Verified,
            Claim: ModuleVcClaim.CheckSatisfiability,
            ConsumedSymbols: refsA);
        var b = new VerificationResult(
            "vc.check.Money", "Money.trulic", 5, 1,
            VerificationState.Verified,
            Claim: ModuleVcClaim.CheckSatisfiability,
            ConsumedSymbols: refsB);

        Assert.Equal(a, b);
        Assert.Equal(a.GetHashCode(), b.GetHashCode());
    }

    [Fact]
    public void Equals_IsFalse_WhenConsumedSymbolsDiffer()
    {
        var a = new VerificationResult(
            "vc.check.Money", "Money.trulic", 5, 1,
            VerificationState.Verified,
            ConsumedSymbols: new[] { new ConsumedRef("Money.Add", 0xdeadbeefUL) });
        var b = new VerificationResult(
            "vc.check.Money", "Money.trulic", 5, 1,
            VerificationState.Verified,
            ConsumedSymbols: new[] { new ConsumedRef("Money.Add", 0xcafef00dUL) });

        Assert.NotEqual(a, b);
    }

    [Fact]
    public void Equals_IsFalse_WhenConsumedProofsDiffer()
    {
        var a = new VerificationResult(
            "vc.invariant.Account", "Account.trulic", 10, 1,
            VerificationState.Verified,
            ConsumedProofs: new[] { new ConsumedRef("Account.NonNegative", 1UL) });
        var b = new VerificationResult(
            "vc.invariant.Account", "Account.trulic", 10, 1,
            VerificationState.Verified,
            ConsumedProofs: new[] { new ConsumedRef("Account.NonNegative", 2UL) });

        Assert.NotEqual(a, b);
    }

    [Fact]
    public void Equals_IsTrue_WhenWitnessesAreStructurallyEqual()
    {
        var w1 = new WitnessModel(
            WitnessKind.Shape,
            Fields: new Dictionary<string, WitnessModel>
            {
                ["amount"] = new WitnessModel(WitnessKind.Primitive, PrimitiveValue: "-1"),
            });
        var w2 = new WitnessModel(
            WitnessKind.Shape,
            Fields: new Dictionary<string, WitnessModel>
            {
                ["amount"] = new WitnessModel(WitnessKind.Primitive, PrimitiveValue: "-1"),
            });
        var a = new VerificationResult(
            "vc.invariant.Account", "Account.trulic", 10, 1,
            VerificationState.Failed,
            Reason: VerificationFailureReason.InvariantViolated,
            Witness: w1);
        var b = a with { Witness = w2 };

        Assert.Equal(a, b);
        Assert.Equal(a.GetHashCode(), b.GetHashCode());
    }

    [Fact]
    public void Equals_IsFalse_WhenClaimFamilyDiffers()
    {
        var a = new VerificationResult(
            "vc.check.Money", "Money.trulic", 5, 1,
            VerificationState.Verified,
            Claim: ModuleVcClaim.CheckSatisfiability);
        var b = a with { Claim = ModuleVcClaim.RejectionCompleteness };

        Assert.NotEqual(a, b);
    }

    [Fact]
    public void Witness_Equality_HandlesElements()
    {
        var w1 = new WitnessModel(
            WitnessKind.List,
            Elements: new[]
            {
                new WitnessModel(WitnessKind.Primitive, PrimitiveValue: "1"),
                new WitnessModel(WitnessKind.Primitive, PrimitiveValue: "2"),
            });
        var w2 = new WitnessModel(
            WitnessKind.List,
            Elements: new[]
            {
                new WitnessModel(WitnessKind.Primitive, PrimitiveValue: "1"),
                new WitnessModel(WitnessKind.Primitive, PrimitiveValue: "2"),
            });
        Assert.Equal(w1, w2);
        Assert.Equal(w1.GetHashCode(), w2.GetHashCode());

        var different = new WitnessModel(
            WitnessKind.List,
            Elements: new[]
            {
                new WitnessModel(WitnessKind.Primitive, PrimitiveValue: "1"),
                new WitnessModel(WitnessKind.Primitive, PrimitiveValue: "3"),
            });
        Assert.NotEqual(w1, different);
    }

    [Fact]
    public void Equals_IsTrue_WhenConsumedSymbolsAreInDifferentOrder()
    {
        // Multi-set semantics per ADR-0003 §Counter-example payload:
        // ConsumedSymbols is the cache-key contribution from discharge
        // dependencies. The order the encoder happened to assert symbols
        // in must not affect cache equality.
        var a = new VerificationResult(
            "vc.invariant.Account", "Account.trulic", 10, 1,
            VerificationState.Verified,
            ConsumedSymbols: new[]
            {
                new ConsumedRef("Account.Balance", 1UL),
                new ConsumedRef("Account.Status", 2UL),
            });
        var b = new VerificationResult(
            "vc.invariant.Account", "Account.trulic", 10, 1,
            VerificationState.Verified,
            ConsumedSymbols: new[]
            {
                new ConsumedRef("Account.Status", 2UL),
                new ConsumedRef("Account.Balance", 1UL),
            });

        Assert.Equal(a, b);
        Assert.Equal(a.GetHashCode(), b.GetHashCode());
    }

    [Fact]
    public void Equals_IsFalse_WhenConsumedSymbolsBagDiffers()
    {
        // Multi-set equality still distinguishes {x} from {x, x}.
        var a = new VerificationResult(
            "vc", "f.trulic", 1, 1, VerificationState.Verified,
            ConsumedSymbols: new[] { new ConsumedRef("X", 1UL) });
        var b = new VerificationResult(
            "vc", "f.trulic", 1, 1, VerificationState.Verified,
            ConsumedSymbols: new[]
            {
                new ConsumedRef("X", 1UL),
                new ConsumedRef("X", 1UL),
            });
        Assert.NotEqual(a, b);
    }

    [Fact]
    public void Witness_GetHashCode_IsIndependentOfFieldInsertionOrder()
    {
        // FieldsEqual compares dictionaries by key lookup, so two witnesses
        // with the same key/value pairs inserted in different orders must
        // hash equal. Without an order-independent fold, the equality/hash
        // contract breaks and #207's cache deduplication of identical
        // witnesses degrades to collision-rate dedup.
        var fields1 = new Dictionary<string, WitnessModel>
        {
            ["balance"] = new(WitnessKind.Primitive, PrimitiveValue: "-1"),
            ["status"] = new(WitnessKind.Primitive, PrimitiveValue: "active"),
        };
        var fields2 = new Dictionary<string, WitnessModel>
        {
            ["status"] = new(WitnessKind.Primitive, PrimitiveValue: "active"),
            ["balance"] = new(WitnessKind.Primitive, PrimitiveValue: "-1"),
        };
        var w1 = new WitnessModel(WitnessKind.Shape, Fields: fields1);
        var w2 = new WitnessModel(WitnessKind.Shape, Fields: fields2);

        Assert.Equal(w1, w2);
        Assert.Equal(w1.GetHashCode(), w2.GetHashCode());
    }

    [Fact]
    public void Witness_Equality_NullVsNonNull()
    {
        var w1 = new WitnessModel(WitnessKind.Primitive, PrimitiveValue: "x");
        Assert.False(w1.Equals(null));
        var w2 = new WitnessModel(
            WitnessKind.Primitive,
            PrimitiveValue: "x",
            Elements: System.Array.Empty<WitnessModel>());
        Assert.NotEqual(w1, w2);
    }

    [Fact]
    public void GetHashCode_FoldsConsumedProofs()
    {
        // Exercises the GetHashCode loop over ConsumedProofs (separate
        // branch from the ConsumedSymbols loop above it). Without this
        // test the loop body is reached only on inequality, which short-
        // circuits before GetHashCode is touched.
        var a = new VerificationResult(
            "vc", "f.trulic", 1, 1, VerificationState.Verified,
            ConsumedProofs: new[]
            {
                new ConsumedRef("Account.NonNeg", 1UL),
                new ConsumedRef("Account.Closed", 2UL),
            });
        var b = a with { };
        Assert.Equal(a.GetHashCode(), b.GetHashCode());
        Assert.Equal(a, b);
    }

    [Fact]
    public void Witness_Equality_VariantWithFieldsDiffers()
    {
        var w1 = new WitnessModel(WitnessKind.Variant, VariantName: "Ok",
            Fields: new Dictionary<string, WitnessModel> { ["v"] = new(WitnessKind.Primitive, PrimitiveValue: "1") });
        var w2 = new WitnessModel(WitnessKind.Variant, VariantName: "Ok",
            Fields: new Dictionary<string, WitnessModel> { ["v"] = new(WitnessKind.Primitive, PrimitiveValue: "2") });
        Assert.NotEqual(w1, w2);

        // Different field keys (same count) — should not be equal.
        var w3 = new WitnessModel(WitnessKind.Variant, VariantName: "Ok",
            Fields: new Dictionary<string, WitnessModel> { ["w"] = new(WitnessKind.Primitive, PrimitiveValue: "1") });
        Assert.NotEqual(w1, w3);
    }
}
