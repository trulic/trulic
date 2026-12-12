using Spectre.Console;
using Trulic.Compiler.Config;

namespace Trulic.Cli;

internal static class CommandInput
{
    private static readonly AsyncLocal<string?> StartDirectoryOverride = new();

    internal static IDisposable StartIn(string directory)
    {
        var previous = StartDirectoryOverride.Value;
        StartDirectoryOverride.Value = directory;
        return new Restore(previous);
    }

    internal static string StartDirectory =>
        StartDirectoryOverride.Value ?? Directory.GetCurrentDirectory();

    public static TrulicRoot? FindSystem(out int exitCode, Action<string>? write = null)
    {
        write ??= AnsiConsole.MarkupLine;
        var start = Path.GetFullPath(StartDirectory);
        var root = TrulicRoot.Find(start);
        if (root is null)
        {
            write(
                $"[red]Error:[/] no {TrulicProjectConfigLoader.FileName} in [yellow]{Markup.Escape(start)}[/] or a parent directory "
                + "(the search stops at a directory that holds .git).");
            write("Run [yellow]trulic init[/] to create one.");
            exitCode = 1;
            return null;
        }

        if (root.IsWorkspace && !root.HasErrors)
        {
            write(
                $"[red]Error:[/] [yellow]{Markup.Escape(root.ConfigPath)}[/] is a workspace. "
                + "Run the command in the folder of one of its members.");
            exitCode = 1;
            return null;
        }

        exitCode = 0;
        return root;
    }

    public static string ErrorCause(TrulicRoot system) =>
        system.Diagnostics.First(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error).Code
            == Trulic.Compiler.Diagnostics.DiagnosticCodes.ConfigNoSources
            ? "no .trulic file under the root"
            : "invalid trulic.json";

    private sealed class Restore(string? previous) : IDisposable
    {
        public void Dispose() => StartDirectoryOverride.Value = previous;
    }
}
