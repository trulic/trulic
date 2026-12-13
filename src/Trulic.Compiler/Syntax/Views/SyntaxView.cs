using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax.Tree;

namespace Trulic.Compiler.Syntax.Views;

/// <summary>A typed view of one <see cref="SyntaxNode"/>: one class for each construct kind, with
/// accessors named after the fields of the Ast record that the kind replaces (ADR 0051). A view holds
/// only its node, so two views of one node are equal.
/// <para>An accessor gives what was written. Where the parser desugars, the view does not: the doc
/// comment of the accessor names the Ast shape, and a reader that moves from the Ast must desugar there
/// (<see cref="AstSyntaxKinds"/> lists the desugarings). An accessor looks through parentheses, as the
/// Ast does; the parentheses stay in the tree, as <see cref="ParenthesizedExpressionSyntax"/>.</para>
/// <para>A required part of a construct is not nullable. On a tree with a parse error such a part can be
/// missing, and its accessor then throws.</para></summary>
internal abstract class SyntaxView : IEquatable<SyntaxView>
{
    private protected SyntaxView(SyntaxNode node)
    {
        Node = node;
    }

    public SyntaxNode Node { get; }

    public SyntaxKind Kind => Node.Kind;

    /// <summary>Where the Ast puts the construct: after the doc comment and the tags it starts with, and
    /// inside the parentheses on the left edge of an expression.</summary>
    public SourceLocation Location
    {
        get
        {
            var start = WrittenStart(Node);
            return start is null ? Node.Location : start.Location;
        }
    }

    /// <summary>Where the Ast ends the construct: before the <c>;</c> of a statement, and one column past
    /// the line that the closing line break of a declaration or a doc comment ends.</summary>
    public SourceLocation End
    {
        get
        {
            var last = Node.LastToken();
            if (last is null)
                return Node.EndLocation;
            if (last.Kind == TokenKind.Newline)
                return new SourceLocation(last.Location.Line, last.Location.Column + 1);
            if (last.Kind == TokenKind.Semicolon && BeforeLast(Node) is { } previous)
                return previous.EndLocation;
            return last.EndLocation;
        }
    }

    /// <summary>The view of <paramref name="node"/>, or null for a kind that has no view of its own: a list,
    /// a clause that its parent view reads, the root, or an error.</summary>
    public static SyntaxView? Of(SyntaxNode? node) => node is null ? null : SyntaxViews.Create(node);

    public bool Equals(SyntaxView? other) => other is not null && ReferenceEquals(Node, other.Node);

    public override bool Equals(object? obj) => obj is SyntaxView other && Equals(other);

    public override int GetHashCode() => Node.GetHashCode();

    public override string ToString() => Node.ToString();

    /// <summary>The first child token of <paramref name="kind"/>, or null.</summary>
    private protected SyntaxToken? Token(TokenKind kind) => Node.ChildToken(kind);

    /// <summary>The first child node of <paramref name="kind"/>, or null.</summary>
    private protected SyntaxNode? Child(SyntaxKind kind) => Node.ChildNode(kind);

    private protected T? Child<T>(SyntaxKind kind) where T : SyntaxView => Of(Node.ChildNode(kind)) as T;

    private protected IReadOnlyList<T> Children<T>(SyntaxKind kind) where T : SyntaxView =>
        [.. Node.ChildNodes(kind).Select(n => (T)Of(n)!)];

    /// <summary>The child nodes that hold a value: an expression or a pattern, in source order.</summary>
    private protected static IEnumerable<SyntaxNode> ValueNodes(SyntaxNode node) =>
        node.ChildNodes().Where(n => SyntaxViews.IsValue(n.Kind));

    /// <summary>The value at <paramref name="index"/> among the child values, through its parentheses.</summary>
    private protected SyntaxView? ValueAt(int index) => ValueNodes(Node).Skip(index).Select(Unwrapped).FirstOrDefault();

    private protected SyntaxView RequiredValueAt(int index) => ValueAt(index) ?? throw Missing("value " + index);

    /// <summary>The views of the child nodes of <paramref name="list"/>, through their parentheses.</summary>
    private protected static IReadOnlyList<SyntaxView> ListItems(SyntaxNode list) =>
        [.. list.ChildNodes().Select(n => Of(Through(n))).OfType<SyntaxView>()];

    /// <summary>The items of the child list of <paramref name="kind"/>, or an empty list.</summary>
    private protected IReadOnlyList<SyntaxView> ItemsOf(SyntaxKind kind) => Child(kind) is { } list ? ListItems(list) : [];

    /// <summary>The value after the first child token of <paramref name="kind"/>, such as the expression
    /// after <c>rejects</c>.</summary>
    private protected SyntaxView? ValueAfter(TokenKind kind)
    {
        var seen = false;
        foreach (var child in Node.Children)
        {
            if (child is SyntaxToken token && token.Kind == kind)
                seen = true;
            else if (seen && child is SyntaxNode node && SyntaxViews.IsValue(node.Kind))
                return Unwrapped(node);
        }
        return null;
    }

