using System.Text;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Syntax.Tree;

/// <summary>A node or a token of a <see cref="SyntaxTree"/>, at its position in the source.</summary>
public abstract class SyntaxElement
{
    private protected SyntaxElement(SyntaxTree tree, SyntaxNode? parent, int position)
    {
        Tree = tree;
        Parent = parent;
        Position = position;
    }

    public SyntaxTree Tree { get; }

    public SyntaxNode? Parent { get; }

    /// <summary>The offset where the element's leading trivia starts.</summary>
    public int Position { get; }

    internal abstract GreenElement GreenElement { get; }

    /// <summary>The element with its leading and trailing trivia.</summary>
    public SourceSpan FullSpan => new(Position, GreenElement.FullWidth);

    /// <summary>The element without the leading trivia of its first token or the trailing trivia of its
    /// last.</summary>
    public abstract SourceSpan Span { get; }

    /// <summary>Where <see cref="Span"/> starts, as a line and column.</summary>
    public SourceLocation Location => Tree.GetLocation(Span.Start);

    /// <summary>Where <see cref="Span"/> ends, as a line and column.</summary>
    public SourceLocation EndLocation => Tree.GetLocation(Span.End);

    /// <summary>The nearest node above this element of <paramref name="kind"/>, or null.</summary>
    public SyntaxNode? FirstAncestor(SyntaxKind kind)
    {
        for (var node = Parent; node is not null; node = node.Parent)
            if (node.Kind == kind)
                return node;
        return null;
    }

    /// <summary>The element's text, trivia included, built from the tokens and trivia the tree holds.</summary>
    public string ToFullString() => Write(leading: true, trailing: true);

    /// <summary>The text of <see cref="Span"/>, built from the tokens and trivia the tree holds.</summary>
    public override string ToString() => Write(leading: false, trailing: false);

    private string Write(bool leading, bool trailing)
    {
        var sb = new StringBuilder(GreenElement.FullWidth);
        GreenElement.WriteTo(sb, leading, trailing);
        return sb.ToString();
    }
}

/// <summary>A construct as written: its kind and its children, tokens and nodes in source order. Printing
/// a tree's root with <see cref="SyntaxElement.ToFullString"/> gives back the source.</summary>
public sealed class SyntaxNode : SyntaxElement
{
    private SyntaxElement[]? _children;
    private SyntaxView? _view;
    private bool _viewComputed;

    internal SyntaxNode(SyntaxTree tree, GreenNode green, SyntaxNode? parent, int position)
        : base(tree, parent, position)
    {
        Green = green;
    }

    internal GreenNode Green { get; }

    internal override GreenElement GreenElement => Green;

    public SyntaxKind Kind => Green.Kind;

    public override SourceSpan Span => Green.HasToken
        ? new SourceSpan(Position + Green.LeadingWidth, Green.FullWidth - Green.LeadingWidth - Green.TrailingWidth)
        : new SourceSpan(Position, 0);

    internal SyntaxElement[] ChildrenArray
    {
        get
        {
            if (Volatile.Read(ref _children) is { } children)
                return children;
            var created = CreateChildren();
            return Interlocked.CompareExchange(ref _children, created, null) ?? created;
        }
    }

    /// <summary>The node's tokens and nodes, in source order. Every reader, on any thread, gets the same
    /// instances, so a red node can key a lookup.</summary>
    public IReadOnlyList<SyntaxElement> Children => ChildrenArray;

    internal SyntaxView? GetOrCreateView()
    {
        if (Volatile.Read(ref _viewComputed))
            return _view;
        var created = SyntaxViews.Create(this);
        var existing = Interlocked.CompareExchange(ref _view, created, null);
        Volatile.Write(ref _viewComputed, true);
        return existing ?? created;
    }

    public IEnumerable<SyntaxNode> ChildNodes()
    {
        var children = ChildrenArray;
        for (var i = 0; i < children.Length; i++)
            if (children[i] is SyntaxNode node)
                yield return node;
    }

    public IEnumerable<SyntaxToken> ChildTokens()
    {
        var children = ChildrenArray;
        for (var i = 0; i < children.Length; i++)
            if (children[i] is SyntaxToken token)
                yield return token;
    }

    public IEnumerable<SyntaxNode> ChildNodes(SyntaxKind kind)
    {
        var children = ChildrenArray;
        for (var i = 0; i < children.Length; i++)
            if (children[i] is SyntaxNode node && node.Kind == kind)
                yield return node;
    }

    public IEnumerable<SyntaxToken> ChildTokens(TokenKind kind)
    {
        var children = ChildrenArray;
        for (var i = 0; i < children.Length; i++)
            if (children[i] is SyntaxToken token && token.Kind == kind)
                yield return token;
    }

    /// <summary>The first child node of <paramref name="kind"/>, or null.</summary>
    public SyntaxNode? ChildNode(SyntaxKind kind)
    {
        var children = ChildrenArray;
        for (var i = 0; i < children.Length; i++)
            if (children[i] is SyntaxNode node && node.Kind == kind)
                return node;
        return null;
    }

