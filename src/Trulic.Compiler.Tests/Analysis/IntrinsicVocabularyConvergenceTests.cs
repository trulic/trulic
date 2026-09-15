using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// The intrinsic vocabulary has two owners — <see cref="IntrinsicMemberCalls"/>
/// in Analysis, which decides what the UFCS rewriter reserves and what the
/// unknown-member diagnostic accepts, and <c>ExpressionEmitter</c>'s dispatch
/// tables, which decide what actually lowers. #728 found them disagreeing:
/// <c>length</c> lowered but was not reserved, so the CALL spelling
/// <c>xs.length()</c> was refused by the analyzer while the emitter carried a
/// branch to lower it.
/// <para>
/// The two sides are read from different subjects — one from Analysis's set,
/// one from the emitter's own tables — so neither can drift without the other
/// noticing. A correspondence test whose sides share an accessor asserts a
/// tautology.
/// </para>
/// </summary>
public class IntrinsicVocabularyConvergenceTests
{
    [Fact]
    public void EveryLoweredIntrinsic_IsReservedByAnalysis()
    {
        var lowered = ExpressionEmitter.LoweredMethodNames.ToHashSet(StringComparer.Ordinal);
        var reserved = IntrinsicMemberCalls.All.ToHashSet(StringComparer.Ordinal);

        var loweredNotReserved = lowered.Except(reserved).OrderBy(n => n, StringComparer.Ordinal).ToList();
        var reservedNotLowered = reserved.Except(lowered).OrderBy(n => n, StringComparer.Ordinal).ToList();

        Assert.True(
            loweredNotReserved.Count == 0 && reservedNotLowered.Count == 0,
            "The intrinsic vocabulary disagrees across its two owners (#728).\n"
            + $"  lowered by ExpressionEmitter, not reserved by IntrinsicMemberCalls: "
            + $"{string.Join(", ", loweredNotReserved)}\n"
            + "    — the UFCS rewriter does not reserve the name, and the "
            + "unknown-member-call diagnostic refuses the call spelling on a program "
            + "the emitter can lower.\n"
            + $"  reserved by IntrinsicMemberCalls, not lowered by ExpressionEmitter: "
            + $"{string.Join(", ", reservedNotLowered)}\n"
            + "    — the rewriter refuses to lower a user function of that name, and "
            + "codegen emits raw member-access C# that does not compile.");
    }

    [Fact]
    public void EveryEmittedCollectionCallbackOrResult_HasOneTypedContract()
    {
        var emitted = ExpressionEmitter.CollectionContractMethodNames
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToList();
        var contracted = IntrinsicMemberCalls.All
            .Where(name => IntrinsicCallSignatures.CollectionOperation(name) is not null)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToList();

        Assert.Equal(emitted, contracted);
    }

    [Fact]
    public void A_NewMaterializedLowering_CannotOptOutOfTheTypedContractPopulation()
    {
        var lowering = new ExpressionEmitter.MemberLowering(
            ".scan",
            ".Scan",
            ExpressionEmitter.MemberLoweringRoute.Materialized,
            ExpressionEmitter.MemberContractOwner.Other);

        Assert.Equal(
            ["scan"],
            ExpressionEmitter.CollectionContractMethodNamesFor([lowering]));
    }

    /// <summary>
    /// The same crossing one question deeper (#810). Reserving a name and
    /// lowering it agree above; what the RECEIVER-typed table admits must agree
    /// with them too, or the language reserves a member no receiver has, or a
    /// receiver is given a member the emitter cannot lower.
    /// <para>
    /// The emitter's dispatch keys on the member name over the emitted TEXT and
    /// carries no receiver types, so this is the whole of the cross it can
    /// derive: the pair set it lowers is every receiver against these names.
    /// The receiver axis has emit → Roslyn for an oracle, and
    /// <c>IntrinsicReceiverGridTests</c> crosses it there.
    /// </para>
    /// </summary>
    [Fact]
    public void EveryLoweredIntrinsic_IsCarriedBySomeReceiver()
    {
        var lowered = ExpressionEmitter.LoweredMethodNames.ToHashSet(StringComparer.Ordinal);
        var admitted = IntrinsicReceivers.AdmittedMembers.ToHashSet(StringComparer.Ordinal);

        var loweredNotCarried = lowered.Except(admitted).OrderBy(n => n, StringComparer.Ordinal).ToList();
        var carriedNotLowered = admitted.Except(lowered).OrderBy(n => n, StringComparer.Ordinal).ToList();

        Assert.True(
            loweredNotCarried.Count == 0 && carriedNotLowered.Count == 0,
            "The intrinsic vocabulary disagrees with its receiver table (#810).\n"
            + $"  lowered by ExpressionEmitter, carried by no receiver: "
            + $"{string.Join(", ", loweredNotCarried)}\n"
            + "    — the emitter lowers a name TRULIC2122 refuses on every "
            + "receiver, so the lowering is unreachable.\n"
            + $"  carried by a receiver, not lowered by ExpressionEmitter: "
            + $"{string.Join(", ", carriedNotLowered)}\n"
            + "    — the table admits a member codegen has no rule for, and the "
            + "emitted C# names a host member that does not exist.");
    }

    /// <summary>
    /// <see cref="IntrinsicMemberCalls.IsReserved"/> exists to stop the UFCS
    /// rewriter lowering a user function that shares an intrinsic's name. The
    /// grammar makes that collision unreachable: a function name is a
    /// <c>TypeIdentifier</c> (it starts with an uppercase letter) and every
    /// intrinsic name is lowercase, so no module can declare one.
    /// <para>
    /// This is why adding a name to the reserved set cannot break a legal
    /// program — the set can only ever gain names no program could have used.
    /// If function names ever admit a lowercase spelling, this test fails and
    /// that reasoning must be re-taken.
    /// </para>
    /// </summary>
    [Theory]
    [MemberData(nameof(IntrinsicNames))]
    public void NoIntrinsicName_CanNameAUserFunction(string name)
    {
        var source = $"module Probe\n\npure {name}(x: Integer): Integer\n{{\n  return x;\n}}\n";

        var failure = Assert.Throws<ParseException>(() => TrulicParser.Parse(source));

        Assert.Contains("to name the function", failure.Message, StringComparison.Ordinal);
    }

    public static TheoryData<string> IntrinsicNames()
    {
        var data = new TheoryData<string>();
        foreach (var name in IntrinsicMemberCalls.All.OrderBy(n => n, StringComparer.Ordinal))
            data.Add(name);
        return data;
    }
}
