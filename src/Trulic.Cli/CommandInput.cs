using Spectre.Console;
using Trulic.Compiler.Config;
using CliPolicyFunctions = Trulic.Cli.CliPolicy.CliPolicyFunctions;
using EmptyInputDecision = Trulic.Cli.CliPolicy.EmptyInputDecision;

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
    /// can still carry config or scan errors
    /// (<see cref="TrulicRoot.HasErrors"/>); each command renders them and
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
    /// The zero-input gate the gate commands share: <c>compile verify</c>,
    /// <c>compile check</c>, <c>compile format --check</c> and <c>compile
    /// mutate</c>. A gate that passes on a system with no <c>.trulic</c> file
    /// reports a green build for an emptied or wrongly excluded tree, so the
    /// run refuses and the message names the root; <c>--allow-empty</c> is
    /// the explicit opt-in for a system that may hold no module. Renders the
    /// refusal or the notice through <paramref name="write"/> and hands the
    /// verdict back, because what follows an allowed empty system differs per
    /// command: <c>compile verify</c> and <c>compile mutate</c> run on, so
    /// their report options still produce an artifact.
    /// <see cref="CliPolicy.CliPolicyFunctions.EmptyInputVerdict"/> owns the
    /// accept / refuse decision; this method translates vocabulary and
    /// renders.
    /// </summary>
    /// <param name="write">
    /// Sink for one Spectre markup line. <c>compile mutate</c> passes its
    /// own writer, because a <c>--format json</c> run owns standard output.
    /// </param>
    public static EmptyInputDecision SourcesVerdict(
        int sourceCount, string rootDir, bool allowEmpty, Action<string>? write = null)
    {
        write ??= AnsiConsole.MarkupLine;
        var verdict = CliPolicyFunctions.EmptyInputVerdict(hasSources: sourceCount > 0, allowEmpty: allowEmpty);
        switch (verdict)
        {
            case EmptyInputDecision.Variants.Proceed:
                break;
            case EmptyInputDecision.Variants.AllowEmpty:
                write($"[yellow]No .trulic files found under the root {Markup.Escape(rootDir)} (--allow-empty).[/]");
                break;
            case EmptyInputDecision.Variants.RejectEmpty:
                write(
                    $"[red]Error:[/] no .trulic files found under the root [yellow]{Markup.Escape(rootDir)}[/]. " +
                    "Pass [yellow]--allow-empty[/] if an empty system is expected.");
                break;
            default:
                // A new verdict must state what a gate does with it. Falling
                // through would open the gate, which is the one direction a
                // gate may not take by default.
                throw new NotSupportedException($"unmapped empty-input verdict: {verdict}");
        }
        return verdict;
    }

    /// <summary>
    /// <see cref="SourcesVerdict"/> for a command that has nothing left to
    /// do on an allowed empty system. Returns <see langword="true"/> when the
    /// caller must stop, with <paramref name="exitCode"/> set.
    /// </summary>
    public static bool StopsOnNoSources(int sourceCount, string rootDir, bool allowEmpty, out int exitCode)
    {
        var verdict = SourcesVerdict(sourceCount, rootDir, allowEmpty);
        exitCode = verdict is EmptyInputDecision.Variants.RejectEmpty ? 1 : 0;
        return verdict is not EmptyInputDecision.Variants.Proceed;
    }

    private sealed class Restore(string? previous) : IDisposable
    {
        public void Dispose() => StartDirectoryOverride.Value = previous;
    }
}
