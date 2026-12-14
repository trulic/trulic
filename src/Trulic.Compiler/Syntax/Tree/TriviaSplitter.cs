namespace Trulic.Compiler.Syntax.Tree;

/// <summary>Divides the text between tokens into trivia and gives each piece an owner. The pieces before
/// the first line break after a token trail that token; every other piece leads the next token. A block
/// comment that spans lines trails whole, and the pieces after it lead the next token. A
/// <see cref="TokenKind.Newline"/> token already ends its line, so it trails nothing.</summary>
internal static class TriviaSplitter
{
    private static readonly char[] LineBreaks = ['\r', '\n'];
    private static readonly GreenTrivia[] SingleSpace = [new(SyntaxTriviaKind.Whitespace, " ")];
    private static readonly GreenTrivia[] TwoSpaces = [new(SyntaxTriviaKind.Whitespace, "  ")];
    private static readonly GreenTrivia[] FourSpaces = [new(SyntaxTriviaKind.Whitespace, "    ")];
    private static readonly GreenTrivia[] SixSpaces = [new(SyntaxTriviaKind.Whitespace, "      ")];
    private static readonly GreenTrivia[] EightSpaces = [new(SyntaxTriviaKind.Whitespace, "        ")];
    private static readonly GreenTrivia[] TenSpaces = [new(SyntaxTriviaKind.Whitespace, "          ")];
    private static readonly GreenTrivia[] TwelveSpaces = [new(SyntaxTriviaKind.Whitespace, "            ")];
    private static readonly GreenTrivia[] SixteenSpaces = [new(SyntaxTriviaKind.Whitespace, "                ")];
    private static readonly GreenTrivia[] Lf = [new(SyntaxTriviaKind.EndOfLine, "\n")];
    private static readonly GreenTrivia[] CrLf = [new(SyntaxTriviaKind.EndOfLine, "\r\n")];
    private static readonly GreenTrivia[] Cr = [new(SyntaxTriviaKind.EndOfLine, "\r")];
    private static readonly GreenTrivia[] Tab = [new(SyntaxTriviaKind.Whitespace, "\t")];

    internal sealed record Pieces(GreenTrivia[]?[] Leading, GreenTrivia[]?[] Trailing);

    public static Pieces Split(IReadOnlyList<Token> tokens, string source)
    {
        var count = tokens.Count;
        var leading = new GreenTrivia[]?[count];
        var trailing = new GreenTrivia[]?[count];
        var pieces = new List<GreenTrivia>(8);
        var previousEnd = 0;
        for (var i = 0; i < count; i++)
        {
            var start = tokens[i].Start;
            if (start > previousEnd)
            {
                // Fast path: single-space gap between two non-newline tokens (most common case in source).
                if (start - previousEnd == 1 && source[previousEnd] == ' ')
                {
                    if (i > 0 && tokens[i - 1].Kind != TokenKind.Newline)
                        trailing[i - 1] = SingleSpace;
                    else
                        leading[i] = SingleSpace;
                }
                else
                {
                    pieces.Clear();
                    Scan(source, previousEnd, start, pieces);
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
                        trailing[i - 1] = Slice(pieces, 0, trailCount);
                    if (trailCount < pieces.Count)
                        leading[i] = Slice(pieces, trailCount, pieces.Count - trailCount);
                }
            }
            previousEnd = Math.Max(previousEnd, tokens[i].End);
        }
        return new Pieces(leading, trailing);
    }

    private static GreenTrivia[] Slice(List<GreenTrivia> pieces, int offset, int length)
    {
        if (length == 1)
        {
            var single = pieces[offset];
            if (single.Kind == SyntaxTriviaKind.Whitespace)
            {
                return single.Text switch
                {
                    " " => SingleSpace,
                    "  " => TwoSpaces,
                    "    " => FourSpaces,
                    "      " => SixSpaces,
                    "        " => EightSpaces,
                    "          " => TenSpaces,
                    "            " => TwelveSpaces,
                    "                " => SixteenSpaces,
                    "\t" => Tab,
                    _ => [single],
                };
            }
            if (single.Kind == SyntaxTriviaKind.EndOfLine)
            {
                return single.Text switch
                {
                    "\n" => Lf,
                    "\r\n" => CrLf,
                    "\r" => Cr,
                    _ => [single],
                };
            }
            return [single];
        }
        var arr = new GreenTrivia[length];
        for (var i = 0; i < length; i++)
            arr[i] = pieces[offset + i];
        return arr;
    }

    private static void Scan(string source, int start, int end, List<GreenTrivia> pieces)
    {
        var pos = start;
        while (pos < end)
        {
            var pieceStart = pos;
            SyntaxTriviaKind kind;
            string text;
            var c = source[pos];
            if (c is ' ' or '\t')
            {
                while (pos < end && source[pos] is ' ' or '\t')
                    pos++;
                kind = SyntaxTriviaKind.Whitespace;
                text = InternWhitespace(source, pieceStart, pos - pieceStart);
            }
            else if (c == '\r')
            {
                if (pos + 1 < end && source[pos + 1] == '\n')
                {
                    pos += 2;
                    text = "\r\n";
                }
                else
                {
                    pos++;
                    text = "\r";
                }
                kind = SyntaxTriviaKind.EndOfLine;
            }
            else if (c == '\n')
            {
                pos++;
                kind = SyntaxTriviaKind.EndOfLine;
                text = "\n";
            }
            else if (StartsComment(source, pos, end, '/'))
            {
                while (pos < end && source[pos] is not ('\r' or '\n'))
                    pos++;
                kind = SyntaxTriviaKind.LineComment;
                text = source.Substring(pieceStart, pos - pieceStart);
            }
            else if (StartsComment(source, pos, end, '*'))
            {
                var close = source.IndexOf("*/", pos + 2, end - pos - 2, StringComparison.Ordinal);
                pos = close < 0 ? end : close + 2;
                kind = SyntaxTriviaKind.BlockComment;
                text = source.Substring(pieceStart, pos - pieceStart);
            }
            else
            {
                pos++;
                while (pos < end && !StartsTrivia(source, pos, end))
                    pos++;
                kind = SyntaxTriviaKind.SkippedText;
                text = source.Substring(pieceStart, pos - pieceStart);
            }
            pieces.Add(new GreenTrivia(kind, text));
        }
    }

    private static string InternWhitespace(string source, int start, int length)
    {
        if (length == 1)
            return source[start] == ' ' ? " " : "\t";
        if (source[start] == ' ' && length is 2 or 4 or 6 or 8 or 10 or 12 or 16)
        {
            for (var i = 1; i < length; i++)
                if (source[start + i] != ' ')
                    return source.Substring(start, length);
            return length switch
            {
                2 => "  ",
                4 => "    ",
                6 => "      ",
                8 => "        ",
                10 => "          ",
                12 => "            ",
                _ => "                ",
            };
        }
        return source.Substring(start, length);
    }

    private static bool StartsComment(string source, int pos, int end, char second) =>
        source[pos] == '/' && pos + 1 < end && source[pos + 1] == second;

    private static bool StartsTrivia(string source, int pos, int end) =>
        source[pos] is ' ' or '\t' or '\r' or '\n'
        || StartsComment(source, pos, end, '/')
        || StartsComment(source, pos, end, '*');
}
