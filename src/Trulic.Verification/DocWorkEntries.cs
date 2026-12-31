using Trulic.Compiler.Config;
using Trulic.Compiler.Docs;
using Trulic.Verification.ExplorationPolicy;
using Trulic.Verification.Smt;
using static Trulic.Verification.Smt.ConjectureSampler;

namespace Trulic.Verification;

internal static class DocWorkEntries
{
    internal static IReadOnlyDictionary<string, DocVerificationWork> From(VerifyRun run)
    {
        DocDiagnosticRedaction? disclosure = null;
        DocClaimCheck Claim(VerificationResult result)
        {
            disclosure ??= new(run.Modules);
            var check = result.CrossCheck;
            var hidden = disclosure.ProtectsResult(Module(result.TargetFunction), new(result.Line, result.Column),
                check?.Detail ?? result.Message, result.Actual, result.Expected, generated: true);
            return new(result.TargetFunction, result.Line, result.Column,
                DocClaimStatusMap.ForallResult(result.State, result.SampledCases), check?.Kind.ToString(),
                result.Reason?.ToString(), !hidden && result.Sample is { } sample
                    ? new(sample.Attempts, sample.Excluded, sample.Lost, sample.Executions, sample.Reused, sample.Accepted)
                    : null, !hidden && check?.Kind == CrossCheckKind.NotRun ? check.Detail : null,
                hidden ? null : result.SolverInputs, hidden);
        }

        var claims = run.Results.Where(VerificationStatePolicy.IsForall).Select(Claim)
            .ToLookup(c => Module(c.Target), StringComparer.Ordinal);
        var searches = run.Searches.ToLookup(s => Module(s.Target), StringComparer.Ordinal);
        return run.OwnModules.Where(m => claims.Contains(m.Name) || searches.Contains(m.Name))
            .ToDictionary(m => m.Name, m => new DocVerificationWork([.. claims[m.Name]], [.. searches[m.Name]]).WithoutProtectedHistories(),
                StringComparer.Ordinal);

        static string Module(string target) => target[..Math.Max(0, target.LastIndexOf('.'))];
    }

    /// <summary>The rules that nothing in the run checked, in the order of the guide, with the reason. The guide only counts
    /// a protected rule, and the terminal leaves it out.</summary>
    internal static IReadOnlyList<(string Rule, string Reason)> Unchecked(VerifyRun run)
    {
        var weak = DocWeakEvidence.Of(From(run).Select(m => DocWeakEvidence.Find(m.Key, m.Value, variants: null, isProtected: _ => false)));
        var gaps = (weak?.Rules ?? []).Where(r => r.Cause == DocWeakness.NotChecked).ToArray();
        if (gaps.Length == 0) return [];
        var disclosure = new DocDiagnosticRedaction(run.Modules);
        return [.. gaps.Where(r => !disclosure.ProtectsImplementation(r.Rule)).Select(r => (r.Rule, r.Reason))];
    }

    internal static IReadOnlyList<DocSearch> Searches(IReadOnlyList<ExplorationCheck> checks,
        ExplorationConfig config, ulong? seed) => [.. checks.Select(c => Describe(c, config, seed))];

    private static DocSearch Describe(ExplorationCheck check, ExplorationConfig config, ulong? seed)
    {
        var search = check.Search;
        var trials = search.Trials;
        var sources = Enum.GetValues<InputSource>()
            .Select(source => (source, count: trials.Count(t => (t.Input.Source & source) != 0)))
            .Where(s => s.count > 0).ToDictionary(s => s.source.ToString(), s => s.count, StringComparer.Ordinal);
        int Count(ComparisonState state) => trials.Count(t => t.Engines?.State == state);
        var witness = check.Failed && !search.Withheld ? check.Witness : null;
        return new(check.Target, check.Location.Line, check.Location.Column, check.Assertion, check.Proved,
            check.Assertion is null ? config.Engines : "evaluator", check.Focus.ToString(), search.Stop.ToString(),
            search.Withheld ? null : check.Reason, search.Population, search.Budget, check.Spent, search.Independent,
            trials.Count, search.Checked, search.Excluded, trials.Count(t => t.Lost),
            trials.Count(t => t.Assertion?.Kind == CaseKind.FilterDefect && !t.Lost),
            search.Executions, search.Emitted, search.Reused, Count(ComparisonState.Agreement),
            Count(ComparisonState.SharedDefect), Count(ComparisonState.Disagreement), sources,
            Search.GeneratorVersion, seed, search.Withheld, check.Finding?.ToString(), check.Failed,
            witness is null ? null : ProjectExploration.Failure(witness),
            witness is null ? null : ReplayValue.Display(witness.Input.Values)) {
                ClaimInputs = search.HistoryClaimInputs,
                Reach = search.Reach,
                OriginalHistory = witness?.History ?? [],
                Routes = search.Withheld || check.Focus != Focus.History ? [] : trials
                    .Where(t => !t.Lost && !t.Excluded && ProjectExploration.Failure(t) is null)
                    .SelectMany(t => t.Routes ?? []).ToHashSet(),
            };
    }
}
