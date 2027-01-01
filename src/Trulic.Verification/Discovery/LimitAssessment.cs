using Trulic.Compiler.Analysis;
using Trulic.Compiler.CoreIr.Evaluation;
using Trulic.Compiler.Hir;
using Trulic.Runtime;
using Trulic.Verification.ChangePolicy;
using Trulic.Verification.DiscoveryPolicy;
using Trulic.Verification.Smt;

namespace Trulic.Verification.Discovery;

internal sealed record LimitCheck(string Condition, bool ImpliedByResultType, int BaselineChecks, int CandidateChecks,
    string Finding, RevisionCase? Replay, string? Reason);

internal sealed record LimitAssessment(List<LimitCheck> Limits, List<string> Gaps)
{
    public Verdict Verdict => ChangePolicyFunctions.Conclude(Limits.Any(l => l.Finding == "violation"),
        Gaps.Count == 0 && Limits.Count > 0 && Limits.All(l => l.Finding == "holds"));

    internal static LimitAssessment Check(RevisionRule baseline, RevisionRule candidate, int budget, CancellationToken token)
    {
        baseline.CheckSignature(candidate);
        foreach (var rule in new[] { baseline, candidate })
            if (PropertyDiscovery.Unsupported(rule.Project, rule.Name) is { } reason)
                throw new InvalidDataException($"Cannot check {rule.Name} because {reason}.");
        if (baseline.Function.ReturnType.BaseTypeName(baseline.Module.Analysis) !=
            candidate.Function.ReturnType.BaseTypeName(candidate.Module.Analysis))
            throw new InvalidDataException("Incompatible numeric result types.");

        var discovery = PropertyDiscovery.Run(baseline.Project,
            new(true, baseline.Name) { Limit = budget, IncludeTypeLimits = true }, token);
        var report = new LimitAssessment([], []);
        if (discovery.Left > 0) report.Gaps.Add($"The baseline search left {discovery.Left} questions after {budget} checks.");
        foreach (var open in discovery.Properties.Where(p => p.Answer is Answer.Undecided or Answer.Contradicted))
            report.Gaps.Add($"Baseline {open.Candidate.Description} — {Reason(open)}.");
        var prior = discovery.Confirmed.ToList();
        if (prior.Count == 0)
        {
            report.Gaps.Add("No baseline limit was confirmed.");
            return report;
        }

        var results = PropertyDiscovery.Recheck(candidate, [.. prior.Select(p => p.Candidate.ForRevision(candidate))], token);
        var observations = new List<Observation>();
        var sameScope = SameScopeByConstruction(baseline, candidate);
        string? scope = null;
        if (!sameScope || results.Any(p => p.Answer == Answer.Undecided))
        {
            var replay = RevisionReplay.Compare(baseline, candidate, token, conditions: [], observe: observations.Add);
            if (!sameScope) scope = ScopeGap(replay);
            if (scope is not null) report.Gaps.Add(scope);
        }
        foreach (var (old, current) in prior.Zip(results))
        {
            token.ThrowIfCancellationRequested();
            var condition = old.Candidate.Description;
            var replay = new RevisionReplay([], [], []);
            var witness = current.Answer == Answer.Disproved && current.Counterexample is { } args
                ? replay.RunPair(baseline, candidate, candidate.Order(args), [new("candidate", "counterexample")], token) : null;
            // The solver may stop or choose a newly accepted input. A common replay can still refute the bound.
            if (current.Answer is Answer.Disproved or Answer.Undecided && (witness is null || !Violates(old.Candidate, witness)))
                witness = observations.FirstOrDefault(pair => Violates(old.Candidate, pair)) ?? witness;
            var violation = witness is not null && Violates(old.Candidate, witness);
            var held = current.Answer == Answer.Confirmed && scope is null;
            var reason = current.Answer switch
            {
                Answer.Confirmed => scope,
                Answer.Disproved when violation => null,
                _ => replay.Skipped.FirstOrDefault()?.Reason ?? Reason(current),
            };
            report.Limits.Add(new(condition, old.OfType, old.Cases, current.Cases,
                violation ? "violation" : held ? "holds" : "unresolved", witness?.Replay, reason));
        }
        return report;
    }

    private static string Reason(DiscoveredProperty property) => property.Answer switch
    {
        Answer.Contradicted => "the solver and evaluator disagree",
        Answer.Disproved => "the same input did not confirm a broken limit on both revisions",
        _ when property.Detail == "the solver reached its limit" => property.Detail,
        _ => "the proof or independent run was inconclusive",
    };

    private static bool Violates(DiscoveryCandidate limit, Observation pair)
    {
        if (pair.Replay.Baseline.Kind != "returns" || pair.Replay.Candidate.Kind != "returns") return false;
        static Rational Number(object? value) => CoreInterpreter.ToRational(PolicyQuestions.Scalar(value), null);
        var bound = limit.Number ?? Number(limit.Function.Parameters.OrderBy(p => p.Name, StringComparer.Ordinal)
            .Zip(pair.Inputs).Single(p => p.First.Name == limit.Shown).Second);
        bool Holds(object? value) => limit.Side == Side.AtMost ? Number(value) <= bound : Number(value) >= bound;
        return Holds(pair.Before.Value) && !Holds(pair.After.Value);
    }

    private static bool SameScopeByConstruction(RevisionRule baseline, RevisionRule candidate)
    {
        var before = LogicHasher.ComputeTargetHashes(baseline.Project.Modules, baseline.Project.Analysis!.Analyses);
        var after = LogicHasher.ComputeTargetHashes(candidate.Project.Modules, candidate.Project.Analysis!.Analyses);
        bool Same(string key) => before.TryGetValue(key, out var a) && after.TryGetValue(key, out var b) && a == b;
        bool SameType(BoundType type) => type.TypeArguments.All(SameType) && (type.Identity switch
        {
            BoundTypeIdentity.BuiltIn => true,
            BoundTypeIdentity.Declared d => Same(d.ModuleName + "." + d.Name),
            _ => false,
        });

        // A numeric claim covers only calls that return. A tighter rejection check can make the old bound vacuous.
        return Same(baseline.Name) || baseline.Function.EffectiveRejects is null && candidate.Function.EffectiveRejects is null
            && baseline.Function.Parameters.All(p => SameType(p.Type.Type!));
    }

    private static string? ScopeGap(RevisionReplay scope)
    {
        if (scope.Cases.Any(c => c.Baseline.Kind != c.Candidate.Kind) ||
            scope.Skipped.Any(c => c.Input is not null && c.Reason == RevisionReplay.Incompatible))
            return "The revisions admit different inputs or return on different inputs.";
        if (scope.Complete && scope.Coverage.All(c => c.Exhaustive)) return null;
        return "Could not establish the same scope of valid inputs and successful returns.";
    }
}
