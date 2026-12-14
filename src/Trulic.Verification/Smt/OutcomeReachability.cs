using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Trulic.Verification.Smt.Ir;
using Status = Microsoft.Z3.Status;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;
using Trulic.Verification.Coverage;

namespace Trulic.Verification.Smt;

internal static class OutcomeReachability
{
    internal sealed record DeadOutcome(
        OutcomeKey Key,
        OutcomeKey? Parent,
        IReadOnlyList<int> ConditionLines,
        IReadOnlyList<int> CheckLines,
        IReadOnlyList<string> AliasTypes)
    {
        public IReadOnlyList<(string Callee, int Line)> CalleeChecks { get; init; } = [];

        public IReadOnlyList<(string? Callee, int Line)> Rejections { get; init; } = [];
    }

    internal static IReadOnlyList<OutcomeKey>? ReachedByClaim(
        ForallBlock claim, FunctionDecl fn, BoundModule hir)
    {
        ArgumentNullException.ThrowIfNull(claim);
        ArgumentNullException.ThrowIfNull(fn);
        ArgumentNullException.ThrowIfNull(hir);
        return ReachedByClaim(hir.BindForall(claim), hir.BindFunction(fn), hir);
    }

    internal static IReadOnlyList<OutcomeKey>? ReachedByClaim(
        BoundForall claim, BoundFunctionDecl fn, BoundModule hir)
    {
        ArgumentNullException.ThrowIfNull(claim);
        ArgumentNullException.ThrowIfNull(fn);
        ArgumentNullException.ThrowIfNull(hir);
        if (fn.Body is null) return null;
        using var encoder = new SmtEncoder(fn, hir);
        if (encoder.EncodeOutcomes(claim) is not { } encoding) return null;
        if (!BodyReached(encoder, encoding)) return null;
        var (reached, _, _) = Enumerate(encoder, encoding, Keys(encoding));
        return [.. reached.OrderBy(k => k.Line).ThenBy(k => k.Column).ThenBy(k => k.Kind).ThenBy(k => k.OutcomeId)];
    }

    internal static IReadOnlyList<DeadOutcome> DeadIn(
        FunctionDecl fn,
        BoundModule hir,
        ExternTaintAnalyzer? externTaint,
        IReadOnlySet<OutcomeKey> reachable,
        Func<OutcomeKey, bool>? skipCandidate = null)
    {
        ArgumentNullException.ThrowIfNull(fn);
        return DeadIn(hir.BindFunction(fn), hir, externTaint, reachable, skipCandidate);
    }

    internal static IReadOnlyList<DeadOutcome> DeadIn(
        BoundFunctionDecl fn,
        BoundModule hir,
        ExternTaintAnalyzer? externTaint,
        IReadOnlySet<OutcomeKey> reachable,
        Func<OutcomeKey, bool>? skipCandidate = null,
        IReadOnlyList<BoundFunctionDecl>? extraFunctions = null)
    {
        ArgumentNullException.ThrowIfNull(fn);
        if (fn.Body is null || BoundDecisionSites.Of(fn).Ordered.Count == 0) return [];
        if (Refused(fn, hir, externTaint, extraFunctions)) return [];
        using var encoder = new SmtEncoder(fn, hir, extraFunctions);
        if (encoder.EncodeOutcomes(null, boundaryParser: true) is not { } encoding) return [];
        var candidates = Keys(encoding)
            .Where(k => !reachable.Contains(k) && (skipCandidate is null || !skipCandidate(k)))
            .ToList();
        if (candidates.Count == 0) return [];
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

    internal sealed record ModelInput(string Text, string? Variant = null, bool ByEqualityOnly = false);

    internal static IReadOnlyDictionary<OutcomeKey, IReadOnlyDictionary<string, ModelInput>> InputsReaching(
        BoundFunctionDecl fn,
        BoundModule hir,
        ExternTaintAnalyzer? externTaint,
        IReadOnlyList<OutcomeKey> keys)
    {
        ArgumentNullException.ThrowIfNull(fn);
        ArgumentNullException.ThrowIfNull(keys);
        var found = new Dictionary<OutcomeKey, IReadOnlyDictionary<string, ModelInput>>();
        if (fn.Body is null || keys.Count == 0) return found;
        if (ProofRefusalPredicate.Check(null, [], fn, hir, externTaint) is not null) return found;
        using var encoder = new SmtEncoder(fn, hir);
        if (encoder.EncodeOutcomes(null) is not { } encoding) return found;
        var parameters = fn.Parameters.Select(p => p.Name).ToHashSet(StringComparer.Ordinal);
        var inputs = encoding.Inputs.Where(i => parameters.Contains(i.Name)).ToList();
        if (inputs.Count != parameters.Count) return found;
        var ctx = encoder.Context;
        var unions = new Dictionary<string, (string Union, IReadOnlyList<EffectiveVariant> Variants)>(StringComparer.Ordinal);
        var strings = new HashSet<string>(StringComparer.Ordinal);
        foreach (var param in fn.Parameters)
        {
            var baseType = param.Type.Type is { } boundType
                ? hir.Analysis.BaseTypeName(boundType)
                : hir.Analysis.BaseTypeName(param.Type.Head);
            if (hir.Analysis.EffectiveVariantsOf(baseType) is { Count: > 0 } variants)
                unions[param.Name] = (baseType, variants);
            else if (baseType == "String")
                strings.Add(param.Name);
        }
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
                if (answer != Status.SATISFIABLE) continue;
                var model = solver.Model;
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

    private static BoolExpr Reach(Context ctx, SmtEncoder.OutcomeEncoding encoding, OutcomeKey key, bool inRange = false) =>
        Or(ctx, encoding.Outcomes
            .Where(o => o.Key == key && encoding.RowChecks[o.Row] is not null)
            .Select(o => And(ctx, (o.Checks ?? encoding.RowChecks[o.Row]!).Select(c => c.Term)
                .Concat(o.Path.Select(p => p.Term))
                .Concat(o.Facts.Select(f => f.Term))
                .Concat(inRange ? o.InRange : []))));

    private static (BoundedSolver Solver, Status Answer) Ask(
        SmtEncoder encoder, SmtEncoder.OutcomeEncoding encoding, BoolExpr[] conditions, Expr[]? reads = null,
        BoolExpr[]? assume = null)
    {
        var ctx = encoder.Context;
        var solver = SolverBounds.NewSolver(ctx);
        foreach (var term in encoding.Domain) solver.Assert(term);
        foreach (var (term, _) in encoding.Aliases) solver.Assert(term);
        foreach (var term in assume ?? []) solver.Assert(term);
        solver.Assert(Or(ctx, conditions));
        Expr[] evaluations = [.. conditions, .. encoder.DecimalInputs, .. reads ?? []];
        return (solver, solver.Check(evaluations));
    }

    private static bool BodyReached(SmtEncoder encoder, SmtEncoder.OutcomeEncoding encoding)
    {
        var ctx = encoder.Context;
        var entered = Or(ctx, encoding.RowChecks
            .Where(checks => checks is not null)
            .Select(checks => And(ctx, checks!.Select(c => c.Term))));
        var (solver, answer) = Ask(encoder, encoding, [entered]);
        using (solver)
            return answer == Status.SATISFIABLE && HoldsDecimals(encoder, solver.Model);
    }

    private static bool HoldsDecimals(SmtEncoder encoder, RemoteModel model)
    {
        foreach (var input in encoder.DecimalInputs)
        {
            if (Z3Values.Rational(model.Eval(input)) is not { } value) return false;
            try { _ = new Trulic.Runtime.Rational(value.Num, value.Den).ToDecimalExact(); }
            catch (InvalidOperationException) { return false; }
            catch (OverflowException) { return false; }
        }
        return true;
    }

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
            if (answer == Status.UNSATISFIABLE) return (reached, rest, true);
            if (answer != Status.SATISFIABLE) return (reached, rest, false);
            var model = solver.Model;
            var newly = rest.Where((_, i) => model.Eval(conditions[i]) == "true").ToList();
            if (newly.Count == 0) return (reached, rest, false);
            if (HoldsDecimals(encoder, model))
                reached.AddRange(newly);
            rest.RemoveAll(newly.Contains);
        }
        return (reached, rest, true);
    }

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

