using Trulic.Compiler.Ast;
using Trulic.Compiler.Lowering;
using Trulic.Compiler.Hir;

namespace Trulic.Compiler.Analysis.Binding;

internal static class ColorColorCalls
{
    internal enum StaticMember
    {
        None,
        Constructor,
        Value,
        Variant,
    }

    internal static StaticMember StaticReading(
        string head, string member, ScopeType? headType, ModuleAnalysis analysis)
    {
        if (ValueHeadedQualifiedNames.IsColorColorVariant([head, member], headType, analysis))
            return StaticMember.Variant;
        if (headType?.Head != head) return StaticMember.None;
        if (IntrinsicConstructorTable.BuiltInValueDenotes(head, member) is not null)
            return StaticMember.Value;
        return IntrinsicConstructorTable.IntrinsicConstructorNames.Contains((head, member))
            ? StaticMember.Constructor
            : StaticMember.None;
    }

    internal static bool WrapperMember(string head, string member, ScopeType headType, ModuleAnalysis analysis)
    {
        if (headType.Bind(analysis) is not { } bound) return false;
        var access = new MemberAccessExpr(new IdentifierExpr(head, headType.Location), member, headType.Location);
        var written = new Dictionary<string, TypeRef>(StringComparer.Ordinal);
        if (headType is ScopeType.Written { Type: var type }) written[head] = type;
        return HirReader.After.Read(
            access,
            new Dictionary<string, string>(StringComparer.Ordinal) { [head] = headType.Head },
            written,
            new Dictionary<string, BoundType>(StringComparer.Ordinal) { [head] = bound },
            analysis) is not null;
    }

    internal static bool VariantAndWrapperMember(
        IReadOnlyList<string> parts, ScopeType? headType, ModuleAnalysis analysis) =>
        parts.Count == 2
        && ValueHeadedQualifiedNames.WrapsItsUnion(parts, headType, analysis)
            == ValueHeadedQualifiedNames.Wrapping.Wrapper
        && WrapperMember(parts[0], parts[1], headType!, analysis);

    internal static bool FunctionReading(string member, ScopeType headType, ModuleAnalysis analysis) =>
        !IntrinsicMemberCalls.IsReserved(member)
        && analysis.TakesAReceiver(member)
        && analysis.CallParameterTypes(new IdentifierExpr(member, headType.Location)) is [{ } first, ..]
        && first.Bind(analysis) is { } slot
        && headType.Bind(analysis) is { } value
        && ModuleAnalysis.SameType(slot, value);

    internal static StaticMember TwoReadings(
        QualifiedIdentifierExpr target, ScopeType? headType, ModuleAnalysis analysis)
    {
        if (target.Parts.Count != 2 || headType is null) return StaticMember.None;
        var reading = StaticReading(target.Parts[0], target.Parts[1], headType, analysis);
        return reading != StaticMember.None && FunctionReading(target.Parts[1], headType, analysis)
            ? reading
            : StaticMember.None;
    }
}
