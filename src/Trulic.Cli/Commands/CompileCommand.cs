using System.ComponentModel;
using Spectre.Console.Cli;

namespace Trulic.Cli.Commands;

/// <summary>
/// A bare <c>trulic compile</c> (#922): builds the whole system the root
/// <c>trulic.json</c> holds. It parses, analyzes and verifies every source and
/// renders the docs into <c>docs/generated</c> under the root, exactly as
/// <see cref="CompileDocsCommand"/> does. Documentation is part of the build,
/// not a separate step.
/// </summary>
public sealed class CompileCommand : Command<CompileCommand.Settings>
{
    public sealed class Settings : CommandSettings
    {
        [CommandOption("-o|--output <DIR>")]
        [Description("Write the docs here instead of docs/generated under the root (CI regenerates into a scratch directory and diffs it)")]
        public string? OutputDir { get; init; }

        [CommandOption("-f|--format <FORMAT>")]
        [Description("Output format(s): json, markdown, or all (default: all)")]
        public string Format { get; init; } = "all";

        [CommandOption("--include-mermaid")]
        [Description("Also emit standalone .mmd state diagrams alongside the primary format(s)")]
        public bool IncludeMermaid { get; init; }

        [CommandOption("--deterministic")]
        [Description("Emit reproducible output: omit `generatedAt` from docs.json so regeneration produces identical bytes")]
        public bool Deterministic { get; init; }

        [CommandOption("--no-verification-status")]
        [Description("Skip verification and render AST-only docs without verification badges")]
        public bool NoVerificationStatus { get; init; }

        [CommandOption("-v|--verbose")]
        [Description("Show detailed output")]
        public bool Verbose { get; init; }
    }

    protected override int Execute(CommandContext context, Settings settings, CancellationToken cancellationToken) =>
        CompileDocsCommand.Run(
            new CompileDocsCommand.Settings
            {
                OutputDir = settings.OutputDir,
                Format = settings.Format,
                IncludeMermaid = settings.IncludeMermaid,
                Deterministic = settings.Deterministic,
                NoVerificationStatus = settings.NoVerificationStatus,
                Verbose = settings.Verbose,
            },
            cancellationToken);
}
