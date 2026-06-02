using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Diagnostics;

public enum DiagnosticSeverity
{
    Error,
    Warning,
    Info
}

public record Diagnostic(
    string Code,
    string Message,
    DiagnosticSeverity Severity,
    SourceLocation Location)
{
    /// <summary>
    /// Width in characters of the source span this diagnostic points at,
    /// starting at <see cref="Location"/>. Drives the caret width in rendered
    /// output. Defaults to 1 (a single-column caret).
    /// </summary>
    public int Length { get; init; } = 1;

    /// <summary>
    /// Short text rendered next to the caret in the source snippet,
    /// e.g. <c>expected `;` here</c>. Null when there is nothing to add
    /// beyond <see cref="Message"/>.
    /// </summary>
    public string? Label { get; init; }

    /// <summary>
    /// Actionable fix suggestion rendered as a trailing <c>help:</c> line,
    /// e.g. <c>add a semicolon after the expression</c>. Null when no
    /// mechanical fix is derivable.
    /// </summary>
    public string? Help { get; init; }

    /// <summary>
    /// Structured names of what the parser expected at this location
    /// (token kinds or construct names). Carried separately from the rendered
    /// <see cref="Message"/> as the hook for structured/localized payloads (#69).
    /// </summary>
    public IReadOnlyList<string> Expected { get; init; } = Array.Empty<string>();

    /// <summary>
    /// The source text actually found at this location, when known.
    /// Structured counterpart of <see cref="Expected"/>.
    /// </summary>
    public string? Found { get; init; }

    public override string ToString() =>
        $"{Severity} {Code} ({Location.Line},{Location.Column}): {Message}";
}
