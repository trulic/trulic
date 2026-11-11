using System.Collections.Generic;
using System.Linq;
using Microsoft.Z3;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;

namespace Trulic.Verification.Smt;

/// <summary>
/// Symbolic producibility check for rejection-completeness (ADR-0010, tier 2).
/// A declared rejection variant is <em>producible</em> when some input reaches a
/// site that constructs it. The pre-pass already established that a construction
/// site exists syntactically; this discharges whether the site's guard is
/// satisfiable:
/// <list type="bullet">
///   <item>a <c>check cond rejects V</c> fires when <c>cond</c> is false, so V is
///     producible iff <c>¬cond</c> is SAT under the function's alias
///     constraints;</item>
///   <item>a body <c>reject</c> / construction of V under <c>if</c> guards is
///     producible iff the conjoined path condition is SAT;</item>
///   <item>a construction the walk cannot attach a path condition to (inside a
///     <c>match</c> arm, say) is treated as unconditionally producible — the
///     safe over-approximation, since the sound direction to protect is
///     <c>Dead</c> (never call a live variant dead).</item>
/// </list>
/// SAT → <see cref="Verdict.Producible"/>; all sites UNSAT →
/// <see cref="Verdict.Dead"/> (the "No Dead Contract Members" guarantee enforced);
/// a site the encoder cannot translate with none SAT → <see cref="Verdict.Unknown"/>.
/// </summary>
internal static class RejectionProducibility
{
    internal enum Verdict
    {
        /// <summary>Some input reaches a site that constructs the variant.</summary>
        Producible,

        /// <summary>Every construction site is unreachable — a dead contract member.</summary>
        Dead,

        /// <summary>A site's guard could not be encoded and none was SAT; undecided.</summary>
        Unknown,
    }

    internal static Verdict Check(
        ModuleDecl module,
        FunctionDecl fn,
        string rejectsName,
        UnionVariant variant,
        ModuleAnalysis analysis,
        uint rlimitForTests = 0,
        System.Action<WitnessModel>? captureWitness = null)
    {
        // Every `check` in declaration order, and the indices of those whose
        // reject constructs the target variant. Execution reaches a later check
        // (or the body) only when every earlier check passed — i.e. its
        // condition held — so the leading conditions gate reachability.
        var allCheckConds = new List<AstNode>(fn.Checks.Count);
        var targetCheckIndices = new List<int>();
        for (var i = 0; i < fn.Checks.Count; i++)
        {
            var clause = fn.Checks[i];
            allCheckConds.Add(clause.Condition);
            // A literal-`true` check never fires, so it is not a producibility
            // site (matching the syntactic pre-pass); it still gates later ones.
            if (!IsLiteralTrue(clause.Condition) &&
                ConstructsVariant(clause.RejectsExpr, rejectsName, variant.Name))
                targetCheckIndices.Add(i);
        }

        var bodyPaths = new List<List<GuardTerm>?>();
        if (fn.Body is not null)
            new BodyWalker(rejectsName, variant.Name, bodyPaths).Walk(fn.Body, new List<GuardTerm>());

        // No site at all — the caller's syntactic pre-pass owns this case, but
        // guard defensively so a stray call returns the sound Dead verdict.
        if (targetCheckIndices.Count == 0 && bodyPaths.Count == 0)
            return Verdict.Dead;

        using var ctx = new Context(new Dictionary<string, string> { ["model"] = "false" });
        // The proof tier's inliner: a `check` or a body guard on the path to a
        // rejection site may call a same-module function (#897).
        var exprEncoder = SmtEncoder.ForModuleVc(ctx, analysis);

        // Bind parameters as fresh consts and assume each one's refined-alias
        // constraints (#458): a variant is only producible over legal inputs.
        var env = new Dictionary<string, Expr>(System.StringComparer.Ordinal);
        var assumptions = new List<BoolExpr>();
        try
        {
        foreach (var param in fn.Params)
        {
            var baseName = analysis.BaseTypeName(param.Type);
            var sort = SmtTypeMapping.SortFor(ctx, baseName);
            var c = ctx.MkConst(ctx.MkSymbol(param.Name), sort);
            exprEncoder.NoteInput(c, baseName);
            env[param.Name] = c;
            AssumeAliasChecks(ctx, exprEncoder, analysis, param.Type, c, assumptions);
        }
        }
        catch (EncoderUnknownException resourceCandidate) when (resourceCandidate is not EncoderResourceException) { return Verdict.Unknown; }
        catch (Z3Exception) { return Verdict.Unknown; }

        var anyUnknown = false;

        // Check-clause sites: the k-th check fires (rejects the target) when its
        // condition is false, but only if every earlier check passed. Producible
        // iff (cond_0 ∧ … ∧ cond_{k-1}) ∧ ¬cond_k is satisfiable.
        foreach (var k in targetCheckIndices)
        {
            try
            {
                var siteAssumptions = new List<BoolExpr>(assumptions);
                AssumeLeadingChecks(exprEncoder, allCheckConds, k, env, siteAssumptions);
                var encoded = exprEncoder.EncodeBool(allCheckConds[k], env);
                if (IsSat(ctx, exprEncoder, siteAssumptions, exprEncoder.DomainAxioms, ctx.MkNot(encoded), rlimitForTests, env, captureWitness))
                    return Verdict.Producible;
            }
            // EncoderUnknownException: the condition is outside the encoder's
            // scope. Z3Exception / a solver UNKNOWN (rethrown as
            // EncoderUnknownException by IsSat): the solver could not decide it.
            // Either way the site is undecided, never evidence of deadness.
            catch (EncoderUnknownException resourceCandidate) when (resourceCandidate is not EncoderResourceException)
            {
                anyUnknown = true;
            }
            catch (Z3Exception)
            {
                anyUnknown = true;
            }
        }

        // Body-construction sites: the body runs only after every check passed,
        // so producible iff (all check conditions) ∧ the guarded path condition
        // is satisfiable.
        foreach (var path in bodyPaths)
        {
            if (path is null) { anyUnknown = true; continue; } // unanalysable → treat as unknown-not-SAT
            try
            {
                var bodyAssumptions = new List<BoolExpr>(assumptions);
                AssumeLeadingChecks(exprEncoder, allCheckConds, allCheckConds.Count, env, bodyAssumptions);
                var guard = EncodePath(ctx, exprEncoder, env, path);
                if (IsSat(ctx, exprEncoder, bodyAssumptions, exprEncoder.DomainAxioms, guard, rlimitForTests, env, captureWitness))
                    return Verdict.Producible;
            }
            catch (EncoderUnknownException resourceCandidate) when (resourceCandidate is not EncoderResourceException)
            {
                anyUnknown = true;
            }
            catch (Z3Exception)
            {
                anyUnknown = true;
            }
        }

        return anyUnknown ? Verdict.Unknown : Verdict.Dead;
    }

