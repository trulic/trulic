using Trulic.Compiler.Syntax.Tree;

namespace Trulic.Lsp.Refactoring;

/// <summary>Analyzes the text that a refactoring would write, so the server refuses a refactoring that breaks a
/// module.</summary>
internal static class RefactorCheck
{
    /// <summary>The refusal of a refactoring whose <paramref name="edits"/> put an error in a document that had none,
    /// or null. A document that already had an error does not count, because its errors can change for any edit. A
    /// missing row does not count either, because a declaration that a refactoring writes has no rows yet.</summary>
    public static RenameRefusal? Refusal(
        TrulicWorkspace workspace, IReadOnlyList<RangeEdit> edits, string what, string uri, int line, int column,
        IReadOnlyList<FileRename>? moved = null, CreatedFile? created = null)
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
