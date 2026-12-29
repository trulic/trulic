using Spectre.Console;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Cli;

internal static class DiagnosticOutput
{
    public static void WriteParseDiagnostics(
        IReadOnlyList<Diagnostic> diagnostics, string source, string fileName)
    {
        var rendered = DiagnosticRenderer.RenderAll(diagnostics, source, fileName, UseColor());
        Console.Out.WriteLine(rendered);
        Console.Out.WriteLine();
    }

    public static string Position(string? sourceFile, int line, int column) =>
        (sourceFile, line > 0) switch
        {
            (not null, true) => $"{sourceFile}({line},{column})",
            (not null, false) => sourceFile,
            (null, true) => $"({line},{column})",
            (null, false) => "",
        };

    public static string Location(Diagnostic diagnostic, string? sourceFile)
    {
        var position = Position(sourceFile, diagnostic.Location.Line, diagnostic.Location.Column);
        return position.Length == 0 ? "" : " " + position;
    }

    public static void WriteDiagnosticLine(Diagnostic diagnostic, string? sourceFile, IAnsiConsole? console = null)
    {
        var output = console ?? AnsiConsole.Console;
        var (color, prefix) = diagnostic.Severity switch
        {
            DiagnosticSeverity.Error => ("red", "ERR"),
            DiagnosticSeverity.Warning => ("yellow", "WRN"),
            _ => ("blue", "INF"),
        };

        var location = Markup.Escape(Location(diagnostic, sourceFile));

        output.MarkupLine(
            $"  [{color}]{prefix} {diagnostic.Code}[/]{location}: {Markup.Escape(diagnostic.Message)}");
        if (diagnostic.Help is { Length: > 0 } help)
            output.MarkupLine($"       {Markup.Escape(help).Replace("\n", "\n       ", StringComparison.Ordinal)}");
        if (Output.GitHubActions.Current is { } github)
            Output.CliOutput.WriteUnwrapped(output, github.Annotation(diagnostic, sourceFile, SourceRoot.Value));
        Report.Value?.Add(diagnostic, sourceFile);
    }

    private static readonly AsyncLocal<Build.DiagnosticsReport?> Report = new();

    /// <summary>The diagnostics that <see cref="WriteDiagnosticLine"/> prints also go to <paramref name="report"/>.</summary>
    public static IDisposable WithReport(Build.DiagnosticsReport? report)
    {
        var previous = Report.Value;
        Report.Value = report;
        return new Scope(() => Report.Value = previous);
    }

    private static readonly AsyncLocal<string?> SourceRoot = new();

    public static IDisposable WithSourceRoot(string root)
    {
        var previous = SourceRoot.Value;
        SourceRoot.Value = root;
        return new Scope(() => SourceRoot.Value = previous);
    }

    private sealed class Scope(Action restore) : IDisposable
    {
        public void Dispose() => restore();
    }

    private static bool UseColor() =>
        !Console.IsOutputRedirected
        && Environment.GetEnvironmentVariable("NO_COLOR") is null;
}
