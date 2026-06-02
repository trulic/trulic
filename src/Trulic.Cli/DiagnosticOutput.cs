using Trulic.Compiler.Diagnostics;

namespace Trulic.Cli;

/// <summary>
/// Shared rendering of parse diagnostics for CLI commands (#263): rustc-style
/// source snippets with carets and help suggestions via
/// <see cref="DiagnosticRenderer"/>.
/// <para>
/// Color follows the rustc heuristic: ANSI color when stdout is a terminal,
/// plain text when piped or redirected, and always plain when the
/// <c>NO_COLOR</c> environment variable is set.
/// </para>
/// </summary>
internal static class DiagnosticOutput
{
    /// <summary>
    /// Writes the rendered diagnostics for one source file to standard output.
    /// </summary>
    public static void WriteParseDiagnostics(
        IReadOnlyList<Diagnostic> diagnostics, string source, string fileName)
    {
        var rendered = DiagnosticRenderer.RenderAll(diagnostics, source, fileName, UseColor());
        Console.Out.WriteLine(rendered);
        Console.Out.WriteLine();
    }

    private static bool UseColor() =>
        !Console.IsOutputRedirected
        && string.IsNullOrEmpty(Environment.GetEnvironmentVariable("NO_COLOR"));
}
