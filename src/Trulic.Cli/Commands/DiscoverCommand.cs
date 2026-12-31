using System.ComponentModel;
using Spectre.Console;
using Spectre.Console.Cli;
using Trulic.Cli.Build;
using Trulic.Cli.Inspection;
using Trulic.Compiler.Hir;
using Trulic.Verification;
using Trulic.Verification.Discovery;
using Trulic.Verification.DiscoveryPolicy;

namespace Trulic.Cli.Commands;

/// <summary>The search that a build runs, with more candidates. It reads the project and writes nothing.</summary>
public sealed class DiscoverCommand : Command<DiscoverCommand.Settings>
{
    internal const int Limit = 10_000;
    private const int Incomplete = 2;

    public sealed class Settings : CommandSettings
    {
        [CommandArgument(0, "[RULE]"), Description("One pure rule by full name, such as Fees.ShippingFee. Omit for the project")]
        public string? Rule { get; init; }
    }

    protected override int Execute(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        try
        {
            if (context.Remaining.Parsed.Count != 0 || context.Remaining.Raw.Count != 0)
                return Stop("Invalid arguments. See trulic discover --help.");
            if (CommandInput.FindSystem(out _) is not { } root) return Incomplete;
            if (root.HasErrors) return Stop(CommandInput.ErrorCause(root));
            var runs = (root.IsWorkspace ? root.Members : [root])
                .Select(project => SourceMap.Analyze(root, project, cancellationToken)).ToList();
            if (settings.Rule is { } rule)
            {
                runs = [.. runs.Where(run => Declares(run, rule))];
                if (runs.Count != 1) return Stop($"Choose one rule named {rule}. Run 'trulic map' to list the rules.");
                if (PropertyDiscovery.Unsupported(runs[0], rule) is { } reason) return Stop($"Trulic cannot search {rule}: {reason}.");
            }

            var found = runs.Select(run => PropertyDiscovery.Run(run, new(Wide: true, settings.Rule) { Limit = Limit }, cancellationToken)).ToList();
            foreach (var search in found) Write(search);
            var all = found.SelectMany(search => search.Properties).ToLookup(property => property.Answer);
            var hidden = found.Sum(search => search.Protected);
            if (hidden > 0) AnsiConsole.WriteLine($"Not searched because a tag protects them: {DiscoveryOutput.Count(hidden, "rule")}.");
            AnsiConsole.WriteLine($"Confirmed {all[Answer.Confirmed].Count()}, disproved {all[Answer.Disproved].Count()}, "
                + $"not decided {all[Answer.Undecided].Count() + all[Answer.Contradicted].Count()}.");
            if (all[Answer.Confirmed].Any()) AnsiConsole.WriteLine(DiscoveryOutput.Notice);
            return found.FirstOrDefault(search => search.Left > 0) is { } stopped ? Stop(DiscoveryOutput.Stopped(stopped).Trim()) : 0;
        }
        catch (InvalidDataException ex) { return Stop(ex.Message); }
        catch (OperationCanceledException) { return Stop("Cancelled."); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return Stop("Cannot read the project."); }
    }

    private static bool Declares(VerifyRun run, string rule) => run.Analysis!.Hir.Any(module =>
        !run.ReferenceModules.Contains(module.Name) && module.DeclarationsOf<BoundFunctionDecl>()
            .Any(function => !function.Synthesized && module.Name + "." + function.Name == rule));

    private static void Write(DiscoveryRun search)
    {
        foreach (var rule in search.Properties.Where(p => p.Answer != Answer.Contradicted).GroupBy(p => p.Candidate.Target))
        {
            AnsiConsole.WriteLine(rule.Key);
            foreach (var property in rule.OrderBy(p => p.Answer))
            {
                var limit = DiscoveryOutput.Limit(property);
                AnsiConsole.WriteLine(property.Answer switch
                {
                    Answer.Confirmed => $"  confirmed    {limit}, {DiscoveryOutput.Checked(property)}",
                    Answer.Disproved => $"  disproved    {limit}, {property.Detail}",
                    _ => $"  not decided  {limit}, {property.Detail}",
                });
            }
        }
        DiscoveryOutput.Faults(search);
    }

    private static int Stop(string reason)
    {
        AnsiConsole.WriteLine("Discovery incomplete. " + reason);
        return Incomplete;
    }
}
