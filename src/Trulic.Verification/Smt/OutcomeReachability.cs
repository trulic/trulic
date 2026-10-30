using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Z3;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Verification.Coverage;

namespace Trulic.Verification.Smt;

/// <summary>
/// Which decision outcomes of a function body a set of inputs reaches, asked
/// of Z3 over the path conditions <see cref="SmtEncoder.EncodeOutcomes"/>
/// records: one satisfiability question per outcome, "is this outcome's path
/// condition satisfiable together with the domain". Two questions use it: the
/// outcomes a proven <c>verify … forall</c> claim credits (its domain is the
/// claim's bindings, <c>where</c> and aliases), and the outcomes no legal
/// input reaches (the dead-outcome rule, TRULIC3022). An outcome Z3 cannot
/// decide is in neither answer.
/// <para>The questions are batched: each satisfiable model credits every
/// outcome it reaches at once, and the batch ends when the outcomes left are
/// unsatisfiable together, or undecided.</para>
/// </summary>
internal static class OutcomeReachability
{
    /// <summary>An outcome no input reaches, with what Z3 used to prove it:
    /// the lines of the conditions on its path, the lines of the function's
    /// <c>check</c>s, and the aliases whose checks it read.</summary>
    internal sealed record DeadOutcome(
        OutcomeKey Key,
        OutcomeKey? Parent,
        IReadOnlyList<int> ConditionLines,
        IReadOnlyList<int> CheckLines,
        IReadOnlyList<string> AliasTypes);

    /// <summary>
    /// The outcomes of <paramref name="fn"/>'s body that the domain of the
    /// proven <paramref name="claim"/> reaches, or null when the claim reaches
    /// no part of the body (or Z3 cannot say that it does). An empty list
    /// means the claim reaches the body and no decision in it.
    /// </summary>
    internal static IReadOnlyList<OutcomeKey>? ReachedByClaim(
        ForallBlock claim, FunctionDecl fn, ModuleDecl module, ModuleAnalysis analysis)
    {
        ArgumentNullException.ThrowIfNull(claim);
        ArgumentNullException.ThrowIfNull(fn);
        if (fn.Body is null) return null;
        using var encoder = new SmtEncoder(fn, module, analysis);
        if (encoder.EncodeOutcomes(claim) is not { } encoding) return null;
        if (!BodyReached(encoder, encoding)) return null;
        var (reached, _, _) = Enumerate(encoder, encoding, Keys(encoding));
        return [.. reached.OrderBy(k => k.Line).ThenBy(k => k.Column).ThenBy(k => k.Kind).ThenBy(k => k.OutcomeId)];
    }

    /// <summary>
    /// The outcomes of <paramref name="fn"/>'s body that no legal input
    /// reaches: none of the parameter values its types admit passes its
    /// <c>check</c>s and the conditions on the outcome's path. Outcomes in
    /// <paramref name="reachable"/> (a verify row took them) are not asked.
    /// Empty when the body does not encode or the refusal predicate declines
    /// it: Z3 then cannot decide, so nothing is dead.
    /// </summary>
    internal static IReadOnlyList<DeadOutcome> DeadIn(
        FunctionDecl fn,
        ModuleDecl module,
        ModuleAnalysis analysis,
        ExternTaintAnalyzer? externTaint,
        IReadOnlySet<OutcomeKey> reachable)
    {
        ArgumentNullException.ThrowIfNull(fn);
        if (fn.Body is null) return [];
        if (ProofRefusalPredicate.Check(null, [], fn, module, analysis, externTaint) is not null) return [];
        using var encoder = new SmtEncoder(fn, module, analysis);
        if (encoder.EncodeOutcomes(null) is not { } encoding) return [];
        var candidates = Keys(encoding).Where(k => !reachable.Contains(k)).ToList();
        if (candidates.Count == 0 || !BodyReached(encoder, encoding)) return [];
        var (_, unreached, decided) = Enumerate(encoder, encoding, candidates);
        if (!decided) return [];

        var dead = new List<DeadOutcome>();
        foreach (var key in unreached)
            if (Explain(encoder, encoding, key) is { } explained)
                dead.Add(explained);
        return dead;
    }

    private static List<OutcomeKey> Keys(SmtEncoder.OutcomeEncoding encoding) =>
        encoding.Outcomes.Select(o => o.Key).Distinct().ToList();

    private static BoolExpr And(Context ctx, IEnumerable<BoolExpr> terms)
    {
        var all = terms.ToArray();
        return all.Length switch { 0 => ctx.MkTrue(), 1 => all[0], _ => ctx.MkAnd(all) };
    }

    private static BoolExpr Or(Context ctx, IEnumerable<BoolExpr> terms)
    {
        var all = terms.ToArray();
        return all.Length switch { 0 => ctx.MkFalse(), 1 => all[0], _ => ctx.MkOr(all) };
    }

    /// <summary>The condition under which some call reaches <paramref name="key"/>.</summary>
    private static BoolExpr Reach(Context ctx, SmtEncoder.OutcomeEncoding encoding, OutcomeKey key) =>
        Or(ctx, encoding.Outcomes
            .Where(o => o.Key == key && encoding.RowChecks[o.Row] is not null)
            .Select(o => And(ctx, encoding.RowChecks[o.Row]!.Select(c => c.Term)
                .Concat(o.Path.Select(p => p.Term))
                .Concat(o.Facts))));