    private static bool Refused(
        BoundFunctionDecl fn,
        BoundModule hir,
        ExternTaintAnalyzer? externTaint,
        IReadOnlyList<BoundFunctionDecl>? extraFunctions)
    {
        if (extraFunctions is null or { Count: 0 })
            return ProofRefusalPredicate.Check(null, [], fn, hir, externTaint) is not null;
        var extraNames = new HashSet<string>(extraFunctions.Select(extra => extra.Name), StringComparer.Ordinal);
        foreach (var extra in extraFunctions)
            if (ProofRefusalPredicate.Check(null, [], StripExtraCalls(extra, extraNames), hir, externTaint) is not null)
                return true;
        return ProofRefusalPredicate.Check(null, [], StripExtraCalls(fn, extraNames), hir, externTaint) is not null;
    }

    private static BoundFunctionDecl StripExtraCalls(BoundFunctionDecl fn, HashSet<string> extraNames)
    {
        if (fn.Body is null) return fn;
        var stripped = (BoundBlock)StripExpr(fn.Body, extraNames);
        return ReferenceEquals(stripped, fn.Body) ? fn : fn with { Body = stripped };
    }

    private static BoundExpr StripExpr(BoundExpr node, HashSet<string> extraNames)
    {
        switch (node)
        {
            case BoundCall call when HirBinder.Unwrap(call.Callee).WrittenName is { } calleeName
                && extraNames.Contains(calleeName):
            {
                var stmts = call.Arguments
                    .Select(arg => (BoundStmt)new BoundExpressionStatement(Synthesis.NoSyntax, StripExpr(arg, extraNames))
                    { Synthesized = true, SynthesizedAt = arg.Location })
                    .ToImmutableArray();
                return new BoundBlock(
                    Synthesis.NoSyntax,
                    call.Type,
                    stmts,
                    new BoundLiteral(Synthesis.NoSyntax, call.Type, LiteralKind.Boolean, "true")
                    { Synthesized = true, SynthesizedAt = call.Location })
                { Synthesized = true, SynthesizedAt = call.Location, SynthesizedForm = BoundBlockForm.Block };
            }
            case BoundBlock block:
            {
                var res = block.Result is null ? null : StripExpr(block.Result, extraNames);
                return ReferenceEquals(res, block.Result) ? block : block with { Result = res };
            }
            case BoundConditional cond:
            {
                var c = StripExpr(cond.Condition, extraNames);
                var t = StripExpr(cond.Then, extraNames);
                var e = StripExpr(cond.Else, extraNames);
                return ReferenceEquals(c, cond.Condition) && ReferenceEquals(t, cond.Then) && ReferenceEquals(e, cond.Else)
                    ? cond
                    : cond with { Condition = c, Then = t, Else = e };
            }
            default:
                return node;
        }
    }
}
