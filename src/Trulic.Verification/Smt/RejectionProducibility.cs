using System.Collections.Generic;
using System.Linq;
using Trulic.Verification.Smt.Ir;
using Status = Microsoft.Z3.Status;
using Z3Exception = Microsoft.Z3.Z3Exception;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;

namespace Trulic.Verification.Smt;

internal static class RejectionProducibility
{
    internal enum Verdict
    {
        Producible,

        Dead,

        Unknown,
    }

    internal static Verdict Check(
        ModuleDecl module,
        FunctionDecl fn,
        RejectionKind target,
        BoundModule hir,
        uint rlimitForTests = 0,
        System.Action<WitnessModel>? captureWitness = null)
    {
        var function = hir.FunctionOf(fn);
        var hasUnknownValue = function.Checks.Where(check => !IsLiteralTrue(check.Condition)).Select(check => check.Rejects.Syntax)
            .Concat(fn.Body is null ? [] : RejectionSites.FindRejectStatements(fn.Body).Select(reject => reject.Error))
            .Any(head => RejectionHeads.ValueKinds(head, hir.Analysis).Any(kind => kind.SameAs(target)));

        var allCheckConds = new List<BoundExpr>(function.Checks.Length);
        var targetCheckIndices = new List<int>();
        var constructions = RejectionConstructions.For(fn, hir.Analysis.RejectionScope, hir);
        bool Constructs(BoundNode? node) => constructions.IdentityOf(node) == target.Identity;
        for (var i = 0; i < function.Checks.Length; i++)
        {
            var check = function.Checks[i];
            allCheckConds.Add(check.Condition);
            if (!IsLiteralTrue(check.Condition) &&
                Constructs(HirBinder.Unwrap(check.Rejects)))
                targetCheckIndices.Add(i);
        }

        var bodyPaths = new List<List<GuardTerm>?>();
        if (function.Body is not null)
            new BodyWalker(Constructs, bodyPaths, hir).Walk(function.Body, new List<GuardTerm>());

        if (targetCheckIndices.Count == 0 && bodyPaths.Count == 0)
            return hasUnknownValue ? Verdict.Unknown : Verdict.Dead;

        using var ctx = new Context(new Dictionary<string, string> { ["model"] = "false" });
        var exprEncoder = SmtEncoder.ForModuleVc(ctx, hir);

        var env = new Dictionary<string, Expr>(System.StringComparer.Ordinal);
        var assumptions = new List<BoolExpr>();
        try
        {
        foreach (var param in function.Parameters)
        {
            var baseName = hir.Analysis.BaseTypeName(param.Type.Written);
            var sort = SmtTypeMapping.SortFor(ctx, baseName);
            var c = ctx.MkConst(ctx.MkSymbol(param.Name), sort);
            exprEncoder.NoteInput(c, baseName);
            env[param.Name] = c;
            AssumeAliasChecks(ctx, exprEncoder, hir, param.Type, c, assumptions);
        }
        }
        catch (EncoderUnknownException resourceCandidate) when (resourceCandidate is not EncoderResourceException) { return Verdict.Unknown; }
        catch (Z3Exception) { return Verdict.Unknown; }

        var anyUnknown = hasUnknownValue;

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
            catch (EncoderUnknownException resourceCandidate) when (resourceCandidate is not EncoderResourceException)
            {
                anyUnknown = true;
            }
            catch (Z3Exception)
            {
                anyUnknown = true;
            }
        }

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
        Context ctx, SmtExprEncoder enc, BoundModule hir,
        BoundTypeRef type, Expr value, List<BoolExpr> assumptions)
    {
        var aliasEnv = new Dictionary<string, Expr>(System.StringComparer.Ordinal) { ["value"] = value };
        foreach (var check in hir.Checks(hir.Analysis.AliasChecksOf(type.Written)))
            assumptions.Add(enc.EncodeBool(check.Condition, aliasEnv));
    }

    private static void AssumeLeadingChecks(
        SmtExprEncoder enc, List<BoundExpr> conds, int count,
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

    private static bool IsLiteralTrue(BoundExpr node) => TryAsBooleanLiteral(node) == true;

    private static bool? TryAsBooleanLiteral(BoundExpr? node)
    {
        if (node is null || HirBinder.Unwrap(node) is not BoundLiteral { Kind: LiteralKind.Boolean } literal)
            return null;
        // The walk read a constant condition off a literal as written; a bound literal comes from one alone.
        System.Diagnostics.Debug.Assert(literal.Synthesized || literal.Syntax is LiteralExpr,
            "a Boolean literal of the typed IR comes from a written literal");
        return literal.Value is "true";
    }

    private readonly record struct GuardTerm(BoundExpr Condition, bool Polarity);

    /// <summary>Walks a body for the constructions of the target rejection, with the guards that hold on the path to
    /// each. A construction under a <c>match</c>, a table or a lambda records a path the walk cannot state.</summary>
    private sealed class BodyWalker
    {
        private readonly System.Func<BoundNode?, bool> _constructs;
        private readonly List<List<GuardTerm>?> _sites;
        private readonly BoundModule _hir;

        public BodyWalker(System.Func<BoundNode?, bool> constructs, List<List<GuardTerm>?> sites, BoundModule hir)
        {
            _constructs = constructs;
            _sites = sites;
            _hir = hir;
        }

        public void Walk(BoundStmt statement, List<GuardTerm> guards)
        {
            // A construction of the target variant records the current path.
            if (_constructs(statement))
                _sites.Add(new List<GuardTerm>(guards));

            switch (statement)
            {
                case BoundIf ifs:
                    Walk(ifs.Condition, guards);
                    var ifsConst = TryAsBooleanLiteral(ifs.Condition);
                    if (ifsConst != false) WalkBranch(ifs.Then, guards, ifs.Condition, true);
                    if (ifs.Else is not null && ifsConst != true)
                        WalkBranch(ifs.Else, guards, ifs.Condition, false);
                    break;
                case BoundReturn ret:
                    Walk(ret.Value, guards);
                    break;
                case BoundReject rej:
                    Walk(rej.Error, guards);
                    break;
                case BoundLet let:
                    Walk(let.Value, guards);
                    break;
                case BoundExpressionStatement es:
                    Walk(es.Expression, guards);
                    break;
                case BoundEmit em:
                    Walk(em.Event, guards);
                    break;
            }
        }

        public void Walk(BoundExpr? value, List<GuardTerm> guards)
        {
            if (value is null) return;
            var node = HirBinder.Unwrap(value);
            // A block written as one statement is that statement.
            if (node is BoundBlock { Form: BoundBlockForm.Statement, Statements: [var only] })
            {
                Walk(only, guards);
                return;
            }

            // A construction of the target variant records the current path.
            if (_constructs(node))
                _sites.Add(new List<GuardTerm>(guards));

            if (node.WrittenMemberAccess is var (receiver, _))
            {
                Walk(receiver, guards);
                return;
            }
            switch (node)
            {
                case BoundBlock block:
                    foreach (var s in block.Statements) Walk(s, guards);
                    Walk(block.Result, guards);
                    break;
                case BoundConditional ife:
                    Walk(ife.Condition, guards);
                    var ifeConst = TryAsBooleanLiteral(ife.Condition);
                    if (ifeConst != false) WalkBranch(ife.Then, guards, ife.Condition, true);
                    if (ifeConst != true) WalkBranch(ife.Else, guards, ife.Condition, false);
                    break;
                case BoundBinary b:
                    Walk(b.Left, guards); Walk(b.Right, guards);
                    break;
                case BoundUnary u:
                    Walk(u.Operand, guards);
                    break;
                case BoundCall call:
                    foreach (var arg in call.Arguments) Walk(arg, guards);
                    break;
                case BoundWith with:
                    Walk(with.Base, guards);
                    foreach (var a in with.Updates) Walk(a, guards);
                    break;
                case BoundFieldInit fa:
                    Walk(fa.Value, guards);
                    break;
                case BoundRecord record:
                    foreach (var a in record.Fields) Walk(a, guards);
                    break;
                case BoundMap map:
                    foreach (var a in map.Entries) Walk(a, guards);
                    break;
                case BoundList le:
                    foreach (var e in le.Elements) Walk(e, guards);
                    break;
                case BoundSome some:
                    Walk(some.Value, guards);
                    break;
                case BoundIndex ix:
                    Walk(ix.Collection, guards); Walk(ix.Index, guards);
                    break;
                case BoundRounded rounded:
                    Walk(rounded.Operand, guards);
                    break;
                case BoundMatch me:
                    Walk(me.Subject, guards);
                    foreach (var arm in me.Arms) WalkUnanalysable(arm.Body);
                    break;
                case BoundTable te:
                    foreach (var iv in te.Inputs) Walk(iv, guards);
                    foreach (var row in te.Rows)
                    {
                        // A cell is walked as the value it is written as.
                        foreach (var p in row.Patterns) WalkUnanalysable(_hir.ValueOf(p));
                        WalkUnanalysable(row.Result);
                    }
                    break;
                case BoundLambda la:
                    WalkUnanalysable(la.Body);
                    break;
                // Leaf / unmodelled forms contribute no further sites.
                default:
                    break;
            }
        }

        private void WalkBranch(BoundExpr branch, List<GuardTerm> guards, BoundExpr condition, bool polarity)
        {
            var extended = new List<GuardTerm>(guards) { new(condition, polarity) };
            Walk(branch, extended);
        }

        private void WalkUnanalysable(BoundExpr? body)
        {
            var before = _sites.Count;
            Walk(body, new List<GuardTerm>());
            for (int i = before; i < _sites.Count; i++)
                _sites[i] = null;
        }
    }
}
