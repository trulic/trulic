using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax.Tree;

namespace Trulic.Compiler.Syntax.Views;

/// <summary><c>let name: Type = value;</c>. The Ast record is <see cref="Ast.LetStatement"/>.</summary>
internal sealed class LetStatementSyntax(SyntaxNode node) : StatementSyntax(node)
{
    public SyntaxToken NameToken => Token(TokenKind.Identifier) ?? throw Missing("name");

    public string Name => NameToken.Value;

    public TypeReferenceSyntax? TypeAnnotation => Child<TypeReferenceSyntax>(SyntaxKind.TypeReference);

    public SyntaxView Value => RequiredValueAt(0);
}

/// <summary><c>return value;</c>. The Ast record is <see cref="Ast.ReturnStatement"/>.</summary>
internal sealed class ReturnStatementSyntax(SyntaxNode node) : StatementSyntax(node)
{
    public SyntaxView Value => RequiredValueAt(0);
}

/// <summary><c>reject error;</c>. The Ast record is <see cref="Ast.RejectStatement"/>.</summary>
internal sealed class RejectStatementSyntax(SyntaxNode node) : StatementSyntax(node)
{
    public SyntaxView Error => RequiredValueAt(0);
}

/// <summary><c>emit event;</c>. The Ast record is <see cref="Ast.EmitStatement"/>.</summary>
internal sealed class EmitStatementSyntax(SyntaxNode node) : StatementSyntax(node)
{
    public SyntaxView Event => RequiredValueAt(0);
}

/// <summary>An expression as a statement, or as the body of a match arm. The Ast record is
/// <see cref="ExprStatement"/>; as the last statement of a block, the Ast keeps only its expression, as
/// <see cref="Block.TrailingExpr"/>.</summary>
internal sealed class ExpressionStatementSyntax(SyntaxNode node) : StatementSyntax(node)
{
    public SyntaxView Expression => RequiredValueAt(0);
}

/// <summary><c>if (c) { … } else { … }</c> as a statement. The Ast record is
/// <see cref="Ast.IfStatement"/>.</summary>
internal sealed class IfStatementSyntax(SyntaxNode node) : StatementSyntax(node)
{
    public SyntaxView Condition => RequiredValueAt(0);

    public BlockSyntax ThenBlock => Child<BlockSyntax>(SyntaxKind.Block) ?? throw Missing("block");

    /// <summary>The block after <c>else</c>, or null; null also for <c>else if</c>.</summary>
    public BlockSyntax? ElseBlock => ElseClause?.ChildNode(SyntaxKind.Block) is { } block ? new BlockSyntax(block) : null;

    /// <summary>The <c>if</c> after <c>else</c>, or null. The Ast wraps it in a made-up
    /// <see cref="Block"/> with <see cref="Block.IsElseIf"/>.</summary>
    public IfStatementSyntax? ElseIf => ElseClause?.ChildNode(SyntaxKind.IfStatement) is { } inner ? new IfStatementSyntax(inner) : null;

    private SyntaxNode? ElseClause => Child(SyntaxKind.ElseClause);
}

/// <summary><c>{ statements }</c>. The Ast record is <see cref="Ast.Block"/>.</summary>
internal sealed class BlockSyntax(SyntaxNode node) : SyntaxView(node)
{
    /// <summary>The statements, without a last expression statement, as the Ast holds them.</summary>
    public IReadOnlyList<SyntaxView> Statements
    {
        get
        {
            var written = WrittenStatements;
            return written.Count > 0 && written[^1] is ExpressionStatementSyntax ? [.. written.Take(written.Count - 1)] : written;
        }
    }

    /// <summary>The expression of the last statement when that statement is an expression statement:
    /// the block's value.</summary>
    public SyntaxView? TrailingExpr =>
        WrittenStatements is { Count: > 0 } written && written[^1] is ExpressionStatementSyntax last ? last.Expression : null;

    /// <summary>Every statement as written, a last expression statement included.</summary>
    public IReadOnlyList<SyntaxView> WrittenStatements => [.. Node.ChildNodes().Select(Of).OfType<StatementSyntax>()];
}
