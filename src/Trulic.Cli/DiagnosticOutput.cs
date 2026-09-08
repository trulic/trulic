using Spectre.Console;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Cli;

/// <summary>
/// Shared rendering of diagnostics for CLI commands (#263): rustc-style source
/// snippets with carets and help suggestions via <see cref="DiagnosticRenderer"/>
/// for parse diagnostics, and a compact single line for the analysis /
/// verification diagnostics every command surfaces.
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

    /// <summary>
    /// Where something points, rendered once for every CLI surface that says
    /// so: `file(line,column)`, the file alone, a bare `(line,column)`, or
    /// nothing. A line at or below zero is the "unknown location" spelling
    /// <see cref="Trulic.Compiler.Diagnostics.DiagnosticRenderer"/> reads
    /// before it omits its own location line: a `trulic.json` that fails
    /// before any token carries no position, and `(0,0)` names a place no
    /// file has.
    /// </summary>
    public static string Position(string? sourceFile, int line, int column) =>
        (sourceFile, line > 0) switch
        {
            (not null, true) => $"{sourceFile}({line},{column})",
            (not null, false) => sourceFile,
            (null, true) => $"({line},{column})",
            (null, false) => "",
        };

    /// <summary>
    /// A diagnostic's <see cref="Position"/> with a leading space, ready to
    /// interpolate after the code, or an empty string when there is nothing
    /// to say.
    /// </summary>
    public static string Location(Diagnostic diagnostic, string? sourceFile)
    {
        var position = Position(sourceFile, diagnostic.Location.Line, diagnostic.Location.Column);
        return position.Length == 0 ? "" : " " + position;
    }

    /// <summary>Same line shape as <see cref="WriteDiagnosticLine"/>, written
    /// plain (no markup, no color) to <paramref name="writer"/>. For command
    /// modes whose stdout an artifact contract owns (`--format json`):
    /// diagnostics route to standard error so stdout stays machine-parseable.
    /// Plain <see cref="TextWriter"/> rather than a Spectre console because a
    /// Spectre console constructed over a redirected stderr silently drops
    /// its output (observed with Spectre.Console 0.55).</summary>
    public static void WriteDiagnosticLinePlain(Diagnostic diagnostic, string? sourceFile, TextWriter writer)
    {
        var prefix = diagnostic.Severity switch
        {
            DiagnosticSeverity.Error => "ERR",
            DiagnosticSeverity.Warning => "WRN",
            _ => "INF",
        };
        var location = Location(diagnostic, sourceFile);
        writer.WriteLine($"  {prefix} {diagnostic.Code}{location}: {diagnostic.Message}");
    }

    /// <summary>
    /// Writes one diagnostic as a compact single line
    /// (<c>ERR TRULICxxxx file(line,col): message</c>).
    /// <para>
    /// <paramref name="sourceFile"/> is <b>required, not optional</b>: a
    /// <see cref="Trulic.Compiler.Ast.SourceLocation"/> carries only line/column, so the same
    /// position is ambiguous across a multi-file project. Forcing every caller
    /// to name the owning file — or pass <c>null</c> for a diagnostic that has
    /// no single source, e.g. a <c>trulic.json</c> config error — keeps that
    /// decision explicit at each call site instead of defaulting to a bare,
    /// file-less location that silently misattributes.
    /// </para>
    /// </summary>
    public static void WriteDiagnosticLine(Diagnostic diagnostic, string? sourceFile)
    {
        var (color, prefix) = diagnostic.Severity switch
        {
            DiagnosticSeverity.Error => ("red", "ERR"),
            DiagnosticSeverity.Warning => ("yellow", "WRN"),
            _ => ("blue", "INF"),
        };

        // File names and diagnostic messages can legally contain characters
        // Spectre treats as markup (`[`, `]`); escape both before interpolating.
        var location = Markup.Escape(Location(diagnostic, sourceFile));

        AnsiConsole.MarkupLine(
            $"  [{color}]{prefix} {diagnostic.Code}[/]{location}: {Markup.Escape(diagnostic.Message)}");
    }

    // NO_COLOR (https://no-color.org/) disables color by its mere presence,
    // regardless of value, so an empty string still counts — only an unset
    // variable (null) leaves color enabled.
    private static bool UseColor() =>
        !Console.IsOutputRedirected
        && Environment.GetEnvironmentVariable("NO_COLOR") is null;
}
