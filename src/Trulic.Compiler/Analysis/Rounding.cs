using System;
using System.Linq;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Analysis;

public static class Rounding
{
    public static bool IsWholeNumberBase(string? baseType) =>
        baseType is "Integer";

    public static Trulic.Runtime.Rational? IncrementOf(RoundedExpressionSyntax rounded) =>
        rounded.Increment is LiteralExpressionSyntax { RawValue: { } raw }
            ? Trulic.Runtime.Rational.ParseExact(raw)
            : null;

    public static bool YieldsWholeNumber(RoundedExpressionSyntax rounded, bool wholeOperand) =>
        rounded.Increment is null
            ? rounded.DecimalPlaces == 0
            : wholeOperand && IncrementOf(rounded) is { } increment && increment.Denominator.IsOne;

    public static bool? ResultIsWhole(RoundedExpressionSyntax rounded, Func<SyntaxView, string?> baseOf)
    {
        if (rounded.Increment is null)
            return rounded.DecimalPlaces == 0;
        if (!YieldsWholeNumber(rounded, wholeOperand: true))
            return false;
        return rounded.Operand is { } operand ? IsWholeNumber(operand, baseOf) : null;
    }

    public static bool? IsWholeNumber(SyntaxView node, Func<SyntaxView, string?> baseOf) => node switch
    {
        ParenthesizedExpressionSyntax { Expression: { } inner } => IsWholeNumber(inner, baseOf),
        ExpressionStatementSyntax { Expression: { } expr } => IsWholeNumber(expr, baseOf),
        ConditionalExpressionSyntax or MatchExpressionSyntax or TableExpressionSyntax or BlockSyntax =>
            Binding.ResultFlow.Leaves(node)
                .Select(leaf => IsWholeNumber(leaf, baseOf))
                .Aggregate((bool?)true, Both),
        LiteralExpressionSyntax { LiteralKind: LiteralKind.Integer } => true,
        LiteralExpressionSyntax { LiteralKind: LiteralKind.Decimal } => false,
        BinaryExpressionSyntax { Operator: "/" } => false,
        BinaryExpressionSyntax { Operator: "+" or "-" or "*", Left: { } left, Right: { } right } =>
            Both(IsWholeNumber(left, baseOf), IsWholeNumber(right, baseOf)),
        UnaryExpressionSyntax { Operator: "-", Operand: { } operand } => IsWholeNumber(operand, baseOf),
        RoundedExpressionSyntax rounded => ResultIsWhole(rounded, baseOf),
        _ => baseOf(node) is { } baseType ? IsWholeNumberBase(baseType) : null,
    };

    private static bool? Both(bool? left, bool? right) =>
        left == false || right == false ? false
        : left is null || right is null ? null
        : true;

    public static string Suffix(RoundedExpressionSyntax rounded) =>
        rounded.Increment is LiteralExpressionSyntax { RawValue: { } raw }
            ? $"rounded {rounded.RoundingMode} by {raw}"
            : $"rounded {rounded.RoundingMode} to {rounded.DecimalPlaces}";
}