    /// <summary>
    /// Asks whether some input satisfies the domain and one of
    /// <paramref name="conditions"/>, and returns the solver that answered,
    /// for its model. A question in which a rounded value takes part reads its
    /// model against the host's rounding (<see cref="SmtEncoder.CheckRounded"/>).
    /// One that reads no rounded value is asked without the axioms that only
    /// state what a rounded value is: the host's rounding satisfies them for
    /// every exact value, so the answer is the same, and Z3 skips the
    /// refinement rounds a rounded model needs.
    /// </summary>
    private static (BoundedSolver Solver, RoundingRefinement.Answer Answer) Ask(
        SmtEncoder encoder, SmtEncoder.OutcomeEncoding encoding, BoolExpr[] conditions)
    {
        var ctx = encoder.Context;
        var rounded = conditions.Any(encoder.MentionsRounding)
            || encoding.Aliases.Any(a => encoder.MentionsRounding(a.Term))
            || encoding.Domain.Any(t => !encoder.StatesRoundingOnly(t) && encoder.MentionsRounding(t));
        var solver = SolverBounds.NewSolver(ctx);
        foreach (var term in encoding.Domain)
            if (rounded || !encoder.StatesRoundingOnly(term))
                solver.Assert(term);
        foreach (var (term, _) in encoding.Aliases) solver.Assert(term);
        solver.Assert(Or(ctx, conditions));
        var answer = rounded
            ? encoder.CheckRounded(solver, conditions)
            : new RoundingRefinement.Answer(solver.Check(conditions), Leans: false);
        return (solver, answer);
    }

    /// <summary>Whether some call passes the function's checks over the domain.</summary>
    private static bool BodyReached(SmtEncoder encoder, SmtEncoder.OutcomeEncoding encoding)
    {
        var ctx = encoder.Context;
        var entered = Or(ctx, encoding.RowChecks
            .Where(checks => checks is not null)
            .Select(checks => And(ctx, checks!.Select(c => c.Term))));
        var (solver, answer) = Ask(encoder, encoding, [entered]);
        using (solver)
            return answer is { Status: Status.SATISFIABLE, Leans: false };
    }

    /// <summary>
    /// Splits <paramref name="candidates"/> into the outcomes some input
    /// reaches and the rest. <c>Decided</c> is true when the rest are
    /// unsatisfiable together; false when Z3 stopped without an answer (or on
    /// a model that leans on the host's rounding), which leaves the rest
    /// undecided.
    /// </summary>
    private static (List<OutcomeKey> Reached, List<OutcomeKey> Unreached, bool Decided) Enumerate(
        SmtEncoder encoder, SmtEncoder.OutcomeEncoding encoding, List<OutcomeKey> candidates)
    {
        var ctx = encoder.Context;
        var reached = new List<OutcomeKey>();
        var rest = new List<OutcomeKey>(candidates);
        while (rest.Count > 0)
        {
            var conditions = rest.Select(k => Reach(ctx, encoding, k)).ToArray();
            var (solver, answer) = Ask(encoder, encoding, conditions);
            using var owned = solver;
            if (answer.Status == Status.UNSATISFIABLE) return (reached, rest, true);
            if (answer.Status != Status.SATISFIABLE || answer.Leans) return (reached, rest, false);
            var model = solver.Model;
            var newly = rest.Where((_, i) => model.Eval(conditions[i]) == "true").ToList();
            if (newly.Count == 0) return (reached, rest, false);
            reached.AddRange(newly);
            rest.RemoveAll(newly.Contains);
        }
        return (reached, rest, true);
    }

    /// <summary>
    /// Re-proves one outcome unreachable with each condition, check and alias
    /// tracked, and names the ones the unsat core holds. Null when the
    /// single question is not UNSAT.
    /// </summary>
    private static DeadOutcome? Explain(SmtEncoder encoder, SmtEncoder.OutcomeEncoding encoding, OutcomeKey key)
    {
        var ctx = encoder.Context;
        var observed = encoding.Outcomes.Where(o => o.Key == key && encoding.RowChecks[o.Row] is not null).ToList();
        if (observed.Count != 1) return null;
        var outcome = observed[0];
        using var solver = SolverBounds.NewSolver(ctx);
        foreach (var term in encoding.Domain) solver.Assert(term);
        foreach (var fact in outcome.Facts) solver.Assert(fact);
        var labels = new Dictionary<string, (IReadOnlyList<int> Lines, int? Check, string? Alias)>(StringComparer.Ordinal);
        void Track(BoolExpr term, IReadOnlyList<int> lines, int? check, string? alias)
        {
            var literal = ctx.MkBoolConst($"__trulic_reach_{labels.Count}");
            solver.Track(term, literal);
            labels[literal.ToString()] = (lines, check, alias);
        }
        foreach (var (term, lines) in outcome.Path) Track(term, lines, null, null);
        foreach (var (term, line) in encoding.RowChecks[outcome.Row]!) Track(term, [], line, null);
        foreach (var (term, type) in encoding.Aliases) Track(term, [], null, type);
        if (solver.Check() != Status.UNSATISFIABLE) return null;

        var used = solver.UnsatCore.Where(labels.ContainsKey).Select(name => labels[name]).ToList();
        return new DeadOutcome(
            key,
            outcome.Parent,
            [.. used.SelectMany(u => u.Lines).Where(l => l > 0).Distinct().Order()],
            [.. used.Where(u => u.Check is not null).Select(u => u.Check!.Value).Distinct().Order()],
            [.. used.Where(u => u.Alias is not null).Select(u => u.Alias!).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)]);
    }
}
