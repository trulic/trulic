using Spectre.Console;
using Trulic.Cli.Commands;
using Trulic.Compiler.Config;
using Trulic.Verification;
using Trulic.Verification.Discovery;
using Trulic.Verification.DiscoveryPolicy;

namespace Trulic.Cli.Build;

/// <summary>What a build and <c>trulic discover</c> print about the limits that no author states.</summary>
internal static class DiscoveryOutput
{
    internal const string Notice = "These describe the current code. They are not requirements.";

    internal static bool Enabled(TrulicProjectConfig config, CompileCommand.Settings settings) =>
        !settings.NoDiscover && config.Verify?.Discover != false;

    internal static DiscoveryRun Run(VerifyRun run, string root, bool verbose, CompactReport? report, CancellationToken token)
    {
        var found = PropertyDiscovery.Run(run, DiscoverySearch.OfBuild(DiscoveryCache.ForRoot(root)), token);
        var limits = found.Confirmed.ToList();
        if (verbose)
            foreach (var limit in limits) AnsiConsole.WriteLine($"Discovered {limit.Candidate.Target}: every result is {Limit(limit)}, {Checked(limit)}.");
        report?.Discovery(Faults(found));
        if (found.Candidates > 0)
        {
            var rules = limits.Select(limit => limit.Candidate.Target).Distinct(StringComparer.Ordinal).Count();
            AnsiConsole.WriteLine((limits.Count == 0 ? "Discovery: no new limits."
                : $"Discovery: {Count(limits.Count, "limit")} on {Count(rules, "rule")}." + (verbose ? " " + Notice : " Use -v to list them."))
                + Stopped(found));
        }
        return found;
    }

    /// <summary>Prints and returns each candidate about which the two engines disagree.</summary>
    internal static IReadOnlyList<string> Faults(DiscoveryRun found)
    {
        string[] faults = [.. found.Properties.Where(p => p.Answer == Answer.Contradicted).Select(fault =>
            $"The solver and the interpreter disagree about {fault.Candidate.Target} ({Limit(fault)}). "
            + $"This can be a fault in Trulic. Please report it. {fault.Detail}")];
        foreach (var fault in faults) AnsiConsole.WriteLine("Discovery: " + fault);
        return faults;
    }

    internal static string Stopped(DiscoveryRun found) => found.Left == 0 ? ""
        : $" The search stopped at the project limit of {found.Candidates} candidates and left {found.Left}.";

    internal static string Limit(DiscoveredProperty property)
    {
        var candidate = property.Candidate;
        return (candidate.Side == Side.AtMost ? "at most " : "at least ")
            + (candidate.Constant is { } name ? $"{name} ({candidate.Shown})" : candidate.Shown);
    }

    internal static string Checked(DiscoveredProperty property) => $"proven and checked on {Count(property.Cases, "input")}";

    internal static string Count(int count, string noun) => count == 1 ? $"1 {noun}" : $"{count} {noun}s";
}
