using Spectre.Console;
using Trulic.Compiler.Config;

namespace Trulic.Cli;

/// <summary>
/// The front door every command shares (#922): a command acts on the whole
/// system whose root <c>trulic.json</c> it finds by walking up from the
/// current directory (<see cref="TrulicRoot"/>). No option names a source
/// tree or a config file.
/// </summary>
internal static class CommandInput
{
    private static readonly AsyncLocal<string?> StartDirectoryOverride = new();

    /// <summary>
    /// Test seam: commands run in this call context start the walk at
    /// <paramref name="directory"/> instead of the process's current
    /// directory, which tests must not change. Dispose to restore.
    /// </summary>
    internal static IDisposable StartIn(string directory)
    {
        var previous = StartDirectoryOverride.Value;
        StartDirectoryOverride.Value = directory;
        return new Restore(previous);
    }

    /// <summary>Where the walk to the root starts.</summary>
    internal static string StartDirectory =>
        StartDirectoryOverride.Value ?? Directory.GetCurrentDirectory();

    /// <summary>
    /// The system that holds <see cref="StartDirectory"/>. When there is no
    /// root, writes the error through <paramref name="write"/>, sets
    /// <paramref name="exitCode"/> to 1 and returns null. A returned system
    /// can still carry config or scan errors (<see cref="TrulicRoot.HasErrors"/>),
    /// a root with no source among them; each command renders them and
    /// aborts in its own words.
    /// </summary>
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

        exitCode = 0;
        return root;
    }

    /// <summary>
    /// What stops a command on a system with errors, in the words its abort
    /// line and abort reports use: a root with no source, or a config error.
    /// </summary>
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
