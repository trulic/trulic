using System.Text.Json;
using Trulic.Compiler.Config;
using Trulic.Compiler.Docs;

namespace Trulic.Cli.Packages;

/// <summary>One project of a docs folder, by the inputs of its build.</summary>
internal sealed record DocumentedProject(string? Folder, string SourceDigest, string? ImplDigest, IReadOnlyList<EffectiveSetting> Settings);

internal enum FileChange { Missing, Altered, Added }

/// <summary>What <c>trulic release</c> reads from a docs folder.</summary>
internal sealed class ReleaseDocs
{
    public const string FileName = "docs.json";

    public required bool Passed { get; init; }
    /// <summary>Why the build failed, one finding to a line.</summary>
    public required IReadOnlyList<string> Failures { get; init; }
    /// <summary>The sources that the claims ran on, or null when none ran.</summary>
    public required string? EvidenceRevision { get; init; }
    public required bool HasEvidence { get; init; }
    public required string Toolchain { get; init; }
    public required IReadOnlyList<DocumentedProject> Projects { get; init; }
    /// <summary><c>docs.json</c> and each file that it lists.</summary>
    public required IReadOnlyList<ReleaseFile> Files { get; init; }

    public static ReleaseDocs Read(string folder)
    {
        try
        {
            var text = File.ReadAllText(Path.Combine(folder, FileName));
            using var document = JsonDocument.Parse(text);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || Text(root, "version") is not { } stated || !Version.TryParse(stated, out var version)
                || Get(root, "modules") is not { ValueKind: JsonValueKind.Array } modules)
                throw new UnusableReleaseException("The file is not a docs.json of Trulic.");
            if (version != Version.Parse(DocSystem.ArtifactVersion))
                throw new UnusableReleaseException($"{(version < Version.Parse(DocSystem.ArtifactVersion) ? "An earlier" : "A later")} Trulic wrote the file: it has the format {stated}, and this Trulic writes the format {DocSystem.ArtifactVersion}. Run `trulic compile`.");

            var build = Get(root, "build");
            var revision = Get(root, "revision");
            var verified = modules.GetArrayLength() == 0 ? null : Text(revision, "evidenceRevision");
            return new ReleaseDocs
            {
                Passed = Text(build, "outcome") == DocJson.NameOf(DocBuildOutcome.Passed),
                Failures = [.. FailuresOf(build)],
                EvidenceRevision = verified,
                HasEvidence = verified is not null && verified == Text(revision, "sourceDigest") && Get(revision, "staleEvidence")?.ValueKind != JsonValueKind.True,
                Toolchain = Text(revision, "toolchain") ?? "",
                Projects = ProjectsOf(revision),
                Files = [new(FileName, Digest.OfText(text)), .. Items(root, "files").Select(file => new ReleaseFile(Text(file, "name") ?? "", Text(file, "sha256") ?? ""))],
            };
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            throw new UnusableReleaseException("The folder has no docs.json. Add \"json\" to docs.formats in trulic.json, and run `trulic compile`.");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new UnusableReleaseException(e.Message);
        }
        catch (JsonException)
        {
            throw new UnusableReleaseException("The file is not a docs.json of Trulic.");
        }
    }

    /// <summary>The first file by which the folder differs from <paramref name="files"/>. A build replaces the whole folder, so
    /// a file beside them came later. A file such as <c>.nojekyll</c> is no page.</summary>
    public static (string Path, FileChange Change)? FirstChanged(string folder, IReadOnlyList<ReleaseFile> files)
    {
        foreach (var file in files)
        {
            var path = Path.Combine(folder, file.Path);
            if (!File.Exists(path)) return (file.Path, FileChange.Missing);
            if (Digest.OfText(File.ReadAllText(path)) != file.Sha256) return (file.Path, FileChange.Altered);
        }
        var known = files.Select(file => file.Path).ToHashSet(StringComparer.Ordinal);
        var added = Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Select(path => Path.GetRelativePath(folder, path).Replace('\\', '/'))
            .Where(path => !known.Contains(path) && !path.Split('/').Any(part => part.StartsWith('.'))).Order(StringComparer.Ordinal).FirstOrDefault();
        return added is null ? null : (added, FileChange.Added);
    }

    private static List<DocumentedProject> ProjectsOf(JsonElement? revision)
    {
        var settings = Items(revision, "settings").ToLookup(setting => Text(setting, "project"),
            setting => new EffectiveSetting(Text(setting, "name") ?? "", Text(setting, "value") ?? ""));
        var members = Items(revision, "projects").Select(member => (Folder: Text(member, "project"), Revision: member)).ToList();
        if (members.Count == 0 && revision is { } own)
            members.Add((null, own));
        return [.. members.Select(member => new DocumentedProject(member.Folder, Text(member.Revision, "sourceDigest") ?? "",
            Text(member.Revision, "implDigest"), [.. settings[member.Folder]]))];
    }

    private static IEnumerable<string> FailuresOf(JsonElement? build)
    {
        foreach (var reason in Items(build, "reasons"))
            yield return reason.GetString() ?? "";
        foreach (var diagnostic in Items(build, "diagnostics"))
        {
            var place = Text(diagnostic, "file") is { } file
                ? file + (Get(diagnostic, "line") is { } line ? $"({line},{Get(diagnostic, "column") ?? line})" : "") + ": " : "";
            yield return $"{place}{Text(diagnostic, "code")} {Text(diagnostic, "message")}";
        }
        foreach (var claim in Items(build, "rejectedClaims"))
            yield return $"{Text(claim, "target")} {Text(claim, "entry")}: {Text(claim, "state")}";
    }

    private static JsonElement? Get(JsonElement? parent, string name) =>
        parent is { ValueKind: JsonValueKind.Object } value && value.TryGetProperty(name, out var found) ? found : null;

    private static string? Text(JsonElement? parent, string name) =>
        Get(parent, name) is { ValueKind: JsonValueKind.String } found ? found.GetString() : null;

    private static JsonElement.ArrayEnumerator Items(JsonElement? parent, string name) =>
        Get(parent, name) is { ValueKind: JsonValueKind.Array } found ? found.EnumerateArray() : default;
}
