using Trulic.Compiler.Syntax.Tree;

namespace Trulic.Lsp.Refactoring;

/// <summary>The changes of one refactoring across documents, each made on the workspace's tree of the document
/// (<see cref="Tree"/>), read once per refactoring so every change refers to one version. A helper that returns
/// no change stops the plan: <see cref="DroppedComment"/> when it refused to drop a comment,
/// <see cref="Unlocated"/> when the tree has no node for the <c>Ast/</c> record.</summary>
internal sealed class EditPlan(TrulicWorkspace workspace)
{
    private readonly Dictionary<string, SyntaxTree?> _trees = new(StringComparer.Ordinal);
    private readonly List<(string Uri, TextChange Change)> _changes = [];
    private readonly List<(string Uri, SyntaxNode Anchor, List<string> Lines)> _linesAfter = [];

    public bool Unlocated { get; private set; }

    public (string Uri, int Line)? DroppedComment { get; private set; }

    /// <summary>The workspace's tree of <paramref name="uri"/>, the same one for each call of this plan, or null when
    /// that version does not parse. It comes from one snapshot of the document, so the parse check and the tree
    /// read one version.</summary>
    public SyntaxTree? Tree(string uri)
    {
        if (!_trees.TryGetValue(uri, out var tree))
            _trees[uri] = tree = workspace.Snapshot(uri) is { Source: not null } snapshot ? snapshot.Tree : null;
        return tree;
    }

    public void Add(string uri, TextChange change) => _changes.Add((uri, change));

    /// <summary>Adds <paramref name="change"/>. A null change of <paramref name="node"/> would drop a comment,
    /// which the refusal names by its line; a null change without a node has no node to edit.</summary>
    public void Add(string uri, TextChange? change, SyntaxNode? node)
    {
        if (change is { } made)
            _changes.Add((uri, made));
        else if (node is null)
            Unlocated = true;
        else
            DroppedComment ??= (uri, CommentLine(node));
    }

    /// <summary>Adds <paramref name="text"/> as a line after <paramref name="anchor"/>. The lines added after one
    /// anchor go in one change, in the order they were added.</summary>
    public void AddLineAfter(string uri, SyntaxNode anchor, string text)
    {
        foreach (var (_, existing, lines) in _linesAfter)
        {
            if (ReferenceEquals(existing, anchor))
            {
                lines.Add(text);
                return;
            }
        }
        _linesAfter.Add((uri, anchor, [text]));
    }

    public IEnumerable<RangeEdit> ToRangeEdits() =>
        _changes
            .Concat(_linesAfter.Select(l => (l.Uri, Change: LinesAfter(l.Anchor, string.Join(l.Anchor.Tree.Lines.LineBreak, l.Lines)))))
            .Select(c => RangeEdit.From(c.Uri, Tree(c.Uri)!.Lines, c.Change));

    /// <summary>Adds <paramref name="text"/> as lines after <paramref name="anchor"/> and the comments after it.
    /// When code follows on the anchor's line, the lines go between the anchor and that code.</summary>
    private static TextChange LinesAfter(SyntaxNode anchor, string text)
    {
        if (SyntaxEdits.InsertLineAfter(anchor, text, indentation: "") is { } change)
            return change;
        var lineBreak = anchor.Tree.Lines.LineBreak;
        var end = SyntaxEdits.CommentRunEnd(anchor);
        var code = anchor.LastToken()!.NextToken()!;
        return new TextChange(new SourceSpan(end, code.Span.Start - end), lineBreak + text + lineBreak);
    }

    /// <summary>The line of the comment that keeps <paramref name="node"/> from changing: the first comment inside
    /// it, else the first comment or doc comment on its lines.</summary>
    private static int CommentLine(SyntaxNode node)
    {
        var tree = node.Tree;
        var comment = SyntaxEdits.CommentIn(tree, node.Span.Start, node.Span.End)?.Span.Start
            ?? SyntaxEdits.CommentIn(tree, SyntaxEdits.LineStart(node), tree.Lines.LineEnd(node.EndLocation.Line))?.Span.Start;
        return tree.GetLocation(comment ?? node.Span.Start).Line;
    }
}

internal static class RefactorPositions
{
    /// <summary>The offset of an editor position. A column past the end of its line is the end of the line;
    /// -1 when the text has no such line.</summary>
    public static int Offset(SyntaxTree tree, int line, int column) =>
        line < 1 || line > tree.Lines.LineCount || column < 1
            ? -1
            : Math.Min(tree.Lines.LineStart(line) + column - 1, tree.Lines.LineEnd(line));

    /// <summary>The index of the span that holds <paramref name="offset"/>, as a half-open range; else of the span
    /// that ends there, with the cursor right after it; else -1.</summary>
    public static int IndexAt(IReadOnlyList<RefactorSpan> spans, int offset)
    {
        for (var i = 0; i < spans.Count; i++)
            if (offset >= spans[i].Start && offset < spans[i].End)
                return i;
        for (var i = 0; i < spans.Count; i++)
            if (offset == spans[i].End)
                return i;
        return -1;
    }
}
