using System.Globalization;
using System.Numerics;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis.Binding;

/// <summary>
/// The whole-number constants: an integer literal, its negation, and
/// <c>+</c>, <c>-</c> or <c>*</c> over two of them, which is the shape the
/// slot owner target-types (<c>NumericNarrowingAnalyzer.IsConstant</c>). One
/// owner of the shape, so the analyzer that judges a constant's value against
/// its slot's range and the emitter that spells the constant at the slot's
/// width agree on which values are constants (#1035).
/// </summary>
internal static class WholeNumberConstants
{
    /// <summary>Reads a decimal or hexadecimal whole literal, with its optional sign.</summary>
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

    /// <summary>The mathematical value of whole constant arithmetic, independent
    /// of whether its checked runtime evaluation is defined.</summary>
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

    /// <summary>Whether <paramref name="node"/> is constant arithmetic: a
    /// whole-number constant that is not a literal's spelling, so an operator
    /// over constants or a negation of one. A negated bare literal,
    /// <c>-42</c>, is how a negative literal is written and is not
    /// arithmetic here.</summary>
    public static bool IsArithmetic(AstNode node) =>
        Fold(node) is not null
        && Unwrapped(node) is BinaryExpr or UnaryExpr { Operand: not LiteralExpr };

    /// <summary>Whether every result of <paramref name="value"/>, through its
    /// <c>if</c>, <c>match</c> and <c>table</c> branches, is a whole-number
    /// constant. An unannotated <c>let</c> over such a value is an
    /// <c>Integer</c>, so the emitter writes it as a <c>long</c> (#1211).</summary>
    public static bool AllResultsFold(AstNode value) =>
        ResultFlow.Leaves(value).All(leaf => Fold(leaf) is not null);

    private static AstNode Unwrapped(AstNode node) =>
        node is ExprStatement statement ? Unwrapped(statement.Expression) : node;
}
