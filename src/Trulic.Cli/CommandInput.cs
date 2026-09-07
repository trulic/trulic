using Spectre.Console;
using CliPolicyFunctions = Trulic.Cli.CliPolicy.CliPolicyFunctions;
using EmptyInputDecision = Trulic.Cli.CliPolicy.EmptyInputDecision;

namespace Trulic.Cli;

/// <summary>
/// Shared front-door validation for the <c>--input</c> directory every compile
/// subcommand takes. Spectre instantiates settings by reflection, which does
/// not enforce the C# <c>required</c> modifier, so an omitted <c>--input</c>
/// arrives as an empty/null value rather than a parse error (#481). Centralizing
/// the check keeps the "option is required" and "directory not found" messages
/// identical across commands and guarantees both paths exit non-zero.
/// </summary>
internal static class CommandInput
{
    /// <summary>
    /// Validates <paramref name="inputDir"/>. When it is missing (omitted
    /// <c>--input</c>) or names a directory that does not exist, writes the
    /// matching error, sets <paramref name="exitCode"/> to 1, and returns
    /// <see langword="true"/> so the caller can bail. Otherwise returns
    /// <see langword="false"/>.
    /// </summary>
    public static bool IsInvalid(string? inputDir, out int exitCode) =>
        IsInvalid(inputDir, out exitCode, out _);

    /// <summary>
    /// <see cref="IsInvalid(string?, out int)"/> plus which of the two
    /// failures occurred. A missing <c>--input</c> is a defect in the
    /// command line; a directory that does not exist is a property of the
    /// workspace — the renamed half of the accident the zero-input gate
    /// catches — so <c>compile verify</c> reports it the way it reports
    /// every other workspace abort.
    /// </summary>
    public static bool IsInvalid(string? inputDir, out int exitCode, out bool directoryMissing)
    {
        directoryMissing = false;
        if (string.IsNullOrWhiteSpace(inputDir))
        {
            AnsiConsole.MarkupLine("[red]Error:[/] the [yellow]--input[/] option is required.");
            exitCode = 1;
            return true;
        }

        if (!Directory.Exists(inputDir))
        {
            AnsiConsole.MarkupLine($"[red]Error:[/] Input directory not found: [yellow]{Markup.Escape(inputDir)}[/]");
            exitCode = 1;
            directoryMissing = true;
            return true;
        }

        exitCode = 0;
        return false;
    }

    /// <summary>
    /// The zero-input gate the gate commands share: <c>compile verify</c>,
    /// <c>compile check</c>, <c>compile format --check</c> and <c>compile
    /// mutate</c>. A gate that passes on a tree with no <c>.trulic</c> file
    /// reports a green build for a renamed or emptied directory, so the run
    /// refuses and the message names the directory; <c>--allow-empty</c> is
    /// the explicit opt-in for a tree that may hold no module. Renders the
    /// refusal or the notice through <paramref name="write"/> and hands the
    /// verdict back, because what follows an allowed empty tree differs per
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
        int sourceCount, string inputDir, bool allowEmpty, Action<string>? write = null)
    {
        write ??= AnsiConsole.MarkupLine;
        var verdict = CliPolicyFunctions.EmptyInputVerdict(hasSources: sourceCount > 0, allowEmpty: allowEmpty);
        switch (verdict)
        {
            case EmptyInputDecision.Variants.Proceed:
                break;
            case EmptyInputDecision.Variants.AllowEmpty:
                write($"[yellow]No .trulic files found in {Markup.Escape(inputDir)} (--allow-empty).[/]");
                break;
            case EmptyInputDecision.Variants.RejectEmpty:
                write(
                    $"[red]Error:[/] no .trulic files found in [yellow]{Markup.Escape(inputDir)}[/]. " +
                    "Pass [yellow]--allow-empty[/] if an empty tree is expected.");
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
    /// do on an allowed empty tree. Returns <see langword="true"/> when the
    /// caller must stop, with <paramref name="exitCode"/> set.
    /// </summary>
    public static bool StopsOnNoSources(int sourceCount, string inputDir, bool allowEmpty, out int exitCode)
    {
        var verdict = SourcesVerdict(sourceCount, inputDir, allowEmpty);
        exitCode = verdict is EmptyInputDecision.Variants.RejectEmpty ? 1 : 0;
        return verdict is not EmptyInputDecision.Variants.Proceed;
    }
}
