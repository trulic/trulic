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
        string? Limitation(VerificationResult result)
        {
            if (result.CrossCheck is not { Kind: CrossCheckKind.NotRun } check) return null;
            disclosure ??= new(run.Modules);
            return disclosure.ProtectsResult(Module(result.TargetFunction), new(result.Line, result.Column),
                check.Detail, result.Actual, result.Expected, generated: true) ? null : check.Detail;
        }

        var claims = run.Results.Where(VerificationStatePolicy.IsForall)
            .Select(r => new DocClaimCheck(r.TargetFunction, r.Line, r.Column,
                DocClaimStatusMap.ForallResult(r.State, r.SampledCases), r.CrossCheck?.Kind.ToString(),
                r.Reason?.ToString(), r.Sample is { } sample
                    ? new(sample.Attempts, sample.Excluded, sample.Lost, sample.Executions, sample.Reused, sample.Accepted)
                    : null, Limitation(r))).ToLookup(c => Module(c.Target), StringComparer.Ordinal);
        var searches = run.Searches.ToLookup(s => Module(s.Target), StringComparer.Ordinal);
        return run.OwnModules.Where(m => claims.Contains(m.Name) || searches.Contains(m.Name))
            .ToDictionary(m => m.Name, m => new DocVerificationWork([.. claims[m.Name]], [.. searches[m.Name]]),
                StringComparer.Ordinal);

        static string Module(string target) => target[..Math.Max(0, target.LastIndexOf('.'))];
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
            witness is null ? null : ReplayValue.Display(witness.Input.Values));
    }
}
