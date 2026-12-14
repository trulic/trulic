namespace Trulic.Compiler.Syntax.Tree;

/// <summary>Records the parser's node boundaries as a flat list of events and builds the green tree from
/// them once parsing ends. A list makes speculation cheap to undo (truncate it) and lets a production wrap
/// a node it has already parsed (insert a start event at a checkpoint).</summary>
internal sealed class SyntaxTreeBuilder
{
    private readonly List<Event> _events = [];
    private readonly List<int> _open = [];

    /// <summary>The number of open nodes.</summary>
    public int Depth => _open.Count;

    public void Open(SyntaxKind kind)
    {
        _open.Add(_events.Count);
        _events.Add(Event.Start(kind));
    }

    public void Close()
    {
        _open.RemoveAt(_open.Count - 1);
        _events.Add(Event.Finish);
    }

    /// <summary>Closes open nodes until <paramref name="depth"/> remain.</summary>
    public void CloseTo(int depth)
    {
        while (_open.Count > depth)
            Close();
    }

    public void Token(int index) => _events.Add(Event.TokenAt(index));

    /// <summary>A position in the events to open a node at later, with <see cref="OpenAt"/>.</summary>
    public int Checkpoint() => _events.Count;

    /// <summary>Opens a node that starts at <paramref name="checkpoint"/>, so the elements recorded since
    /// then become its first children. Every node open at the checkpoint is still open.</summary>
    public void OpenAt(int checkpoint, SyntaxKind kind)
    {
        _events.Insert(checkpoint, Event.Start(kind));
        _open.Add(checkpoint);
    }

    /// <summary>Changes the kind of the innermost open node.</summary>
    public void Retag(SyntaxKind kind) => _events[_open[_open.Count - 1]] = Event.Start(kind);

    /// <summary>Changes the kind of the node closed last.</summary>
    public void RetagLastClosed(SyntaxKind kind)
    {
        var start = StartOfLastClosed();
        if (start >= 0)
            _events[start] = Event.Start(kind);
    }

    /// <summary>Removes the node closed last and keeps its children in its place: a sign folds into the
    /// numeric literal pattern after it.</summary>
    public void UnwrapLastClosed()
    {
        var start = StartOfLastClosed();
        if (start < 0)
            return;
        _events.RemoveAt(_events.Count - 1);
        _events.RemoveAt(start);
    }

    /// <summary>Moves the start of the node closed last back to <paramref name="checkpoint"/>, so the
    /// elements recorded between the two join it: a declaration takes the doc comment and modifiers its
    /// caller parsed first.</summary>
    public void AbsorbLeading(int checkpoint)
    {
        var start = StartOfLastClosed();
        if (start <= checkpoint)
            return;
        var startEvent = _events[start];
        _events.RemoveAt(start);
        _events.Insert(checkpoint, startEvent);
    }

    /// <summary>Moves the token recorded last into the node closed just before it: a statement takes its
    /// terminating <c>;</c>.</summary>
    public void AbsorbTrailingToken()
    {
        var last = _events.Count - 1;
        if (last < 1 || _events[last].Type != EventType.Token || _events[last - 1].Type != EventType.Finish)
            return;
        (_events[last - 1], _events[last]) = (_events[last], _events[last - 1]);
    }

    public State Save() => new(_events.Count, _open.Count);

    public void Restore(State state)
    {
        _events.RemoveRange(state.Events, _events.Count - state.Events);
        _open.RemoveRange(state.Depth, _open.Count - state.Depth);
    }

