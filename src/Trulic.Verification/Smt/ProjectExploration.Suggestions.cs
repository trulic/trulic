using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Mutation;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;
using Trulic.Verification.Coverage;
using Trulic.Verification.ExplorationPolicy;
using Trulic.Verification.Mutation;
using static Trulic.Verification.Smt.ConjectureSampler;

namespace Trulic.Verification.Smt;

internal sealed record MissedOutcome(string Target, OutcomeKey Key);

internal sealed record DraftCandidate(string Target, string Row, SearchInput Input,
    IReadOnlyList<MutationVariant> Variants, IReadOnlyList<MissedOutcome> Outcomes);

internal sealed record DraftChoice(DraftCandidate Candidate, IReadOnlyList<MutationVariant> NewVariants,
    IReadOnlyList<MissedOutcome> NewOutcomes);

internal sealed record DraftPlan(IReadOnlyList<DraftChoice> Choices, IReadOnlySet<MutationVariant> RemainingVariants,
    IReadOnlySet<MissedOutcome> RemainingOutcomes);

internal static partial class ProjectExploration
{
    private sealed record DraftScope(ExplorationCheck Check, MutationVariant[] Edits, HashSet<MissedOutcome> Missed);

    internal static DraftPlan Suggest(VerifyRun run, IReadOnlyList<ExplorationCheck> checks,
        IReadOnlyList<MutationVariant> survivors, int budget, CancellationToken token, int limit = 3)
    {
        var variants = new HashSet<MutationVariant>();
        var outcomes = new HashSet<MissedOutcome>();
        var candidates = new List<DraftCandidate>();
        var work = new List<DraftScope>();
        if (survivors.Count == 0 && run.UntakenOutcomes.Count == 0) return new([], variants, outcomes);
        var graph = CallGraph.Build(run.Modules);
        foreach (var check in checks.Where(c => c.Assertion is null))
        {
            token.ThrowIfCancellationRequested();
            var reachable = Reachable(graph, check.Target);
            var missed = new HashSet<MissedOutcome>();
            foreach (var owner in reachable)
                if (run.UntakenOutcomes.TryGetValue(owner, out var keys))
                    foreach (var key in keys)
                        if (run.DeadOutcomes.GetValueOrDefault(owner)?.Contains(key) != true) missed.Add(new(owner, key));
            var edits = survivors.Where(v => v.SubjectKind == MutationSubjectKind.Function && reachable.Contains(v.TargetFqn)).ToArray();
            if (missed.Count == 0 && edits.Length == 0) continue;
            outcomes.UnionWith(missed);
            variants.UnionWith(edits);
            if (!check.Search.Withheld && check.Search.Checked > 0) work.Add(new(check, edits, missed));
        }

        var pending = work.Count(item => item.Edits.Length > 0);
        var modules = run.OwnModules.ToDictionary(m => m.Name, StringComparer.Ordinal);
        foreach (var group in work.GroupBy(item => item.Check.Target[..item.Check.Target.LastIndexOf('.')]))
        {
            var module = EngineModules.Bind(modules[group.Key], run.Modules);
            using var batch = new EngineBatch(module, run.ModulePaths, run.Config, reuse: false, token: token);
            foreach (var scope in group)
            {
                token.ThrowIfCancellationRequested();
                var count = scope.Edits.Length == 0 ? 0 : budget / pending-- / scope.Edits.Length;
                budget -= ReplayCandidates(run, scope, module, batch, count, candidates, token);
            }
        }
        return Rank(candidates, variants, outcomes, limit, token);
    }

