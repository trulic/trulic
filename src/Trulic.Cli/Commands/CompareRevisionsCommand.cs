using System.ComponentModel;
using System.Text.Json;
using Spectre.Console;
using Spectre.Console.Cli;
using Trulic.Cli.Compare;
using Trulic.Cli.Output;
using Trulic.Verification;
using Trulic.Verification.ExplorationPolicy;

namespace Trulic.Cli.Commands;

public sealed class CompareRevisionsCommand : Command<CompareRevisionsCommand.Settings>
{
    public sealed class Settings : CommandSettings
    {
        [CommandArgument(0, "<BASELINE>"), Description("The accepted project directory")]
        public required string Baseline { get; init; }

        [CommandArgument(1, "<CANDIDATE>"), Description("The proposed project directory")]
        public required string Candidate { get; init; }

        [CommandArgument(2, "<RULE>"), Description("A qualified pure function or transition in both projects")]
        public required string Rule { get; init; }

        [CommandOption("--json"), Description("Print versioned JSON")]
        public bool Json { get; init; }
    }

    internal const string Invalid = "Invalid arguments. See trulic compare revisions --help.";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    internal static int Error(bool json, string reason)
    {
        CliOutput.WriteUnwrapped(AnsiConsole.Console, json ? JsonSerializer.Serialize(new { version = 1, error = reason }, Json)
            : "Comparison incomplete. " + reason);
        return (int)RuleComparison.Incomplete;
    }

    protected override int Execute(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        try
        {
            if (context.Remaining.Parsed.Count != 0 || context.Remaining.Raw.Count != 0) return Error(settings.Json, Invalid);
            var result = RevisionComparison.Read(settings.Baseline, settings.Candidate, settings.Rule, cancellationToken);
            if (settings.Json) CliOutput.WriteUnwrapped(AnsiConsole.Console, JsonSerializer.Serialize(result, Json));
            else Write(result);
            return (int)result.Replay.Status;
        }
        catch (InvalidDataException ex) { return Error(settings.Json, ex.Message); }
        catch (OperationCanceledException) { return Error(settings.Json, "Cancelled."); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return Error(settings.Json, "Cannot read the project.");
        }
    }

    private static void Write(RevisionComparison report)
    {
        var replay = report.Replay;
        AnsiConsole.WriteLine(report.Target);
        AnsiConsole.WriteLine($"{replay.Changed} of {replay.Completed} completed replays changed. {replay.Skipped.Count} skipped.");
        if (!replay.Complete) AnsiConsole.WriteLine("Replay incomplete.");
        if (replay.Completed == 0) AnsiConsole.WriteLine("Impact unknown. No input ran to completion on both revisions.");
        else if (replay.Changed == 0) AnsiConsole.WriteLine("Impact unknown. Agreement on tested inputs does not prove equivalence.");
        foreach (var item in replay.Cases.OrderByDescending(c => c.Changed))
        {
            AnsiConsole.WriteLine((item.Changed ? "Changed: " : "Agreed: ") + item.Input);
            WriteOrigins(item.Origins);
            AnsiConsole.WriteLine($"  Baseline {item.Baseline.Kind} {item.Baseline.Value}");
            AnsiConsole.WriteLine($"  Candidate {item.Candidate.Kind} {item.Candidate.Value}");
        }
        foreach (var skip in replay.Skipped)
        {
            AnsiConsole.WriteLine($"Skipped: {skip.Input} {skip.Reason}");
            WriteOrigins(skip.Origins);
        }
        foreach (var limit in replay.Limits) AnsiConsole.WriteLine("Search limit: " + limit);
        WriteSource("Baseline", report.Baseline);
        WriteSource("Candidate", report.Candidate);
        foreach (var change in report.StructuralChanges) AnsiConsole.WriteLine("Structure: " + change);
        foreach (var change in report.WordingChanges) AnsiConsole.WriteLine("Wording: " + change);
        if (report.ProjectEvidence is null) AnsiConsole.WriteLine("Project evidence comparison unavailable.");
        else
        {
            AnsiConsole.WriteLine($"Project evidence findings: {report.ProjectEvidence.Length}");
            foreach (var finding in report.ProjectEvidence)
            {
                AnsiConsole.WriteLine($"  {finding.Finding}: {finding.Title}");
                foreach (var detail in finding.Details) AnsiConsole.WriteLine("    " + detail);
            }
        }
    }

    private static void WriteOrigins(IReadOnlyList<ReplayOrigin> origins)
    {
        foreach (var origin in origins)
        {
            var example = origin.Block is null ? "" : $" {origin.Block} #{origin.Row} expects {origin.Expectation}";
            AnsiConsole.WriteLine($"  {origin.Revision} {origin.Source}{example}");
            foreach (var id in origin.Approvals ?? []) AnsiConsole.WriteLine($"    Approved under {id}");
        }
    }

    private static void WriteSource(string label, RevisionInfo source)
    {
        AnsiConsole.WriteLine($"{label} {source.Source}  {source.Signature}");
        foreach (var caller in source.DirectCallers) AnsiConsole.WriteLine("  Direct caller: " + caller);
        AnsiConsole.WriteLine($"  Build records: {source.Records}");
        foreach (var review in source.Reviews)
            AnsiConsole.WriteLine($"  Review {review.Decision}: {review.Status} {string.Join(" ", review.Reasons)}");
        foreach (var approval in source.Approvals)
            AnsiConsole.WriteLine($"  Approval {approval.Decision}: {approval.Status} {approval.Expectation} {string.Join(" ", approval.Reasons)}");
    }
}
