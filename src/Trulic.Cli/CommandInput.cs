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
    public static bool IsInvalid(string? inputDir, out int exitCode)
    {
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
            return true;
        }

        exitCode = 0;
        return false;
    }

    /// <summary>
    /// The zero-input gate the three gate commands share: <c>compile
    /// verify</c>, <c>compile check</c> and <c>compile format --check</c>.
    /// A gate that passes on a tree with no <c>.trulic</c> file reports a
    /// green build for a renamed or emptied directory, so the run refuses
    /// and the message names the directory; <c>--allow-empty</c> is the
    /// explicit opt-in for a tree that may hold no module. Returns
    /// <see langword="true"/> when the caller must stop, with
    /// <paramref name="exitCode"/> set. The accept / refuse decision lives
    /// in the dogfooded CliPolicy.trulic (EmptyInputVerdict); this method
    /// only translates vocabulary and renders.
    /// </summary>
    public static bool HasNoSources(int sourceCount, string inputDir, bool allowEmpty, out int exitCode)
    {
        switch (CliPolicyFunctions.EmptyInputVerdict(hasSources: sourceCount > 0, allowEmpty: allowEmpty))
        {
            case EmptyInputDecision.Variants.AllowEmpty:
                AnsiConsole.MarkupLine(
                    $"[yellow]No .trulic files found in {Markup.Escape(inputDir)} (--allow-empty).[/]");
                exitCode = 0;
                return true;
            case EmptyInputDecision.Variants.RejectEmpty:
                AnsiConsole.MarkupLine(
                    $"[red]Error:[/] no .trulic files found in [yellow]{Markup.Escape(inputDir)}[/]. " +
                    "Pass [yellow]--allow-empty[/] if an empty tree is expected.");
                exitCode = 1;
                return true;
            default:
                exitCode = 0;
                return false;
        }
    }
}
