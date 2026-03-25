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
    public override string ToString() =>
        $"{Severity} {Code} ({Location.Line},{Location.Column}): {Message}";
}