    private static void AssumeAliasChecks(
        Context ctx, SmtExprEncoder enc, ModuleAnalysis analysis,
        TypeRef type, Expr value, List<BoolExpr> assumptions)
    {
        var aliasEnv = new Dictionary<string, Expr>(System.StringComparer.Ordinal) { ["value"] = value };
        foreach (var clause in analysis.AliasChecksOf(type))
            assumptions.Add(enc.EncodeBool(clause.Condition, aliasEnv));
    }

    // Assumes the first <paramref name="count"/> check conditions hold: a site
    // is reached only when every earlier `check` passed (its condition is true).
    // A leading check that cannot be encoded is NOT dropped — omitting it would
    // weaken the reachability antecedent and let a site that never passes the
    // real precondition look producible (hiding a dead contract member). Instead
    // the encode failure propagates, and the caller records the site as unknown
    // (Refused) — the honest verdict when reachability can't be established.
    private static void AssumeLeadingChecks(
        SmtExprEncoder enc, List<AstNode> conds, int count,
        IReadOnlyDictionary<string, Expr> env, List<BoolExpr> into)
    {
        for (var i = 0; i < count; i++)
            into.Add(enc.EncodeBool(conds[i], env));
    }

    private static BoolExpr EncodePath(
        Context ctx, SmtExprEncoder enc, IReadOnlyDictionary<string, Expr> env, List<GuardTerm> path)
    {
        var terms = new List<BoolExpr>(path.Count);
        foreach (var g in path)
        {
            var b = enc.EncodeBool(g.Condition, env);
            terms.Add(g.Polarity ? b : ctx.MkNot(b));
        }
        return terms.Count switch
        {
            0 => ctx.MkTrue(),
            1 => terms[0],
            _ => ctx.MkAnd(terms.ToArray()),
        };
    }

