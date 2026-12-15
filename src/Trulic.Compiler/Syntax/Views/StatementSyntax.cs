using Trulic.Compiler.Syntax.Tree;

namespace Trulic.Compiler.Syntax.Views;

/// <summary><c>let name: Type = value;</c>.</summary>
public sealed class LetStatementSyntax : StatementSyntax
{
    internal LetStatementSyntax(SyntaxNode node) : base(node) { }

    public SyntaxToken? NameToken => Token(TokenKind.Identifier);

    public string? Name => NameToken?.Value;

    public SourceLocation? NameEnd => NameToken?.EndLocation;

    public TypeReferenceSyntax? TypeAnnotation => Child<TypeReferenceSyntax>(SyntaxKind.TypeReference);

    public SyntaxView? Value => ValueAt(0);
}

/// <summary><c>return value;</c>.</summary>
public sealed class ReturnStatementSyntax : StatementSyntax
{
    internal ReturnStatementSyntax(SyntaxNode node) : base(node) { }

    public SyntaxView? Value => ValueAt(0);
}

/// <summary><c>reject error;</c>.</summary>
public sealed class RejectStatementSyntax : StatementSyntax
{
    internal RejectStatementSyntax(SyntaxNode node) : base(node) { }

    public SyntaxView? Error => ValueAt(0);
}

/// <summary><c>emit event;</c>.</summary>
public sealed class EmitStatementSyntax : StatementSyntax
{
    internal EmitStatementSyntax(SyntaxNode node) : base(node) { }

    public SyntaxView? Event => ValueAt(0);
}

/// <summary>A statement-position <c>match</c>, or the expression body of a match arm.</summary>
public sealed class ExpressionStatementSyntax : StatementSyntax
{
    internal ExpressionStatementSyntax(SyntaxNode node) : base(node) { }

    public SyntaxView? Expression => ValueAt(0);
}

/// <summary><c>if (c) { … } else { … }</c> as a statement.</summary>
public sealed class IfStatementSyntax : StatementSyntax
{
    internal IfStatementSyntax(SyntaxNode node) : base(node) { }

    public SyntaxView? Condition => ValueAt(0);

    public BlockSyntax? ThenBlock => Child<BlockSyntax>(SyntaxKind.Block);

    /// <summary>The block after <c>else</c>, or null; null also for <c>else if</c>.</summary>
    public BlockSyntax? ElseBlock => ElseClause?.ChildNode(SyntaxKind.Block) is { } block ? (BlockSyntax?)Of(block) : null;

    /// <summary>The <c>if</c> after <c>else</c>, or null.</summary>
    public IfStatementSyntax? ElseIf => ElseClause?.ChildNode(SyntaxKind.IfStatement) is { } inner ? (IfStatementSyntax?)Of(inner) : null;

    public bool IsElseIf => ElseIf is not null;

    private SyntaxNode? ElseClause => Child(SyntaxKind.ElseClause);
}

/// <summary><c>{ statements }</c>.</summary>
public sealed class BlockSyntax : SyntaxView
{
    private IReadOnlyList<SyntaxView>? _writtenStatements;

    internal BlockSyntax(SyntaxNode node) : base(node) { }

    /// <summary>The statements in this block.</summary>
    public IReadOnlyList<SyntaxView> Statements => WrittenStatements;

    /// <summary>Every statement as written.</summary>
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
