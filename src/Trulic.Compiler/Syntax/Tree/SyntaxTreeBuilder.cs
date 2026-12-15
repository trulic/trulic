using System.Buffers;

namespace Trulic.Compiler.Syntax.Tree;

/// <summary>Records the parser's node boundaries as a flat array of events and builds the green tree from
/// them once parsing ends. Speculation truncates the event count, and wrapping an already-parsed node
/// attaches a forward-parent link at a checkpoint in O(1) time.</summary>
internal sealed class SyntaxTreeBuilder
{
    private Event[] _events;
    private int _eventCount;
    private readonly List<int> _open;
    private List<(int Index, Event Previous)>? _mutations;
    private int _highWaterSave;

    public SyntaxTreeBuilder(int estimatedTokens = 0)
    {
        var initialCapacity = estimatedTokens > 0 ? Math.Max(64, estimatedTokens * 3) : 64;
        _events = ArrayPool<Event>.Shared.Rent(initialCapacity);
        _open = new List<int>(32);
    }

    /// <summary>The number of open nodes.</summary>
    public int Depth => _open.Count;

    public void Open(SyntaxKind kind)
    {
        var idx = _eventCount;
        _open.Add(idx);
        AddEvent(Event.Start(kind, idx));
    }

    public void Close()
    {
        var startIdx = _open[_open.Count - 1];
        _open.RemoveAt(_open.Count - 1);
        AddEvent(Event.Finish(startIdx));
    }

    /// <summary>Closes open nodes until <paramref name="depth"/> remain.</summary>
    public void CloseTo(int depth)
    {
        while (_open.Count > depth)
            Close();
    }

    public void Token(int index) => AddEvent(Event.TokenAt(index));

    public void Token(int index, TokenKind contextualKind) => AddEvent(Event.ContextualTokenAt(index, contextualKind));

    /// <summary>A position in the events to open a node at later, with <see cref="OpenAt"/>.</summary>
    public int Checkpoint()
    {
        var idx = _eventCount;
        AddEvent(Event.Anchor(-1));
        return idx;
    }

    /// <summary>Opens a node that starts at <paramref name="checkpoint"/>, so the elements recorded since
    /// then become its first children. Every node open at the checkpoint is still open.</summary>
    public void OpenAt(int checkpoint, SyntaxKind kind)
    {
        var idx = _eventCount;
        var prevHead = _events[checkpoint].Data;
        AddEvent(Event.ForwardedStart(kind, prevHead, checkpoint));
        WriteEvent(checkpoint, Event.Anchor(idx));
        _open.Add(idx);
    }

    /// <summary>Changes the kind of the innermost open node.</summary>
    public void Retag(SyntaxKind kind)
    {
        var startIdx = _open[_open.Count - 1];
        var current = _events[startIdx];
        WriteEvent(startIdx, current.WithKind(kind));
    }

    /// <summary>Changes the kind of the node closed last.</summary>
    public void RetagLastClosed(SyntaxKind kind)
    {
        var finishIdx = LastFinishIndex();
        if (finishIdx < 0)
            return;
        var startIdx = _events[finishIdx].Data;
        var current = _events[startIdx];
        WriteEvent(startIdx, current.WithKind(kind));
    }

    /// <summary>Removes the node closed last and keeps its children in its place: a sign folds into the
    /// numeric literal pattern after it.</summary>
    public void UnwrapLastClosed()
    {
        var finishIdx = LastFinishIndex();
        if (finishIdx < 0)
            return;
        var startIdx = _events[finishIdx].Data;
        var startEvent = _events[startIdx];
        WriteEvent(startIdx, Event.Tombstone(startEvent.Type == EventType.ForwardedStart ? startEvent.Data : -1));
        WriteEvent(finishIdx, Event.Tombstone(-1));
    }

