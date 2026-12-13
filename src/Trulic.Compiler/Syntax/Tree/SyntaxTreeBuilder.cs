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
        var stack = new List<(SyntaxKind Kind, List<GreenElement> Children)> { (SyntaxKind.SourceFile, []) };
        var next = 0;

        foreach (var e in _events)
        {
            switch (e.Type)
            {
                case EventType.Start:
                    stack.Add((e.Kind, []));
                    break;
                case EventType.Finish:
                    var (kind, children) = stack[stack.Count - 1];
                    stack.RemoveAt(stack.Count - 1);
                    if (children.Count > 0 || kind != SyntaxKind.Error)
                        stack[stack.Count - 1].Children.Add(new GreenNode(kind, children.ToArray()));
                    break;
                case EventType.Token:
                    if (e.TokenIndex < next)
                        throw new InvalidOperationException($"the parser recorded token {e.TokenIndex} twice");
                    var into = stack[stack.Count - 1].Children;
                    if (e.TokenIndex > next)
                    {
                        var skipped = new List<GreenElement>();
                        for (; next < e.TokenIndex; next++)
                            skipped.Add(GreenTokenAt(tokens, source, trivia, next));
                        into.Add(new GreenNode(SyntaxKind.Error, skipped.ToArray()));
                    }
                    into.Add(GreenTokenAt(tokens, source, trivia, next++));
                    break;
            }
        }

        while (stack.Count > 1)
        {
            var (kind, children) = stack[stack.Count - 1];
            stack.RemoveAt(stack.Count - 1);
            stack[stack.Count - 1].Children.Add(new GreenNode(kind, children.ToArray()));
        }

        var root = stack[0].Children;
        if (next < tokens.Count)
        {
            var rest = new List<GreenElement>();
            for (; next < tokens.Count - 1; next++)
                rest.Add(GreenTokenAt(tokens, source, trivia, next));
            if (rest.Count > 0)
                root.Add(new GreenNode(SyntaxKind.Error, rest.ToArray()));
            root.Add(GreenTokenAt(tokens, source, trivia, next++));
        }

        // A parser that recorded its own root yields one SourceFile child; unwrap it.
        return root.Count == 1 && root[0] is GreenNode { Kind: SyntaxKind.SourceFile } only
            ? only
            : new GreenNode(SyntaxKind.SourceFile, root.ToArray());
    }

    private static GreenToken GreenTokenAt(
        IReadOnlyList<Token> tokens, string source, TriviaSplitter.Pieces trivia, int index)
    {
        var token = tokens[index];
        return new GreenToken(
            token.Kind,
            source.Substring(token.Start, token.End - token.Start),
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
