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
/// <param name="Docs">
/// The <c>docs</c> section (#922): the <c>compile docs</c> runs that together
/// render one generated-docs tree. A bare <c>trulic compile docs</c> performs
/// every run and writes the tree's front page, which no single run can know
/// about its siblings. Null when not configured.
/// </param>
public sealed record TrulicProjectConfig(
    IReadOnlyDictionary<string, string> Trackers,
    IReadOnlyDictionary<string, ConfigSeverityOverride> Diagnostics,
    string? TrulicLang = null,
    VerifyConfig? Verify = null,
    string? NamespacePrefix = null,
    FormattingOptions? Formatting = null,
    ModuleNamesConfig? ModuleNames = null,
    DocsConfig? Docs = null)
{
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
/// <c>compile verify</c> and the LSP scheduler. When null the CLI uses
/// <c>ProcessorCount</c>; the LSP uses <c>min(8, max(1, ProcessorCount - 1))</c>.
/// </param>
/// <param name="CollectProofEvidence">
/// When true, verified proofs run a separate unsat-core solve and report
/// per-obligation assumption evidence. False by default.
/// </param>
public sealed record VerifyConfig(
    int? MaxParallelSmt = null,
    bool CollectProofEvidence = false);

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

/// <summary>
/// The <c>docs</c> section of <c>trulic.json</c> (#922).
/// </summary>
/// <param name="Root">
/// The generated-docs tree, relative to the <c>trulic.json</c> location. The
/// tree's <c>README.md</c> indexes every run.
/// </param>
/// <param name="Runs">
/// One entry per <c>compile docs</c> run, in the order the index lists them.
/// The loader guarantees at least one, and that no two outputs are the same
/// directory or nest inside each other.
/// </param>
public sealed record DocsConfig(
    string Root,
    IReadOnlyList<DocsRun> Runs);

/// <summary>One <c>compile docs</c> run inside a <see cref="DocsConfig"/>.</summary>
/// <param name="Input">
/// The source tree, relative to the <c>trulic.json</c> location, with
/// <c>/</c> separators. Kept relative because the index prints it: an
/// absolute path would bake one machine's layout into committed output.
/// </param>
/// <param name="Output">
/// The run's output directory, relative to <see cref="DocsConfig.Root"/>, with
/// <c>/</c> separators.
/// </param>
public sealed record DocsRun(
    string Input,
    string Output);
