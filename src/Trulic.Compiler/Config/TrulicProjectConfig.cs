using Trulic.Compiler.Formatting;

namespace Trulic.Compiler.Config;

public sealed record TrulicProjectConfig(
    IReadOnlyDictionary<string, string> Trackers,
    IReadOnlyDictionary<string, ConfigSeverityOverride> Diagnostics,
    string? TrulicLang = null,
    VerifyConfig? Verify = null,
    string? NamespacePrefix = null,
    FormattingOptions? Formatting = null,
    ModuleNamesConfig? ModuleNames = null)
{
    public IReadOnlyList<SourceGlob> Exclude { get; init; } = [];

    public ComplexityConfig? Complexity { get; init; }

    public DocsConfig Docs { get; init; } = DocsConfig.Default;

    public BoundaryConfig Boundary { get; init; } = BoundaryConfig.Default;

    public ProjectLayout Layout { get; init; } = ProjectLayout.Library;

    /// <summary>The member folders of a workspace, relative to its folder; null when the file is a project.</summary>
    public IReadOnlyList<string>? Projects { get; init; }

    /// <summary>The folders of the projects this project imports from, relative to its folder.</summary>
    public IReadOnlyList<string> References { get; init; } = [];

    /// <summary>The top-level keys the file writes, so a member replaces only those of its workspace.</summary>
    public IReadOnlyCollection<string> WrittenKeys { get; init; } = [];

    public bool IsWorkspace => Projects is not null;

    /// <summary>The namespace prefix of each module a referenced project owns, by module name: that project's own
    /// <c>namespace_prefix</c>, so its code emits as its own build emits it (ADR-0050). Never read from a file.</summary>
    public IReadOnlyDictionary<string, string?>? ReferencePrefixes { get; init; }

    /// <summary>The boundary configuration of each module a referenced project owns, by module name, so cross-project
    /// wire forms and collision checks honor each module's declaring project settings (#1669). Never read from a file.</summary>
    public IReadOnlyDictionary<string, BoundaryConfig>? ReferenceBoundaries { get; init; }

    internal IReadOnlyDictionary<string, ReferenceProject>? ReferenceProjects { get; init; }

    internal string? ProjectOf(string module) =>
        ReferenceProjects is not null && ReferenceProjects.TryGetValue(module, out var project) ? project.Directory : null;

    /// <summary>Whether a compile of the project of <paramref name="module"/> reads <paramref name="other"/>.</summary>
    internal bool Reads(string module, string other) =>
        ReferenceProjects is null || !ReferenceProjects.TryGetValue(module, out var project)
        || ProjectOf(other) is { } directory && project.Reads.Contains(directory);

    public BoundaryConfig BoundaryFor(string? moduleName) =>
        moduleName is not null && ReferenceBoundaries is { } refs && refs.TryGetValue(moduleName, out var own)
            ? own
            : Boundary;

    public static readonly TrulicProjectConfig Empty = new(
        new Dictionary<string, string>(),
        new Dictionary<string, ConfigSeverityOverride>());
}

/// <summary>A referenced project: its folder, and the folder of each project that its own compile reads.</summary>
internal sealed record ReferenceProject(string Directory, IReadOnlyCollection<string> Reads);

public enum ProjectLayout
{
    Library,
    InHost,
}

public enum ModuleNamesMode
{
    Declared,

    Folders,
}

public sealed record ModuleNamesConfig(
    ModuleNamesMode Mode,
    string? Root = null,
    string? Prefix = null);

public sealed record ExplorationConfig(
    string? Rule = null,
    int Budget = 1000,
    int Seed = 42,
    string Engines = "evaluator",
    bool Claims = true)
{
    public const int MaximumBudget = 100000;
}

public sealed record VerifyConfig(
    int? MaxParallelSmt = null,
    bool CollectProofEvidence = false,
    IReadOnlyList<string>? FailOn = null)
{
    public ExplorationConfig? Explore { get; init; }

    /// <summary>Whether a build looks for limits that no author states.</summary>
    public bool Discover { get; init; } = true;

    public static readonly IReadOnlyList<string> FailOnStates = ["failed", "unverified", "refused", "sampled"];

    public static readonly IReadOnlyList<string> DefaultFailOn = ["failed", "unverified"];
}

public sealed record DocsConfig(IReadOnlyList<string> Formats)
{
    public const string None = "none";
    public const string Links = "links";
    public const string Embedded = "embedded";

    public string? Source { get; init; }
    public string? MemberSource { get; init; }
    public static bool IsSourceMode(string? mode) => mode is None or Links or Embedded;

    public const string Markdown = "markdown";
    public const string Html = "html";
    public const string Json = "json";
    public const string OpenApi = "openapi";

    public static readonly IReadOnlyList<string> AllFormats = [Markdown, Html, Json, OpenApi];

    public static readonly DocsConfig Default = new([Markdown]);

    public bool Renders(string format) => Formats.Contains(format, StringComparer.Ordinal);
}

public enum ConfigSeverityOverride
{
    Error,
    Warning,
    Info,
    None,
}

public sealed record ComplexityConfig(int? Max = null);

public enum BoundaryCasing
{
    Pascal,
    Camel,
}

public sealed record BoundaryConfig(BoundaryCasing Casing = BoundaryCasing.Pascal)
{
    public static readonly BoundaryConfig Default = new(BoundaryCasing.Pascal);

    public string WireName(string fieldName)
    {
        var bare = fieldName.TrimStart('@');
        return Casing == BoundaryCasing.Camel
            ? System.Text.Json.JsonNamingPolicy.CamelCase.ConvertName(bare)
            : bare;
    }
}
