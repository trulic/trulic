using System.Text;
using Trulic.Compiler.Syntax.Tree;

namespace Trulic.Lsp.Refactoring;

/// <summary>The text that a move or an extract takes from its tree, with the comments that go with it. A
/// declaration's text is its node, with its doc comment and its tags; the comments on their own lines directly
/// above it, with no blank line between; and the comments after it on its last line. A comment that a blank
/// line separates from the declaration stays where it is. A clause (<see cref="OfClause"/>) takes no comment
/// from the lines above it.</summary>
internal sealed record RefactorSpan(SyntaxTree Tree, int Start, int End)
{
    public string Text => Tree.Text[Start..End];

    public int StartLine => Tree.GetLocation(Start).Line;

    public int EndLine => Tree.GetLocation(End).Line;

    /// <summary>The offset where the line of <see cref="Start"/> starts.</summary>
    public int LineStart => Tree.Lines.LineStart(StartLine);

    /// <summary>The offset after the line break that ends the line of <see cref="End"/>, or null on the last
    /// line.</summary>
    public int? NextLineStart => EndLine < Tree.Lines.LineCount ? Tree.Lines.LineStart(EndLine + 1) : null;

    /// <summary>True when only spaces and tabs come before the span on its first line.</summary>
    public bool StartsLine => Tree.Text.AsSpan(LineStart, Start - LineStart).IsWhiteSpace();

    /// <summary>True when no token comes after the span on its last line.</summary>
    public bool EndsLine => TokenAfter(End) is null or { Kind: TokenKind.Newline or TokenKind.Eof };

    /// <summary>The span of the top-level <paramref name="declaration"/>, or null when the tree has no node of
    /// its kind at its location.</summary>
    public static RefactorSpan? OfDeclaration(SyntaxTree tree, AstNode declaration) =>
        DeclarationKind(declaration) is { } kind && Node(tree, declaration.Location, kind) is { } node
            ? From(node, commentsAbove: true)
            : null;

    /// <summary>The span of <paramref name="clause"/> and the comments after it on its last line.</summary>
    public static RefactorSpan OfClause(SyntaxNode clause) => From(clause, commentsAbove: false);

    /// <summary>The node of <paramref name="kind"/> that an <c>Ast/</c> record at <paramref name="location"/> was
    /// parsed from.</summary>
    public static SyntaxNode? Node(SyntaxTree tree, SourceLocation location, SyntaxKind kind) =>
        tree.FindNode(location, kind: kind);

    /// <summary>The span's text with each line break between tokens written as <paramref name="lineBreak"/>. A
    /// comment or a string keeps the line breaks inside it.</summary>
    public string TextWith(string lineBreak)
    {
        var text = new StringBuilder(End - Start);
        void Add(SourceSpan span, bool isLineBreak)
        {
            var from = Math.Max(span.Start, Start);
            var to = Math.Min(span.End, End);
            if (from >= to)
                return;
            if (isLineBreak && from == span.Start && to == span.End)
                text.Append(lineBreak);
            else
                text.Append(Tree.Text, from, to - from);
        }

        for (SyntaxToken? token = Tree.FindToken(Start); token is not null && token.FullSpan.Start < End; token = token.NextToken())
        {
            foreach (var trivia in token.LeadingTrivia)
                Add(trivia.Span, trivia.Kind == SyntaxTriviaKind.EndOfLine);
            Add(token.Span, token.Kind == TokenKind.Newline);
            foreach (var trivia in token.TrailingTrivia)
                Add(trivia.Span, trivia.Kind == SyntaxTriviaKind.EndOfLine);
        }
        return text.ToString();
    }

    /// <summary>The change that removes the span. When the span is alone on its lines, the change removes those
    /// lines, and with <paramref name="blankLineAfter"/> one blank line after them. Otherwise it removes the span
    /// and the spaces between it and the code next to it on the line.</summary>
    public TextChange Removal(bool blankLineAfter = true)
    {
        if (StartsLine && EndsLine)
        {
            var end = NextLineStart ?? Tree.Text.Length;
            var blank = EndLine + 1;
            if (blankLineAfter && NextLineStart is not null && IsBlank(blank))
                end = blank < Tree.Lines.LineCount ? Tree.Lines.LineStart(blank + 1) : Tree.Text.Length;
            return new TextChange(new SourceSpan(LineStart, end - LineStart), "");
        }
        if (!EndsLine)
        {
            var next = TokenAfter(End)!;
            return new TextChange(new SourceSpan(Start, next.Span.Start - Start), "");
        }
        var previous = Tree.FindToken(Start).PreviousToken();
        var start = previous?.Span.End ?? Start;
        foreach (var trivia in previous?.TrailingTrivia ?? [])
            if (trivia.Kind != SyntaxTriviaKind.Whitespace)
                start = trivia.Span.End;
        return new TextChange(new SourceSpan(start, End - start), "");
    }

