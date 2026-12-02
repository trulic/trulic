using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Diagnostics;

public enum DiagnosticSeverity
{
    Error,
    Warning,
    Info
}

/// <summary>A suggested verify row: the function's simple name and the row
/// as written, <c>(-1000) == ___</c>.</summary>
public sealed record SuggestedVerifyRow(string Function, string Row)
{
    /// <summary>
    /// The hash of the text the row was named for, when the editor named it:
    /// the function's dead-outcome entry hash, which covers its code, what it
    /// calls, and its rows. The quick fix inserts the row only while the
    /// workspace has that hash (Copilot r4441051896).
    /// </summary>
    public ulong? Hash { get; init; }
}

/// <summary>An enclosing parameter read by a function claim that did not bind it.</summary>
public sealed record MissingForallBinding(
    string Claim,
    string Parameter,
    SourceLocation BlockLocation);

/// <summary>The import that would bring <paramref name="Name"/> in: the one
/// module of the system that declares it (#1365).</summary>
public sealed record MissingImport(string Module, string Name);

internal sealed record SourceChange(SourceLocation Start, SourceLocation End, string Replacement);

internal sealed record SourceFix(string Title, IReadOnlyList<SourceChange> Changes, bool RemoveTrailingComma = false);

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

    /// <summary>
    /// The verify row an untaken outcome's diagnostic (TRULIC3005) suggests,
    /// and the function it goes on, when one was found (#1276 Q2): what
    /// <c>trulic compile fix</c> and the editor's quick fix insert, carried
    /// beside <see cref="Message"/> so neither reads it back out of the text.
    /// </summary>
    public SuggestedVerifyRow? SuggestedRow { get; init; }

    /// <summary>The binding that a claim must add for this read.</summary>
    public MissingForallBinding? MissingForallBinding { get; init; }

    /// <summary>The import an undefined name needs, when exactly one other
    /// module declares it: what <c>trulic compile fix</c> and the editor's
    /// quick fix add.</summary>
    public MissingImport? MissingImport { get; init; }

    internal SourceFix? Fix { get; init; }

    public override string ToString() =>
        $"{Severity} {Code} ({Location.Line},{Location.Column}): {Message}";
}
