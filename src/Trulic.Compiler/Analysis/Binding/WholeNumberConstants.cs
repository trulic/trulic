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
    /// <summary>The value of a whole-number constant, folded exactly; null for
    /// any other node, a fractional literal and a hexadecimal one among them.
    /// An <c>ExprStatement</c> wrapper is looked through.</summary>
    public static BigInteger? Fold(AstNode node) => node switch
    {
        ExprStatement statement => Fold(statement.Expression),
        LiteralExpr { Kind: LiteralKind.Integer, RawValue: var raw }
            when BigInteger.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out var value)
            => value,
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
