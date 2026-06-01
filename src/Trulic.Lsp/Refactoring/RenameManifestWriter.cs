using System.IO;
using System.Text.Json;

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
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
    };

    /// <summary>
    /// Appends a successful rename to the manifest. No-ops when the workspace
    /// has no root, the rename was refused, or it produced no edits.
    /// </summary>
    public static void Append(string? rootPath, RenameOutcome outcome)
    {
        if (rootPath is null ||
            outcome.Refusal is not null ||
            outcome.Edits is null ||
            outcome.Edits.Count == 0 ||
            outcome.Symbol is null)
        {
            return;
        }

        try
        {
            var trulicDir = Path.Combine(rootPath, ".trulic");
            Directory.CreateDirectory(trulicDir);
            var manifestPath = Path.Combine(trulicDir, "renames.json");

            var entries = ReadExistingEntries(manifestPath);

            entries.Add(new ManifestEntry(
                DateTimeOffset.UtcNow.ToString("O"),
                outcome.Symbol.Kind.ToString(),
                outcome.OldName ?? "",
                outcome.NewName ?? "",
                outcome.Symbol.Module,
                outcome.Symbol.Container,
                outcome.Edits
                    .Select(e => new ManifestLocation(e.Uri, e.Line, e.Column))
                    .ToList()));

            var manifest = new Manifest(entries);
            File.WriteAllText(manifestPath, JsonSerializer.Serialize(manifest, JsonOptions));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The manifest is best-effort bookkeeping: a locked or read-only
            // .trulic directory must never fail the rename that already
            // succeeded in the editor.
        }
    }

    private static List<ManifestEntry> ReadExistingEntries(string manifestPath)
    {
        if (!File.Exists(manifestPath))
            return [];

        try
        {
            var existing = JsonSerializer.Deserialize<Manifest>(File.ReadAllText(manifestPath), JsonOptions);
            return existing?.Renames?.ToList() ?? [];
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            // A corrupt or unreadable manifest must not block the rename
            // itself; start fresh.
            return [];
        }
    }

    // JSON shape — see docs/spec/rename-manifest.schema.json
    private sealed record Manifest(IReadOnlyList<ManifestEntry> Renames);

    private sealed record ManifestEntry(
        string Timestamp,
        string Kind,
        string OldName,
        string NewName,
        string Module,
        string Container,
        IReadOnlyList<ManifestLocation> Locations);

    private sealed record ManifestLocation(string Uri, int Line, int Column);
}