    /// <summary>Moves the start of the node closed last back to <paramref name="checkpoint"/>, so the
    /// elements recorded between the two join it: a declaration takes the doc comment and modifiers its
    /// caller parsed first.</summary>
    public void AbsorbLeading(int checkpoint)
    {
        var finishIdx = LastFinishIndex();
        if (finishIdx < 0)
            return;
        var startIdx = _events[finishIdx].Data;
        var startEvent = _events[startIdx];
        if (startEvent.LogicalStart <= checkpoint)
            return;
        WriteEvent(startIdx, Event.Tombstone(startEvent.Type == EventType.ForwardedStart ? startEvent.Data : -1));
        var newIdx = _eventCount;
        var prevHead = _events[checkpoint].Data;
        AddEvent(Event.ForwardedStart(startEvent.Kind, prevHead, checkpoint));
        WriteEvent(checkpoint, Event.Anchor(newIdx));
        WriteEvent(finishIdx, Event.Finish(newIdx));
    }

    /// <summary>Moves the token recorded last into the node closed just before it: a statement takes its
    /// terminating <c>;</c>.</summary>
    public void AbsorbTrailingToken()
    {
        var last = _eventCount - 1;
        if (last < 1 || _events[last].Type != EventType.Token)
            return;
        var prev = last - 1;
        while (prev >= 0 && _events[prev].Type is EventType.Tombstone or EventType.ForwardedStart)
            prev--;
        if (prev < 0 || _events[prev].Type != EventType.Finish)
            return;
        var finishEvent = _events[prev];
        var tokenEvent = _events[last];
        WriteEvent(prev, tokenEvent);
        WriteEvent(last, finishEvent);
    }

    public State Save()
    {
        if (_eventCount > _highWaterSave)
            _highWaterSave = _eventCount;
        return new State(_eventCount, _open.Count, _mutations?.Count ?? 0);
    }

    public void Restore(State state)
    {
        if (_mutations is not null && _mutations.Count > state.Mutations)
        {
            for (var i = _mutations.Count - 1; i >= state.Mutations; i--)
            {
                var (idx, prev) = _mutations[i];
                if (idx < state.Events)
                    _events[idx] = prev;
            }
            _mutations.RemoveRange(state.Mutations, _mutations.Count - state.Mutations);
        }
        _eventCount = state.Events;
        _open.RemoveRange(state.Depth, _open.Count - state.Depth);
        if (_highWaterSave > state.Events)
            _highWaterSave = state.Events;
    }

    /// <summary>The green tree of <paramref name="source"/>. A token the events skip joins an
    /// <see cref="SyntaxKind.Error"/> node where it falls, so the tree spells the source whatever the
    /// parser recorded. Releases the rented event buffer when done.</summary>
    public GreenNode Build(IReadOnlyList<Token> tokens, string source)
    {
        var events = _events;
        var eventCount = _eventCount;
        _events = [];
        _eventCount = 0;
        try
        {
            var trivia = TriviaSplitter.Split(tokens, source);
            var frames = new List<(SyntaxKind Kind, int Start)>(32) { (SyntaxKind.SourceFile, 0) };
            var buffer = new List<GreenElement>(Math.Min(Math.Max(tokens.Count, 32), 256));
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

            for (var idx = 0; idx < eventCount; idx++)
            {
                var e = events[idx];
                switch (e.Type)
                {
                    case EventType.Start:
                        frames.Add((e.Kind, buffer.Count));
                        break;
                    case EventType.Anchor:
                        for (var cur = e.Data; cur >= 0; cur = events[cur].Data)
                        {
                            var f = events[cur];
                            if (f.Type == EventType.ForwardedStart)
                                frames.Add((f.Kind, buffer.Count));
                        }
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
                    case EventType.ContextualToken:
                        if (e.Data < next)
                            throw new InvalidOperationException($"the parser recorded token {e.Data} twice");
                        if (e.Data > next)
                        {
                            var skippedCount = e.Data - next;
                            var skipped = new GreenElement[skippedCount];
                            for (var k = 0; k < skippedCount; k++)
                                skipped[k] = GreenTokenAt(tokens, source, trivia, next++, kindOverride: null);
                            buffer.Add(new GreenNode(SyntaxKind.Error, skipped));
                        }
                        buffer.Add(GreenTokenAt(tokens, source, trivia, next++,
                            e.Type == EventType.ContextualToken ? e.TokenKind : null));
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
                        rest[k] = GreenTokenAt(tokens, source, trivia, next++, kindOverride: null);
                    buffer.Add(new GreenNode(SyntaxKind.Error, rest));
                }
                buffer.Add(GreenTokenAt(tokens, source, trivia, next++, kindOverride: null));
            }

            // A parser that recorded its own root yields one SourceFile child; unwrap it.
            return buffer.Count == 1 && buffer[0] is GreenNode { Kind: SyntaxKind.SourceFile } only
                ? only
                : new GreenNode(SyntaxKind.SourceFile, buffer.ToArray());
        }
        finally
        {
            if (events.Length > 0)
                ArrayPool<Event>.Shared.Return(events, clearArray: false);
        }
    }

