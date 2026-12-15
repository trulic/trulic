using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Analysis.Binding;

/// <summary>The written shape of a literal: a number, a negated number, and the type a literal of each kind has when
/// no slot types it.</summary>
internal static class LiteralShapes
{
    /// <summary>The built-in type a literal of <paramref name="kind"/> has when no slot types it.</summary>
    internal static string? DefaultLiteralTypeName(LiteralKind kind)
    {
        var name = TypeSpellingPolicy.TypeSpellingPolicyFunctions.DefaultLiteralType(kind.ToString());
        return name.Length == 0 ? null : name;
    }

    internal static LiteralExpressionSyntax? AsNumericLiteral(SyntaxView node) => node switch
    {
        ParenthesizedExpressionSyntax { Expression: { } inner } => AsNumericLiteral(inner),
        LiteralExpressionSyntax { LiteralKind: LiteralKind.Integer or LiteralKind.Decimal } lit => lit,
        UnaryExpressionSyntax { Operator: "-", Operand: LiteralExpressionSyntax { LiteralKind: LiteralKind.Integer or LiteralKind.Decimal } lit } =>
            lit,
        _ => null,
    };

    internal static bool IsIntegerLiteralSeed(SyntaxView node) => node switch
    {
        ParenthesizedExpressionSyntax { Expression: { } inner } => IsIntegerLiteralSeed(inner),
        LiteralExpressionSyntax { LiteralKind: LiteralKind.Integer } => true,
        UnaryExpressionSyntax { Operator: "-", Operand: LiteralExpressionSyntax { LiteralKind: LiteralKind.Integer } } => true,
        _ => false,
    };
}
