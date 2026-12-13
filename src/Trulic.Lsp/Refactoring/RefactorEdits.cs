using Trulic.Compiler.Syntax.Tree;

namespace Trulic.Lsp.Refactoring;

/// <summary>The trees of the documents that one refactoring reads, each parsed once.</summary>
internal sealed class SourceTrees(TrulicWorkspace workspace)
{
    private readonly Dictionary<string, SyntaxTree?> _trees = new(StringComparer.Ordinal);

    public SyntaxTree? Get(string uri)
    {
        if (!_trees.TryGetValue(uri, out var tree))
            _trees[uri] = tree = workspace.GetDocumentContent(uri) is { } content ? SyntaxTree.Parse(content) : null;
        return tree;
    }
}

/// <summary>The changes of one refactoring across documents. A helper that returns no change stops the plan:
/// <see cref="DroppedComment"/> when it refused to drop a comment, <see cref="Unlocated"/> when the tree has no
/// node for the <c>Ast/</c> record.</summary>
internal sealed class EditPlan
{
    private readonly List<(string Uri, TextChange Change)> _changes = [];

    public bool Unlocated { get; private set; }

    public (string Uri, int Line)? DroppedComment { get; private set; }

    public void Add(string uri, TextChange change) => _changes.Add((uri, change));

    /// <summary>Adds <paramref name="change"/>. A null change made at <paramref name="anchor"/> would drop a
    /// comment; a null change without an anchor has no node to edit.</summary>
    public void Add(string uri, TextChange? change, SyntaxElement? anchor)
    {
        if (change is { } made)
            _changes.Add((uri, made));
        else if (anchor is null)
            Unlocated = true;
        else
            DroppedComment ??= (uri, anchor.Location.Line);
    }

    public IEnumerable<RangeEdit> ToRangeEdits(SourceTrees trees) =>
        _changes.Select(c => RangeEdit.From(c.Uri, trees.Get(c.Uri)!.Lines, c.Change));
}

internal static class RefactorPositions
{
    /// <summary>The offset of an editor position. A column past the end of its line is the end of the line;
    /// -1 when the text has no such line.</summary>
    public static int Offset(SyntaxTree tree, int line, int column) =>
        line < 1 || line > tree.Lines.LineCount || column < 1
            ? -1
            : Math.Min(tree.Lines.LineStart(line) + column - 1, tree.Lines.LineEnd(line));
}
