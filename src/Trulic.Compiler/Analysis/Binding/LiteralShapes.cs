using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;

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

    internal static LiteralExpr? AsNumericLiteral(AstNode node) => node switch
    {
        LiteralExpr { Kind: LiteralKind.Integer or LiteralKind.Decimal } lit => lit,
        UnaryExpr { Operator: "-", Operand: LiteralExpr { Kind: LiteralKind.Integer or LiteralKind.Decimal } lit } =>
            lit,
        _ => null,
    };

    internal static bool IsIntegerLiteralSeed(AstNode node) => node switch
    {
        LiteralExpr { Kind: LiteralKind.Integer } => true,
        UnaryExpr { Operator: "-", Operand: LiteralExpr { Kind: LiteralKind.Integer } } => true,
        _ => false,
    };
}
