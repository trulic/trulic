using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Hir;

namespace Trulic.Compiler.Analysis;

internal static class OptionOrdering
{
    public sealed record Judgement(BoundType? Shared, string Left, string Right, string? Reason);

    public static BoundType? SharedType(
        AstNode left, AstNode right, Func<AstNode, BoundType?> typeOf, ModuleAnalysis analysis) =>
        Judge(left, right, typeOf, analysis) is { Reason: null, Shared: { } shared } ? shared : null;

    public static Judgement? Judge(
        AstNode left, AstNode right, Func<AstNode, BoundType?> typeOf, ModuleAnalysis analysis)
    {
        var leftType = typeOf(left);
        var rightType = typeOf(right);
        var leftConstant = leftType is null && IsOptionConstant(left);
        var rightConstant = rightType is null && IsOptionConstant(right);
        if (!leftConstant && !rightConstant && !IsOption(leftType, analysis) && !IsOption(rightType, analysis))
            return null;

        if (leftConstant && rightConstant)
        {
            leftType = ConstantType(left, typeOf, analysis);
            rightType = ConstantType(right, typeOf, analysis);
            if (leftType is null && rightType is null)
                return Refuse("neither operand has a payload type");
            leftConstant = leftType is null;
            rightConstant = rightType is null;
        }

        if (leftConstant || rightConstant)
        {
            var typed = leftConstant ? rightType : leftType;
            var constant = leftConstant ? left : right;
            if (typed is null)
                return Refuse("neither operand has a payload type");
            if (!IsOption(typed, analysis))
                return Refuse("an `Option` orders only against an `Option`");
            if (!ConstantFits(constant, typed, typeOf, analysis))
                return Refuse($"`{Syntax.TrulicExpressionFormatter.Format(constant)}` does not fit "
                              + $"`{typed.Type.Format()}`");
            leftType ??= typed;
            rightType ??= typed;
        }

        if (leftType is null || rightType is null)
            return null;
        var reason = Refusal(leftType, rightType, analysis);
        return new Judgement(reason is null ? leftType : null, Spell(left, leftType), Spell(right, rightType), reason);

        Judgement Refuse(string why) =>
            new(null, Spell(left, leftType), Spell(right, rightType), why);
    }

    public static bool IsOption(BoundType? type, ModuleAnalysis analysis) =>
        type is not null && Payload(type, analysis) is not null;

    private static string Spell(AstNode node, BoundType? type) =>
        type is not null && !IsOptionConstant(node)
            ? MapEntry.Spell(type)
            : $"`{Syntax.TrulicExpressionFormatter.Format(node)}`";

    private static string? Refusal(BoundType left, BoundType right, ModuleAnalysis analysis)
    {
        var leftPayload = Payload(left, analysis);
        var rightPayload = Payload(right, analysis);
        if (leftPayload is null || rightPayload is null)
            return "an `Option` orders only against an `Option`";
        if (!ModuleAnalysis.SameType(leftPayload, rightPayload))
            return "the payload types differ";
        if (Payload(leftPayload, analysis) is not null)
            return Refusal(leftPayload, rightPayload, analysis);
        return HirReader.Orders(leftPayload, analysis)
            ? null
            : $"{MapEntry.Spell(leftPayload)} has no order";
    }

    private static bool ConstantFits(
        AstNode node, BoundType option, Func<AstNode, BoundType?> typeOf, ModuleAnalysis analysis)
    {
        if (node is NoneExpr) return true;
        if (node is not SomeExpr some || Payload(option, analysis) is not { } payload) return false;
        if (some.Value is SomeExpr or NoneExpr)
            return IsOption(payload, analysis) && ConstantFits(some.Value, payload, typeOf, analysis);
        if (!NumericNarrowingAnalyzer.IsConstant(some.Value))
            return typeOf(some.Value) is { } valueType && ModuleAnalysis.SameType(valueType, payload);
        return analysis.ResolveBaseType(payload)?.Base is
               {
                   Identity: BoundTypeIdentity.BuiltIn { Name: var name },
                   TypeArguments.Count: 0,
               }
               && NumericNarrowingAnalyzer.ConstantSpellsSlot(some.Value, name);
    }

    private static BoundType? Payload(BoundType type, ModuleAnalysis analysis) =>
        analysis.ResolveBaseType(type)?.Base is
        {
            Identity: BoundTypeIdentity.BuiltIn { Name: "Option" },
            TypeArguments: [var payload],
        }
            ? payload
            : null;

    private static bool IsOptionConstant(AstNode node) => node is SomeExpr or NoneExpr;

    private static BoundType? ConstantType(
        AstNode node, Func<AstNode, BoundType?> typeOf, ModuleAnalysis analysis)
    {
        if (node is not SomeExpr some)
            return null;
        var payload = some.Value is SomeExpr or NoneExpr
            ? ConstantType(some.Value, typeOf, analysis)
            : typeOf(some.Value);
        return payload is null ? null : analysis.BuiltInType("Option", [payload], some.Location);
    }
}
