using System.Collections.Generic;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Formatting;

/// <summary>
/// One rendered leading-trivia line: a blank-line separator or a comment.
/// </summary>
internal readonly struct LeadingLine
{
    public readonly bool IsBlank;
    public readonly Doc Content;

    private LeadingLine(bool isBlank, Doc content)
    {
        IsBlank = isBlank;
        Content = content;
    }

    public static readonly LeadingLine Blank = new(true, Doc.Nil);
    public static LeadingLine Comment(Doc doc) => new(false, doc);
}

/// <summary>
/// Re-attaches the lexer's side-channel comment trivia to the AST during the
/// formatting walk (#216). Comments classify as:
/// <list type="bullet">
/// <item><b>trailing</b> — a comment sharing a source line with code before it;
/// fetched by line via <see cref="TakeTrailing"/>.</item>
/// <item><b>leading / standalone</b> — a comment (and the blank lines around it)
/// on its own line; consumed in source order via <see cref="TakeLeadingBefore"/>
/// as the walk reaches the node the trivia precedes.</item>
/// </list>
/// Doc comments (<c>///</c>) are real tokens carried on the AST nodes, not
/// trivia, and are emitted by the visitor directly.
/// </summary>
internal sealed class TriviaCursor
{
    // Blank-line markers and non-trailing comments, in source order.
    private readonly List<TriviaToken> _leading = new();
    private int _pos;

    // Trailing comments keyed by the source line they sit on. A line can carry
    // more than one (e.g. `X: Integer // a /* b */`), kept in source order.
    private readonly Dictionary<int, List<TriviaToken>> _trailing = new();

    public TriviaCursor(IReadOnlyList<TriviaToken> trivia, IReadOnlyList<Token> tokens)
    {
        var codeLines = new HashSet<int>();
        foreach (var t in tokens)
        {
            if (t.Kind is not (TokenKind.Newline or TokenKind.Eof))
                codeLines.Add(t.Line);
        }

        foreach (var t in trivia)
        {
            if (t.Kind != TriviaKind.BlankLine && codeLines.Contains(t.Line))
            {
                // trailing: shares a line with code before it
                if (!_trailing.TryGetValue(t.Line, out var onLine))
                    _trailing[t.Line] = onLine = new List<TriviaToken>();
                onLine.Add(t);
            }
            else
                _leading.Add(t);
        }
    }

    /// <summary>
    /// Consumes every leading entry positioned strictly before
    /// <paramref name="line"/>, returning the rendered lines with blank runs
    /// collapsed to one.
    /// </summary>
    public List<LeadingLine> TakeLeadingBefore(int line)
    {
        var raw = new List<TriviaToken>();
        while (_pos < _leading.Count && _leading[_pos].Line < line)
            raw.Add(_leading[_pos++]);
        return Render(raw);
    }

    /// <summary>Consumes all remaining leading trivia (module / block tail).</summary>
    public List<LeadingLine> TakeRemainingLeading()
    {
        var raw = new List<TriviaToken>();
        while (_pos < _leading.Count)
            raw.Add(_leading[_pos++]);
        return Render(raw);
    }

    /// <summary>
    /// Returns the trailing comment(s) on <paramref name="line"/> as a Doc, or
    /// null. Multiple comments on the line are joined by a single space.
    /// Consumes them so they are not emitted twice.
    /// </summary>
    public Doc? TakeTrailing(int line)
    {
        if (_trailing.TryGetValue(line, out var onLine))
        {
            _trailing.Remove(line);
            var rendered = new List<Doc>(onLine.Count);
            foreach (var t in onLine)
                rendered.Add(RenderComment(t));
            return Doc.Join(Doc.Text(" "), rendered);
        }
        return null;
    }

    private static List<LeadingLine> Render(List<TriviaToken> raw)
    {
        var result = new List<LeadingLine>(raw.Count);
        var lastWasBlank = false;
        foreach (var t in raw)
        {
            if (t.Kind == TriviaKind.BlankLine)
            {
                if (lastWasBlank)
                    continue; // collapse runs of 2+ blanks to one
                result.Add(LeadingLine.Blank);
                lastWasBlank = true;
            }
            else
            {
                result.Add(LeadingLine.Comment(RenderComment(t)));
                lastWasBlank = false;
            }
        }
        return result;
    }

    private static Doc RenderComment(TriviaToken t) =>
        t.Kind == TriviaKind.BlockComment
            ? Doc.Text("/*" + t.Value + "*/")
            : Doc.Text("//" + t.Value);
}