    /// <summary>The view of a value node, through its parentheses.</summary>
    private protected SyntaxView Unwrapped(SyntaxNode node) => Of(Through(node)) ?? throw Missing("view of " + node.Kind);

    private static SyntaxNode Through(SyntaxNode node)
    {
        while (node.Kind is SyntaxKind.ParenthesizedExpression or SyntaxKind.ParenthesizedPattern
               && node.ChildNodes().FirstOrDefault() is { } inner)
            node = inner;
        return node;
    }

    /// <summary>The names of a dotted path such as <c>Home.City</c>: the canonical value of each name token,
    /// without the dots.</summary>
    private protected static IReadOnlyList<string> Names(SyntaxNode? path) =>
        path is null ? [] : [.. path.ChildTokens().Where(t => t.Kind != TokenKind.Dot).Select(t => t.Value)];

    /// <summary>Whether the last token before <paramref name="closing"/> is a comma.</summary>
    private protected static bool TrailingCommaBefore(SyntaxNode list, TokenKind closing)
    {
        SyntaxElement? previous = null;
        foreach (var child in list.Children)
        {
            if (child is SyntaxToken token && token.Kind == closing)
                return previous is SyntaxToken { Kind: TokenKind.Comma };
            if (child is not SyntaxToken { Kind: TokenKind.Newline })
                previous = child;
        }
        return false;
    }

    private protected InvalidOperationException Missing(string part) =>
        new($"the {Kind} at {Node.Location.Line}:{Node.Location.Column} has no {part}");

    private static SyntaxToken? WrittenStart(SyntaxNode syntax)
    {
        var children = syntax.Children;
        var i = 0;
        while (i < children.Count && children[i] is SyntaxNode { Kind: SyntaxKind.DocComment or SyntaxKind.TagApplication })
        {
            i++;
            while (i < children.Count && children[i] is SyntaxToken { Kind: TokenKind.Newline })
                i++;
        }
        if (i == children.Count)
            return syntax.FirstToken();
        var first = children[i];
        while (first is SyntaxNode node)
        {
            var inner = node.Children.Count == 0 ? null : node.Kind == SyntaxKind.ParenthesizedExpression && node.Children.Count > 1 ? node.Children[1] : node.Children[0];
            if (inner is null)
                return node.FirstToken();
            first = inner;
        }
        return (SyntaxToken)first;
    }

    // The last token before the node's last child, which a statement's `;` is.
    private static SyntaxToken? BeforeLast(SyntaxNode node)
    {
        for (var i = node.Children.Count - 2; i >= 0; i--)
        {
            if (node.Children[i] is SyntaxToken token)
                return token;
            if (((SyntaxNode)node.Children[i]).LastToken() is { } last)
                return last;
        }
        return null;
    }
}

/// <summary>A view of an expression kind.</summary>
internal abstract class ExpressionSyntax(SyntaxNode node) : SyntaxView(node);

/// <summary>A view of a pattern kind: what a match arm, a table row, or a transition source tests.</summary>
internal abstract class PatternSyntax(SyntaxNode node) : SyntaxView(node);

/// <summary>A view of a statement kind.</summary>
internal abstract class StatementSyntax(SyntaxNode node) : SyntaxView(node);

/// <summary>A view of a declaration: a member of a module. Every declaration has a name and can have a
/// doc comment and tags before its keyword.</summary>
internal abstract class DeclarationSyntax(SyntaxNode node) : SyntaxView(node)
{
    public SyntaxToken NameToken =>
        Node.ChildTokens().FirstOrDefault(t => t.Kind == TokenKind.TypeIdentifier) ?? throw Missing("name");

    public string Name => NameToken.Value;

    public DocCommentSyntax? Doc => Child<DocCommentSyntax>(SyntaxKind.DocComment);

    /// <summary>The tags before the keyword.</summary>
    public IReadOnlyList<TagApplicationSyntax> Tags =>
        [.. Node.Children.TakeWhile(c => c is SyntaxNode { Kind: SyntaxKind.DocComment or SyntaxKind.TagApplication } or SyntaxToken { Kind: TokenKind.Newline })
            .OfType<SyntaxNode>().Where(n => n.Kind == SyntaxKind.TagApplication).Select(n => new TagApplicationSyntax(n))];

    /// <summary>The visibility as the parser sets it: private after <c>private</c>, internal for an
    /// <c>extern</c> function without <c>public</c>, else public.</summary>
    public Visibility Visibility =>
        Token(TokenKind.Private) is not null ? Visibility.Private
        : Token(TokenKind.Extern) is not null && Token(TokenKind.Public) is null ? Visibility.Internal
        : Visibility.Public;
}
