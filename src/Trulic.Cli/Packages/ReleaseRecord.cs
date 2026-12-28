using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Trulic.Compiler.Docs;

namespace Trulic.Cli.Packages;

internal sealed record ReleaseFile(string Path, string Sha256);

internal sealed record ReleaseDependency(string Id, string Version, string? TargetFramework = null);

internal sealed record ReleasePackage(string File, string Id, string Version, string Sha256, string ContentSha256,
    IReadOnlyList<ReleaseDependency> Dependencies);

internal sealed record ReleaseSetting(string Name, string Value);

/// <summary>One library of the package, and the inputs that it shares with the docs.</summary>
/// <param name="Project">The folder of the workspace member, or null in the docs of one project.</param>
/// <param name="Settings">The settings of <c>trulic.json</c> that differ from their default.</param>
internal sealed record ReleaseLibrary(string Path, string Sha256, string SourceDigest, IReadOnlyList<ReleaseSetting> Settings,
    string? ImplDigest = null, string? Project = null, ReleaseFile? Documentation = null);

internal sealed record ReleaseTools(string Trulic, string Z3);

/// <summary>What ran. The checks run on a verification build of the same inputs, so they say nothing about a run of the
/// shipped library itself.</summary>
internal sealed record ReleaseChecks(string VerificationBuild, string ShippedLibrary);

/// <summary>The file that <c>trulic release</c> writes beside a package (ADR-0112). It holds no time and no path of the
/// machine, so the same inputs give the same record.</summary>
internal sealed record ReleaseRecord(string Version, ReleasePackage Package, IReadOnlyList<ReleaseLibrary> Libraries, ReleaseTools Tools,
    ReleaseChecks Checks, IReadOnlyList<ReleaseFile> Docs)
{
    public const string CurrentVersion = "1";

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        WriteIndented = true,
        NewLine = "\n",
    };

    public static string PathFor(string package) => System.IO.Path.ChangeExtension(package, ".trulic-release.json");

    public string ToJson() => JsonSerializer.Serialize(this, Json) + "\n";

    public static ReleaseRecord Read(string file)
    {
        try
        {
            var text = File.ReadAllText(file);
            using var document = JsonDocument.Parse(text);
            if (document.RootElement.ValueKind != JsonValueKind.Object || !document.RootElement.TryGetProperty("version", out var version)
                || version.ValueKind != JsonValueKind.String)
                throw new UnusableReleaseException("The file is not a release record.");
            if (version.GetString() != CurrentVersion)
                throw new UnusableReleaseException($"A later Trulic wrote the release record: it has the format {version.GetString()}, and this Trulic reads the format {CurrentVersion}.");
            var record = JsonSerializer.Deserialize<ReleaseRecord>(text, Json);
            // Without docs.json, a check would accept each docs folder.
            return record is not null && record.Docs.Any(entry => entry?.Path == ReleaseDocs.FileName) ? record : throw new JsonException();
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            throw new UnusableReleaseException("The package has no release record. Run `trulic release` first, or put the record beside the package.");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new UnusableReleaseException(e.Message);
        }
        catch (JsonException)
        {
            throw new UnusableReleaseException("The file is not a release record.");
        }
    }
}
