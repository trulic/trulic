using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Analysis;

public static class Rounding
{
    public static bool IsWholeNumberBase(string? baseType) =>
        baseType is "Integer";

    public static Trulic.Runtime.Rational? IncrementOf(RoundedExpr rounded) =>
        rounded.Increment is LiteralExpr literal ? Trulic.Runtime.Rational.ParseExact(literal.RawValue) : null;

    public static bool YieldsWholeNumber(RoundedExpr rounded, bool wholeOperand) =>
        rounded.Increment is null
            ? rounded.DecimalPlaces == 0
            : wholeOperand && IncrementOf(rounded) is { } increment && increment.Denominator.IsOne;

    public static bool? ResultIsWhole(RoundedExpr rounded, Func<AstNode, string?> baseOf)
    {
        if (rounded.Increment is null)
            return rounded.DecimalPlaces == 0;
        if (!YieldsWholeNumber(rounded, wholeOperand: true))
            return false;
        return IsWholeNumber(rounded.Operand, baseOf);
    }

    public static bool? IsWholeNumber(AstNode node, Func<AstNode, string?> baseOf) => node switch
    {
        ExprStatement statement => IsWholeNumber(statement.Expression, baseOf),
        IfExpr or MatchExpr or TableExpr or Block => Binding.ResultFlow.Leaves(node)
            .Select(leaf => IsWholeNumber(leaf, baseOf))
            .Aggregate((bool?)true, Both),
        LiteralExpr { Kind: LiteralKind.Integer } => true,
        LiteralExpr { Kind: LiteralKind.Decimal } => false,
        BinaryExpr { Operator: "/" } => false,
        BinaryExpr { Operator: "+" or "-" or "*" } binary =>
            Both(IsWholeNumber(binary.Left, baseOf), IsWholeNumber(binary.Right, baseOf)),
        UnaryExpr { Operator: "-" } negation => IsWholeNumber(negation.Operand, baseOf),
        RoundedExpr rounded => ResultIsWhole(rounded, baseOf),
        _ => baseOf(node) is { } baseType ? IsWholeNumberBase(baseType) : null,
    };

    private static bool? Both(bool? left, bool? right) =>
        left == false || right == false ? false
        : left is null || right is null ? null
        : true;

    public static string Suffix(RoundedExpr rounded) =>
        rounded.Increment is LiteralExpr literal
            ? $"rounded {rounded.RoundingMode} by {literal.RawValue}"
            : $"rounded {rounded.RoundingMode} to {rounded.DecimalPlaces}";
}
