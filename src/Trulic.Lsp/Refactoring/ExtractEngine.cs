namespace Trulic.Lsp.Refactoring;

/// <summary>Outcome of an extract refactor: either Edits or Refusal.</summary>
public sealed record ExtractOutcome(
    IReadOnlyList<RangeEdit>? Edits,
    RenameRefusal? Refusal)
{
    public static ExtractOutcome Refused(RenameRefusal refusal) => new(null, refusal);

    public static ExtractOutcome NotApplicable() => new(null, null);
}

/// <summary>
/// Pure logic for the two extract refactors:
/// <list type="bullet">
/// <item><b>Extract Type</b> — turn a function check clause that constrains a
/// single parameter into a named type alias, retype the parameter, and replace
/// every structurally identical check in the module.</item>
/// <item><b>Extract Function</b> — turn a selected expression into a named
/// function whose kind (pure/contextual) is inferred from the selection's
/// capability footprint.</item>
/// </list>
/// </summary>
public static class ExtractEngine
{
    /// <summary>
    /// Extracts the check clause at the given position into a named type alias.
    /// </summary>
    public static ExtractOutcome ExtractType(
        TrulicWorkspace workspace, string uri, int line, int column, string newTypeName) =>
        throw new NotImplementedException();

    /// <summary>
    /// Extracts the selected expression into a named function and replaces the
    /// selection with a call.
    /// </summary>
    public static ExtractOutcome ExtractFunction(
        TrulicWorkspace workspace, string uri,
        int startLine, int startColumn, int endLine, int endColumn,
        string newFunctionName) =>
        throw new NotImplementedException();
}
