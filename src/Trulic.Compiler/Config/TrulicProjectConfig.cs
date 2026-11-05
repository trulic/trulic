using Trulic.Compiler.Formatting;

namespace Trulic.Compiler.Config;

/// <summary>
/// Parsed contents of a <c>trulic.json</c> project configuration file.
/// All fields are optional; an empty file is valid and produces the <see cref="Empty"/> config.
/// </summary>
/// <param name="NamespacePrefix">
/// Project-wide emit-namespace prefix (#306, ADR-0006). Every module that does
/// not declare its own file-level <c>namespace</c> clause emits into
/// <c>{NamespacePrefix}.{ModuleName}</c>. Null when not configured.
/// </param>
/// <param name="Formatting">
/// The <c>formatting</c> section knobs (#217). Null when the file declares no
/// <c>formatting</c> section; consumers fall back to
/// <see cref="FormattingOptions.Default"/>.
/// </param>
/// <param name="ModuleNames">
/// The <c>module_names</c> section (ADR-0014): how a module's identity is
/// formed. Null (or <see cref="ModuleNamesMode.Declared"/>) keeps today's
/// behavior — the identity is the declared dotted name verbatim. Under
/// <see cref="ModuleNamesMode.Folders"/> the identity is composed from the
/// folder path relative to <c>root</c>. Unlike <see cref="NamespacePrefix"/>
/// (a deployment knob that never touches identity), this is a
/// source-organization mode versioned with the source.
/// </param>
public sealed record TrulicProjectConfig(
    IReadOnlyDictionary<string, string> Trackers,
    IReadOnlyDictionary<string, ConfigSeverityOverride> Diagnostics,
    string? TrulicLang = null,
    VerifyConfig? Verify = null,
    string? NamespacePrefix = null,
    FormattingOptions? Formatting = null,
    ModuleNamesConfig? ModuleNames = null)
{
    /// <summary>
    /// The <c>exclude</c> globs (#922): files under the root that are not
    /// sources of the system. <see cref="TrulicSources"/> applies them.
    /// </summary>
    public IReadOnlyList<SourceGlob> Exclude { get; init; } = [];

    /// <summary>The optional source complexity ceiling.</summary>
    public ComplexityConfig? Complexity { get; init; }

    /// <summary>The <c>docs</c> section (#922): what a build renders.</summary>
    public DocsConfig Docs { get; init; } = DocsConfig.Default;

    /// <summary>Default config used when no <c>trulic.json</c> is found.</summary>
    public static readonly TrulicProjectConfig Empty = new(
        new Dictionary<string, string>(),
        new Dictionary<string, ConfigSeverityOverride>());
}

/// <summary>How a module's fully-qualified identity is formed (ADR-0014).</summary>
public enum ModuleNamesMode
{
    /// <summary>The identity is the declared dotted name, verbatim (today's behavior).</summary>
    Declared,

    /// <summary>
    /// The identity is composed: <c>prefix</c> + folder segments (relative to
    /// <c>root</c>, verbatim apart from <c>-</c> → <c>_</c>) + the declared
    /// leaf. Move = rename.
    /// </summary>
    Folders,
}

/// <summary>
/// The <c>module_names</c> section of <c>trulic.json</c> (ADR-0014).
/// </summary>
/// <param name="Mode">Declared (default) or folder-derived identity.</param>
/// <param name="Root">
/// Folder-mode anchor: the directory, relative to the <c>trulic.json</c>
/// location, that folder segments are measured from. Null anchors at the
/// config directory itself. Ignored in declared mode.
/// </param>
/// <param name="Prefix">
/// Folder-mode leading identity segment(s), e.g. a vendor prefix
/// (<c>Acme</c>). Null adds nothing. Ignored in declared mode.
/// </param>
public sealed record ModuleNamesConfig(
    ModuleNamesMode Mode,
    string? Root = null,
    string? Prefix = null);

/// <summary>
/// The <c>verify</c> section of <c>trulic.json</c>. Knobs that govern the
/// in-process verification runtime and the LSP scheduler (ADR-0004).
/// </summary>
/// <param name="MaxParallelSmt">
/// Worker-pool ceiling for concurrent SMT discharges in
/// <c>trulic compile</c> and the LSP scheduler. When null the CLI uses
/// <c>ProcessorCount</c>; the LSP uses <c>min(8, max(1, ProcessorCount - 1))</c>.
/// </param>
/// <param name="CollectProofEvidence">
/// When true, verified proofs run a separate unsat-core solve and report
/// per-obligation assumption evidence. False by default.
/// </param>
/// <param name="FailOn">
/// The verification states that fail <c>trulic compile</c>, lowercased and
/// each one of <see cref="FailOnStates"/>. Null when the key is absent, which
/// means <see cref="DefaultFailOn"/>.
/// </param>
public sealed record VerifyConfig(
    int? MaxParallelSmt = null,
    bool CollectProofEvidence = false,
    IReadOnlyList<string>? FailOn = null)
{
    /// <summary>The states <c>verify.failOn</c> may name.</summary>
    public static readonly IReadOnlyList<string> FailOnStates = ["failed", "unverified", "refused", "sampled"];

    /// <summary>The failing set when <c>verify.failOn</c> is absent (ADR-0002).</summary>
    public static readonly IReadOnlyList<string> DefaultFailOn = ["failed", "unverified"];
}

/// <summary>
/// The <c>docs</c> section of <c>trulic.json</c> (#922): the formats a build
/// renders into <c>docs/generated</c>.
/// </summary>
/// <param name="Formats">
/// Distinct values of <see cref="AllFormats"/>, in the order written. An
/// absent or empty list is <see cref="Default"/>.
/// </param>
public sealed record DocsConfig(IReadOnlyList<string> Formats)
{
    public const string Markdown = "markdown";
    public const string Html = "html";
    public const string Json = "json";

    /// <summary>The values <c>docs.formats</c> may hold.</summary>
    public static readonly IReadOnlyList<string> AllFormats = [Markdown, Html, Json];

    /// <summary>The docs a build renders when <c>docs.formats</c> is absent or empty.</summary>
    public static readonly DocsConfig Default = new([Markdown]);

    public bool Renders(string format) => Formats.Contains(format, StringComparer.Ordinal);
}

/// <summary>
/// Severity value that a diagnostic code may be overridden to in <c>trulic.json</c>.
/// <c>None</c> suppresses the diagnostic entirely.
/// </summary>
public enum ConfigSeverityOverride
{
    Error,
    Warning,
    Info,
    None,
}

/// <summary>The optional source complexity ceiling.</summary>
public sealed record ComplexityConfig(int? Max = null);
