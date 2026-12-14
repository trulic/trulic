using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax.Tree;

namespace Trulic.Compiler.Syntax.Views;

/// <summary><c>let name: Type = value;</c>. The Ast record is <see cref="Ast.LetStatement"/>.</summary>
public sealed class LetStatementSyntax : StatementSyntax
{
    internal LetStatementSyntax(SyntaxNode node) : base(node) { }

    public SyntaxToken? NameToken => Token(TokenKind.Identifier);

    public string? Name => NameToken?.Value;

    public SourceLocation? NameEnd => NameToken?.EndLocation;

    public TypeReferenceSyntax? TypeAnnotation => Child<TypeReferenceSyntax>(SyntaxKind.TypeReference);

    public SyntaxView? Value => ValueAt(0);
}

/// <summary><c>return value;</c>. The Ast record is <see cref="Ast.ReturnStatement"/>.</summary>
public sealed class ReturnStatementSyntax : StatementSyntax
{
    internal ReturnStatementSyntax(SyntaxNode node) : base(node) { }

    public SyntaxView? Value => ValueAt(0);
}

/// <summary><c>reject error;</c>. The Ast record is <see cref="Ast.RejectStatement"/>.</summary>
public sealed class RejectStatementSyntax : StatementSyntax
{
    internal RejectStatementSyntax(SyntaxNode node) : base(node) { }

    public SyntaxView? Error => ValueAt(0);
}

/// <summary><c>emit event;</c>. The Ast record is <see cref="Ast.EmitStatement"/>.</summary>
public sealed class EmitStatementSyntax : StatementSyntax
{
    internal EmitStatementSyntax(SyntaxNode node) : base(node) { }

    public SyntaxView? Event => ValueAt(0);
}

/// <summary>An expression as a statement, or as the body of a match arm. The Ast record is
/// <see cref="ExprStatement"/>; as the last statement of a block, the Ast keeps only its expression, as
/// <see cref="Block.TrailingExpr"/>.</summary>
public sealed class ExpressionStatementSyntax : StatementSyntax
{
    internal ExpressionStatementSyntax(SyntaxNode node) : base(node) { }

    public SyntaxView? Expression => ValueAt(0);
}

/// <summary><c>if (c) { … } else { … }</c> as a statement. The Ast record is
/// <see cref="Ast.IfStatement"/>.</summary>
public sealed class IfStatementSyntax : StatementSyntax
{
    internal IfStatementSyntax(SyntaxNode node) : base(node) { }

    public SyntaxView? Condition => ValueAt(0);

    public BlockSyntax? ThenBlock => Child<BlockSyntax>(SyntaxKind.Block);

    /// <summary>The block after <c>else</c>, or null; null also for <c>else if</c>.</summary>
    public BlockSyntax? ElseBlock => ElseClause?.ChildNode(SyntaxKind.Block) is { } block ? (BlockSyntax?)Of(block) : null;

    /// <summary>The <c>if</c> after <c>else</c>, or null. The Ast wraps it in a made-up
    /// <see cref="Block"/> with <see cref="Block.IsElseIf"/>.</summary>
    public IfStatementSyntax? ElseIf => ElseClause?.ChildNode(SyntaxKind.IfStatement) is { } inner ? (IfStatementSyntax?)Of(inner) : null;

    public bool IsElseIf => ElseIf is not null;

    private SyntaxNode? ElseClause => Child(SyntaxKind.ElseClause);
}

/// <summary><c>{ statements }</c>. The Ast record is <see cref="Ast.Block"/>.</summary>
public sealed class BlockSyntax : SyntaxView
{
    private IReadOnlyList<SyntaxView>? _writtenStatements;
    private IReadOnlyList<SyntaxView>? _statements;

    internal BlockSyntax(SyntaxNode node) : base(node) { }

    /// <summary>The statements, without a last expression statement, as the Ast holds them.</summary>
    public IReadOnlyList<SyntaxView> Statements
    {
        get
        {
            if (_statements is not null)
                return _statements;
            var written = WrittenStatements;
            if (written.Count == 0 || written[^1] is not ExpressionStatementSyntax)
                return _statements = written;
            var list = new SyntaxView[written.Count - 1];
            for (var i = 0; i < list.Length; i++)
                list[i] = written[i];
            return _statements = list;
        }
    }

    /// <summary>The expression of the last statement when that statement is an expression statement:
    /// the block's value.</summary>
    public SyntaxView? TrailingExpr =>
        WrittenStatements is { Count: > 0 } written && written[^1] is ExpressionStatementSyntax last ? last.Expression : null;

    /// <summary>Every statement as written, a last expression statement included.</summary>
    public IReadOnlyList<SyntaxView> WrittenStatements
    {
        get
        {
            if (_writtenStatements is not null)
                return _writtenStatements;
            var children = Node.ChildrenArray;
            List<SyntaxView>? list = null;
            for (var i = 0; i < children.Length; i++)
            {
                if (children[i] is SyntaxNode child && Of(child) is StatementSyntax stmt)
                {
                    list ??= [];
                    list.Add(stmt);
                }
            }
            return _writtenStatements = list is null ? [] : list;
        }
    }
}