    /// <summary>Inserts <paramref name="text"/> after the span, separated from it by a blank line: at the start
    /// of the next line, or right after the span when code follows it on its line or no line follows.</summary>
    public TextChange InsertAfter(string text)
    {
        var lineBreak = Tree.Lines.LineBreak;
        if (EndsLine && NextLineStart is { } next)
            return TextChange.Insert(next, lineBreak + text + lineBreak);
        return TextChange.Insert(EndsLine ? Tree.Text.Length : End, lineBreak + lineBreak + text + lineBreak);
    }

    /// <summary>The span from the start of the text through its last code or comment.</summary>
    public static RefactorSpan Content(SyntaxTree tree)
    {
        var eof = tree.FindToken(tree.Text.Length);
        var end = 0;
        foreach (var trivia in eof.LeadingTrivia)
            if (trivia.IsComment)
                end = trivia.Span.End;
        for (var token = eof.PreviousToken(); end == 0 && token is not null; token = token.PreviousToken())
        {
            if (token.Kind == TokenKind.Newline)
                continue;
            end = token.Span.End;
            foreach (var trivia in token.TrailingTrivia)
                if (trivia.IsComment)
                    end = trivia.Span.End;
        }
        return new RefactorSpan(tree, 0, end);
    }

    private SyntaxToken? TokenAfter(int offset)
    {
        var token = Tree.FindToken(offset);
        return token.Span.Start >= offset ? token : token.NextToken();
    }

    private bool IsBlank(int line) =>
        line <= Tree.Lines.LineCount
        && Tree.Text.AsSpan(Tree.Lines.LineStart(line), Tree.Lines.LineEnd(line) - Tree.Lines.LineStart(line)).IsWhiteSpace();

    private static RefactorSpan From(SyntaxNode node, bool commentsAbove)
    {
        var first = node.FirstToken()!;
        var start = first.Span.Start;
        if (commentsAbove)
        {
            var trivia = first.LeadingTrivia;
            var i = trivia.Count - 1;
            for (; i >= 0 && trivia[i].Kind != SyntaxTriviaKind.EndOfLine; i--)
                if (trivia[i].IsComment)
                    start = trivia[i].Span.Start;
            // Each step takes the line above when it holds a comment; a blank line ends the walk.
            while (i >= 0)
            {
                int? lineStart = null;
                var j = i - 1;
                for (; j >= 0 && trivia[j].Kind != SyntaxTriviaKind.EndOfLine; j--)
                    if (trivia[j].IsComment)
                        lineStart = trivia[j].Span.Start;
                if (lineStart is not { } comment)
                    break;
                start = comment;
                i = j;
            }
        }

        var last = node.LastToken()!;
        while (last.Kind == TokenKind.Newline && last.PreviousToken() is { } previous && previous.Span.Start >= node.Span.Start)
            last = previous;
        var end = last.Span.End;
        foreach (var trivia in last.TrailingTrivia)
            if (trivia.IsComment)
                end = trivia.Span.End;
        return new RefactorSpan(node.Tree, start, end);
    }

    private static SyntaxKind? DeclarationKind(AstNode declaration) => declaration switch
    {
        ShapeDecl => SyntaxKind.ShapeDeclaration,
        EntityDecl => SyntaxKind.EntityDeclaration,
        UnionDecl => SyntaxKind.UnionDeclaration,
        EnumDecl => SyntaxKind.EnumDeclaration,
        ErrorDecl => SyntaxKind.ErrorDeclaration,
        TraitDecl => SyntaxKind.TraitDeclaration,
        TypeAliasDecl => SyntaxKind.TypeAliasDeclaration,
        FunctionDecl => SyntaxKind.FunctionDeclaration,
        TagDecl => SyntaxKind.TagDeclaration,
        ProjectionDecl => SyntaxKind.ProjectionDeclaration,
        _ => null,
    };
}
