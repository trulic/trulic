using System;
using System.Collections.Generic;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Lowering;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Compiler.Syntax.Views;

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
        var access = SyntheticMemberAccess(head, member);
        var written = new Dictionary<string, WrittenType>(StringComparer.Ordinal);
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
        && analysis.CallParameterTypes(SyntheticName(member)) is [{ } first, ..]
        && first.Bind(analysis) is { } slot
        && headType.Bind(analysis) is { } value
        && ModuleAnalysis.SameType(slot, value);

    internal static StaticMember TwoReadings(
        QualifiedNameExpressionSyntax target, ScopeType? headType, ModuleAnalysis analysis)
    {
        if (target.Parts.Count != 2 || headType is null) return StaticMember.None;
        var reading = StaticReading(target.Parts[0], target.Parts[1], headType, analysis);
        return reading != StaticMember.None && FunctionReading(target.Parts[1], headType, analysis)
            ? reading
            : StaticMember.None;
    }

    private static GreenToken IdentToken(string name) =>
        new(name.Length > 0 && char.IsUpper(name[0]) ? TokenKind.TypeIdentifier : TokenKind.Identifier, name, name, null, null);

    private static NameExpressionSyntax SyntheticName(string name)
    {
        var green = new GreenNode(SyntaxKind.NameExpression, [IdentToken(name)]);
        var tree = new SyntaxTree(name, green, []);
        return (NameExpressionSyntax)SyntaxView.Of(tree.Root)!;
    }

    private static MemberAccessExpressionSyntax SyntheticMemberAccess(string head, string member)
    {
        var obj = new GreenNode(SyntaxKind.NameExpression, [IdentToken(head)]);
        var dot = new GreenToken(TokenKind.Dot, ".", ".", null, null);
        var green = new GreenNode(SyntaxKind.MemberAccessExpression, [obj, dot, IdentToken(member)]);
        var tree = new SyntaxTree(head + "." + member, green, []);
        return (MemberAccessExpressionSyntax)SyntaxView.Of(tree.Root)!;
    }
}
