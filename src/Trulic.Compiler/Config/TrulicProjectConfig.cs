namespace Trulic.Compiler.Config;

/// <summary>
/// Parsed contents of a <c>trulic.json</c> project configuration file.
/// All fields are optional; an empty file is valid and produces the <see cref="Empty"/> config.
/// </summary>
public sealed record TrulicProjectConfig(
    IReadOnlyDictionary<string, string> Trackers,
    IReadOnlyDictionary<string, ConfigSeverityOverride> Diagnostics,
    string? TrulicLang = null)
{
    /// <summary>Default config used when no <c>trulic.json</c> is found.</summary>
    public static readonly TrulicProjectConfig Empty = new(
        new Dictionary<string, string>(),
        new Dictionary<string, ConfigSeverityOverride>());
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
