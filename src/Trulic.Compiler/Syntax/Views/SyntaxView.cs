using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax.Tree;

namespace Trulic.Compiler.Syntax.Views;

/// <summary>A typed view of one <see cref="SyntaxNode"/>: one class for each construct kind, with
/// accessors named after the fields of the Ast record that the kind replaces (ADR 0051).
/// <para>An accessor gives what was written. Where the parser desugars, the view does not: the doc
/// comment of the accessor names the Ast shape, and a reader that moves from the Ast must desugar there
/// (<see cref="AstSyntaxKinds"/> lists the desugarings). An accessor looks through parentheses, as the
/// Ast does; the parentheses stay in the tree, as <see cref="ParenthesizedExpressionSyntax"/>.</para>
/// <para>A tree with parse errors can be missing any part of a construct. No accessor throws: an
/// accessor for a part gives null when the part is missing, and an accessor for a list gives the items
/// that were written. A name is a name token or null, never punctuation or an empty string. So a reader
/// of a recovered tree, such as the language server, checks each part for null and can still read the
/// parts after a missing one.</para>
/// <para>A view holds only its node and is cached on <see cref="Node"/> on first read. A lookup still
/// keys on <see cref="Node"/>, which is the canonical node of the tree.</para></summary>
public abstract class SyntaxView : IEquatable<SyntaxView>
{
    private SourceLocation? _location;
    private SourceLocation? _end;

    private protected SyntaxView(SyntaxNode node)
    {
        Node = node;
    }

    public SyntaxNode Node { get; }

    public SyntaxKind Kind => Node.Kind;

    /// <summary>Where the Ast puts the construct: after the doc comment and the tags it starts with, at
    /// its first written token. A construct that the parser starts where its left operand starts (a binary
    /// operation, a member access, an index, a call, a <c>with</c>, a bound case) starts there, and so
    /// inside the parentheses of that operand.</summary>
    public SourceLocation Location
    {
        get
        {
            if (_location is { } cached)
                return cached;
            var start = WrittenStart(Node);
            var value = start is null ? Node.Location : start.Location;
            _location = value;
            return value;
        }
    }

    /// <summary>Where the Ast ends the construct: before the <c>;</c> of a statement, and one column past
    /// the line that the closing line break of a declaration or a doc comment ends.</summary>
    public SourceLocation End
    {
        get
        {
            if (_end is { } cached)
                return cached;
            var last = Node.LastToken();
            SourceLocation value;
            if (last is null)
                value = Node.EndLocation;
            else if (last.Kind == TokenKind.Newline)
                value = new SourceLocation(last.Location.Line, last.Location.Column + 1);
            else if (last.Kind == TokenKind.Semicolon && BeforeLast(Node) is { } previous)
                value = previous.EndLocation;
            else
                value = last.EndLocation;
            _end = value;
            return value;
        }
    }

    /// <summary>Where the construct starts as written when the parser records a separate written start
    /// (verify-row inputs, including enclosing parentheses or a parenthesized left operand); null for every
    /// other construct, matching <see cref="AstNode.WrittenLocation"/>.</summary>
    public SourceLocation? WrittenLocation
    {
        get
        {
            var outer = Node;
            while (outer.Parent is { Kind: SyntaxKind.ParenthesizedExpression or SyntaxKind.ParenthesizedPattern } parent)
                outer = parent;
            return outer.Parent?.Kind == SyntaxKind.VerifyInputList ? outer.Location : null;
        }
    }

    /// <summary>The view of <paramref name="node"/>, or null for a kind that has no view of its own: a list,
    /// a clause that its parent view reads, the root, or an error.</summary>
    public static SyntaxView? Of(SyntaxNode? node) => node?.GetOrCreateView();

    public bool Equals(SyntaxView? other) => other is not null && ReferenceEquals(Node, other.Node);

    public override bool Equals(object? obj) => obj is SyntaxView other && Equals(other);

