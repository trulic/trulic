using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Diagnostics;

public enum DiagnosticSeverity
{
    Error,
    Warning,
    Info
}

public sealed record SuggestedVerifyRow(string Function, string Row)
{
    public ulong? Hash { get; init; }
}

public sealed record MissingForallBinding(
    string Claim,
    string Parameter,
    SourceLocation BlockLocation);

public sealed record MissingImport(string Module, string Name)
{
    /// <summary>The spelling of the import that must list <see cref="Name"/>, when a qualifier is written with it;
    /// null when any import of <see cref="Module"/> may list it.</summary>
    public string? Qualifier { get; init; }
}

internal sealed record SourceChange(SourceLocation Start, SourceLocation End, string Replacement);

internal sealed record SourceFix(string Title, IReadOnlyList<SourceChange> Changes, bool RemoveTrailingComma = false);

public record Diagnostic(
    string Code,
    string Message,
    DiagnosticSeverity Severity,
    SourceLocation Location)
{
    public int Length { get; init; } = 1;

    public string? Label { get; init; }

    public string? Help { get; init; }

    public IReadOnlyList<string> Expected { get; init; } = Array.Empty<string>();

    public string? Found { get; init; }

    public SuggestedVerifyRow? SuggestedRow { get; init; }

    public MissingForallBinding? MissingForallBinding { get; init; }

    public MissingImport? MissingImport { get; init; }

    public string? SourceFile { get; init; }

    internal SourceFix? Fix { get; init; }

    public override string ToString() =>
        $"{Severity} {Code} ({Location.Line},{Location.Column}): {Message}";
}
