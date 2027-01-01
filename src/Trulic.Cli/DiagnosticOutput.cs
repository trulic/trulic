using Spectre.Console;
using Trulic.Cli.OutputPolicy;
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
        (sourceFile ?? "") + (line > 0 ? $"({line},{column})" : "");

    internal static BuildSeverity Severity(DiagnosticSeverity severity) => severity switch
    {
        DiagnosticSeverity.Error => BuildSeverity.Error,
        DiagnosticSeverity.Warning => BuildSeverity.Warning,
        DiagnosticSeverity.Info => BuildSeverity.Info,
        _ => throw new ArgumentOutOfRangeException(nameof(severity)),
    };

    public static string Location(Diagnostic diagnostic, string? sourceFile)
    {
        var position = Position(sourceFile, diagnostic.Location.Line, diagnostic.Location.Column);
        return position.Length == 0 ? "" : " " + position;
    }

    public static void WriteDiagnosticLine(Diagnostic diagnostic, string? sourceFile)
    {
        var mark = OutputPolicyFunctions.DiagnosticMark(Severity(diagnostic.Severity));
        var location = Markup.Escape(Location(diagnostic, sourceFile));

        AnsiConsole.MarkupLine(
            $"  [{mark.Color}]{mark.Label} {diagnostic.Code}[/]{location}: {Markup.Escape(diagnostic.Message)}");
        if (diagnostic.Help is { Length: > 0 } help)
            AnsiConsole.MarkupLine($"       {Markup.Escape(help).Replace("\n", "\n       ", StringComparison.Ordinal)}");
        if (Output.GitHubActions.Current is { } github)
            Output.CliOutput.WriteUnwrapped(AnsiConsole.Console, github.Annotation(diagnostic, sourceFile, SourceRoot.Value));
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
        OutputPolicyFunctions.UseColor(Console.IsOutputRedirected, Environment.GetEnvironmentVariable("NO_COLOR") is not null);
}
