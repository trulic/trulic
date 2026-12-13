using System.Globalization;
using System.Numerics;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Analysis.Binding;

internal static class WholeNumberConstants
{
    internal static bool TryLiteral(AstNode node, out BigInteger value)
    {
        value = default;
        if (node is ExprStatement statement)
            return TryLiteral(statement.Expression, out value);
        if (node is UnaryExpr { Operator: "-", Operand: LiteralExpr } negative
            && TryLiteral(negative.Operand, out var magnitude))
        {
            value = -magnitude;
            return true;
        }
        if (node is LiteralExpr { Kind: LiteralKind.HexByte, RawValue: var hex })
        {
            var hexMagnitude = hex.TrimStart('+', '-');
            if (hexMagnitude.Length < 3 || !hexMagnitude.StartsWith("0x", System.StringComparison.OrdinalIgnoreCase)
                || !BigInteger.TryParse("0" + hexMagnitude.Substring(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out value))
                return false;
            if (hex.StartsWith("-", System.StringComparison.Ordinal)) value = -value;
            return true;
        }
        return node switch
        {
            LiteralExpr { Kind: LiteralKind.Integer, RawValue: var raw } =>
                BigInteger.TryParse(raw, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out value),
            _ => false,
        };
    }

    public static BigInteger? Fold(AstNode node) => TryLiteral(node, out var literal) ? literal : node switch
    {
        ExprStatement statement => Fold(statement.Expression),
        UnaryExpr { Operator: "-", Operand: var negated } => -Fold(negated),
        BinaryExpr { Operator: "+" or "-" or "*" } binary
            when Fold(binary.Left) is { } left && Fold(binary.Right) is { } right
            => binary.Operator switch
            {
                "+" => left + right,
                "-" => left - right,
                _ => left * right,
            },
        _ => null,
    };

    public static bool IsArithmetic(AstNode node) =>
        Fold(node) is not null
        && Unwrapped(node) is BinaryExpr or UnaryExpr { Operand: not LiteralExpr };

    public static bool AllResultsFold(AstNode value) =>
        ResultFlow.Leaves(value).All(leaf => Fold(leaf) is not null);

    private static AstNode Unwrapped(AstNode node) =>
        node is ExprStatement statement ? Unwrapped(statement.Expression) : node;
}
