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
public sealed record TrulicProjectConfig(
    IReadOnlyDictionary<string, string> Trackers,
    IReadOnlyDictionary<string, ConfigSeverityOverride> Diagnostics,
    string? TrulicLang = null,
    VerifyConfig? Verify = null,
    string? NamespacePrefix = null,
    FormattingOptions? Formatting = null)
{
    /// <summary>Default config used when no <c>trulic.json</c> is found.</summary>
    public static readonly TrulicProjectConfig Empty = new(
        new Dictionary<string, string>(),
        new Dictionary<string, ConfigSeverityOverride>());
}

/// <summary>
/// The <c>verify</c> section of <c>trulic.json</c>. Knobs that govern the
/// in-process verification runtime and the LSP scheduler (ADR-0004).
/// </summary>
/// <param name="MaxParallelSmt">
/// Worker-pool ceiling for cold SMT discharges in the LSP scheduler.
/// When null the scheduler picks its own default
/// (<c>min(8, ProcessorCount - 1)</c>).
/// </param>
public sealed record VerifyConfig(int? MaxParallelSmt = null);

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
