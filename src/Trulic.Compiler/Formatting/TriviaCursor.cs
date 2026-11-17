using System.Collections.Generic;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Ast;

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

    // An else prefix belongs inside its braces even when outer code shares its line.
    private readonly Dictionary<SourceLocation, List<TriviaToken>> _elseLeading = new();

    public TriviaCursor(IReadOnlyList<TriviaToken> trivia, IReadOnlyList<Token> tokens)
    {
        foreach (var t in trivia)
        {
            if (t.Kind != TriviaKind.BlankLine && ElsePrefix(t, tokens) is { } opening)
            {
                if (!_elseLeading.TryGetValue(opening, out var prefix))
                    _elseLeading[opening] = prefix = new List<TriviaToken>();
                prefix.Add(t);
            }
            else if (t.Kind != TriviaKind.BlankLine && HasCodeBefore(t, tokens))
            {
                // trailing: real code precedes it on the same line
                if (!_trailing.TryGetValue(t.Line, out var onLine))
                    _trailing[t.Line] = onLine = new List<TriviaToken>();
                onLine.Add(t);
            }
            else
                _leading.Add(t);
        }
    }

    private static SourceLocation? ElsePrefix(TriviaToken trivia, IReadOnlyList<Token> tokens)
    {
        var previous = trivia.NextTokenIndex - 1;
        while (previous >= 0 && tokens[previous].Kind == TokenKind.Newline)
            previous--;
        if (previous < 0 || tokens[previous].Kind != TokenKind.LBrace)
            return null;
        var opening = tokens[previous--];
        while (previous >= 0 && tokens[previous].Kind == TokenKind.Newline)
            previous--;
        return previous >= 0 && tokens[previous].Kind == TokenKind.Else
            ? new SourceLocation(opening.Line, opening.Column) : null;
    }

    public List<LeadingLine> TakeElseLeading(SourceLocation opening)
    {
        if (!_elseLeading.TryGetValue(opening, out var prefix))
            return new List<LeadingLine>();
        _elseLeading.Remove(opening);
        return Render(prefix);
    }

    /// <summary>
    /// Parentheses have no AST node, so find the written opening brace between
    /// the branches rather than at the else expression's first token.
    /// </summary>
    public List<LeadingLine> TakeElseLeadingBetween(SourceLocation after, SourceLocation before)
    {
        foreach (var opening in _elseLeading.Keys)
            if (Before(after, opening) && Before(opening, before))
                return TakeElseLeading(opening);
        return new List<LeadingLine>();
    }

    private static bool Before(SourceLocation left, SourceLocation right) =>
        left.Line < right.Line || (left.Line == right.Line && left.Column < right.Column);

    /// <summary>
    /// True when real code precedes the trivia on its own line — the token
    /// immediately before it in the stream (<c>NextTokenIndex - 1</c>) is a
    /// non-newline token on the same line. Code that appears <em>after</em> the
    /// trivia on the same line (e.g. <c>/*c*/ trait A</c>) does not make it
    /// trailing, so such a comment stays leading.
    /// </summary>
    private static bool HasCodeBefore(TriviaToken t, IReadOnlyList<Token> tokens)
    {
        var prev = t.NextTokenIndex - 1;
        if (prev < 0 || prev >= tokens.Count)
            return false;
        var before = tokens[prev];
        return before.Kind is not (TokenKind.Newline or TokenKind.Eof) && before.Line == t.Line;
    }

    /// <summary>
    /// Consumes every leading entry up to and including <paramref name="line"/>,
    /// returning the rendered lines with blank runs collapsed to one. A leading
    /// entry that shares <paramref name="line"/> sits at the line's start (a
    /// comment with code before it is classified trailing, not leading), so it
    /// always precedes the construct on that line and attaches to it.
    /// </summary>
    public List<LeadingLine> TakeLeadingBefore(int line)
    {
        var raw = new List<TriviaToken>();
        while (_pos < _leading.Count && _leading[_pos].Line <= line)
            raw.Add(_leading[_pos++]);
        return Render(raw);
    }

    /// <summary>
    /// True when a comment not yet taken sits on a line from
    /// <paramref name="fromLine"/> to <paramref name="toLine"/>, leading or
    /// trailing. Takes nothing. A printer that would fold those lines into one
    /// asks first, so a comment never loses its line.
    /// </summary>
    public bool HasCommentBetween(int fromLine, int toLine)
    {
        for (var i = _pos; i < _leading.Count && _leading[i].Line <= toLine; i++)
            if (_leading[i].Kind != TriviaKind.BlankLine && _leading[i].Line >= fromLine)
                return true;
        foreach (var line in _trailing.Keys)
            if (line >= fromLine && line <= toLine)
                return true;
        foreach (var prefix in _elseLeading.Values)
            foreach (var comment in prefix)
                if (comment.Line >= fromLine && comment.Line <= toLine)
                    return true;
        return false;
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
