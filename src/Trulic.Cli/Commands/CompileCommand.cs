using System.ComponentModel;
using Spectre.Console.Cli;

namespace Trulic.Cli.Commands;

/// <summary>
/// A bare <c>trulic compile</c> (#922): builds the project that the
/// <c>docs</c> section of <c>trulic.json</c> describes. Each run parses,
/// analyzes and verifies its source tree and renders its docs, exactly as
/// <c>compile docs --input</c> would, and the tree's <c>README.md</c> indexes
/// the runs. Documentation is part of the build, not a separate step.
/// </summary>
public sealed class CompileCommand : Command<CompileCommand.Settings>
{
    public sealed class Settings : CommandSettings
    {
        [CommandOption("-o|--output <DIR>")]
        [Description("Write the docs tree here instead of `docs.root` (CI regenerates into a scratch directory and diffs it)")]
        public string? OutputDir { get; init; }

        [CommandOption("-f|--format <FORMAT>")]
        [Description("Output format(s): json, markdown, or all (default: all)")]
        public string Format { get; init; } = "all";

        [CommandOption("--include-mermaid")]
        [Description("Also emit standalone .mmd state diagrams alongside the primary format(s)")]
        public bool IncludeMermaid { get; init; }

        [CommandOption("--config <PATH>")]
        [Description("Path to trulic.json project config (default: auto-discovered from the current directory)")]
        public string? ConfigPath { get; init; }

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
        CompileDocsCommand.RunTree(
            new CompileDocsCommand.Settings
            {
                OutputDir = settings.OutputDir,
                Format = settings.Format,
                IncludeMermaid = settings.IncludeMermaid,
                ConfigPath = settings.ConfigPath,
                Deterministic = settings.Deterministic,
                NoVerificationStatus = settings.NoVerificationStatus,
                Verbose = settings.Verbose,
            },
            cancellationToken);
}
