using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Z3;

namespace Trulic.Verification.Smt;

internal readonly record struct UnsatCoreAssumption(
    BoolExpr Expression,
    ProofAssumption Source);

internal readonly record struct UnsatCoreObligation(
    BoolExpr Comparison,
    IReadOnlyList<BoolExpr> Assumptions,
    IReadOnlyList<UnsatCoreAssumption> TrackedAssumptions,
    int Line,
    int Column);

internal static class UnsatCoreAnalyzer
{
    /// <summary>
    /// Re-checks a question whose UNSAT verdict is already known, with each
    /// of <paramref name="tracked"/> tracked, and returns the labels of the
    /// terms the unsat core holds. Null when the question is not UNSAT. The
    /// dead-outcome rule (#1276) uses it to name why an outcome is dead, after
    /// <c>OutcomeReachability</c> proved it dead with no tracking.
    /// </summary>
    public static List<TLabel>? Core<TLabel>(
        Context context,
        IEnumerable<BoolExpr> asserted,
        IReadOnlyList<(BoolExpr Term, TLabel Label)> tracked)
    {
        using var solver = SolverBounds.NewSolver(context);
        foreach (var term in asserted) solver.Assert(term);
        var literals = new List<(BoolExpr Literal, TLabel Label)>(tracked.Count);
        foreach (var (term, label) in tracked)
        {
            var literal = (BoolExpr)context.MkFreshConst("core_reach", context.BoolSort);
            solver.Track(term, literal);
            literals.Add((literal, label));
        }
        if (solver.Check() != Status.UNSATISFIABLE) return null;
        var coreNames = solver.UnsatCore.ToHashSet(StringComparer.Ordinal);
        return [.. literals.Where(x => coreNames.Contains(x.Literal.ToString())).Select(x => x.Label)];
    }

    public static List<ProofObligationEvidence>? Analyze(
        Context context,
        IReadOnlyList<BoolExpr> globalAssumptions,
        IReadOnlyList<UnsatCoreAssumption> trackedGlobalAssumptions,
        IReadOnlyList<UnsatCoreObligation> obligations)
    {
        var evidence = new List<ProofObligationEvidence>(obligations.Count);
        foreach (var obligation in obligations)
        {
            var tracked = trackedGlobalAssumptions.Concat(obligation.TrackedAssumptions).ToList();
            using var solver = SolverBounds.NewSolver(context);
            var trackedIds = tracked.Select(a => a.Expression.Id).ToHashSet();
            foreach (var assumption in globalAssumptions)
                if (!trackedIds.Contains(assumption.Id)) solver.Assert(assumption);
            foreach (var assumption in obligation.Assumptions)
                if (!trackedIds.Contains(assumption.Id)) solver.Assert(assumption);

            var literals = new List<(BoolExpr Literal, UnsatCoreAssumption Assumption)>(tracked.Count);
            foreach (var assumption in tracked)
            {
                var literal = (BoolExpr)context.MkFreshConst("core_assumption", context.BoolSort);
                solver.Track(assumption.Expression, literal);
                literals.Add((literal, assumption));
            }

            var assumptionsStatus = solver.Check();
            if (assumptionsStatus == Status.UNKNOWN) return null;

            var isVacuous = assumptionsStatus == Status.UNSATISFIABLE;
            if (!isVacuous)
            {
                var goalLiteral = (BoolExpr)context.MkFreshConst("core_negated_goal", context.BoolSort);
                solver.Track(context.MkNot(obligation.Comparison), goalLiteral);
                if (solver.Check() != Status.UNSATISFIABLE) return null;
            }

            var coreNames = solver.UnsatCore.ToHashSet(StringComparer.Ordinal);
            var core = literals
                .Where(x => coreNames.Contains(x.Literal.ToString()))
                .Select(x => x.Assumption.Source)
                .ToList();
            var unused = literals
                .Where(x => !coreNames.Contains(x.Literal.ToString()))
                .Select(x => x.Assumption.Source)
                .ToList();
            evidence.Add(new ProofObligationEvidence(
                obligation.Line,
                obligation.Column,
                isVacuous,
                core,
                unused));
        }
        return evidence;
    }
}