    public override int GetHashCode() => Node.GetHashCode();

    public override string ToString() => Node.ToString();

    /// <summary>The first child token of <paramref name="kind"/>, or null.</summary>
    private protected SyntaxToken? Token(TokenKind kind) => Node.ChildToken(kind);

    /// <summary>The first child token after the first child token of <paramref name="kind"/>, or null.</summary>
    private protected SyntaxToken? TokenAfter(TokenKind kind)
    {
        var seen = false;
        var children = Node.ChildrenArray;
        for (var i = 0; i < children.Length; i++)
        {
            if (children[i] is not SyntaxToken token)
                continue;
            if (seen)
                return token;
            seen = token.Kind == kind;
        }
        return null;
    }

    /// <summary><paramref name="token"/> if it is a name, or null: on a tree with parse errors, the token
    /// where a name belongs can be punctuation.</summary>
    private protected static SyntaxToken? AsName(SyntaxToken? token) =>
        token is { Value.Length: > 0 } && (char.IsLetter(token.Value[0]) || token.Value[0] == '_') ? token : null;

    /// <summary>The first child node of <paramref name="kind"/>, or null.</summary>
    private protected SyntaxNode? Child(SyntaxKind kind) => Node.ChildNode(kind);

    private protected T? Child<T>(SyntaxKind kind) where T : SyntaxView => Of(Node.ChildNode(kind)) as T;

    private protected static IReadOnlyList<T> ChildrenOf<T>(SyntaxNode parent, SyntaxKind kind) where T : SyntaxView
    {
        var children = parent.ChildrenArray;
        List<T>? list = null;
        for (var i = 0; i < children.Length; i++)
        {
            if (children[i] is SyntaxNode child && child.Kind == kind && Of(child) is T view)
            {
                list ??= [];
                list.Add(view);
            }
        }
        return list is null ? [] : list;
    }

    private protected IReadOnlyList<T> Children<T>(SyntaxKind kind) where T : SyntaxView => ChildrenOf<T>(Node, kind);

    /// <summary>The child nodes that hold a value: an expression or a pattern, in source order.</summary>
    private protected static IEnumerable<SyntaxNode> ValueNodes(SyntaxNode node)
    {
        var children = node.ChildrenArray;
        for (var i = 0; i < children.Length; i++)
            if (children[i] is SyntaxNode child && SyntaxViews.IsValue(child.Kind))
                yield return child;
    }

    /// <summary>The value at <paramref name="index"/> among the child values, through its parentheses,
    /// or null.</summary>
    private protected SyntaxView? ValueAt(int index) => ValueAt(Node, index);

    /// <summary>The value at <paramref name="index"/> among the child values of <paramref name="node"/>,
    /// through its parentheses, or null.</summary>
    private protected static SyntaxView? ValueAt(SyntaxNode node, int index)
    {
        // A loop, not LINQ: views are read often, and each read must not allocate more than the view.
        var children = node.ChildrenArray;
        for (var i = 0; i < children.Length; i++)
        {
            if (children[i] is SyntaxNode child && SyntaxViews.IsValue(child.Kind) && index-- == 0)
                return Unwrapped(child);
        }
        return null;
    }

    /// <summary>The views of the child nodes of <paramref name="list"/>, through their parentheses.</summary>
    private protected static IReadOnlyList<SyntaxView> ListItems(SyntaxNode list)
    {
        var children = list.ChildrenArray;
        List<SyntaxView>? items = null;
        for (var i = 0; i < children.Length; i++)
        {
            if (children[i] is SyntaxNode child && Of(Through(child)) is { } view)
            {
                items ??= [];
                items.Add(view);
            }
        }
        return items is null ? [] : items;
    }

    /// <summary>The items of the child list of <paramref name="kind"/>, or an empty list.</summary>
    private protected IReadOnlyList<SyntaxView> ItemsOf(SyntaxKind kind) => Child(kind) is { } list ? ListItems(list) : [];

