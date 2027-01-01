using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Serialization;
using Spectre.Console;
using Spectre.Console.Cli;
using Trulic.Cli.Build;
using Trulic.Cli.Compare;
using Trulic.Cli.Output;
using Trulic.Verification;
using Trulic.Verification.ChangePolicy;
using Trulic.Verification.Discovery;

namespace Trulic.Cli.Commands;

public class ChangeSettings : CommandSettings
{
    [CommandArgument(0, "<BASELINE>"), Description("The accepted project directory")]
    public required string Baseline { get; init; }

    [CommandArgument(1, "<CANDIDATE>"), Description("The proposed project directory")]
    public required string Candidate { get; init; }

    [CommandArgument(2, "<RULE>"), Description("The same qualified pure function in both projects")]
    public required string Rule { get; init; }

    [CommandOption("--json"), Description("Print versioned JSON")]
    public bool Json { get; init; }
}

public sealed class ComparePolicyCommand : Command<ComparePolicyCommand.Settings>
{
    public sealed class Settings : ChangeSettings
    {
        [CommandOption("--policy <PROJECT>"), Description("An independent Trulic project with Required, Expected and optional Permitted functions")]
        public string? Policy { get; init; }
    }

    protected override int Execute(CommandContext context, Settings settings, CancellationToken cancellationToken) =>
        ChangeReport.Run(context, settings, cancellationToken);
}

public sealed class CompareLimitsCommand : Command<ChangeSettings>
{
    protected override int Execute(CommandContext context, ChangeSettings settings, CancellationToken cancellationToken) =>
        ChangeReport.Run(context, settings, cancellationToken);
}

internal static class ChangeReport
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    internal static string InvalidArguments(string command) => $"Invalid arguments. See trulic compare {command} --help.";

    internal static int Error(bool json, string reason)
    {
        Write(json ? JsonSerializer.Serialize(new { version = 1, verdict = Verdict.Unresolved, error = reason }, Json)
            : "Comparison unresolved. " + reason);
        return (int)Verdict.Unresolved;
    }

    private static void Write(string text) => CliOutput.WriteUnwrapped(AnsiConsole.Console, text);

    internal static int Run(CommandContext context, ChangeSettings settings, CancellationToken token)
    {
        try
        {
            if (context.Remaining.Parsed.Count != 0 || context.Remaining.Raw.Count != 0)
                return Error(settings.Json, InvalidArguments(settings is ComparePolicyCommand.Settings ? "policy" : "limits"));
            if (settings is ComparePolicyCommand.Settings policy && string.IsNullOrWhiteSpace(policy.Policy))
                return Error(settings.Json, "Specify --policy with the directory of the independent policy project.");
            var before = ComparisonProject.Read("baseline", settings.Baseline, token);
            var after = ComparisonProject.Read("candidate", settings.Candidate, token);
            var left = before.Function("baseline", settings.Rule);
            var right = after.Function("candidate", settings.Rule);
            if (left.Name != right.Name || left.Name != settings.Rule)
                throw new InvalidDataException("Choose the same qualified pure function in both projects.");
            var target = left.Name;
            var baseline = before.Describe(left);
            var candidate = after.Describe(right);
            const int version = 1;
            if (settings is ComparePolicyCommand.Settings request)
            {
                var project = ComparisonProject.Read("policy", request.Policy!, token);
                project.RequireIndependentOf(before, after);
                var required = project.Function("Required", "Required");
                var expected = project.Function("Expected", "Expected");
                var permitted = project.Map.Declarations.Any(d => d.Target.Key == "Permitted")
                    ? project.Function("Permitted", "Permitted") : null;
                var result = PolicyAssessment.Check(left, right, required, expected, permitted, token);
                var rules = new { source = project.Digest, required = required.Name, expected = expected.Name, permitted = permitted?.Name };
                if (settings.Json)
                    Write(JsonSerializer.Serialize(new
                    {
                        version, target, baseline, candidate, policy = rules, result.Verdict, result.Completed, result.Changed,
                        result.Required, result.Permitted, result.Coverage, result.Cases, result.Skipped, result.Gaps,
                    }, Json));
                else
                {
                    Header(result.Verdict);
                    Write($"Policy {rules.source}  {rules.required}, {rules.expected}" + (permitted is null ? "" : ", " + permitted.Name));
                    WritePolicy(result);
                }
                return (int)result.Verdict;
            }

            var limits = LimitAssessment.Check(left, right, DiscoverCommand.Limit, token);
            const string scope = "Discovered limits on successful returns. " + DiscoveryOutput.Notice + " This check excludes author claims.";
            if (settings.Json)
                Write(JsonSerializer.Serialize(new
                {
                    version, target, baseline, candidate, scope, limits.Verdict, limits.Limits, limits.Gaps,
                }, Json));
            else
            {
                Header(limits.Verdict);
                Write(scope);
                foreach (var limit in limits.Limits)
                {
                    Write($"{limit.Condition} — {limit.Finding}");
                    if (limit.ImpliedByResultType) Write("  The baseline result type also implies this limit.");
                    Write("  Baseline proven and checked on " + DiscoveryOutput.Count(limit.BaselineChecks, "input") + ".");
                    if (limit.CandidateChecks > 0)
                        Write("  Candidate proven and checked on " + DiscoveryOutput.Count(limit.CandidateChecks, "input") + ".");
                    if (limit.Replay is { } replay) WriteReplay(replay);
                    if (limit.Reason is { } reason) Write("  " + reason);
                }
                foreach (var gap in limits.Gaps) Write("Gap: " + gap);
            }
            return (int)limits.Verdict;

            void Header(Verdict verdict)
            {
                Write($"{target} — {verdict}");
                Write("Baseline " + baseline.Source);
                Write("Candidate " + candidate.Source);
                foreach (var id in baseline.Decisions.Union(candidate.Decisions)) Write("Business decision: " + id);
            }
        }
        catch (InvalidDataException ex) { return Error(settings.Json, ex.Message); }
        catch (OperationCanceledException) { return Error(settings.Json, "Cancelled."); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return Error(settings.Json, "Cannot read the project.");
        }
    }

    private static void WritePolicy(PolicyAssessment result)
    {
        Write($"{result.Changed} of {result.Completed} completed replays changed. {result.Skipped.Count} skipped.");
        Write($"Required: {result.Required}. Permitted outside Required: {result.Permitted}.");
        foreach (var search in result.Coverage)
        {
            var size = search.Population?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "unknown";
            Write($"{search.Source}: {search.Tried} tried, {search.Excluded} excluded, population {size}, budget {search.Budget}, seed {search.Seed}.");
        }
        foreach (var item in result.Cases.OrderBy(c => c.Finding == "holds"))
        {
            var expectation = item.Condition switch
            {
                Condition.Required => item.Expected is { } answer ? "Required, expected " + answer.Value : "Required",
                Condition.Permitted => "Permitted, preserve rejections",
                _ => item.Condition is null ? "Condition unknown" : "Preserve the baseline",
            };
            Write($"{expectation} — {item.Finding}");
            WriteReplay(item.Replay);
            if (item.Reason is { } reason) Write("  " + reason);
        }
        foreach (var skip in result.Skipped) Write($"Skipped: {skip.Input} {skip.Reason}");
        foreach (var gap in result.Gaps) Write("Gap: " + gap);
    }

    private static void WriteReplay(RevisionCase replay)
    {
        Write("  " + replay.Input);
        Write($"  Baseline {replay.Baseline.Kind} {replay.Baseline.Value}");
        Write($"  Candidate {replay.Candidate.Kind} {replay.Candidate.Value}");
    }
}
