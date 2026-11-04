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
    /// <c>check</c>s, the checks of the callees it called before the outcome
    /// (by callee, with each check's line), the lines of the earlier
    /// rejections that did not fire, and the aliases whose checks it read.</summary>
    internal sealed record DeadOutcome(
        OutcomeKey Key,
        OutcomeKey? Parent,
        IReadOnlyList<int> ConditionLines,
        IReadOnlyList<int> CheckLines,
        IReadOnlyList<string> AliasTypes)
    {
        /// <summary>The callee checks Z3 used, as (callee, line), in order.</summary>
        public IReadOnlyList<(string Callee, int Line)> CalleeChecks { get; init; } = [];

        /// <summary>The earlier rejections Z3 used, as (the inlined callee
        /// each is in, null in the function itself; its line), in order.</summary>
        public IReadOnlyList<(string? Callee, int Line)> Rejections { get; init; } = [];
    }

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
        if (encoder.EncodeOutcomes(null, boundaryParser: true) is not { } encoding) return [];
        var candidates = Keys(encoding).Where(k => !reachable.Contains(k)).ToList();
        if (!BodyReached(encoder, encoding))
            candidates = candidates.Where(key => encoding.Outcomes.Any(outcome => outcome.Key == key && outcome.Checks is not null)).ToList();
        if (candidates.Count == 0) return [];
        var (_, unreached, decided) = Enumerate(encoder, encoding, candidates);
        if (!decided) return [];

        var dead = new List<DeadOutcome>();
        foreach (var key in unreached)
            if (Explain(encoder, encoding, key) is { } explained)
                dead.Add(explained);
        return dead;
    }

    /// <summary>
    /// One parameter's value in a model: as Z3 prints it, and what a row can
    /// write of a value Z3 prints as an element of an opaque sort.
    /// </summary>
    /// <param name="Text">The value as Z3 prints it.</param>
    /// <param name="Variant">For a union input, the payload-free variant
    /// whose recogniser holds in the model; null when the input is no union,
    /// or the variant carries a payload.</param>
    /// <param name="ByEqualityOnly">For a String input, whether the question
    /// reads it only by equality with other String inputs, or not at all:
    /// then distinct elements are distinct strings and any letters that keep
    /// the model's equalities reach the outcome
    /// (<see cref="Mutation.EquivalenceWitness.ReadString"/>).</param>
    internal sealed record ModelInput(string Text, string? Variant = null, bool ByEqualityOnly = false);

    /// <summary>
    /// For each of <paramref name="keys"/>, the value of each parameter
    /// (<see cref="ModelInput"/>) of one call that passes
    /// <paramref name="fn"/>'s checks and reaches the outcome: the inputs of
    /// the row the suggestion writes (#1276 Q2), with no <c>+ - *</c> on the
    /// way to the outcome overflowing, so the row reaches it rather than
    /// throwing before it (Copilot r4441051952). A union input is asked to be
    /// a payload-free variant first, as a number is asked to be small. An
    /// outcome Z3 finds no such call for (unsatisfiable, undecided, or a
    /// model that leans on the host's rounding) is left out, as is every
    /// outcome when the body does not encode or the refusal predicate
    /// declines it.
    /// </summary>
    internal static IReadOnlyDictionary<OutcomeKey, IReadOnlyDictionary<string, ModelInput>> InputsReaching(
        FunctionDecl fn,
        ModuleDecl module,
        ModuleAnalysis analysis,
        ExternTaintAnalyzer? externTaint,
        IReadOnlyList<OutcomeKey> keys)
    {
        ArgumentNullException.ThrowIfNull(fn);
        ArgumentNullException.ThrowIfNull(keys);
        var found = new Dictionary<OutcomeKey, IReadOnlyDictionary<string, ModelInput>>();
        if (fn.Body is null || keys.Count == 0) return found;
        if (ProofRefusalPredicate.Check(null, [], fn, module, analysis, externTaint) is not null) return found;
        using var encoder = new SmtEncoder(fn, module, analysis);
        if (encoder.EncodeOutcomes(null) is not { } encoding) return found;
        var parameters = fn.Params.Select(p => p.Name).ToHashSet(StringComparer.Ordinal);
        var inputs = encoding.Inputs.Where(i => parameters.Contains(i.Name)).ToList();
        if (inputs.Count != parameters.Count) return found;
        var ctx = encoder.Context;
        var unions = new Dictionary<string, (string Union, IReadOnlyList<EffectiveVariant> Variants)>(StringComparer.Ordinal);
        var strings = new HashSet<string>(StringComparer.Ordinal);
        foreach (var param in fn.Params)
        {
            var baseType = analysis.BaseTypeName(param.Type);
            if (analysis.EffectiveVariantsOf(baseType) is { Count: > 0 } variants)
                unions[param.Name] = (baseType, variants);
            else if (baseType == "String")
                strings.Add(param.Name);
        }
        // A row reads best with small numbers and a variant it can name: Z3
        // is asked for inputs within ±SmallInput, each union input a
        // payload-free variant, first, and for any input when there are none.
        var prefer = inputs
            .Where(i => i.Constant is ArithExpr)
            .Select(i => (ArithExpr)i.Constant)
            .Select(x => x is IntExpr
                ? ctx.MkAnd(ctx.MkLe(ctx.MkInt(-SmallInput), x), ctx.MkLe(x, ctx.MkInt(SmallInput)))
                : ctx.MkAnd(ctx.MkLe(ctx.MkReal(-SmallInput), x), ctx.MkLe(x, ctx.MkReal(SmallInput))))
            .Concat(inputs
                .Where(i => unions.ContainsKey(i.Name) && unions[i.Name].Variants.Any(v => v.IsPayloadFree))
                .Select(i => Or(ctx, unions[i.Name].Variants
                    .Where(v => v.IsPayloadFree)
                    .Select(v => encoder.Recognises(i.Constant, unions[i.Name].Union, v.Name)))))
            .ToArray();
        // The solver answers in another process, so every value read of the
        // model is named before the question: each input, and the recogniser
        // of each variant over each union input.
        var recognisers = inputs
            .Where(i => unions.ContainsKey(i.Name))
            .ToDictionary(
                i => i.Name,
                i => unions[i.Name].Variants
                    .Select(v => (v.Name, v.IsPayloadFree, Term: encoder.Recognises(i.Constant, unions[i.Name].Union, v.Name)))
                    .ToList(),
                StringComparer.Ordinal);
        Expr[] reads = [.. inputs.Select(i => i.Constant), .. recognisers.Values.SelectMany(r => r.Select(v => (Expr)v.Term))];
        BoolExpr[][] attempts = prefer.Length > 0 ? [prefer, []] : [[]];
        foreach (var key in keys.Distinct())
        {
            if (!encoding.Outcomes.Any(o => o.Key == key && encoding.RowChecks[o.Row] is not null)) continue;
            BoolExpr[] reach = [Reach(ctx, encoding, key, inRange: true)];
            foreach (var assume in attempts)
            {
                var (solver, answer) = Ask(encoder, encoding, reach, reads, assume);
                using var owned = solver;
                if (answer is not { Status: Status.SATISFIABLE, Leans: false }) continue;
                var model = solver.Model;
                // The terms the question asserted: a String input that
                // appears in them only as a side of an equality between
                // String inputs is read by nothing but that equality.
                var asserted = encoding.Domain
                    .Concat(encoding.Aliases.Select(a => a.Term))
                    .Concat(reach)
                    .ToList();
                found[key] = inputs.ToDictionary(
                    i => i.Name,
                    i => new ModelInput(
                        model.Eval(i.Constant),
                        recognisers.TryGetValue(i.Name, out var variants) ? VariantIn(model, variants) : null,
                        strings.Contains(i.Name) && ReadByEqualityOnly(i.Constant, asserted, inputs)),
                    StringComparer.Ordinal);
                break;
            }
        }
        return found;
    }

    /// <summary>The payload-free variant whose recogniser holds in
    /// <paramref name="model"/>; null when the one that holds carries a
    /// payload, or none does.</summary>
    private static string? VariantIn(
        RemoteModel model, IReadOnlyList<(string Name, bool IsPayloadFree, BoolExpr Term)> variants)
    {
        foreach (var variant in variants)
        {
            if (!string.Equals(model.Eval(variant.Term), "true", StringComparison.Ordinal)) continue;
            return variant.IsPayloadFree ? variant.Name : null;
        }
        return null;
    }

    /// <summary>Whether <paramref name="input"/> appears in
    /// <paramref name="terms"/> only as a side of an equality (or a
    /// distinctness) whose every side is an input, or not at all.</summary>
    private static bool ReadByEqualityOnly(
        Expr input, IReadOnlyList<BoolExpr> terms, IReadOnlyList<(string Name, Expr Constant)> inputs)
    {
        var constants = inputs.Select(i => i.Constant.Id).ToHashSet();
        var seen = new HashSet<uint>();
        var pending = new Stack<Expr>(terms);
        while (pending.Count > 0)
        {
            var term = pending.Pop();
            if (!seen.Add(term.Id) || !term.IsApp) continue;
            var args = term.Args;
            if ((term.IsEq || term.IsDistinct) && args.All(a => constants.Contains(a.Id))) continue;
            foreach (var arg in args)
            {
                if (arg.Id == input.Id) return false;
                pending.Push(arg);
            }
        }
        return true;
    }

    /// <summary>The bound a suggested row's numbers are first asked within.</summary>
    private const int SmallInput = 1000;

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

    /// <summary>The condition under which some call reaches <paramref name="key"/>,
    /// and, with <paramref name="inRange"/>, overflows nowhere on the way
    /// (<see cref="SmtEncoder.OutcomeReach.InRange"/>).</summary>
    private static BoolExpr Reach(Context ctx, SmtEncoder.OutcomeEncoding encoding, OutcomeKey key, bool inRange = false) =>
        Or(ctx, encoding.Outcomes
            .Where(o => o.Key == key && encoding.RowChecks[o.Row] is not null)
            .Select(o => And(ctx, (o.Checks ?? encoding.RowChecks[o.Row]!).Select(c => c.Term)
                .Concat(o.Path.Select(p => p.Term))
                .Concat(o.Facts.Select(f => f.Term))
                .Concat(inRange ? o.InRange : []))));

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
        SmtEncoder encoder, SmtEncoder.OutcomeEncoding encoding, BoolExpr[] conditions, Expr[]? reads = null,
        BoolExpr[]? assume = null)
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
        foreach (var term in assume ?? []) solver.Assert(term);
        solver.Assert(Or(ctx, conditions));
        // The model answers the conditions, the Decimal inputs it is read
        // back by (HoldsDecimals), and any value the caller reads.
        Expr[] evaluations = [.. conditions, .. encoder.DecimalInputs, .. reads ?? []];
        var answer = rounded
            ? encoder.CheckRounded(solver, evaluations)
            : new RoundingRefinement.Answer(solver.Check(evaluations), Leans: false);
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
            return answer is { Status: Status.SATISFIABLE, Leans: false } && HoldsDecimals(encoder, solver.Model);
    }

    /// <summary>
    /// Whether <paramref name="model"/> gives every <c>Decimal</c> input a
    /// value a <c>Decimal</c> holds (<see cref="RoundingRefinement.HeldExactly"/>).
    /// The encoding reads a <c>Decimal</c> as a real bounded in magnitude
    /// only, so a model can hold 5e-29, which no <c>Decimal</c> can: such a
    /// model is no input of the program, and what it reaches is not reached
    /// (Copilot r4439292420). The domain is left as the proof's
    /// (ReachabilityDomainParityTests); the model is read back instead.
    /// </summary>
    private static bool HoldsDecimals(SmtEncoder encoder, RemoteModel model)
    {
        foreach (var input in encoder.DecimalInputs)
        {
            if (Z3Values.Rational(model.Eval(input)) is not { } value) return false;
            var common = System.Numerics.BigInteger.GreatestCommonDivisor(value.Num, value.Den);
            if (common.IsZero || !RoundingRefinement.HeldExactly((value.Num / common, value.Den / common)))
                return false;
        }
        return true;
    }

    /// <summary>
    /// Splits <paramref name="candidates"/> into the outcomes some input
    /// reaches and the rest. <c>Decided</c> is true when the rest are
    /// unsatisfiable together; false when Z3 stopped without an answer (or on
    /// a model that leans on the host's rounding), which leaves the rest
    /// undecided. An outcome only a model no input is reached in (a
    /// <c>Decimal</c> no <c>Decimal</c> holds) is in neither list.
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
            // A model that holds a value no `Decimal` can is no input: what
            // it reaches is neither reached nor unreached, and is asked no
            // further (HoldsDecimals). The rest are asked on.
            if (HoldsDecimals(encoder, model))
                reached.AddRange(newly);
            rest.RemoveAll(newly.Contains);
        }
        return (reached, rest, true);
    }

    /// <summary>
    /// Re-proves one outcome unreachable with each condition, check, alias,
    /// callee check and earlier rejection tracked, and names the ones the
    /// unsat core holds. Null when the single question is not UNSAT.
    /// </summary>
    private static DeadOutcome? Explain(SmtEncoder encoder, SmtEncoder.OutcomeEncoding encoding, OutcomeKey key)
    {
        var ctx = encoder.Context;
        var observed = encoding.Outcomes.Where(o => o.Key == key && encoding.RowChecks[o.Row] is not null).ToList();
        if (observed.Count != 1) return null;
        var outcome = observed[0];
        var tracked = new List<(BoolExpr, (IReadOnlyList<int> Lines, int? Check, string? Alias, SmtEncoder.OutcomeFact? Fact))>();
        foreach (var (term, lines) in outcome.Path) tracked.Add((term, (lines, null, null, null)));
        foreach (var (term, line) in outcome.Checks ?? encoding.RowChecks[outcome.Row]!) tracked.Add((term, ([], line, null, null)));
        foreach (var (term, type) in encoding.Aliases) tracked.Add((term, ([], null, type, null)));
        foreach (var fact in outcome.Facts) tracked.Add((fact.Term, ([], null, null, fact)));
        if (UnsatCoreAnalyzer.Core(ctx, encoding.Domain, tracked) is not { } used) return null;
        var facts = used.Where(u => u.Fact is not null).Select(u => u.Fact!).ToList();
        return new DeadOutcome(
            key,
            outcome.Parent,
            [.. used.SelectMany(u => u.Lines).Where(l => l > 0).Distinct().Order()],
            [.. used.Where(u => u.Check is not null).Select(u => u.Check!.Value).Distinct().Order()],
            [.. used.Where(u => u.Alias is not null).Select(u => u.Alias!).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)])
        {
            CalleeChecks = [.. facts.Where(f => !f.IsRejection && f.Callee is not null).Select(f => (f.Callee!, f.Line)).Distinct()
                .OrderBy(c => c.Item1, StringComparer.Ordinal).ThenBy(c => c.Line)],
            Rejections = [.. facts.Where(f => f.IsRejection && f.Line > 0).Select(f => (f.Callee, f.Line)).Distinct()
                .OrderBy(r => r.Callee ?? "", StringComparer.Ordinal).ThenBy(r => r.Line)],
        };
    }
}
