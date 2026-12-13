namespace Trulic.Compiler.Syntax.Tree;

/// <summary>An immutable piece of the lossless tree that knows its width but not its position, so one
/// green subtree can sit under any parent. <see cref="SyntaxNode"/> and <see cref="SyntaxToken"/> add the
/// position when a reader walks the tree.</summary>
internal abstract class GreenElement
{
    public abstract int FullWidth { get; }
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

    public int LeadingWidth { get; }

    public int TrailingWidth { get; }

    public override int FullWidth => LeadingWidth + Text.Length + TrailingWidth;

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

    public GreenNode(SyntaxKind kind, GreenElement[] children)
    {
        Kind = kind;
        Children = children;
        foreach (var child in children)
            _fullWidth += child.FullWidth;
    }

    public SyntaxKind Kind { get; }

    public GreenElement[] Children { get; }

    public override int FullWidth => _fullWidth;
}