    /// <summary>The value after the first child token of <paramref name="kind"/>, such as the expression
    /// after <c>rejects</c>.</summary>
    private protected SyntaxView? ValueAfter(TokenKind kind)
    {
        var seen = false;
        var children = Node.ChildrenArray;
        for (var i = 0; i < children.Length; i++)
        {
            var child = children[i];
            if (child is SyntaxToken token && token.Kind == kind)
                seen = true;
            else if (seen && child is SyntaxNode node && SyntaxViews.IsValue(node.Kind))
                return Unwrapped(node);
        }
        return null;
    }

    /// <summary>The view of a value node, through its parentheses, or null for parentheses with no value
    /// in them, such as <c>()</c> on a tree with a parse error. <see cref="Of"/> still gives the view of
    /// the parentheses.</summary>
    private protected static SyntaxView? Unwrapped(SyntaxNode node) => Of(Through(node));

    // The node inside the parentheses, or null if they hold no node.
    private static SyntaxNode? Through(SyntaxNode node)
    {
        SyntaxNode? inner = node;
        while (inner is { Kind: SyntaxKind.ParenthesizedExpression or SyntaxKind.ParenthesizedPattern })
            inner = FirstChildNode(inner);
        return inner;
    }

    private static SyntaxNode? FirstChildNode(SyntaxNode node)
    {
        var children = node.ChildrenArray;
        for (var i = 0; i < children.Length; i++)
        {
            if (children[i] is SyntaxNode child)
                return child;
        }
        return null;
    }

    /// <summary>The name tokens of a dotted path such as <c>Home.City</c>, without the dots.</summary>
    private protected static IReadOnlyList<SyntaxToken> NameTokens(SyntaxNode? path)
    {
        if (path is null)
            return [];
        var children = path.ChildrenArray;
        List<SyntaxToken>? tokens = null;
        for (var i = 0; i < children.Length; i++)
        {
            if (children[i] is SyntaxToken token && AsName(token) is not null)
            {
                tokens ??= [];
                tokens.Add(token);
            }
        }
        return tokens is null ? [] : tokens;
    }

    /// <summary>The names of a dotted path such as <c>Home.City</c>: the canonical value of each name token,
    /// without the dots.</summary>
    private protected static IReadOnlyList<string> Names(SyntaxNode? path)
    {
        if (path is null)
            return [];
        var children = path.ChildrenArray;
        List<string>? names = null;
        for (var i = 0; i < children.Length; i++)
        {
            if (children[i] is SyntaxToken token && AsName(token) is not null)
            {
                names ??= [];
                names.Add(token.Value);
            }
        }
        return names is null ? [] : names;
    }

    /// <summary>The names of a dotted path joined with dots, or null if the path has no name.</summary>
    private protected static string? Dotted(SyntaxNode? path) => Names(path) is { Count: > 0 } names ? string.Join(".", names) : null;

    /// <summary>Whether the last token before <paramref name="closing"/> is a comma.</summary>
    private protected static bool TrailingCommaBefore(SyntaxNode list, TokenKind closing)
    {
        SyntaxElement? previous = null;
        var children = list.ChildrenArray;
        for (var i = 0; i < children.Length; i++)
        {
            var child = children[i];
            if (child is SyntaxToken token && token.Kind == closing)
                return previous is SyntaxToken { Kind: TokenKind.Comma };
            if (child is not SyntaxToken { Kind: TokenKind.Newline })
                previous = child;
        }
        return false;
    }

    // The token where the Ast starts the construct. The parser decides this for each production: most
    // start at their first written token, and these start where their left operand starts.
    private static bool StartsAtOperand(SyntaxKind kind) => kind is
        SyntaxKind.BinaryExpression or SyntaxKind.BinaryPattern
        or SyntaxKind.MemberAccessExpression or SyntaxKind.MemberAccessPattern
        or SyntaxKind.CallExpression or SyntaxKind.CasePayloadPattern
        or SyntaxKind.IndexExpression or SyntaxKind.WithExpression or SyntaxKind.BoundCasePattern;

