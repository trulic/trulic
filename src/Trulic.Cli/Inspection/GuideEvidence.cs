using System.Text.Json;
using System.Text.Json.Nodes;
using Trulic.Cli.Build;
using Trulic.Compiler.Config;
using Trulic.Compiler.Docs;

namespace Trulic.Cli.Inspection;

internal sealed record GuideEvidence(string State, string? Reason, JsonObject? Artifact, string Folder)
{
    private readonly Dictionary<string, string?> _pages = new(StringComparer.Ordinal);

    internal static GuideEvidence Read(TrulicRoot root, DocSystem source)
    {
        var folder = Path.Combine(root.Directory, DocsOutput.DefaultOutput);
        var path = Path.Combine(folder, "docs.json");
        if (!File.Exists(path))
            return new("absent", "Add json to docs.formats in trulic.json and run 'trulic compile'.", null, folder);
        try
        {
            if (JsonNode.Parse(File.ReadAllText(path)) is JsonObject artifact &&
                (string?)artifact["version"] == DocSystem.ArtifactVersion &&
                artifact["revision"] is JsonObject revision &&
                source.Revision is { ReviewDigest: not null } current &&
                JsonNode.DeepEquals(revision, JsonSerializer.SerializeToNode(
                    current with { EvidenceRevision = current.SourceDigest }, DocJson.Options)) &&
                artifact["modules"] is JsonArray)
                return new("current", null, artifact, folder);
            return new("stale", "The guide does not match the current project. Run 'trulic compile'.", null, folder);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or ArgumentException)
        {
            return new("unavailable", "Cannot read docs.json. Run 'trulic compile'.", null, folder);
        }
    }

    internal string? Link(Declaration item, string? anchor) =>
        anchor is null || item.Paths?.Production.Reason is not null ? null :
            Link(item.Target.Module + ".md", anchor) ?? Link("index.html", "m-" + item.Target.Module + anchor);

    internal string? Link(string file, string anchor)
    {
        if (!_pages.TryGetValue(file, out var text)) _pages[file] = text = Page(file);
        if (text is null) return null;
        if (anchor.Length == 0) return $"{DocsOutput.DefaultOutput}/{file}";
        return text.Contains($"id=\"{anchor}\"", StringComparison.Ordinal)
            ? $"{DocsOutput.DefaultOutput}/{file}#{anchor}" : null;
    }

    private string? Page(string file)
    {
        if (Artifact?["files"] is not JsonArray files || Path.GetFileName(file) != file) return null;
        try
        {
            var entry = files.SingleOrDefault(e => (string?)e?["name"] == file);
            if (entry?["sha256"] is not JsonValue digest) return null;
            var text = File.ReadAllText(Path.Combine(Folder, file));
            if (Digest.OfText(text) == (string?)digest) return text;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or JsonException) { }
        return null;
    }
}
