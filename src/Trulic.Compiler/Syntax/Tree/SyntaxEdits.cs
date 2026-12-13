namespace Trulic.Compiler.Syntax.Tree;

/// <summary>The <see cref="TextChange"/> shapes that a code fix makes from the tree. A fix locates the text it
/// changes through the tree, not through a line split or a token scan. A helper that removes text keeps
/// each comment in it, or refuses and returns null. A doc comment is a comment here too, also when it is
/// part of the declaration that the helper removes.</summary>
public static class SyntaxEdits
{
    public static TextChange Replace(SyntaxElement element, string text) => new(element.Span, text);

    /// <summary>The spaces and tabs at the start of the line where <paramref name="element"/> starts.</summary>
    public static string Indentation(SyntaxElement element)
    {
        var text = element.Tree.Text;
        var start = LineStart(element);
        var end = start;
        while (end < text.Length && text[end] is ' ' or '\t')
            end++;
        return text.Substring(start, end - start);
    }

    /// <summary>The offset where the line of <paramref name="element"/> starts.</summary>
    public static int LineStart(SyntaxElement element) => element.Tree.Lines.LineStart(element.Location.Line);

    /// <summary>True when only spaces and tabs come before <paramref name="element"/> on its line.</summary>
    public static bool StartsLine(SyntaxElement element)
    {
        var text = element.Tree.Text;
        for (var i = LineStart(element); i < element.Span.Start; i++)
            if (text[i] is not (' ' or '\t'))
                return false;
        return true;
    }

    /// <summary>True when no token comes after <paramref name="element"/> on its line. A comment can.</summary>
    public static bool EndsLine(SyntaxElement element) =>
        LastToken(element)?.NextToken() is null or { Kind: TokenKind.Newline or TokenKind.Eof };

    /// <summary>Removes <paramref name="node"/>. When the node is alone on its lines, the change removes
    /// those lines (<see cref="RemoveLines"/>); otherwise it removes only the node's text. Refuses with null
    /// when a comment or a doc comment is on a line the node spans, so the change never drops a comment or
    /// leaves one on another construct's line.</summary>
    public static TextChange? Remove(SyntaxNode node)
    {
        var lines = node.Tree.Lines;
        if (HoldsComment(node.Tree, LineStart(node), lines.LineEnd(node.EndLocation.Line)))
            return null;
        return StartsLine(node) && EndsLine(node)
            ? RemoveLines([node])
            : new TextChange(node.Span, "");
    }

    /// <summary>Removes the lines that hold <paramref name="nodes"/>: from the start of the first node's
    /// line through the line break after the last node. Blank lines between the nodes go too. Refuses with
    /// null when these lines hold a token outside the nodes, other than a line break, or hold a comment or
    /// a doc comment.</summary>
    public static TextChange? RemoveLines(IReadOnlyList<SyntaxNode> nodes)
    {
        if (nodes is null) throw new ArgumentNullException(nameof(nodes));
        if (nodes.Count == 0)
            return null;
        var sorted = nodes.OrderBy(n => n.Span.Start).ToList();
        var first = sorted[0];
        var last = sorted.OrderByDescending(n => n.Span.End).First();
        if (!StartsLine(first) || !EndsLine(last) || first.FirstToken() is not { } firstToken)
            return null;
        var tree = first.Tree;
        var start = LineStart(first);
        var after = last.LastToken()!.NextToken();
        var end = after is { Kind: TokenKind.Newline } ? after.Span.End : after?.Span.Start ?? tree.Text.Length;
        for (var token = firstToken; token is not null && token.Span.Start < end; token = token.NextToken())
        {
            if (token.Kind != TokenKind.Newline
                && !sorted.Any(n => n.Span.Start <= token.Span.Start && token.Span.End <= n.Span.End))
                return null;
        }
        if (HoldsComment(tree, start, end))
            return null;
        return new TextChange(new SourceSpan(start, end - start), "");
    }

