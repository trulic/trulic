using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Syntax.Tree;

/// <summary>The lossless concrete syntax tree of one source text. Every character of <see cref="Text"/>
/// belongs to exactly one token or one piece of trivia, so <c>Root.ToFullString() == Text</c> for any
/// input, including one the parser recovered from.</summary>
public sealed class SyntaxTree
{
    private SyntaxNode? _root;
    private LineMap? _lines;
    private AstSyntaxMap? _astMap;
    private SyntaxToken[]? _tokens;

    internal SyntaxTree(string text, GreenNode green, IReadOnlyList<Diagnostic> diagnostics)
    {
        Text = text;
        Green = green;
        Diagnostics = diagnostics;
    }

    public string Text { get; }

    /// <summary>The lines of <see cref="Text"/>.</summary>
    public LineMap Lines
    {
        get
        {
            if (Volatile.Read(ref _lines) is { } lines)
                return lines;
            var created = new LineMap(Text);
            return Interlocked.CompareExchange(ref _lines, created, null) ?? created;
        }
    }

    /// <summary>The <see cref="SyntaxKind.SourceFile"/> node.</summary>
    public SyntaxNode Root
    {
        get
        {
            if (Volatile.Read(ref _root) is { } root)
                return root;
            var created = new SyntaxNode(this, Green, parent: null, position: 0);
            return Interlocked.CompareExchange(ref _root, created, null) ?? created;
        }
    }

    /// <summary>The lexer's and the parser's diagnostics for <see cref="Text"/>.</summary>
    public IReadOnlyList<Diagnostic> Diagnostics { get; }

    internal GreenNode Green { get; }

    /// <summary>The module the same parse built, when it found no error and the caller asked for it
    /// (<see cref="TrulicParser.TryParseWithTree"/>). The tree keeps the module alive.</summary>
    internal ModuleDecl? Module { get; init; }

    /// <summary>The link between <see cref="Module"/> and this tree, built on first use and published once;
    /// null without a module.</summary>
    internal AstSyntaxMap? AstMap
    {
        get
        {
            if (Module is not { } module)
                return null;
            if (Volatile.Read(ref _astMap) is { } map)
                return map;
            var built = AstSyntaxMap.Build(module, this);
            return Interlocked.CompareExchange(ref _astMap, built, null) ?? built;
        }
    }

    public static SyntaxTree Parse(string text) => TrulicParser.ParseSyntaxTree(text);

    /// <inheritdoc cref="LineMap.GetLocation"/>
    public SourceLocation GetLocation(int offset) => Lines.GetLocation(offset);

    /// <inheritdoc cref="LineMap.GetOffset"/>
    public int GetOffset(SourceLocation location) => Lines.GetOffset(location);

    /// <summary>The token whose text or trivia holds <paramref name="offset"/>; the end-of-file token at the
    /// end of the text.</summary>
    public SyntaxToken FindToken(int offset)
    {
        var current = Root;
        while (true)
        {
            var children = current.ChildrenArray;
            if (children.Length == 0)
                return Tokens[0];
            int low = 0, high = children.Length - 1;
            while (low < high)
            {
                var mid = (low + high + 1) >> 1;
                if (children[mid].Position <= offset)
                    low = mid;
                else
                    high = mid - 1;
            }
            SyntaxElement? chosen = null;
            for (var i = low; i >= 0; i--)
            {
                if (children[i].GreenElement.HasToken)
                {
                    chosen = children[i];
                    break;
                }
            }
            if (chosen is null)
            {
                for (var i = low + 1; i < children.Length; i++)
                {
                    if (children[i].GreenElement.HasToken)
                    {
                        chosen = children[i];
                        break;
                    }
                }
            }
            if (chosen is SyntaxToken token)
                return token;
            if (chosen is SyntaxNode next)
                current = next;
            else
                return Tokens[0];
        }
    }

    /// <summary>The token whose text starts at <paramref name="start"/>, or null. With
    /// <see cref="FindNode"/>, the bridge from an <c>Ast/</c> location to the tree.</summary>
    public SyntaxToken? FindToken(SourceLocation start)
    {
        var offset = GetOffset(start);
        return offset >= 0 && FindToken(offset) is { } token && token.Span.Start == offset ? token : null;
    }

    /// <summary>The node that an <c>Ast/</c> record at <paramref name="start"/> was parsed from: the
    /// outermost node whose first token starts at <paramref name="start"/>, of <paramref name="kind"/> when
    /// given, and ending at <paramref name="end"/> when given. A declaration or a verify block starts at its
    /// doc comment, so with no such node, a node of <paramref name="kind"/> that holds the token at
    /// <paramref name="start"/> as its own child matches too. Null when no node matches. This is the one
    /// bridge from an <c>Ast/</c> location to the tree; it goes when the <c>Ast/</c> records go.</summary>
    public SyntaxNode? FindNode(SourceLocation start, SourceLocation? end = null, SyntaxKind? kind = null)
    {
        var offset = GetOffset(start);
        if (offset < 0)
            return null;
        var endOffset = end is null ? -1 : GetOffset(end);
        if (end is not null && endOffset < 0)
            return null;
        var token = FindToken(offset);
        if (token.Span.Start != offset)
            return null;
        SyntaxNode? found = null;
        for (var node = token.Parent; node is not null && node.Span.Start == offset; node = node.Parent)
        {
            if ((kind is null || node.Kind == kind) && (end is null || node.Span.End == endOffset))
                found = node;
        }
        if (found is null && kind is not null && token.Parent is { } parent && parent.Kind == kind
            && (end is null || parent.Span.End == endOffset))
            found = parent;
        return found;
    }

    /// <summary>The innermost node whose <see cref="SyntaxElement.Span"/> holds <paramref name="span"/>.
    /// A node's span excludes its trivia. Null when no node's span holds <paramref name="span"/>, for example
    /// when the span starts in the whitespace before the first token.</summary>
    public SyntaxNode? FindCoveringNode(SourceSpan span)
    {
        for (SyntaxNode? node = FindToken(span.Start).Parent ?? Root; node is not null; node = node.Parent)
            if (node.Span.Start <= span.Start && span.End <= node.Span.End)
                return node;
        return null;
    }

    internal SyntaxToken[] Tokens
    {
        get
        {
            if (Volatile.Read(ref _tokens) is { } tokens)
                return tokens;
            var built = Root.DescendantTokens().ToArray();
            return Interlocked.CompareExchange(ref _tokens, built, null) ?? built;
        }
    }

    /// <summary>The index of <paramref name="token"/> in <see cref="Tokens"/>.</summary>
    internal int IndexOf(SyntaxToken token)
    {
        var tokens = Tokens;
        int low = 0, high = tokens.Length - 1;
        while (low <= high)
        {
            var mid = (low + high) / 2;
            var position = tokens[mid].Position;
            if (position == token.Position)
            {
                // A zero-width token shares its position with the token after it.
                while (mid > 0 && tokens[mid - 1].Position == position) mid--;
                while (!ReferenceEquals(tokens[mid], token) && mid + 1 < tokens.Length && tokens[mid + 1].Position == position) mid++;
                return mid;
            }
            if (position < token.Position)
                low = mid + 1;
            else
                high = mid - 1;
        }
        return -1;
    }
}
