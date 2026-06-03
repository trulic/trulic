using System;
using System.ComponentModel;
using System.IO;
using System.Linq;
using Spectre.Console.Cli;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;
using Trulic.Verification;

namespace Trulic.Cli.Commands;

/// <summary>
/// <c>compile proof status</c> (#207): report cached proof / conjecture
/// verification state per claim without discharging anything. <c>--stale</c>
/// narrows to entries whose logic has drifted from the cache and need
/// re-verification. Read-only: always exits 0.
/// <para>
/// Output is plain text (one claim per line) so it stays readable in CI logs
/// and other non-interactive contexts where rich tables collapse.
/// </para>
/// </summary>
public sealed class CompileProofStatusCommand : Command<CompileProofStatusCommand.Settings>
{
    public sealed class Settings : CommandSettings
    {
        [CommandOption("-i|--input <DIR>")]
        [Description("Directory containing .trulic source files")]
        public required string InputDir { get; init; }

        [CommandOption("--stale")]
        [Description("Show only entries whose cached logic has drifted from the current source")]
        public bool StaleOnly { get; init; }
    }

    protected override int Execute(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        if (!Directory.Exists(settings.InputDir))
        {
            Console.Error.WriteLine($"Error: Input directory not found: {settings.InputDir}");
            return 1;
        }

        var modules = new System.Collections.Generic.List<ModuleDecl>();
        var paths = new System.Collections.Generic.List<string>();
        foreach (var file in Directory.GetFiles(settings.InputDir, "*.trulic", SearchOption.AllDirectories))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var (module, _) = TrulicParser.TryParse(File.ReadAllText(file));
            if (module is not null)
            {
                modules.Add(module);
                paths.Add(file);
            }
        }

        var rows = ProofStatus.Compute(settings.InputDir, modules, paths);
        if (settings.StaleOnly)
            rows = rows.Where(r => r.IsStale).ToList();

        if (rows.Count == 0)
        {
            Console.WriteLine(settings.StaleOnly
                ? "No stale proof-cache entries."
                : "No proof/conjecture claims found.");
            return 0;
        }

        foreach (var row in rows)
        {
            var status = row.IsStale
                ? "stale"
                // Extern taint is an Unverified outcome, but rendered
                // distinctly so a permanently-undischargeable proof reads
                // differently from a timed-out / unknown one.
                : row.Reason == VerificationFailureReason.ExternTaint
                    ? "tainted-by-extern"
                    : row.State switch
                    {
                        VerificationState.Verified => "verified",
                        VerificationState.Failed => "failed",
                        VerificationState.Unverified => "unverified",
                        VerificationState.Refused => "refused",
                        _ => "uncached",
                    };
            Console.WriteLine($"  {status,-17}  {row.EntryName} ({row.TargetFunction})");
        }

        Console.WriteLine($"{rows.Count} claim(s).");
        return 0;
    }
}