    /// <summary>The first child token of <paramref name="kind"/>, or null.</summary>
    public SyntaxToken? ChildToken(TokenKind kind)
    {
        var children = ChildrenArray;
        for (var i = 0; i < children.Length; i++)
            if (children[i] is SyntaxToken token && token.Kind == kind)
                return token;
        return null;
    }

    /// <summary>Every node below this one, parents before children.</summary>
    public IEnumerable<SyntaxNode> DescendantNodes()
    {
        var children = ChildrenArray;
        for (var i = 0; i < children.Length; i++)
        {
            if (children[i] is not SyntaxNode child)
                continue;
            yield return child;
            foreach (var descendant in child.DescendantNodes())
                yield return descendant;
        }
    }

    public IEnumerable<SyntaxNode> DescendantNodesAndSelf()
    {
        yield return this;
        foreach (var descendant in DescendantNodes())
            yield return descendant;
    }

    /// <summary>Every token below this node, in source order.</summary>
    public IEnumerable<SyntaxToken> DescendantTokens()
    {
        var children = ChildrenArray;
        for (var i = 0; i < children.Length; i++)
        {
            if (children[i] is SyntaxToken token)
            {
                yield return token;
                continue;
            }
            foreach (var descendant in ((SyntaxNode)children[i]).DescendantTokens())
                yield return descendant;
        }
    }

    public SyntaxToken? FirstToken()
    {
        if (!Green.HasToken)
            return null;
        var children = ChildrenArray;
        for (var i = 0; i < children.Length; i++)
        {
            if (children[i] is SyntaxToken token)
                return token;
            if (((SyntaxNode)children[i]).FirstToken() is { } first)
                return first;
        }
        return null;
    }

    public SyntaxToken? LastToken()
    {
        if (!Green.HasToken)
            return null;
        var children = ChildrenArray;
        for (var i = children.Length - 1; i >= 0; i--)
        {
            if (children[i] is SyntaxToken token)
                return token;
            if (((SyntaxNode)children[i]).LastToken() is { } last)
                return last;
        }
        return null;
    }

    /// <summary>An indented outline of the node's kinds and tokens, for tests and debugging.</summary>
    public string Dump()
    {
        var builder = new StringBuilder();
        Dump(builder, 0);
        return builder.ToString();
    }

    private void Dump(StringBuilder builder, int depth)
    {
        builder.Append(' ', depth * 2).Append(Kind).Append('\n');
        foreach (var child in Children)
        {
            if (child is SyntaxNode node)
                node.Dump(builder, depth + 1);
            else
                builder.Append(' ', (depth + 1) * 2).Append(((SyntaxToken)child).Kind).Append(' ')
                    .Append(((SyntaxToken)child).Text.Replace("\n", "\\n").Replace("\r", "\\r")).Append('\n');
        }
    }

    private SyntaxElement[] CreateChildren()
    {
        var greens = Green.Children;
        var children = new SyntaxElement[greens.Length];
        var position = Position;
        for (var i = 0; i < greens.Length; i++)
        {
            children[i] = greens[i] is GreenNode node
                ? new SyntaxNode(Tree, node, this, position)
                : new SyntaxToken(Tree, (GreenToken)greens[i], this, position);
            position += greens[i].FullWidth;
        }
        return children;
    }
}

/// <summary>A token as written, with the trivia it owns.</summary>
public sealed class SyntaxToken : SyntaxElement
{
    private IReadOnlyList<SyntaxTrivia>? _leading;
    private IReadOnlyList<SyntaxTrivia>? _trailing;

    internal SyntaxToken(SyntaxTree tree, GreenToken green, SyntaxNode? parent, int position)
        : base(tree, parent, position)
    {
        Green = green;
    }

    internal GreenToken Green { get; }

    internal override GreenElement GreenElement => Green;

    public TokenKind Kind => Green.Kind;

    /// <inheritdoc cref="GreenToken.Text"/>
    public string Text => Green.Text;

    /// <inheritdoc cref="GreenToken.Value"/>
    public string Value => Green.Value;

    public override SourceSpan Span => new(Position + Green.LeadingWidth, Green.Text.Length);

    /// <summary>The token after this one in the source, or null after the end-of-file token.</summary>
    public SyntaxToken? NextToken()
    {
        var index = Tree.IndexOf(this);
        return index >= 0 && index + 1 < Tree.Tokens.Length ? Tree.Tokens[index + 1] : null;
    }

    /// <summary>The token before this one in the source, or null for the first token.</summary>
    public SyntaxToken? PreviousToken()
    {
        var index = Tree.IndexOf(this);
        return index > 0 ? Tree.Tokens[index - 1] : null;
    }

    public IReadOnlyList<SyntaxTrivia> LeadingTrivia => _leading ??= Trivia(Green.Leading, Position);

    public IReadOnlyList<SyntaxTrivia> TrailingTrivia => _trailing ??= Trivia(Green.Trailing, Span.End);

    private static SyntaxTrivia[] Trivia(GreenTrivia[] greens, int position)
    {
        var trivia = new SyntaxTrivia[greens.Length];
        for (var i = 0; i < greens.Length; i++)
        {
            trivia[i] = new SyntaxTrivia(greens[i].Kind, greens[i].Text, position);
            position += greens[i].Text.Length;
        }
        return trivia;
    }
}