    // SAT → true; UNSAT → false; UNKNOWN (timeout / resource bound / solver
    // incompleteness) → throws EncoderUnknownException so the caller records it
    // as undecided (Verdict.Unknown → Refused) rather than collapsing it into
    // false, which would falsely read as UNSAT / dead (ADR-0010: unknown is
    // never a dead contract member).
    private static bool IsSat(
        Context ctx, SmtExprEncoder encoder, IReadOnlyList<BoolExpr> assumptions, IReadOnlyList<BoolExpr> axioms,
        BoolExpr goal, uint rlimit, IReadOnlyDictionary<string, Expr> inputs,
        System.Action<WitnessModel>? captureWitness)
    {
        using var solver = SolverBounds.NewSolver(ctx, rlimit);
        foreach (var a in assumptions) solver.Assert(a);
        foreach (var a in axioms) solver.Assert(a);
        solver.Assert(goal);
        var status = encoder.CheckWitness(solver, assumptions, inputs.Values.ToArray());
        if (status == Status.SATISFIABLE)
            captureWitness?.Invoke(new WitnessModel(WitnessKind.Shape, Fields: inputs.ToDictionary(pair => pair.Key,
                pair => new WitnessModel(WitnessKind.Primitive, PrimitiveValue: Z3Values.Render(solver.Model.Eval(pair.Value))))));
        return status switch
        {
            Status.SATISFIABLE => true,
            Status.UNSATISFIABLE => false,
            _ => throw new EncoderUnknownException("solver returned unknown deciding producibility"),
        };
    }

    private static bool ConstructsVariant(AstNode? node, string rejectsName, string variantName)
        => ExtractVariantName(node) is { } v
            && string.Equals(v.Owner, rejectsName, System.StringComparison.Ordinal)
            && string.Equals(v.Variant, variantName, System.StringComparison.Ordinal);

    // Uniformly extracts the (owner, variant) name pair a node constructs across
    // the forms an error-variant construction can take: a dotted reference
    // `E.Bad`, a call `E.Bad(...)` (payload variant), or a braced construction
    // `E.Bad { ... }`. Returns null when the node is not a variant construction.
    private static (string Owner, string Variant)? ExtractVariantName(AstNode? node)
    {
        switch (node)
        {
            case QualifiedIdentifierExpr q when q.Parts.Count >= 2:
                return (q.Parts[^2], q.Parts[^1]);
            case CallExpr call:
                return ExtractVariantName(call.Target);
            case ConstructExpr ce:
                return SplitLastTwo(ce.Type.Name);
            default:
                return null;
        }
    }

    private static (string Owner, string Variant)? SplitLastTwo(string dottedName)
    {
        var parts = dottedName.Split('.');
        return parts.Length >= 2 ? (parts[^2], parts[^1]) : null;
    }

    private static bool IsLiteralTrue(AstNode node)
        => node is LiteralExpr { Kind: LiteralKind.Boolean } lit && lit.RawValue is "true";

    private static bool? TryAsBooleanLiteral(AstNode? node)
        => node is LiteralExpr { Kind: LiteralKind.Boolean } lit ? lit.RawValue is "true" : null;

    private readonly record struct GuardTerm(AstNode Condition, bool Polarity);

    // Walks a function body accumulating, for each construction of the target
    // variant, the conjoined `if`-guard path that reaches it. A guard stack of
    // length 0 is an unconditional site; a `null` entry marks a construction the
    // walk could not attach a precise path to (inside a `match` arm), which the
    // caller treats conservatively.
    private sealed class BodyWalker
    {
        private readonly string _rejectsName;
        private readonly string _variantName;
        private readonly List<List<GuardTerm>?> _sites;

        public BodyWalker(string rejectsName, string variantName, List<List<GuardTerm>?> sites)
        {
            _rejectsName = rejectsName;
            _variantName = variantName;
            _sites = sites;
        }

