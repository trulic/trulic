using System.Collections.Generic;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Formatting;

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

internal sealed class TriviaCursor
{
    // Blank-line markers and non-trailing comments, in source order.
    private readonly List<TriviaToken> _leading = new();
    private int _pos;

    private readonly Dictionary<int, List<TriviaToken>> _trailing = new();

    public TriviaCursor(IReadOnlyList<TriviaToken> trivia, IReadOnlyList<Token> tokens)
    {
        foreach (var t in trivia)
        {
            if (t.Kind != TriviaKind.BlankLine && HasCodeBefore(t, tokens))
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

    private static bool HasCodeBefore(TriviaToken t, IReadOnlyList<Token> tokens)
    {
        var prev = t.NextTokenIndex - 1;
        if (prev < 0 || prev >= tokens.Count)
            return false;
        var before = tokens[prev];
        return before.Kind is not (TokenKind.Newline or TokenKind.Eof) && before.Line == t.Line;
    }

    public List<LeadingLine> TakeLeadingBefore(int line)
    {
        var raw = new List<TriviaToken>();
        while (_pos < _leading.Count && _leading[_pos].Line <= line)
            raw.Add(_leading[_pos++]);
        return Render(raw);
    }

    public bool HasCommentBetween(int fromLine, int toLine)
    {
        for (var i = _pos; i < _leading.Count && _leading[i].Line <= toLine; i++)
            if (_leading[i].Kind != TriviaKind.BlankLine && _leading[i].Line >= fromLine)
                return true;
        foreach (var line in _trailing.Keys)
            if (line >= fromLine && line <= toLine)
                return true;
        return false;
    }

    public List<LeadingLine> TakeRemainingLeading()
    {
        var raw = new List<TriviaToken>();
        while (_pos < _leading.Count)
            raw.Add(_leading[_pos++]);
        return Render(raw);
    }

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
