using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;

namespace Trulic.Compiler.Analysis.Binding;

/// <summary>
/// Whether a call on a Color Color value (<c>Bytes: Bytes</c>) has two
/// readings (#1088). The static reading is a member of the type the head
/// spells: a built-in constructor or value, or a variant of the value's own
/// union. The function reading is a function the bare member name calls whose
/// first parameter takes the value. <c>TRULIC2130</c> refuses a call with
/// both; the UFCS rewrite and <see cref="BuiltInHeadedQualifiedNames"/> read
/// the same answer, so neither picks a winner. A member name that two imports
/// declare with different signatures gives no function reading
/// (<see cref="ModuleAnalysis.CallParameterSlots"/> declines it), so this
/// owner is silent there and TRULIC2082 refuses the program.
/// </summary>
internal static class ColorColorCalls
{
    internal enum StaticMember
    {
        None,
        Constructor,
        Value,
        Variant,
    }

    /// <summary>The static reading of <c>head.member</c> written on a value of
    /// <paramref name="headType"/>, or <see cref="StaticMember.None"/> when the
    /// value is not Color Color or its type carries no such member.</summary>
    internal static StaticMember StaticReading(
        string head, string member, TypeRef? headType, ModuleAnalysis analysis)
    {
        if (ValueHeadedQualifiedNames.IsColorColorVariant([head, member], headType, analysis))
            return StaticMember.Variant;
        if (headType?.Name != head) return StaticMember.None;
        if (ExpressionEmitter.IntrinsicValueDenotes(head, member) is not null
            || BuiltInConstructors.Named(head, member) is { IsValue: true })
            return StaticMember.Value;
        return ExpressionEmitter.IntrinsicConstructorNames.Contains((head, member))
            ? StaticMember.Constructor
            : StaticMember.None;
    }

    /// <summary>Whether the bare call <c>member(value, …)</c> names a function
    /// that takes a receiver (<see cref="ModuleAnalysis.TakesAReceiver"/>; an
    /// <c>extern</c> does not) and whose first parameter takes a value of
    /// <paramref name="headType"/>, at any argument count.</summary>
    internal static bool FunctionReading(string member, TypeRef headType, ModuleAnalysis analysis) =>
        !IntrinsicMemberCalls.IsReserved(member)
        && analysis.TakesAReceiver(member)
        && analysis.CallParameterSlots(new IdentifierExpr(member, headType.Location)) is [{ } first, ..]
        && analysis.BindType(first.Type) is { } slot
        && analysis.BindType(headType) is { } value
        && ModuleAnalysis.SameType(slot, value);

    /// <summary>The static reading of a CALL whose target is
    /// <paramref name="target"/>, when a function reading answers it too;
    /// otherwise <see cref="StaticMember.None"/>.</summary>
    internal static StaticMember TwoReadings(
        QualifiedIdentifierExpr target, TypeRef? headType, ModuleAnalysis analysis)
    {
        if (target.Parts.Count != 2 || headType is null) return StaticMember.None;
        var reading = StaticReading(target.Parts[0], target.Parts[1], headType, analysis);
        return reading != StaticMember.None && FunctionReading(target.Parts[1], headType, analysis)
            ? reading
            : StaticMember.None;
    }
}
