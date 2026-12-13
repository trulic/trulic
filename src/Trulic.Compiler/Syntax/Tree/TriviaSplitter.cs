namespace Trulic.Compiler.Syntax.Tree;

/// <summary>Divides the text between tokens into trivia and gives each piece an owner. The pieces before
/// the first line break after a token trail that token; every other piece leads the next token. A block
/// comment that spans lines trails whole, and the pieces after it lead the next token. A
/// <see cref="TokenKind.Newline"/> token already ends its line, so it trails nothing.</summary>
internal static class TriviaSplitter
{
    private static readonly char[] LineBreaks = ['\r', '\n'];

    internal sealed record Pieces(GreenTrivia[]?[] Leading, GreenTrivia[]?[] Trailing);

    public static Pieces Split(IReadOnlyList<Token> tokens, string source)
    {
        var leading = new GreenTrivia[]?[tokens.Count];
        var trailing = new GreenTrivia[]?[tokens.Count];
        var previousEnd = 0;
        for (var i = 0; i < tokens.Count; i++)
        {
            var start = tokens[i].Start;
            if (start > previousEnd)
            {
                var pieces = Scan(source, previousEnd, start);
                var trailCount = 0;
                if (i > 0 && tokens[i - 1].Kind != TokenKind.Newline)
                {
                    while (trailCount < pieces.Count && pieces[trailCount].Kind != SyntaxTriviaKind.EndOfLine)
                    {
                        if (pieces[trailCount++] is { Kind: SyntaxTriviaKind.BlockComment } comment
                            && comment.Text.IndexOfAny(LineBreaks) >= 0)
                            break;
                    }
                }
                if (trailCount > 0)
                    trailing[i - 1] = pieces.GetRange(0, trailCount).ToArray();
                if (trailCount < pieces.Count)
                    leading[i] = pieces.GetRange(trailCount, pieces.Count - trailCount).ToArray();
            }
            previousEnd = Math.Max(previousEnd, tokens[i].End);
        }
        return new Pieces(leading, trailing);
    }

    private static List<GreenTrivia> Scan(string source, int start, int end)
    {
        var pieces = new List<GreenTrivia>();
        var pos = start;
        while (pos < end)
        {
            var pieceStart = pos;
            SyntaxTriviaKind kind;
            var c = source[pos];
            if (c is ' ' or '\t')
            {
                while (pos < end && source[pos] is ' ' or '\t')
                    pos++;
                kind = SyntaxTriviaKind.Whitespace;
            }
            else if (c == '\r')
            {
                pos += pos + 1 < end && source[pos + 1] == '\n' ? 2 : 1;
                kind = SyntaxTriviaKind.EndOfLine;
            }
            else if (c == '\n')
            {
                pos++;
                kind = SyntaxTriviaKind.EndOfLine;
            }
            else if (StartsComment(source, pos, end, '/'))
            {
                while (pos < end && source[pos] is not ('\r' or '\n'))
                    pos++;
                kind = SyntaxTriviaKind.LineComment;
            }
            else if (StartsComment(source, pos, end, '*'))
            {
                var close = source.IndexOf("*/", pos + 2, end - pos - 2, StringComparison.Ordinal);
                pos = close < 0 ? end : close + 2;
                kind = SyntaxTriviaKind.BlockComment;
            }
            else
            {
                pos++;
                while (pos < end && !StartsTrivia(source, pos, end))
                    pos++;
                kind = SyntaxTriviaKind.SkippedText;
            }
            pieces.Add(new GreenTrivia(kind, source.Substring(pieceStart, pos - pieceStart)));
        }
        return pieces;
    }

    private static bool StartsComment(string source, int pos, int end, char second) =>
        source[pos] == '/' && pos + 1 < end && source[pos + 1] == second;

    private static bool StartsTrivia(string source, int pos, int end) =>
        source[pos] is ' ' or '\t' or '\r' or '\n'
        || StartsComment(source, pos, end, '/')
        || StartsComment(source, pos, end, '*');
}