        public void Walk(AstNode? node, List<GuardTerm> guards)
        {
            if (node is null) return;

            // A construction of the target variant records the current path.
            if (ConstructsVariant(node, _rejectsName, _variantName))
                _sites.Add(new List<GuardTerm>(guards));

            switch (node)
            {
                case Block block:
                    foreach (var s in block.Statements) Walk(s, guards);
                    Walk(block.TrailingExpr, guards);
                    break;
                case IfStatement ifs:
                    Walk(ifs.Condition, guards);
                    var ifsConst = TryAsBooleanLiteral(ifs.Condition);
                    if (ifsConst != false) WalkBranch(ifs.ThenBlock, guards, ifs.Condition, true);
                    if (ifs.ElseBlock is not null && ifsConst != true)
                        WalkBranch(ifs.ElseBlock, guards, ifs.Condition, false);
                    break;
                case IfExpr ife:
                    Walk(ife.Condition, guards);
                    var ifeConst = TryAsBooleanLiteral(ife.Condition);
                    if (ifeConst != false) WalkBranch(ife.ThenBranch, guards, ife.Condition, true);
                    if (ifeConst != true) WalkBranch(ife.ElseBranch, guards, ife.Condition, false);
                    break;
                case ReturnStatement ret:
                    Walk(ret.Value, guards);
                    break;
                case RejectStatement rej:
                    Walk(rej.Error, guards);
                    break;
                case LetStatement let:
                    Walk(let.Value, guards);
                    break;
                case ExprStatement es:
                    Walk(es.Expression, guards);
                    break;
                case EmitStatement em:
                    Walk(em.Event, guards);
                    break;
                case BinaryExpr b:
                    Walk(b.Left, guards); Walk(b.Right, guards);
                    break;
                case UnaryExpr u:
                    Walk(u.Operand, guards);
                    break;
                case CallExpr call:
                    // The call target may itself construct the variant (handled
                    // above); its arguments can too.
                    foreach (var arg in call.Arguments) Walk(arg, guards);
                    break;
                case WithExpr with:
                    Walk(with.Base, guards);
                    foreach (var a in with.Assignments) Walk(a, guards);
                    break;
                case FieldAssignment fa:
                    Walk(fa.Value, guards);
                    break;
                case ConstructExpr ce:
                    foreach (var a in ce.Assignments) Walk(a, guards);
                    break;
                case ListExpr le:
                    foreach (var e in le.Elements) Walk(e, guards);
                    break;
                case SomeExpr some:
                    Walk(some.Value, guards);
                    break;
                case MemberAccessExpr m:
                    Walk(m.Object, guards);
                    break;
                case IndexExpr ix:
                    Walk(ix.Collection, guards); Walk(ix.Index, guards);
                    break;
                case RoundedExpr rounded:
                    Walk(rounded.Operand, guards);
                    break;
                case MatchExpr me:
                    // A construction inside a match arm carries a pattern-match
                    // path condition the encoder does not model; record it as an
                    // unanalysable site (null path) so the caller stays sound.
                    Walk(me.Subject, guards);
                    foreach (var arm in me.Arms) WalkUnanalysable(arm.Body);
                    break;
                case TableExpr te:
                    // Same as match: a decision-table result carries a row's
                    // pattern condition the encoder does not model. Without this
                    // case a table-constructed rejection reaches an empty
                    // body-path set and is falsely reported dead. Patterns are
                    // covered too (the syntactic pre-pass flags a variant named
                    // in one), also as unanalysable.
                    foreach (var iv in te.InputVars) Walk(iv, guards);
                    foreach (var row in te.Rows)
                    {
                        foreach (var p in row.Patterns) WalkUnanalysable(p);
                        WalkUnanalysable(row.Result);
                    }
                    break;
                case LambdaExpr la:
                    // A construction inside a lambda body is not reached directly
                    // by the function's inputs on a straight path — treat it as
                    // unanalysable rather than unconditionally producible.
                    WalkUnanalysable(la.Body);
                    break;
                // Leaf / unmodelled forms contribute no further sites.
                default:
                    break;
            }
        }

        private void WalkBranch(AstNode branch, List<GuardTerm> guards, AstNode condition, bool polarity)
        {
            var extended = new List<GuardTerm>(guards) { new(condition, polarity) };
            Walk(branch, extended);
        }

        // Walk a sub-tree whose path condition the encoder cannot model (a match
        // arm, a table row, a lambda body): any construction found under it is
        // recorded with a null path, which the caller treats as unanalysable
        // (Unknown → Refused) rather than dead — the sound over-approximation.
        private void WalkUnanalysable(AstNode? body)
        {
            var before = _sites.Count;
            Walk(body, new List<GuardTerm>());
            for (int i = before; i < _sites.Count; i++)
                _sites[i] = null;
        }
    }
}