    private static SyntaxToken? WrittenStart(SyntaxNode syntax)
    {
        var children = syntax.ChildrenArray;
        var i = 0;
        while (i < children.Length && children[i] is SyntaxNode { Kind: SyntaxKind.DocComment or SyntaxKind.TagApplication })
        {
            i++;
            while (i < children.Length && children[i] is SyntaxToken { Kind: TokenKind.Newline })
                i++;
        }
        if (i == children.Length)
            return syntax.FirstToken();
        // A parenthesized operand gives the Ast node inside it, so the start is inside the parentheses.
        if (StartsAtOperand(syntax.Kind) && children[i] is SyntaxNode operand)
            return Through(operand) is { } inner ? WrittenStart(inner) : operand.FirstToken();
        for (; i < children.Length; i++)
        {
            if (children[i] is SyntaxToken token)
                return token;
            if (((SyntaxNode)children[i]).FirstToken() is { } first)
                return first;
        }
        return null;
    }

    // The last token before the node's last child, which a statement's `;` is.
    private static SyntaxToken? BeforeLast(SyntaxNode node)
    {
        var children = node.ChildrenArray;
        for (var i = children.Length - 2; i >= 0; i--)
        {
            if (children[i] is SyntaxToken token)
                return token;
            if (((SyntaxNode)children[i]).LastToken() is { } last)
                return last;
        }
        return null;
    }
}

/// <summary>A view of an expression kind.</summary>
public abstract class ExpressionSyntax : SyntaxView
{
    private protected ExpressionSyntax(SyntaxNode node) : base(node) { }
}

/// <summary>A view of a pattern kind: what a match arm, a table row, or a transition source tests.</summary>
public abstract class PatternSyntax : SyntaxView
{
    private protected PatternSyntax(SyntaxNode node) : base(node) { }
}

/// <summary>A view of a statement kind.</summary>
public abstract class StatementSyntax : SyntaxView
{
    private protected StatementSyntax(SyntaxNode node) : base(node) { }
}

/// <summary>A view of a declaration: a member of a module. Every declaration has a name and can have a
/// doc comment and tags before its keyword.</summary>
public abstract class DeclarationSyntax : SyntaxView
{
    private IReadOnlyList<TagApplicationSyntax>? _tags;

    private protected DeclarationSyntax(SyntaxNode node) : base(node) { }

    public SyntaxToken? NameToken => Token(TokenKind.TypeIdentifier);

    public string? Name => NameToken?.Value;

    public DocCommentSyntax? Doc => Child<DocCommentSyntax>(SyntaxKind.DocComment);

    /// <summary>The tags before the keyword.</summary>
    public IReadOnlyList<TagApplicationSyntax> Tags
    {
        get
        {
            if (_tags is not null)
                return _tags;
            var children = Node.ChildrenArray;
            List<TagApplicationSyntax>? tags = null;
            for (var i = 0; i < children.Length; i++)
            {
                var child = children[i];
                if (child is SyntaxNode node)
                {
                    if (node.Kind == SyntaxKind.TagApplication)
                    {
                        tags ??= [];
                        tags.Add((TagApplicationSyntax)Of(node)!);
                    }
                    else if (node.Kind != SyntaxKind.DocComment)
                    {
                        break;
                    }
                }
                else if (child is not SyntaxToken { Kind: TokenKind.Newline })
                {
                    break;
                }
            }
            return _tags = tags is null ? [] : tags;
        }
    }

    /// <summary>The visibility as the parser sets it: private after <c>private</c>, internal for an
    /// <c>extern</c> function without <c>public</c>, else public.</summary>
    public Visibility Visibility =>
        Token(TokenKind.Private) is not null ? Visibility.Private
        : Token(TokenKind.Extern) is not null && Token(TokenKind.Public) is null ? Visibility.Internal
        : Visibility.Public;
}