    /// <summary>The green tree of <paramref name="source"/>. A token the events skip joins an
    /// <see cref="SyntaxKind.Error"/> node where it falls, so the tree spells the source whatever the
    /// parser recorded.</summary>
    public GreenNode Build(IReadOnlyList<Token> tokens, string source)
    {
        var trivia = TriviaSplitter.Split(tokens, source);
        var frames = new List<(SyntaxKind Kind, int Start)>(32) { (SyntaxKind.SourceFile, 0) };
        var buffer = new List<GreenElement>(tokens.Count * 2);
        var next = 0;

        GreenElement[] PopChildren(int start)
        {
            var count = buffer.Count - start;
            if (count == 0)
                return [];
            var arr = new GreenElement[count];
            buffer.CopyTo(start, arr, 0, count);
            buffer.RemoveRange(start, count);
            return arr;
        }

        for (var idx = 0; idx < _events.Count; idx++)
        {
            var e = _events[idx];
            switch (e.Type)
            {
                case EventType.Start:
                    frames.Add((e.Kind, buffer.Count));
                    break;
                case EventType.Finish:
                {
                    var (kind, start) = frames[frames.Count - 1];
                    frames.RemoveAt(frames.Count - 1);
                    if (buffer.Count > start || kind != SyntaxKind.Error)
                        buffer.Add(new GreenNode(kind, PopChildren(start)));
                    break;
                }
                case EventType.Token:
                    if (e.TokenIndex < next)
                        throw new InvalidOperationException($"the parser recorded token {e.TokenIndex} twice");
                    if (e.TokenIndex > next)
                    {
                        var skippedCount = e.TokenIndex - next;
                        var skipped = new GreenElement[skippedCount];
                        for (var k = 0; k < skippedCount; k++)
                            skipped[k] = GreenTokenAt(tokens, source, trivia, next++);
                        buffer.Add(new GreenNode(SyntaxKind.Error, skipped));
                    }
                    buffer.Add(GreenTokenAt(tokens, source, trivia, next++));
                    break;
            }
        }

        while (frames.Count > 1)
        {
            var (kind, start) = frames[frames.Count - 1];
            frames.RemoveAt(frames.Count - 1);
            buffer.Add(new GreenNode(kind, PopChildren(start)));
        }

        if (next < tokens.Count)
        {
            var errorCount = tokens.Count - 1 - next;
            if (errorCount > 0)
            {
                var rest = new GreenElement[errorCount];
                for (var k = 0; k < errorCount; k++)
                    rest[k] = GreenTokenAt(tokens, source, trivia, next++);
                buffer.Add(new GreenNode(SyntaxKind.Error, rest));
            }
            buffer.Add(GreenTokenAt(tokens, source, trivia, next++));
        }

        // A parser that recorded its own root yields one SourceFile child; unwrap it.
        return buffer.Count == 1 && buffer[0] is GreenNode { Kind: SyntaxKind.SourceFile } only
            ? only
            : new GreenNode(SyntaxKind.SourceFile, buffer.ToArray());
    }

    private static GreenToken GreenTokenAt(
        IReadOnlyList<Token> tokens, string source, TriviaSplitter.Pieces trivia, int index)
    {
        var token = tokens[index];
        var len = token.End - token.Start;
        string text;
        if (len == 0)
            text = string.Empty;
        else if (len == token.Value.Length && string.CompareOrdinal(source, token.Start, token.Value, 0, len) == 0)
            text = token.Value;
        else if (len == 1 && source[token.Start] == '\n')
            text = "\n";
        else if (len == 2 && source[token.Start] == '\r' && source[token.Start + 1] == '\n')
            text = "\r\n";
        else
            text = source.Substring(token.Start, len);
        return new GreenToken(
            token.Kind,
            text,
            token.Value,
            trivia.Leading[index],
            trivia.Trailing[index]);
    }

    /// <summary>The index of the start event of the node whose finish event is the last event, or -1.</summary>
    private int StartOfLastClosed()
    {
        var depth = 0;
        for (var i = _events.Count - 1; i >= 0; i--)
        {
            switch (_events[i].Type)
            {
                case EventType.Finish:
                    depth++;
                    break;
                case EventType.Start:
                    if (--depth == 0)
                        return i;
                    break;
            }
            if (depth <= 0)
                return -1;
        }
        return -1;
    }

    internal readonly record struct State(int Events, int Depth);

    private enum EventType : byte
    {
        Start,
        Finish,
        Token,
    }

    private readonly record struct Event(EventType Type, SyntaxKind Kind, int TokenIndex)
    {
        public static Event Start(SyntaxKind kind) => new(EventType.Start, kind, -1);

        public static readonly Event Finish = new(EventType.Finish, default, -1);

        public static Event TokenAt(int index) => new(EventType.Token, default, index);
    }
}
