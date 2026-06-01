namespace Trulic.Lsp.Refactoring;

/// <summary>
/// A range text replacement spanning whole or partial lines. Positions are
/// 1-based, end-exclusive on (EndLine, EndColumn). Used by Move and Extract,
/// whose edits delete or insert multi-line blocks.
/// </summary>
public sealed record RangeEdit(
    string Uri, int StartLine, int StartColumn, int EndLine, int EndColumn, string NewText);

/// <summary>A new file to create (moving a declaration into a new module).</summary>
public sealed record CreatedFile(string Uri, string Content);

/// <summary>
/// Outcome of a move: either Edits (plus an optional new file) or Refusal.
/// </summary>
public sealed record MoveOutcome(
    IReadOnlyList<RangeEdit>? Edits,
    RenameRefusal? Refusal,
    CreatedFile? NewFile)
{
    public static MoveOutcome Refused(RenameRefusal refusal) => new(null, refusal, null);

    public static MoveOutcome NotADeclaration() => new(null, null, null);
}

/// <summary>
/// Pure move logic: relocate a top-level declaration to another module,
/// adjusting imports across the workspace and refusing moves that would create
/// import cycles or land in extern modules.
/// </summary>
public static class MoveEngine
{
    /// <summary>
    /// Computes the workspace edits moving the top-level declaration at the
    /// given position into <paramref name="targetModuleName"/>. Pass
    /// <paramref name="newModuleUri"/> to create the target module as a new file.
    /// </summary>
    public static MoveOutcome Move(
        TrulicWorkspace workspace,
        string sourceUri, int line, int column,
        string targetModuleName,
        string? newModuleUri = null) =>
        throw new NotImplementedException();
}
