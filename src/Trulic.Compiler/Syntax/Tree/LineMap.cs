namespace Trulic.Compiler.Syntax.Tree;

/// <summary>The lines of a text, as the lexer counts them: from 1, one column per UTF-16 character, with
/// <c>\r\n</c>, <c>\r</c>, and <c>\n</c> each ending a line.</summary>
public sealed class LineMap
{
    private readonly int[] _lineStarts;

    public LineMap(string text)
    {
        Text = text ?? throw new ArgumentNullException(nameof(text));
        (_lineStarts, LineBreak) = ScanLines(text);
    }

    public string Text { get; }

    public int LineCount => _lineStarts.Length;

    /// <summary>The text's first line break, or <c>\n</c> when it has none. An edit that adds a line
    /// writes this line break.</summary>
    public string LineBreak { get; }

    public SourceLocation GetLocation(int offset)
    {
        var line = Array.BinarySearch(_lineStarts, offset);
        if (line < 0)
            line = ~line - 1;
        return new SourceLocation(line + 1, offset - _lineStarts[line] + 1);
    }

    /// <summary>The offset of <paramref name="location"/>, or -1 when the text has no such line, or the
    /// column is past the end of its line.</summary>
    public int GetOffset(SourceLocation location)
    {
        if (location.Line < 1 || location.Line > _lineStarts.Length || location.Column < 1)
            return -1;
        var offset = _lineStarts[location.Line - 1] + location.Column - 1;
        return offset <= LineEnd(location.Line) ? offset : -1;
    }

    /// <summary>The offset where <paramref name="line"/> starts.</summary>
    public int LineStart(int line) => _lineStarts[line - 1];

    /// <summary>The offset of the line break that ends <paramref name="line"/>, or the text's length on the
    /// last line.</summary>
    public int LineEnd(int line)
    {
        if (line >= _lineStarts.Length)
            return Text.Length;
        var next = _lineStarts[line];
        return next >= 2 && Text[next - 2] == '\r' && Text[next - 1] == '\n' ? next - 2 : next - 1;
    }

    private static (int[] Starts, string LineBreak) ScanLines(string text)
    {
        var starts = new List<int>(Math.Max(16, text.Length / 32)) { 0 };
        string? firstBreak = null;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (c == '\r')
            {
                if (i + 1 < text.Length && text[i + 1] == '\n')
                {
                    firstBreak ??= "\r\n";
                    i++;
                }
                else
                {
                    firstBreak ??= "\r";
                }
                starts.Add(i + 1);
            }
            else if (c == '\n')
            {
                firstBreak ??= "\n";
                starts.Add(i + 1);
            }
        }
        return (starts.ToArray(), firstBreak ?? "\n");
    }
}
