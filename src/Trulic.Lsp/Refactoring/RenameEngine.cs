namespace Trulic.Lsp.Refactoring;

/// <summary>A single text replacement. Positions are 1-based (Trulic convention).</summary>
public sealed record RenameEdit(string Uri, int Line, int Column, int Length, string NewText);

/// <summary>
/// A rename refusal: the edit is withheld entirely and this diagnostic explains
/// why, pointing at the symbol occurrence the request started from.
/// </summary>
public sealed record RenameRefusal(string Code, string Message, string Uri, int Line, int Column);

/// <summary>The renameable range and current name, for prepareRename.</summary>
public sealed record RenameRange(int Line, int Column, int Length, string Placeholder);

/// <summary>Outcome of prepareRename: a range, a refusal, or neither (not a symbol).</summary>
public sealed record PrepareRenameOutcome(RenameRange? Range, RenameRefusal? Refusal);

/// <summary>
/// Outcome of a rename: either Edits (success — possibly empty for a no-op) or
/// Refusal. Document versions accompany the edits so the client can refuse
/// stale applications.
/// </summary>
public sealed record RenameOutcome(
    IReadOnlyList<RenameEdit>? Edits,
    RenameRefusal? Refusal,
    IReadOnlyDictionary<string, int?> DocumentVersions,
    SymbolKey? Symbol,
    string? OldName,
    string? NewName)
{
    public static RenameOutcome Refused(RenameRefusal refusal) =>
        new(null, refusal, new Dictionary<string, int?>(), null, null, null);

    public static RenameOutcome NotASymbol() =>
        new(null, null, new Dictionary<string, int?>(), null, null, null);
}

/// <summary>
/// Pure rename logic: prepareRename refusal vocabulary, workspace edit
/// generation, conflict detection, and name validation.
/// </summary>
public static class RenameEngine
{
    /// <summary>Determines whether the symbol at the position can be renamed.</summary>
    public static PrepareRenameOutcome PrepareRename(
        TrulicWorkspace workspace, string uri, int line, int column) =>
        throw new NotImplementedException();

    /// <summary>
    /// Computes the workspace edits renaming the symbol at the position to
    /// <paramref name="newName"/>, or a refusal.
    /// </summary>
    public static RenameOutcome Rename(
        TrulicWorkspace workspace, string uri, int line, int column, string newName) =>
        throw new NotImplementedException();
}
