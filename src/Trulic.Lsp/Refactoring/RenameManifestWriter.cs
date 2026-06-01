namespace Trulic.Lsp.Refactoring;

/// <summary>
/// Appends applied renames to the cumulative manifest at
/// <c>&lt;workspace root&gt;/.trulic/renames.json</c>. The manifest is consumed
/// by external tooling (e.g. future cross-language host migration) to replay
/// renames against artifacts the LSP cannot rewrite itself.
/// Schema: docs/spec/rename-manifest.schema.json.
/// </summary>
public static class RenameManifestWriter
{
    /// <summary>
    /// Appends a successful rename to the manifest. No-ops when the workspace
    /// has no root, the rename was refused, or it produced no edits.
    /// </summary>
    public static void Append(string? rootPath, RenameOutcome outcome) =>
        throw new NotImplementedException();
}