    private void AddEvent(Event value)
    {
        if (_eventCount == _events.Length)
            Grow();
        _events[_eventCount++] = value;
    }

    private void Grow()
    {
        var next = ArrayPool<Event>.Shared.Rent(_events.Length * 2);
        Array.Copy(_events, next, _eventCount);
        ArrayPool<Event>.Shared.Return(_events, clearArray: false);
        _events = next;
    }

    private void WriteEvent(int index, Event value)
    {
        if (index < _highWaterSave)
            (_mutations ??= []).Add((index, _events[index]));
        _events[index] = value;
    }

    private int LastFinishIndex()
    {
        for (var i = _eventCount - 1; i >= 0; i--)
        {
            switch (_events[i].Type)
            {
                case EventType.Finish:
                    return i;
                case EventType.Tombstone:
                case EventType.ForwardedStart:
                case EventType.Anchor:
                    continue;
                default:
                    return -1;
            }
        }
        return -1;
    }

    private static GreenToken GreenTokenAt(
        IReadOnlyList<Token> tokens, string source, TriviaSplitter.Pieces trivia, int index, TokenKind? kindOverride)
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
            kindOverride ?? token.Kind,
            text,
            token.Value,
            trivia.Leading[index],
            trivia.Trailing[index]);
    }

    internal readonly record struct State(int Events, int Depth, int Mutations);

    private enum EventType : byte
    {
        Start,
        ForwardedStart,
        Finish,
        Token,
        ContextualToken,
        Anchor,
        Tombstone,
    }

    private readonly struct Event
    {
        public readonly int Data;
        public readonly int LogicalStart;
        private readonly ushort _kind;
        public readonly EventType Type;

        private Event(EventType type, SyntaxKind kind, int data, int logicalStart)
        {
            Type = type;
            _kind = (ushort)kind;
            Data = data;
            LogicalStart = logicalStart;
        }

        private Event(EventType type, TokenKind tokenKind, int data)
        {
            Type = type;
            _kind = (ushort)tokenKind;
            Data = data;
            LogicalStart = -1;
        }

        public SyntaxKind Kind => (SyntaxKind)_kind;

        public TokenKind TokenKind => (TokenKind)_kind;

        public Event WithKind(SyntaxKind kind) => new(Type, kind, Data, LogicalStart);

        public static Event Start(SyntaxKind kind, int index) => new(EventType.Start, kind, -1, index);

        public static Event ForwardedStart(SyntaxKind kind, int nextInChain, int anchorIndex) =>
            new(EventType.ForwardedStart, kind, nextInChain, anchorIndex);

        public static Event Finish(int startIndex) => new(EventType.Finish, default, startIndex, -1);

        public static Event TokenAt(int index) => new(EventType.Token, default(SyntaxKind), index, -1);

        public static Event ContextualTokenAt(int index, TokenKind tokenKind) => new(EventType.ContextualToken, tokenKind, index);

        public static Event Anchor(int headIndex) => new(EventType.Anchor, default, headIndex, -1);

        public static Event Tombstone(int nextInChain) => new(EventType.Tombstone, default, nextInChain, -1);
    }
}
