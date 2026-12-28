using System.IO;
using System.Text.Json;

namespace Trulic.Lsp.Refactoring;

public static class RenameManifestWriter
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
    };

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
                outcome.Symbol.ModulePrefix + outcome.OldName,
                outcome.Symbol.ModulePrefix + outcome.NewName,
                outcome.Symbol.DefiningModule,
                outcome.Symbol.Container,
                outcome.Edits
                    .Select(e => new ManifestLocation(e.Uri, e.Line, e.Column))
                    .ToList()));

            var manifest = new Manifest(entries);
            File.WriteAllText(manifestPath, JsonSerializer.Serialize(manifest, JsonOptions));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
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