    /// <summary>Inserts <paramref name="text"/> as a new line before the line of <paramref name="anchor"/>,
    /// after <paramref name="indentation"/> (by default the anchor's) and ended with the file's line break.
    /// Null when a token comes before the anchor on its line.</summary>
    public static TextChange? InsertLineBefore(SyntaxElement anchor, string text, string? indentation = null) =>
        StartsLine(anchor)
            ? TextChange.Insert(LineStart(anchor), (indentation ?? Indentation(anchor)) + text + anchor.Tree.Lines.LineBreak)
            : null;

    /// <summary>Inserts <paramref name="text"/> as a new line after the line where <paramref name="anchor"/>
    /// ends, after <paramref name="indentation"/> (by default the anchor's). Each comment after the anchor
    /// stays on the anchor's line, also at the end of the file. Null when a token comes after the anchor on
    /// its line.</summary>
    public static TextChange? InsertLineAfter(SyntaxElement anchor, string text, string? indentation = null)
    {
        if (!EndsLine(anchor) || LastToken(anchor) is not { } last)
            return null;
        var indent = indentation ?? Indentation(anchor);
        var lineBreak = anchor.Tree.Lines.LineBreak;
        return last.NextToken() is { Kind: TokenKind.Newline } newline
            ? TextChange.Insert(newline.Span.End, indent + text + lineBreak)
            : TextChange.Insert(LineEnd(anchor), lineBreak + indent + text);
    }

    /// <summary>The offset after <paramref name="anchor"/> and the run of comments after it: before the
    /// line break, or before the next token when code follows on the line. A block comment that spans lines
    /// does not end the run, so the offset never comes between two comments that share a line. Text inserted
    /// here with a leading line break leaves each of these comments on the anchor's line.</summary>
    public static int LineEnd(SyntaxElement anchor)
    {
        var last = LastToken(anchor) ?? throw new ArgumentException("The anchor has no token.", nameof(anchor));
        var next = last.NextToken();
        // The line break, or with no line break the end-of-file token, can own comments after the anchor's
        // own trailing trivia.
        if (next is { Kind: TokenKind.Newline or TokenKind.Eof })
            return next.Span.Start;
        return Math.Max(last.FullSpan.End, CommentRunEnd(anchor));
    }

    /// <summary>The offset after <paramref name="anchor"/> and the run of comments after it on its line: the end
    /// of the last of these comments, or of the anchor when none follows. The run holds the anchor's trailing
    /// comments and the comments that the next token owns before its line break, such as those of a line break
    /// that follows a block comment with a line break inside.</summary>
    public static int CommentRunEnd(SyntaxElement anchor)
    {
        var last = LastToken(anchor) ?? throw new ArgumentException("The anchor has no token.", nameof(anchor));
        var end = last.Span.End;
        foreach (var trivia in last.TrailingTrivia)
            if (trivia.IsComment)
                end = trivia.Span.End;
        foreach (var trivia in last.NextToken()?.LeadingTrivia ?? [])
        {
            if (trivia.Kind == SyntaxTriviaKind.EndOfLine)
                break;
            if (trivia.IsComment)
                end = trivia.Span.End;
        }
        return end;
    }

    /// <summary>The first comment that overlaps <c>[start, end)</c>, or null.</summary>
    public static SyntaxTrivia? CommentIn(SyntaxTree tree, int start, int end)
    {
        if (tree is null) throw new ArgumentNullException(nameof(tree));
        for (SyntaxToken? token = tree.FindToken(start); token is not null && token.Position < end; token = token.NextToken())
        {
            foreach (var trivia in token.LeadingTrivia.Concat(token.TrailingTrivia))
                if (trivia.IsComment && trivia.Span.Start < end && trivia.Span.End > start)
                    return trivia;
        }
        return null;
    }

    /// <summary>True when a comment or a doc comment overlaps <c>[start, end)</c>.</summary>
    private static bool HoldsComment(SyntaxTree tree, int start, int end)
    {
        if (CommentIn(tree, start, end) is not null)
            return true;
        for (SyntaxToken? token = tree.FindToken(start); token is not null && token.Position < end; token = token.NextToken())
            if (token.Kind == TokenKind.DocComment && token.Span.Start < end && token.Span.End > start)
                return true;
        return false;
    }

    private static SyntaxToken? LastToken(SyntaxElement element) =>
        element as SyntaxToken ?? ((SyntaxNode)element).LastToken();
}
