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
        var hasUnknownValue = fn.Checks.Where(check => !IsLiteralTrue(check.Condition)).Select(check => check.RejectsExpr)
            .Concat(fn.Body is null ? [] : RejectionSites.FindRejectStatements(fn.Body).Select(reject => reject.Error))
            .Any(head => RejectionHeads.ValueKinds(head, hir.Analysis).Any(kind => kind.SameAs(target)));

        var allCheckConds = new List<AstNode>(fn.Checks.Count);
        var targetCheckIndices = new List<int>();
        var constructions = RejectionConstructions.For(fn, hir.Analysis.RejectionScope, hir);
        bool Constructs(AstNode? node) => constructions.IdentityOf(node) == target.Identity;
        for (var i = 0; i < fn.Checks.Count; i++)
        {
            var clause = fn.Checks[i];
            allCheckConds.Add(clause.Condition);
            if (!IsLiteralTrue(clause.Condition) &&
                Constructs(clause.RejectsExpr))
                targetCheckIndices.Add(i);
        }

        var bodyPaths = new List<List<GuardTerm>?>();
        if (fn.Body is not null)
            new BodyWalker(Constructs, bodyPaths).Walk(fn.Body, new List<GuardTerm>());

        if (targetCheckIndices.Count == 0 && bodyPaths.Count == 0)
            return hasUnknownValue ? Verdict.Unknown : Verdict.Dead;

        using var ctx = new Context(new Dictionary<string, string> { ["model"] = "false" });
        var exprEncoder = SmtEncoder.ForModuleVc(ctx, hir);

        var env = new Dictionary<string, Expr>(System.StringComparer.Ordinal);
        var assumptions = new List<BoolExpr>();
        try
        {
        foreach (var param in fn.Params)
        {
            var baseName = hir.Analysis.BaseTypeName(param.Type);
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
        TypeRef type, Expr value, List<BoolExpr> assumptions)
    {
        var aliasEnv = new Dictionary<string, Expr>(System.StringComparer.Ordinal) { ["value"] = value };
        foreach (var clause in hir.Analysis.AliasChecksOf(type))
            assumptions.Add(enc.EncodeBool(clause.Condition, aliasEnv));
    }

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

    private static bool IsLiteralTrue(AstNode node)
        => node is LiteralExpr { Kind: LiteralKind.Boolean } lit && lit.RawValue is "true";

    private static bool? TryAsBooleanLiteral(AstNode? node)
        => node is LiteralExpr { Kind: LiteralKind.Boolean } lit ? lit.RawValue is "true" : null;

    private readonly record struct GuardTerm(AstNode Condition, bool Polarity);

    private sealed class BodyWalker
    {
        private readonly System.Func<AstNode?, bool> _constructs;
        private readonly List<List<GuardTerm>?> _sites;

        public BodyWalker(System.Func<AstNode?, bool> constructs, List<List<GuardTerm>?> sites)
        {
            _constructs = constructs;
            _sites = sites;
        }

        public void Walk(AstNode? node, List<GuardTerm> guards)
        {
            if (node is null) return;

            // A construction of the target variant records the current path.
            if (_constructs(node))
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
                    Walk(me.Subject, guards);
                    foreach (var arm in me.Arms) WalkUnanalysable(arm.Body);
                    break;
                case TableExpr te:
                    foreach (var iv in te.InputVars) Walk(iv, guards);
                    foreach (var row in te.Rows)
                    {
                        foreach (var p in row.Patterns) WalkUnanalysable(p);
                        WalkUnanalysable(row.Result);
                    }
                    break;
                case LambdaExpr la:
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

        private void WalkUnanalysable(AstNode? body)
        {
            var before = _sites.Count;
            Walk(body, new List<GuardTerm>());
            for (int i = before; i < _sites.Count; i++)
                _sites[i] = null;
        }
    }
}
