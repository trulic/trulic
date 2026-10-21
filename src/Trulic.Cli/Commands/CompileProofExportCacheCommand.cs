using System;
using System.ComponentModel;
using System.IO;
using Spectre.Console.Cli;
using Trulic.Verification;

namespace Trulic.Cli.Commands;

/// <summary>
/// <c>compile proof export-cache</c> (#207): write the committable
/// <c>proof-status.json</c> sidecar from the root's discharge cache. Committing it
/// makes the verification claim diff-reviewable — a PR that breaks or drifts a
/// proof flips an entry, and a CI <c>git diff --exit-code</c> gate catches it.
/// </summary>
public sealed class CompileProofExportCacheCommand : Command<CompileProofExportCacheCommand.Settings>
{
    public sealed class Settings : CommandSettings
    {
        [CommandOption("-o|--output <PATH>")]
        [Description("Sidecar output path (default: <root>/verify/proof-status.json)")]
        public string? OutputPath { get; init; }
    }

    protected override int Execute(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        if (Trulic.Cli.CommandInput.FindSystem(out var noRoot) is not { } system)
            return noRoot;

        var output = settings.OutputPath ?? Path.Combine(system.Directory, "verify", "proof-status.json");
        var count = ProofStatus.ExportSidecar(system.Directory, output);

        Console.WriteLine($"Wrote {count} claim(s) to {output}");
        return 0;
    }
}
