using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Mutation;
using Trulic.Compiler.CoreIr;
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
        IReadOnlyList<MutationVariant> survivors, int budget, CancellationToken token, int limit = 3,
        IReadOnlyDictionary<MutationVariant, IReadOnlyDictionary<string, object>>? comparisons = null)
    {
        var variants = new HashSet<MutationVariant>();
        var outcomes = new HashSet<MissedOutcome>();
        var candidates = new List<DraftCandidate>();
        var work = new List<DraftScope>();
        if (survivors.Count == 0 && run.UntakenOutcomes.Count == 0) return new([], variants, outcomes);
        var references = ExecutableCalls(run, token);
        foreach (var check in checks.Where(c => c.Search.HistoryClaims is null && c.Assertion is null))
        {
            token.ThrowIfCancellationRequested();
            var reachable = MutationOracleIndex.ComputeDeclarationClosure(references, check.Target);
            reachable.Add(check.Target);
            var missed = new HashSet<MissedOutcome>();
            foreach (var (owner, keys) in run.UntakenOutcomes)
                if (reachable.Contains(owner))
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
                var found = scope.Edits.Where(edit => edit.TargetFqn == scope.Check.Target)
                    .Select(edit => comparisons?.GetValueOrDefault(edit)).OfType<IReadOnlyDictionary<string, object>>();
                var prior = ExplorationInputs.Differences(scope.Check.Target, found).Take(count);
                budget -= ReplayCandidates(run, scope, module, batch, count, candidates, prior, token);
            }
        }
        return Rank(candidates, variants, outcomes, limit, token);
    }

    // A type in a signature can name a check that never runs. Follow the operations that construct a value.
    private static IReadOnlyDictionary<string, HashSet<string>> ExecutableCalls(VerifyRun run, CancellationToken token)
    {
        var calls = CallGraph.Build(run.Modules).Edges;
        foreach (var module in SampleProgram.Of(run.Modules).Program.Modules)
        {
            foreach (var declaration in module.Core.Declarations)
            {
                token.ThrowIfCancellationRequested();
                var owner = declaration is CoreFunction ? module.Name + "." + declaration.Name
                    : CheckOwners.CheckTarget(module.Name, declaration.Name);
                if (!calls.TryGetValue(owner, out var edges)) continue;
                IEnumerable<CoreNode> roots = declaration switch
                {
                    CoreFunction { Body: { } body } fn => [.. fn.Checks, body],
                    CoreRecordDecl record => record.Checks,
                    CoreTypeAlias alias => alias.Checks,
                    _ => [],
                };
                foreach (var node in roots.SelectMany(CoreWalk.DescendantsAndSelf))
                    switch (node)
                    {
                        case CoreLanding landing:
                            foreach (var alias in landing.Aliases) edges.Add(CheckOwners.CheckTarget(alias.Module, alias.Alias));
                            break;
                        case CoreAliasCreate { Alias: var built }:
                            edges.Add(CheckOwners.CheckTarget(built.Module, built.Alias));
                            break;
                        case CoreRecordUpdate { Type.Identity: BoundTypeIdentity.Declared type }:
                            edges.Add(CheckOwners.CheckTarget(type.ModuleName, type.Name));
                            break;
                    }
            }
        }
        return calls;
    }

    private static int ReplayCandidates(VerifyRun run, DraftScope scope, BoundModule module, EngineBatch batch, int count,
        List<DraftCandidate> candidates, IEnumerable<SearchInput> priorInputs, CancellationToken token)
    {
        var (check, edits, missed) = scope;
        var name = check.Target[(module.Name.Length + 1)..];
        if (module.Declaration<BoundFunctionDecl>(name) is not { } fn) return 0;
        var inputs = priorInputs.Concat(check.Search.Trials.Where(t => t is { Lost: false, Excluded: false }
            && t.Result?.Kind is SubjectOutcomeKind.Returned or SubjectOutcomeKind.Rejected
            && t.Engines?.State is null or ComparisonState.Agreement).Select(t => t.Input)).ToArray();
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
            var arguments = fn.Parameters.Select(p => EquivalenceWitness.Literal(trial.Input.Values[p.Name], p.Type, module.Analysis)).ToList();
            // A row supplies the default of a capability that it does not name.
            foreach (var slot in InputsOf(fn).Where(slot => slot.Capability))
                if (trial.Input.Values[slot.Name] is var held && !held.Equals(DefaultOf(slot)))
                    arguments.Add(HostScalar.Of(held) is { } scalar ? $"{slot.Name}: {scalar.Literal(held)}" : null);
            if (arguments.Contains(null)) continue;
            drafts.Add((trial, $"({string.Join(", ", arguments)}) == {TrulicIdentifier.RowBlank}"));
        }

        var ordered = drafts.OrderByDescending(d => d.Trial.Input.Source.HasFlag(InputSource.Mutation))
            .ThenBy(d => d.Trial.Input.Source.HasFlag(InputSource.Example))
            .ThenBy(d => d.Trial.Input.Source == InputSource.Draw)
            .ThenByDescending(d => d.Trial.Hits.Count).ToArray();
        var prior = ordered.Take(count).Select(d => d.Trial.Input).ToArray();
        var differences = prior.Select(_ => new List<MutationVariant>()).ToArray();
        if (prior.Length > 0)
        {
            foreach (var edit in edits)
            {
                token.ThrowIfCancellationRequested();
                var changed = edit.Module;
                var subject = module.Name == changed.Name ? changed : module.Syntax;
                var other = EngineModules.Bind(subject, [.. run.Modules.Select(m => m.Name == changed.Name ? changed : m)]);
                if (other.Declaration<BoundFunctionDecl>(fn.Name) is not { } modified)
                    continue;
                using var variant = new EngineBatch(other, run.ModulePaths, run.Config, reuse: false, token: token);
                var comparison = variant.Run(modified, options with { Budget = prior.Length, Prior = prior }, compare: false);
                if (comparison.Withheld || comparison.Trials.Count != prior.Length)
                    continue;
                for (var i = 0; i < prior.Length; i++)
                {
                    var trial = comparison.Trials[i];
                    if (trial.Lost || trial.Excluded || trial.Result is not { } result) continue;
                    if (!SameOutcome(ordered[i].Trial.Result!.Value, result)) differences[i].Add(edit);
                }
            }
        }

        for (var i = 0; i < ordered.Length; i++)
        {
            var (trial, row) = ordered[i];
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
