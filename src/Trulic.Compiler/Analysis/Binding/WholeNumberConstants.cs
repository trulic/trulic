using System;
using System.Globalization;
using System.Linq;
using System.Numerics;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Analysis.Binding;

internal static class WholeNumberConstants
{
    internal static bool TryLiteral(SyntaxView node, out BigInteger value)
    {
        value = default;
        switch (node)
        {
            case ExpressionStatementSyntax { Expression: { } expr }:
                return TryLiteral(expr, out value);
            case ParenthesizedExpressionSyntax { Expression: { } expr }:
                return TryLiteral(expr, out value);
            case ParenthesizedPatternSyntax { Pattern: { } pattern }:
                return TryLiteral(pattern, out value);
            case UnaryExpressionSyntax { Operator: "-", Operand: LiteralExpressionSyntax lit }:
                if (!TryLiteral(lit, out var magnitude))
                    return false;
                value = -magnitude;
                return true;
            case UnaryPatternSyntax { FoldedSignedLiteral: { } folded }:
                return TryParseLiteral(folded.Kind, folded.RawValue, out value);
            case UnaryPatternSyntax { Operator: "-", Operand: LiteralPatternSyntax lit }:
                if (!TryLiteral(lit, out var patMagnitude))
                    return false;
                value = -patMagnitude;
                return true;
            case LiteralExpressionSyntax { LiteralKind: var kind, RawValue: { } raw }:
                return TryParseLiteral(kind, raw, out value);
            case LiteralPatternSyntax { LiteralKind: var kind, RawValue: { } raw }:
                return TryParseLiteral(kind, raw, out value);
            default:
                return false;
        }
    }

    private static bool TryParseLiteral(LiteralKind kind, string raw, out BigInteger value)
    {
        value = default;
        if (kind == LiteralKind.HexByte)
        {
            var hexMagnitude = raw.TrimStart('+', '-');
            if (hexMagnitude.Length < 3 || !hexMagnitude.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
                || !BigInteger.TryParse("0" + hexMagnitude.Substring(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out value))
                return false;
            if (raw.StartsWith("-", StringComparison.Ordinal)) value = -value;
            return true;
        }
        return kind == LiteralKind.Integer
            && BigInteger.TryParse(raw, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out value);
    }

    public static BigInteger? Fold(SyntaxView node) => TryLiteral(node, out var literal) ? literal : node switch
    {
        ExpressionStatementSyntax { Expression: { } expr } => Fold(expr),
        ParenthesizedExpressionSyntax { Expression: { } expr } => Fold(expr),
        ParenthesizedPatternSyntax { Pattern: { } pattern } => Fold(pattern),
        UnaryExpressionSyntax { Operator: "-", Operand: { } negated } => -Fold(negated),
        UnaryPatternSyntax { Operator: "-", Operand: { } negated } => -Fold(negated),
        BinaryExpressionSyntax { Operator: "+" or "-" or "*", Left: { } l, Right: { } r } binary
            when Fold(l) is { } left && Fold(r) is { } right
            => binary.Operator switch
            {
                "+" => left + right,
                "-" => left - right,
                _ => left * right,
            },
        BinaryPatternSyntax { Operator: "+" or "-" or "*", Left: { } l, Right: { } r } binary
            when Fold(l) is { } left && Fold(r) is { } right
            => binary.Operator switch
            {
                "+" => left + right,
                "-" => left - right,
                _ => left * right,
            },
        _ => null,
    };

    public static bool IsArithmetic(SyntaxView node) =>
        Fold(node) is not null
        && Unwrapped(node) is BinaryExpressionSyntax
            or UnaryExpressionSyntax { Operand: not LiteralExpressionSyntax }
            or BinaryPatternSyntax
            or UnaryPatternSyntax { FoldedSignedLiteral: null, Operand: not LiteralPatternSyntax };

    public static bool AllResultsFold(SyntaxView value) =>
        ResultFlow.Leaves(value).All(leaf => Fold(leaf) is not null);

    private static SyntaxView Unwrapped(SyntaxView node) => node switch
    {
        ExpressionStatementSyntax { Expression: { } expr } => Unwrapped(expr),
        ParenthesizedExpressionSyntax { Expression: { } expr } => Unwrapped(expr),
        ParenthesizedPatternSyntax { Pattern: { } pattern } => Unwrapped(pattern),
        _ => node,
    };
}
