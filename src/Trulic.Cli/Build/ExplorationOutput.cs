using System.Globalization;
using Spectre.Console;
using Trulic.Cli.CommandPolicy;
using Trulic.Cli.Commands;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Config;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Docs;
using Trulic.Compiler.Syntax;
using Trulic.Runtime;
using Trulic.Verification;
using Trulic.Verification.ExplorationPolicy;
using Trulic.Verification.Mutation;
using Trulic.Verification.Smt;

namespace Trulic.Cli.Build;

internal static class ExplorationOutput
{
    private static int? Number(string? text) =>
        int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var value) ? value : null;

    private static Option<string> Text(string? text) => text is null ? default : Option.Some(text);

    // NumberStyles.None cannot parse a negative number. Keep a malformed option distinct from an absent one.
    private static Option<long> Numeric(string? text) => text is null ? default : Option.Some<long>(Number(text) ?? -1);

    private static SearchOptions Options(CompileCommand.Settings settings) =>
        new(settings.Explore, Text(settings.Rule is { } rule && string.IsNullOrWhiteSpace(rule) ? "" : settings.Rule),
            Numeric(settings.Budget), Numeric(settings.Seed), Text(settings.Engines), Text(settings.Claims));

    private static Result<bool, ExploreError> Request(CompileCommand.Settings settings) =>
        CommandPolicyFunctions.Explore(Options(settings), settings.NoExplore, ExplorationConfig.MaximumBudget);

    internal static string? Invalid(CompileCommand.Settings settings)
    {
        var request = Request(settings);
        return request.IsOk ? null : request.Error switch
        {
            ExploreError.Variants.Disabled => "Error: --no-explore cannot be combined with exploration options.",
            ExploreError.Variants.Rule => "Error: --explore-rule requires a fully qualified rule.",
            ExploreError.Variants.Budget => $"Error: --explore-budget requires an integer from 1 to {ExplorationConfig.MaximumBudget}.",
            ExploreError.Variants.Seed => "Error: --explore-seed requires an integer from 0 to 2147483647.",
            ExploreError.Variants.Engines => "Error: --explore-engines requires both or evaluator.",
            ExploreError.Variants.Claims => "Error: --explore-claims requires on or off.",
        };
    }

    internal static TrulicRoot? Owner(IEnumerable<TrulicRoot> members, string selector, CancellationToken token)
    {
        var dot = selector.LastIndexOf('.');
        if (dot <= 0) return null;
        var name = selector[..dot];
        foreach (var member in members)
            foreach (var path in member.Sources)
            {
                token.ThrowIfCancellationRequested();
                if (TrulicParser.TryParse(File.ReadAllText(path)).Module is not { } parsed) continue;
                var (modules, _) = ModuleIdentityResolver.Resolve([parsed], [path], member.Config, member.Directory);
                if (modules[0].Name == name) return member;
            }
        return null;
    }

    private static ExplorationConfig Effective(TrulicRoot project, CompileCommand.Settings settings)
    {
        var config = project.Config.Verify?.Explore ?? new();
        var search = CommandPolicyFunctions.Effective(Options(settings),
            new SearchSettings(Text(config.Rule), config.Budget, config.Seed, config.Engines, config.Claims));
        return new ExplorationConfig(search.Rule.IsSome ? search.Rule.Value : null,
            (int)search.Budget, (int)search.Seed, search.Engines, search.Claims);
    }

    /// <summary>The settings of <c>trulic.json</c> with the exploration and discovery options of this build over them.</summary>
    internal static IReadOnlyList<EffectiveSetting> SettingsOf(TrulicRoot project, VerifyRun run, CompileCommand.Settings settings)
    {
        var effective = EffectiveSetting.Of(project.Config with
        {
            Verify = (project.Config.Verify ?? new()) with
            {
                Explore = Effective(project, settings),
                Discover = DiscoveryOutput.Enabled(project.Config, settings),
            },
            ReferencePrefixes = run.Config?.ReferencePrefixes,
            ReferenceBoundaries = run.Config?.ReferenceBoundaries,
        });
        return settings.NoExplore
            ? [.. effective.Where(setting => !setting.Name.StartsWith("verify.explore.", StringComparison.Ordinal)), new("verify.explore", "off")]
            : effective;
    }

    internal static int Run(VerifyRun run, TrulicRoot project, CompileCommand.Settings settings, BuildReports? reports,
        MutationRatchet.Stored? baseline, string displayRoot, CancellationToken token, out Action<MutationGateOutcome>? suggest,
        out IReadOnlyList<DocSearch> searches, out Action? publish, out IReadOnlyList<AttributedDiagnostic> diagnosticErrors)
    {
        publish = null;
        diagnosticErrors = [];
        searches = [];
        suggest = null;
        var config = Effective(project, settings);
        var checks = ProjectExploration.RunProject(run, config, token, baseline);
        if (config.Rule is not null && checks.Count == 0)
        {
            if (settings.Rule is null && !project.Config.WrittenKeys.Contains("verify") && project.WorkspaceConfigPath is { } path
                && Owner(TrulicRoot.Open(path).Members, config.Rule, token) is { } owner
                && !ProjectFolders.SamePath(owner.ConfigPath, project.ConfigPath))
            {
                if (Request(settings).Value) AnsiConsole.WriteLine("Exploration skipped. The selected module belongs to another member.");
                return 0;
            }
            const string error = "Exploration failed: no rule or transition owner matches the selected name in this project.";
            settings.Output?.Error(error);
            AnsiConsole.WriteLine(error);
            reports?.Error("Invalid exploration rule", project.ConfigPath, error);
            return 1;
        }

        var errors = Report(run, config, checks, reports, settings.Verbose, settings.Explore);
        diagnosticErrors = Diagnose(run, project.Config, checks, reports, displayRoot);
        var seed = PublicSeed(checks, config);
        searches = DocWorkEntries.Searches(checks, config, seed);
        if (checks.Count > 0)
        {
            var measured = run with { Searches = searches };
            if (!settings.Verbose && !settings.Explore) NameGaps(measured);
            List<ExplorationFeedback.Draft> drafts = [];
            suggest = mutation => Suggest(run, checks, mutation, config.Budget, drafts, token);
            publish = () => ExplorationFeedback.Write(project.Directory, measured, checks, drafts);
        }
        foreach (var check in checks.Where(c => c.Failed))
        {
            token.ThrowIfCancellationRequested();
            var file = ReplayRecord.Capture(run, check, config.Engines) is { } record
                ? CompileReplayCommand.Save(project, record with { Seed = seed }) : null;
            settings.Output?.Exploration(run, check, file);
        }
        return errors;
    }

    /// <summary>Prints what the searches establish about the source, and returns the diagnostics that fail the build.</summary>
    private static List<AttributedDiagnostic> Diagnose(VerifyRun run, TrulicProjectConfig config, IReadOnlyList<ExplorationCheck> checks,
        BuildReports? reports, string displayRoot)
    {
        var errors = new List<AttributedDiagnostic>();
        foreach (var check in checks)
        foreach (var diagnostic in check.Diagnostics)
        {
            if (!TrulicProjectConfigLoader.TryApplyOverride(diagnostic, config, out var effective)) continue;
            var module = check.Target[..check.Target.LastIndexOf('.')];
            var file = Path.GetRelativePath(displayRoot, run.ModuleFiles[module]);
            DiagnosticOutput.WriteDiagnosticLine(effective, file);
            if (effective.Severity == DiagnosticSeverity.Error) errors.Add(new(module, effective, file, check.Target));
        }
        reports?.Exploration(errors, run, displayRoot);
        return errors;
    }

    /// <summary>Names the first rules that nothing checked. With <c>-v</c> or <c>--explore</c>, each search already has a line.</summary>
    private static void NameGaps(VerifyRun run)
    {
        const int named = 3;
        var gaps = DocWorkEntries.Unchecked(run);
        foreach (var (rule, reason) in gaps.Take(named)) AnsiConsole.WriteLine($"  {rule}: {reason}");
        if (gaps.Count > named) AnsiConsole.WriteLine($"  {gaps.Count - named} more in the generated docs");
    }

    private static void Suggest(VerifyRun run, IReadOnlyList<ExplorationCheck> checks, MutationGateOutcome mutation,
        int budget, List<ExplorationFeedback.Draft> drafts, CancellationToken token)
    {
        var survivors = mutation.AllVariants!.Where(v => v.Verdict == DocMutationVerdict.Indistinguishable)
            .Select(v => mutation.LocateSite!(v).Site).ToArray();
        var plan = ProjectExploration.Suggest(run, checks, survivors, budget, token, comparisons: mutation.Comparisons);
        if (plan.Choices.Count == 0 && plan.RemainingVariants.Count == 0 && plan.RemainingOutcomes.Count == 0) return;
        var redaction = new DocMutationRedaction(run.Modules);
        foreach (var choice in plan.Choices)
        {
            var feedback = ExplorationFeedback.Describe(choice, redaction);
            drafts.Add(feedback);
            var draft = choice.Candidate;
            AnsiConsole.WriteLine($"Draft {draft.Target}: {draft.Row} could address {choice.NewVariants.Count} additional variant(s)"
                + $" and {choice.NewOutcomes.Count} additional outcome(s), {feedback.Overlap.Length} already suggested.");
        }
        AnsiConsole.WriteLine($"Drafts leave {plan.RemainingVariants.Count} variant(s) and {plan.RemainingOutcomes.Count} outcome(s)"
            + " without a suggestion. Only completed examples count.");
    }

    private static ulong? PublicSeed(IReadOnlyList<ExplorationCheck> checks, ExplorationConfig config) =>
        checks.Any(check => check.Search.Withheld) ? null : (ulong)config.Seed;

    internal static int Report(VerifyRun run, ExplorationConfig config, IReadOnlyList<ExplorationCheck> checks, BuildReports? reports, bool verbose = false, bool showResults = false)
    {
        var errors = 0;
        foreach (var check in checks)
        {
            var search = check.Search;
            var name = check.Target + (check.Assertion is { } row ? $" claim at {check.Location.Line}:{check.Location.Column} assertion {row}" : "");
            if (verbose && !check.Proved)
                AnsiConsole.WriteLine($"Explore plan {name}: {check.Focus}, {search.Budget} allocated, {search.Independent} independent.");
            var stop = check.Proved ? "proof control" : search.Stop.ToString();
            var size = search.Population is { } count ? $", population {count}" : "";
            var lost = search.Trials.Count(t => t.Lost);
            var reason = check.Reason;
            // How many histories a machine needs can tell a protected limit.
            var detail = search.Withheld && check.Focus == Focus.History ? $"{stop}, counts withheld"
                : $"{stop}, {search.Checked} checked, {search.Excluded} excluded, {lost} lost{size}";
            if (reason is not null) detail += search.Withheld ? ", reason withheld" : ", " + reason;
            if (check.Assertion is not null && search.Checked == 0) detail += ", no admitted assertion";
            if (check.Witness is { } witness)
            {
                detail += $", {check.Finding}";
                if (search.Withheld) detail += ", evidence withheld";
                else
                {
                    detail += $", {ProjectExploration.Failure(witness)}, case {search.Trials.IndexOf(witness) + 1}";
                    if (witness.Engines?.Differences is { Count: > 0 } differences)
                        detail += " (" + string.Join(", ", differences) + ")";
                }
            }
            if (verbose || showResults || check.Witness is not null)
                AnsiConsole.WriteLine($"Explore {name}: {detail}.");
            if ((verbose || showResults) && search.Reach is { } reach)
            {
                AnsiConsole.WriteLine($"States {name}: {DocReach.Plain(reach.Summary())}");
                if (reach.Search != DocReachSearch.NotRun)
                    foreach (var state in reach.States) AnsiConsole.WriteLine($"  {state.State}: {DocReach.Plain(state.Phrase())}");
            }
            if ((verbose || showResults || check.Failed) && search.HistoryDraft is { } draft) AnsiConsole.WriteLine($"History draft {name}:{Environment.NewLine}{draft}");
            if (!check.Failed) continue;
            errors++;
            reports?.Exploration("Explore " + name, run.ModuleFiles[check.Target[..check.Target.LastIndexOf('.')]],
                check.Location.Line, check.Location.Column, detail, check.Finding == Finding.ToolchainError);
        }
        var seed = PublicSeed(checks, config)?.ToString(CultureInfo.InvariantCulture) ?? "withheld";
        var gaps = checks.Count(c => !c.Failed && (c.Search.Stop is SearchStop.Unavailable or SearchStop.Incomplete
            || c.Finding == Finding.Incomplete || c.Search.Checked == 0));
        var summary = gaps == 0 ? "" : $" {gaps} gap(s).";
        AnsiConsole.WriteLine($"Exploration: {checks.Sum(c => c.Spent)}/{config.Budget} inputs, seed {seed}, engines {config.Engines}, {errors} failures.{summary}");
        return errors;
    }
}
