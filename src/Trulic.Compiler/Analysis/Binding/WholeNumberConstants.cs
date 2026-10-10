using System;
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

    private static AstNode Unwrapped(AstNode node) =>
        node is ExprStatement statement ? Unwrapped(statement.Expression) : node;

    /// <summary>
    /// A whole-number constant rendered leaf by leaf: <paramref name="leaf"/>
    /// spells each integer literal, a negation is <paramref name="negate"/> of
    /// its operand, and an operator keeps its two operands in parentheses.
    /// Null where <see cref="Fold"/> is null.
    /// </summary>
    public static string? Render(AstNode node, Func<LiteralExpr, string> leaf, Func<string, string> negate)
    {
        if (Fold(node) is null)
            return null;
        return Spell(node);

        string Spell(AstNode current) => current switch
        {
            ExprStatement statement => Spell(statement.Expression),
            LiteralExpr literal => leaf(literal),
            UnaryExpr { Operand: var negated } => negate(Spell(negated)),
            BinaryExpr binary => $"({Spell(binary.Left)} {binary.Operator} {Spell(binary.Right)})",
            _ => throw new InvalidOperationException("Fold admitted a node Spell does not."),
        };
    }
}
