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

    /// <summary>
    /// Whether a value of <paramref name="headType"/>, which wraps the union
    /// <paramref name="head"/> names, answers <paramref name="member"/> itself:
    /// <c>Value</c> on an <c>Option</c>, or a field of a generic shape. The
    /// binder types the member access, so this reads what the value reading
    /// would give. Then <c>head.member</c> has two readings (TRULIC2130).
    /// </summary>
    internal static bool WrapperMember(string head, string member, TypeRef headType, ModuleAnalysis analysis)
    {
        if (analysis.BindType(headType) is not { } bound) return false;
        var access = new MemberAccessExpr(new IdentifierExpr(head, headType.Location), member, headType.Location);
        return ExpressionTypes.ResolveBoundType(
            access,
            new Dictionary<string, string>(StringComparer.Ordinal) { [head] = headType.Name },
            new Dictionary<string, TypeRef>(StringComparer.Ordinal) { [head] = headType },
            new Dictionary<string, BoundType>(StringComparer.Ordinal) { [head] = bound },
            analysis) is not null;
    }

    /// <summary>Whether <c>head.member</c> on a value of
    /// <paramref name="headType"/> reads both a variant of the union it wraps
    /// and a member of the value's own type.</summary>
    internal static bool VariantAndWrapperMember(
        IReadOnlyList<string> parts, TypeRef? headType, ModuleAnalysis analysis) =>
        parts.Count == 2
        && ValueHeadedQualifiedNames.WrapsItsUnion(parts, headType, analysis)
            == ValueHeadedQualifiedNames.Wrapping.Wrapper
        && WrapperMember(parts[0], parts[1], headType!, analysis);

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
