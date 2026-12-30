using Trulic.Compiler.Analysis;
using Trulic.Compiler.Config;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;
using Trulic.Verification.ExplorationPolicy;

namespace Trulic.Verification.Smt;

public sealed partial class ConjectureSampler
{
    internal sealed record ComparedRule(BoundModule Module, BoundFunctionDecl Function)
    {
        internal string Name => Module.Name + "." + Function.Name;

        internal bool Protected => Disclosure(Module).Restricts(Module, Function)
            || Disclosure(Module).ProtectsGeneratedInputs(Module, Function)
            || Disclosure(Module).Results.HiddenPayload(Function, protectedArguments: [], PayloadKind.Rejection) is not null;

        internal bool Comparable => Function.Kind == FunctionKind.Pure && Supported(Function, Module)
            && !Module.Analysis.FunctionEmits(Module.Name, Function.Name);
    }

    internal sealed record Comparison(RuleComparison Status, int Agreed, string? Reason = null,
        PolicyQuestions.Difference? Question = null);

    internal static Comparison CompareRules(VerifyRun run, ComparedRule left, ComparedRule right, CancellationToken token)
    {
        static Comparison Incomplete(string reason) => new(RuleComparison.Incomplete, 0, reason);
        if (left.Protected || right.Protected)
            return Incomplete("The comparison would disclose protected evidence.");
        if (!left.Comparable || !right.Comparable)
            return Incomplete("Choose two pure functions that the evaluator can run.");
        var parameters = left.Function.Parameters;
        var other = right.Function.Parameters.ToDictionary(p => p.Name, StringComparer.Ordinal);
        if (parameters.Length != other.Count || parameters.Any(p => !other.TryGetValue(p.Name, out var slot)
            || p.Type.Type is not { } a || slot.Type.Type is not { } b || !ModuleAnalysis.SameType(a, b)))
            return Incomplete("Incompatible inputs. Match parameter names and declared types in both rules.");
        if (left.Module.SuccessTypeOf(left.Function) is not { } first || right.Module.SuccessTypeOf(right.Function) is not { } second
            || !ModuleAnalysis.SameType(first, second))
            return Incomplete("Incompatible results. Choose rules with the same return type.");

        var config = run.Config?.Verify?.Explore ?? new ExplorationConfig();
        var options = new SearchOptions(config.Budget, (ulong)config.Seed);
        var seen = new HashSet<object[]>(TupleIdentityComparer.Instance);
        var aSide = new EquivalenceSide(left.Function, left.Module, null, token);
        var bSide = new EquivalenceSide(right.Function, right.Module, null, token);
        var agreed = 0;
        string? gap = null;
        string? fault = null;
        foreach (var rule in new[] { left, right })
        {
            var search = Explore(rule.Function, rule.Module, options, token);
            if (search.Withheld) return Incomplete("The comparison would disclose protected evidence.");
            if (search.Stop is not (SearchStop.Budget or SearchStop.Exhausted))
                gap ??= $"{rule.Name}: {search.Reason ?? "no complete sample"}.";
            foreach (var trial in search.Trials)
            {
                token.ThrowIfCancellationRequested();
                if (trial.Excluded || trial.Lost) continue;
                var values = trial.Input.Values;
                if (!seen.Add([.. parameters.Select(p => values[p.Name])])) continue;
                var pair = Observe(trial.Input, rule, trial.Result);
                if (pair is null)
                {
                    gap ??= "An input could not be evaluated.";
                    continue;
                }
                if (!pair.Differs)
                {
                    agreed++;
                    continue;
                }

                // A smaller input must preserve both complete answers, including the rejection payload.
                Trial? Repeat(SearchInput input) => Observe(input) is { } replay
                    && SameOutcome(pair.Result!.Value, replay.Result!.Value)
                    && SameOutcome(pair.Variant!.Value, replay.Variant!.Value) ? replay : null;

                var replayed = ProjectExploration.Reduce(pair.Input, ReplayObservation.Of(pair)!, Repeat, left.Module);
                if (replayed.Best is not { } best) return Incomplete("The original difference did not replay.");
                var question = PolicyQuestions.FromComparison(run, left, right, pair, best);
                if (question is null) return Incomplete("The comparison would disclose protected evidence.");
                return new(ExplorationPolicyFunctions.CompareRules(true, false, true), agreed, Question: question);
            }
        }
        var status = ExplorationPolicyFunctions.CompareRules(false, gap is null, agreed > 0);
        return new(status, agreed, fault ?? gap ?? (agreed == 0 ? "No common input could be checked." : null));

        Trial? Observe(SearchInput input, ComparedRule? sampled = null, SubjectOutcome? result = null)
        {
            token.ThrowIfCancellationRequested();
            var args = new Dictionary<string, object>(input.Values, StringComparer.Ordinal);
            if (!aSide.Admits(args) || !bSide.Admits(args)) return null;
            var a = sampled == left && result is { } firstResult ? firstResult : aSide.Observe(args);
            var b = sampled == right && result is { } secondResult ? secondResult : bSide.Observe(args);
            token.ThrowIfCancellationRequested();
            if (a.Kind == SubjectOutcomeKind.Faulted || b.Kind == SubjectOutcomeKind.Faulted)
            {
                fault ??= (a.Kind, b.Kind) switch
                {
                    (SubjectOutcomeKind.Faulted, SubjectOutcomeKind.Faulted) => SameOutcome(a, b)
                        ? $"{left.Name} and {right.Name} raised {a.Value}."
                        : $"{left.Name} raised {a.Value}. {right.Name} raised {b.Value}.",
                    (SubjectOutcomeKind.Faulted, _) => $"{left.Name} raised {a.Value}.",
                    _ => $"{right.Name} raised {b.Value}.",
                };
                return null;
            }
            if (a.Kind == SubjectOutcomeKind.Unknown || b.Kind == SubjectOutcomeKind.Unknown) return null;
            return new(input) { Result = a, Variant = b };
        }
    }
}
