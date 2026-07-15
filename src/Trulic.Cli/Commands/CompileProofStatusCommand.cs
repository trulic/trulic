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
/// re-verification. Read-only (never writes), and exits 0 on a clean read;
/// a file that fails to parse makes the inventory incomplete, so those are
/// reported by name and the command exits non-zero rather than presenting an
/// authoritative-but-shorter list (#481).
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
        if (Trulic.Cli.CommandInput.IsInvalid(settings.InputDir, out var badInput))
            return badInput;

        var modules = new System.Collections.Generic.List<ModuleDecl>();
        var paths = new System.Collections.Generic.List<string>();
        var unparseable = new System.Collections.Generic.List<string>();
        foreach (var file in Directory.GetFiles(settings.InputDir, "*.trulic", SearchOption.AllDirectories))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var (module, _) = TrulicParser.TryParse(File.ReadAllText(file));
            if (module is not null)
            {
                modules.Add(module);
                paths.Add(file);
            }
            else
            {
                // A file that will not parse is dropped from the inventory. If we
                // stayed silent (exit 0) a broken key file would make the proof
                // status read complete and authoritative when it is neither, so
                // name each skipped file and fail the command (#481).
                unparseable.Add(Path.GetRelativePath(settings.InputDir, file));
            }
        }

        if (unparseable.Count > 0)
        {
            unparseable.Sort(StringComparer.Ordinal);
            foreach (var name in unparseable)
                Console.Error.WriteLine($"Error: could not parse {name}; excluded from proof status.");
            Console.Error.WriteLine(
                $"{unparseable.Count} file(s) failed to parse; proof status is incomplete.");
            return 1;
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
