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
    internal static DraftPlan Suggest(VerifyRun run, IReadOnlyList<ExplorationCheck> checks,
        IReadOnlyList<MutationVariant> survivors, CancellationToken token, int limit = 3)
    {
        var variants = new HashSet<MutationVariant>();
        var outcomes = new HashSet<MissedOutcome>();
        var candidates = new List<DraftCandidate>();
        var calls = checks.Where(c => c.Assertion is null).ToLookup(c => c.Target[..c.Target.LastIndexOf('.')], StringComparer.Ordinal);
        var graph = survivors.Count == 0 ? null : CallGraph.Build(run.Modules);
        foreach (var source in run.OwnModules)
        {
            BoundModule? module = null;
            foreach (var check in calls[source.Name])
            {
                token.ThrowIfCancellationRequested();
                var name = check.Target[(source.Name.Length + 1)..];
                var missed = (run.UntakenOutcomes.GetValueOrDefault(check.Target) ?? new HashSet<OutcomeKey>())
                    .Where(key => run.DeadOutcomes.GetValueOrDefault(check.Target)?.Contains(key) != true)
                    .Select(key => new MissedOutcome(check.Target, key)).ToArray();
                var edits = graph is null ? [] : Relevant(graph, check.Target, survivors);
                if (missed.Length == 0 && edits.Length == 0) continue;
                outcomes.UnionWith(missed);
                variants.UnionWith(edits);
                if (check.Search.Withheld || check.Search.Checked == 0) continue;

                module ??= EngineModules.Bind(source, run.Modules);
                if (module.Declaration<BoundFunctionDecl>(name) is not { } fn) continue;
                candidates.AddRange(ReplayCandidates(run, check, module, fn, missed, edits, token));
            }
        }
        return Rank(candidates, variants, outcomes, limit, token);
    }

    private static MutationVariant[] Relevant(CallGraph graph, string target, IReadOnlyList<MutationVariant> survivors)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var pending = new Stack<string>();
        pending.Push(target);
        while (pending.TryPop(out var next))
            if (seen.Add(next) && graph.BodyEdges.TryGetValue(next, out var callees))
                foreach (var callee in callees) pending.Push(callee);
        return survivors.Where(v => v.SubjectKind == MutationSubjectKind.Function && seen.Contains(v.TargetFqn)).ToArray();
    }

    private static IEnumerable<DraftCandidate> ReplayCandidates(VerifyRun run, ExplorationCheck check,
        BoundModule module, BoundFunctionDecl fn, MissedOutcome[] missed, MutationVariant[] edits, CancellationToken token)
    {
        // Spend the rule's allocation on complete comparisons of existing inputs. Never sample another input here.
        var count = check.Search.Budget / Math.Max(1, edits.Length);
        var inputs = check.Search.Trials.Where(t => t is { Lost: false, Excluded: false }
            && t.Result?.Kind is SubjectOutcomeKind.Returned or SubjectOutcomeKind.Rejected
            && t.Engines?.State is null or ComparisonState.Agreement)
            .Where(t => edits.Length > 0 || missed.Any(m => t.Taken.Contains(m.Key)))
            .Take(count).Select(t => t.Input).ToArray();
        if (inputs.Length == 0) yield break;

        var options = new SearchOptions(inputs.Length, check.Search.Seed) { PriorOnly = true, Prior = inputs };
        var original = Explore(fn, module, options, token);
        if (original.Withheld || original.Trials.Count != inputs.Length) yield break;
        var differences = inputs.Select(_ => new List<MutationVariant>()).ToArray();
        var complete = original.Trials.Select(t => !t.Lost && !t.Excluded).ToArray();
        foreach (var edit in edits)
        {
            token.ThrowIfCancellationRequested();
            var changed = edit.Module;
            var subject = module.Name == changed.Name ? changed : module.Syntax;
            var other = EngineModules.Bind(subject, [.. run.Modules.Select(m => m.Name == changed.Name ? changed : m)]);
            var comparison = Explore(fn, module, options with { Variant = other }, token);
            if (comparison.Withheld || comparison.Trials.Count != inputs.Length) yield break;
            for (var i = 0; i < inputs.Length; i++)
            {
                var trial = comparison.Trials[i];
                if (trial.Lost || trial.Excluded) complete[i] = false;
                else if (trial.Differs) differences[i].Add(edit);
            }
        }

        for (var i = 0; i < inputs.Length; i++)
        {
            if (!complete[i]) continue;
            var hits = missed.Where(m => original.Trials[i].Taken.Contains(m.Key)).ToArray();
            if (hits.Length == 0 && differences[i].Count == 0) continue;
            var input = inputs[i];
            var arguments = fn.Parameters.Select(p => EquivalenceWitness.Literal(input.Values[p.Name], p.Type, module.Analysis)).ToArray();
            if (arguments.Any(a => a is null)) continue;
            var row = $"({string.Join(", ", arguments)}) == {TrulicIdentifier.RowBlank}";
            yield return new(check.Target, row, input, differences[i], hits);
        }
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
