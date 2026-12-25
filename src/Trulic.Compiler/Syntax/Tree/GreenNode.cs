namespace Trulic.Compiler.Syntax.Tree;

/// <summary>An immutable piece of the lossless tree that knows its width but not its position, so one
/// green subtree can sit under any parent. <see cref="SyntaxNode"/> and <see cref="SyntaxToken"/> add the
/// position when a reader walks the tree.</summary>
internal abstract class GreenElement
{
    public abstract int FullWidth { get; }

    public abstract int LeadingWidth { get; }

    public abstract int TrailingWidth { get; }

    /// <summary>Appends the element's own text, trivia included unless the flags leave it out at the
    /// element's two edges.</summary>
    public abstract void WriteTo(System.Text.StringBuilder sb, bool leading, bool trailing);

    /// <summary>Whether the element is a token or holds one. An end-of-file token has no width but still
    /// marks an edge of its parent.</summary>
    public abstract bool HasToken { get; }
}

internal readonly record struct GreenTrivia(SyntaxTriviaKind Kind, string Text);

internal sealed class GreenToken : GreenElement
{
    private static readonly GreenTrivia[] None = [];

    public GreenToken(TokenKind kind, string text, string value, GreenTrivia[]? leading, GreenTrivia[]? trailing)
    {
        Kind = kind;
        Text = text;
        Value = value;
        Leading = leading ?? None;
        Trailing = trailing ?? None;
        LeadingWidth = Width(Leading);
        TrailingWidth = Width(Trailing);
    }

    public TokenKind Kind { get; }

    /// <summary>The token exactly as written.</summary>
    public string Text { get; }

    /// <summary>The token's meaning: a string literal's characters after escapes, a number without digit
    /// separators, an identifier in canonical form.</summary>
    public string Value { get; }

    public GreenTrivia[] Leading { get; }

    public GreenTrivia[] Trailing { get; }

    public override int LeadingWidth { get; }

    public override int TrailingWidth { get; }

    public override int FullWidth => LeadingWidth + Text.Length + TrailingWidth;

    public override bool HasToken => true;

    public override void WriteTo(System.Text.StringBuilder sb, bool leading, bool trailing)
    {
        if (leading)
            foreach (var piece in Leading)
                sb.Append(piece.Text);
        sb.Append(Text);
        if (trailing)
            foreach (var piece in Trailing)
                sb.Append(piece.Text);
    }

    private static int Width(GreenTrivia[] trivia)
    {
        var width = 0;
        foreach (var piece in trivia)
            width += piece.Text.Length;
        return width;
    }
}

internal sealed class GreenNode : GreenElement
{
    private readonly int _fullWidth;
    private readonly int _leadingWidth;
    private readonly int _trailingWidth;
    private readonly bool _hasToken;

    public GreenNode(SyntaxKind kind, GreenElement[] children)
    {
        Kind = kind;
        Children = children;
        var width = 0;
        var first = -1;
        var last = -1;
        var depth = 0;
        for (var i = 0; i < children.Length; i++)
        {
            var child = children[i];
            width += child.FullWidth;
            if (child is GreenNode node) depth = Math.Max(depth, node.Depth);
            if (child.HasToken)
            {
                if (first < 0) first = i;
                last = i;
            }
        }
        _fullWidth = width;
        Depth = depth + 1;
        _hasToken = first >= 0;
        if (_hasToken)
        {
            _leadingWidth = children[first].LeadingWidth;
            _trailingWidth = children[last].TrailingWidth;
        }
    }

    public SyntaxKind Kind { get; }

    public GreenElement[] Children { get; }

    /// <summary>The number of nodes on the longest path down from this one, itself included.</summary>
    public int Depth { get; }

    public override int FullWidth => _fullWidth;

    public override int LeadingWidth => _leadingWidth;

    public override int TrailingWidth => _trailingWidth;

    public override bool HasToken => _hasToken;

    public override void WriteTo(System.Text.StringBuilder sb, bool leading, bool trailing)
    {
        if (!_hasToken)
            return;
        var first = 0;
        while (first < Children.Length && !Children[first].HasToken)
            first++;
        var last = Children.Length - 1;
        while (last >= 0 && !Children[last].HasToken)
            last--;
        for (var i = first; i <= last; i++)
            Children[i].WriteTo(sb, leading || i > first, trailing || i < last);
    }
}