    private static HashSet<string> Reachable(CallGraph graph, string target)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var pending = new Stack<string>();
        pending.Push(target);
        while (pending.TryPop(out var next))
            if (seen.Add(next) && graph.Edges.TryGetValue(next, out var callees))
                foreach (var callee in callees) pending.Push(callee);
        return seen;
    }

    private static int ReplayCandidates(VerifyRun run, DraftScope scope, BoundModule module, EngineBatch batch, int count,
        List<DraftCandidate> candidates, CancellationToken token)
    {
        var (check, edits, missed) = scope;
        var name = check.Target[(module.Name.Length + 1)..];
        if (module.Declaration<BoundFunctionDecl>(name) is not { } fn) return 0;
        var inputs = check.Search.Trials.Where(t => t is { Lost: false, Excluded: false }
            && t.Result?.Kind is SubjectOutcomeKind.Returned or SubjectOutcomeKind.Rejected
            && t.Engines?.State is null or ComparisonState.Agreement).Select(t => t.Input).ToArray();
        if (inputs.Length == 0) return 0;
        var options = new SearchOptions(inputs.Length, check.Search.Seed) { PriorOnly = true, Prior = inputs };
        var original = batch.Run(fn, options, compare: false, missed);
        if (original.Withheld) return 0;
        var drafts = new List<(Trial Trial, string Row)>();
        foreach (var trial in original.Trials)
        {
            if (trial.Lost || trial.Excluded || trial.Result?.Kind is not (SubjectOutcomeKind.Returned or SubjectOutcomeKind.Rejected))
                continue;
            if (trial.Hits.Count == 0 && edits.Length == 0) continue;
            var arguments = fn.Parameters.Select(p => EquivalenceWitness.Literal(trial.Input.Values[p.Name], p.Type, module.Analysis)).ToArray();
            if (arguments.Any(a => a is null)) continue;
            drafts.Add((trial, $"({string.Join(", ", arguments)}) == {TrulicIdentifier.RowBlank}"));
        }

        var ordered = drafts.OrderBy(d => d.Trial.Input.Source.HasFlag(InputSource.Example))
            .ThenBy(d => d.Trial.Input.Source == InputSource.Draw)
            .ThenByDescending(d => d.Trial.Hits.Count).ToArray();
        var prior = ordered.Take(count).Select(d => d.Trial.Input).ToArray();
        var differences = prior.Select(_ => new List<MutationVariant>()).ToArray();
        var lost = new bool[prior.Length];
        if (prior.Length > 0)
        {
            foreach (var edit in edits)
            {
                token.ThrowIfCancellationRequested();
                var changed = edit.Module;
                var subject = module.Name == changed.Name ? changed : module.Syntax;
                var other = EngineModules.Bind(subject, [.. run.Modules.Select(m => m.Name == changed.Name ? changed : m)]);
                if (other.Declaration<BoundFunctionDecl>(fn.Name) is not { } modified) return prior.Length * edits.Length;
                using var variant = new EngineBatch(other, run.ModulePaths, run.Config, reuse: false, token: token);
                var comparison = variant.Run(modified, options with { Budget = prior.Length, Prior = prior }, compare: false);
                if (comparison.Withheld || comparison.Trials.Count != prior.Length) return prior.Length * edits.Length;
                for (var i = 0; i < prior.Length; i++)
                {
                    var trial = comparison.Trials[i];
                    if (trial.Lost || trial.Excluded || trial.Result is not { } result) lost[i] = true;
                    else if (!SameOutcome(ordered[i].Trial.Result!.Value, result)) differences[i].Add(edit);
                }
            }
        }

        for (var i = 0; i < ordered.Length; i++)
        {
            var (trial, row) = ordered[i];
            if (i < prior.Length && lost[i]) continue;
            MutationVariant[] changed = i < prior.Length ? [.. differences[i]] : [];
            if (trial.Hits.Count != 0 || changed.Length != 0)
                candidates.Add(new(check.Target, row, trial.Input, changed, trial.Hits));
        }
        return prior.Length * edits.Length;
    }

    private static DraftPlan Rank(List<DraftCandidate> candidates, HashSet<MutationVariant> variants,
        HashSet<MissedOutcome> outcomes, int limit, CancellationToken token)
    {
        var ordered = candidates.OrderBy(c => c.Target, StringComparer.Ordinal).ThenBy(c => c.Row, StringComparer.Ordinal).ToArray();
        var choices = new List<DraftChoice>();
        while (choices.Count < limit)
        {
            var bestGain = 0;
            DraftCandidate? best = null;
            foreach (var candidate in ordered)
            {
                token.ThrowIfCancellationRequested();
                var gain = candidate.Variants.Count(variants.Contains) + candidate.Outcomes.Count(outcomes.Contains);
                if (gain == 0 || !ExplorationPolicyFunctions.PreferDraft(gain, candidate.Row.Length, bestGain, best?.Row.Length ?? 0)) continue;
                best = candidate;
                bestGain = gain;
            }
            if (best is null) break;
            choices.Add(new(best, best.Variants.Where(variants.Remove).ToArray(), best.Outcomes.Where(outcomes.Remove).ToArray()));
        }
        return new(choices, variants, outcomes);
    }
}
