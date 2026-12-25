using Trulic.Compiler.Syntax.Tree;

namespace Trulic.Lsp.Refactoring;

/// <summary>Analyzes the text that a refactoring would write, so the server refuses a refactoring that breaks a
/// module.</summary>
internal static class RefactorCheck
{
    /// <summary>The refusal of a refactoring whose <paramref name="edits"/> put an error in a document that had none,
    /// or null. A document that already had an error does not count, because its errors can change for any edit. A
    /// missing row does not count either, because a declaration that a refactoring writes has no rows yet. A rename
    /// gives the symbols <paramref name="before"/> it, and is refused too when a name would then name another
    /// declaration, which gives no error.</summary>
    public static RenameRefusal? Refusal(
        TrulicWorkspace workspace, IReadOnlyList<RangeEdit> edits, string what, string uri, int line, int column,
        IReadOnlyList<FileRename>? moved = null, CreatedFile? created = null, SymbolGraph? before = null)
    {
        var copy = workspace.Copy();
        // The client refuses an edit of another version, and the plan's lines are not the lines of this text.
        if (edits.Any(edit => copy.GetDocumentVersion(edit.Uri) != edit.Version))
            return null;
        var texts = edits.GroupBy(edit => edit.Uri, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => Apply(copy.GetDocumentContent(group.Key) ?? "", [.. group]), StringComparer.Ordinal);
        if (created is not null)
            texts[created.Uri] = created.Content;
        var places = (moved ?? []).ToDictionary(file => file.OldUri, file => file.NewUri, StringComparer.Ordinal);
        var broken = copy.GetAllDocumentUris().Where(at => FirstError(copy, at) is not null)
            .Select(at => places.GetValueOrDefault(at, at)).ToHashSet(StringComparer.Ordinal);

        copy.Replace(texts, places);
        foreach (var at in copy.GetAllDocumentUris().Where(at => !broken.Contains(at)).Order(StringComparer.Ordinal))
        {
            if (FirstError(copy, at) is { } error)
                return new RenameRefusal(
                    DiagnosticCodes.RefactorAddsError,
                    $"Cannot {what}: line {error.Location.Line} of '{at[(at.LastIndexOf('/') + 1)..]}' would have an error. {error.Code}: {error.Message}",
                    uri, line, column);
        }
        if (before is null || copy.GetSymbolGraph() is var after && NameThatChanges(before, after, edits, places) is not var (span, name, taken))
            return null;
        var named = taken is null ? "another declaration"
            : $"the {RenameEngine.LabelOf(after, taken)}{(taken.Container.Length > 0 ? $" of '{taken.Container}'" : "")}";
        return new RenameRefusal(
            DiagnosticCodes.RenameConflict,
            $"Cannot {what}: '{name}' on line {span.Line} of '{span.Uri[(span.Uri.LastIndexOf('/') + 1)..]}' would then name {named}.",
            uri, line, column);
    }

    /// <summary>The first name that names another declaration after <paramref name="edits"/>, as it is written then, and
    /// what it names, or null when the graph does not know. A local starts with a lowercase letter, so it hides no
    /// declaration and is not compared.</summary>
    private static (SymbolSpan Span, string Name, SymbolKey? Named)? NameThatChanges(
        SymbolGraph before, SymbolGraph after, IReadOnlyList<RangeEdit> edits, IReadOnlyDictionary<string, string> places)
    {
        var byLine = edits.ToLookup(edit => (edit.Uri, edit.StartLine));
        (string Uri, int Line, int Column) Moved(SymbolSpan span) => (
            places.GetValueOrDefault(span.Uri, span.Uri),
            span.Line,
            span.Column + byLine[(span.Uri, span.Line)].Where(edit => edit.StartColumn < span.Column)
                .Sum(edit => edit.NewText.Length - (edit.EndColumn - edit.StartColumn)));

        var named = after.AllReferences.ToLookup(
            reference => (reference.Span.Uri, reference.Span.Line, reference.Span.Column), reference => reference.Key);
        foreach (var reference in before.AllReferences
            .OrderBy(r => r.Span.Uri, StringComparer.Ordinal).ThenBy(r => r.Span.Line).ThenBy(r => r.Span.Column))
        {
            if (reference.Key.Kind == SymbolKind.Local
                || before.HasAmbiguousDefinitions(reference.Key)
                || before.GetDefinition(reference.Key) is not { } definition)
                continue;
            var declared = Moved(definition.NameSpan);
            var now = named[Moved(reference.Span)].Where(key => after.GetDefinition(key) is not null).ToList();
            if (now.Exists(key => after.HasAmbiguousDefinitions(key)
                || after.GetDefinition(key)!.NameSpan is var span && (span.Uri, span.Line, span.Column) == declared))
                continue;
            var renamed = byLine[(reference.Span.Uri, reference.Span.Line)].FirstOrDefault(edit => edit.StartColumn == reference.Span.Column);
            return (reference.Span, renamed?.NewText ?? reference.Key.Name, now.FirstOrDefault());
        }
        return null;
    }

    private static Diagnostic? FirstError(TrulicWorkspace workspace, string uri) =>
        workspace.GetDiagnostics(uri).FirstOrDefault(d => d.Severity == DiagnosticSeverity.Error
            && (!d.Code.StartsWith("TRULIC3", StringComparison.Ordinal) || d.Code == DiagnosticCodes.ClosedRejectionSetViolation));

    private static string Apply(string text, IReadOnlyList<RangeEdit> edits)
    {
        var lines = new LineMap(text);
        int Offset(int line, int column) => lines.LineStart(line) + column - 1;
        return TextChange.Apply(text, edits.Select(edit =>
        {
            var start = Offset(edit.StartLine, edit.StartColumn);
            return new TextChange(new SourceSpan(start, Offset(edit.EndLine, edit.EndColumn) - start), edit.NewText);
        }));
    }
}
