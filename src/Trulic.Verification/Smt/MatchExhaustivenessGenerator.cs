using System.Collections.Generic;
using Microsoft.Z3;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Verification.Smt;

/// <summary>
/// Module-VC claim family: match exhaustiveness under guards (ADR-0003).
/// Fires only when the structural <c>TRULIC2030</c> check on a match
/// expression already passes — this generator covers the remaining gap
/// where every variant is named but guards leave some input uncovered.
/// One universal VC per guarded match with no wildcard arm.
///
/// <para>Day-1 scope: integer / decimal subjects where each arm binds the
/// subject to a local name and provides an optional guard. The
/// disjunction of the per-arm guards is SAT-checked under negation; SAT
/// means an uncovered input exists. Subjects of other sorts (unions,
/// shapes, strings) are skipped — adding them is a straightforward
/// follow-up that does not change the outcome contract.</para>
/// </summary>
internal static class MatchExhaustivenessGenerator
{
    public static void Run(
        ModuleDecl module,
        string sourceFile,
        ModuleAnalysis analysis,
        IReadOnlyDictionary<string, VerificationResult> verifiedProofs,
        List<VerificationResult> results,
        List<Diagnostic> diagnostics)
    {
        var ctx = new ModuleVcDischargeContext(verifiedProofs, EmptyWitnesses, diagnostics);
        foreach (var subject in CollectSubjects(module, sourceFile, analysis))
            results.Add(subject.Discharge(subject, ctx));
    }

    private static readonly IReadOnlySet<string> EmptyWitnesses = new HashSet<string>(0);

    /// <summary>
    /// Enumerate the match-exhaustiveness-under-guards obligations for
    /// <paramref name="module"/> without invoking Z3 — one per guarded
    /// integer/decimal match with no wildcard arm. The wildcard / sort /
    /// guard gating is Z3-free, so a subject is produced only for sites the
    /// discharge would actually solve; a site the gate rejects yields no
    /// subject at all (#311).
    /// </summary>
    public static IReadOnlyList<ModuleVcSubject> CollectSubjects(
        ModuleDecl module,
        string sourceFile,
        ModuleAnalysis analysis)
    {
        var subjects = new List<ModuleVcSubject>();
        foreach (var decl in module.Declarations)
        {
            if (decl is not FunctionDecl fn) continue;
            if (fn.Body is null) continue;

            var collector = new MatchSiteCollector(fn);
            collector.Visit(fn.Body);

            foreach (var site in collector.Sites)
            {
                CollectMatch(module, sourceFile, analysis, fn, site, subjects);
            }
        }
        return subjects;
    }

    private static void CollectMatch(
        ModuleDecl module,
        string sourceFile,
        ModuleAnalysis analysis,
        FunctionDecl fn,
        MatchSiteCollector.Site site,
        List<ModuleVcSubject> subjects)
    {
        var match = site.Match;

        // Skip matches that already have a wildcard or an unconditional
        // identifier-pattern arm — they are trivially exhaustive and the
        // module-VC claim's contract is to fire only when the structural
        // pass already cleared the match.
        if (HasUnconditionalArm(match)) return;

        // Day-1 sort gating: only integer / Decimal subjects (resolved
        // through the alias chain so refined types like `PositiveInt`
        // count). The explicit integer widths encode to the same SMT sort
        // as `Integer`, so they get the same exhaustiveness VC. Unions go
        // through the structural pass; widening to encoded unions is a follow-up.
        var (subjectType, declaredTypeName) = ResolveSubjectType(match, fn, analysis);
        if (subjectType is null) return;
        if (subjectType is not ("Integer" or "Int32" or "Int64" or "Decimal")) return;

        // Skip matches with no guards — they cannot be the under-guards case.
        var anyGuard = false;
        foreach (var arm in match.Arms)
        {
            if (arm.Guard is not null) { anyGuard = true; break; }
        }
        if (!anyGuard) return;

        subjects.Add(new ModuleVcSubject(
            EntryName: $"vc.match.{fn.Name}.{match.Location.Line}_{match.Location.Column}",
            SourceFile: sourceFile,
            Line: match.Location.Line,
            Column: match.Location.Column,
            TargetFunction: $"{module.Name}.{fn.Name}",
            Claim: ModuleVcClaim.MatchExhaustivenessUnderGuards,
            Tier: VcTier.Fast,
            Discharge: (s, ctx) => DischargeMatch(s, analysis, fn, match, subjectType, declaredTypeName, ctx.Diagnostics)));
    }

    private static VerificationResult DischargeMatch(
        ModuleVcSubject subject,
        ModuleAnalysis analysis,
        FunctionDecl fn,
        MatchExpr match,
        string subjectType,
        string? declaredTypeName,
        List<Diagnostic> diagnostics)
    {
        var entryName = subject.EntryName;
        var sourceFile = subject.SourceFile;
        var target = subject.TargetFunction;
        VerificationResult? result = null;

        try
        {
            using var ctx = Z3ContextGate.Create(new Dictionary<string, string> { ["model"] = "true" });
            var sort = SmtTypeMapping.SortFor(ctx, subjectType);
            var subjectConst = ctx.MkConst("__match_subject", sort);
            var encoder = new SmtExprEncoder(ctx, fallback: null, analysis.MemberBaseTypeName);

            var disjuncts = new List<BoolExpr>();
            foreach (var arm in match.Arms)
            {
                // Day-1 restriction: every arm pattern must be a bare
                // identifier (the subject-binding name). Concrete patterns
                // — literals, qualified variants, constructor patterns —
                // need their pattern-match predicate encoded into coverage
                // before the disjunction is sound; refusing keeps the
                // four-state contract honest until that lands.
                if (arm.Pattern is not IdentifierExpr)
                {
                    throw new EncoderUnknownException(
                        $"match arm pattern `{arm.Pattern.GetType().Name}` is not encoded by the module-VC tier");
                }
                var armEnv = new Dictionary<string, Expr>();
                BindPattern(arm.Pattern, subjectConst, armEnv);
                // No guard on an identifier pattern means the arm fires
                // unconditionally over the subject's full domain — the
                // remaining arms are unreachable, so coverage is trivially
                // satisfied.
                if (arm.Guard is null)
                {
                    disjuncts.Add(ctx.MkTrue());
                    break;
                }
                disjuncts.Add(encoder.EncodeBool(arm.Guard, armEnv));
            }

            BoolExpr coverage = disjuncts.Count switch
            {
                1 => disjuncts[0],
                _ => ctx.MkOr(disjuncts.ToArray()),
            };

            using var solver = ctx.MkSolver();
            using (var p = ctx.MkParams())
            {
                p.Add("timeout", 5000U);
                solver.Parameters = p;
            }
            // #458(b) — a refined-alias subject only ranges over the values
            // its inherited `check` clauses admit. Assert them alongside the
            // negated coverage so an "uncovered input" the type excludes
            // (e.g. n = 0 for `PositiveInt`) is not reported as a gap.
            if (declaredTypeName is not null)
            {
                var valueEnv = new Dictionary<string, Expr> { ["value"] = subjectConst };
                foreach (var clause in analysis.CollectInheritedChecks(declaredTypeName))
                {
                    solver.Assert(encoder.EncodeBool(clause.Condition, valueEnv));
                }
            }
            // #500 — domain axioms recorded while encoding the guards (e.g.
            // `length >= 0` for a heuristic-fallback size projection) restrict
            // the uncovered-input search to values that can exist.
            foreach (var axiom in encoder.DomainAxioms)
            {
                solver.Assert(axiom);
            }
            solver.Assert(ctx.MkNot(coverage));
            var status = solver.Check();

            switch (status)
            {
                case Status.UNSATISFIABLE:
                    result = new VerificationResult(
                        EntryName: entryName,
                        SourceFile: sourceFile,
                        Line: subject.Line,
                        Column: subject.Column,
                        State: VerificationState.Verified,
                        TargetFunction: target,
                        Claim: ModuleVcClaim.MatchExhaustivenessUnderGuards,
                        Tier: VcTier.Fast);
                    break;
                case Status.SATISFIABLE:
                    result = new VerificationResult(
                        EntryName: entryName,
                        SourceFile: sourceFile,
                        Line: subject.Line,
                        Column: subject.Column,
                        State: VerificationState.Failed,
                        Message: $"match in `{fn.Name}` has uncovered input under guards (subject: {subjectType})",
                        TargetFunction: target,
                        Claim: ModuleVcClaim.MatchExhaustivenessUnderGuards,
                        Reason: VerificationFailureReason.MatchInputUncovered,
                        Tier: VcTier.Fast);
                    break;
                default:
                    // #482 — classify the UNKNOWN rather than labelling every
                    // one a timeout: a genuine incompleteness is a stable
                    // property of the VC, not a transient load-dependent abort.
                    result = new VerificationResult(
                        EntryName: entryName,
                        SourceFile: sourceFile,
                        Line: subject.Line,
                        Column: subject.Column,
                        State: VerificationState.Unverified,
                        Message: $"solver returned unknown for match exhaustiveness{SolverUnknown.Describe(solver.ReasonUnknown)}",
                        TargetFunction: target,
                        Claim: ModuleVcClaim.MatchExhaustivenessUnderGuards,
                        Reason: SolverUnknown.Classify(solver.ReasonUnknown),
                        Tier: VcTier.Fast);
                    break;
            }
        }
        catch (EncoderUnknownException ex)
        {
            result = new VerificationResult(
                EntryName: entryName,
                SourceFile: sourceFile,
                Line: subject.Line,
                Column: subject.Column,
                State: VerificationState.Refused,
                Message: $"refused by match-exhaustiveness encoder: {ex.Message}",
                TargetFunction: target,
                Claim: ModuleVcClaim.MatchExhaustivenessUnderGuards,
                Reason: VerificationFailureReason.RefusedOperator,
                Tier: VcTier.Fast);
        }
        catch (System.Exception ex)
        {
            result = new VerificationResult(
                EntryName: entryName,
                SourceFile: sourceFile,
                Line: subject.Line,
                Column: subject.Column,
                State: VerificationState.Unverified,
                Message: $"encoder failure: {ex.Message}",
                TargetFunction: target,
                Claim: ModuleVcClaim.MatchExhaustivenessUnderGuards,
                Reason: VerificationFailureReason.EncoderError,
                Tier: VcTier.Fast);
            diagnostics.Add(ModuleVcGenerator.EncoderInternalDiagnostic(
                "match exhaustiveness", target, ex.Message, match.Location));
        }

        return result!;
    }

    private static bool HasUnconditionalArm(MatchExpr match)
    {
        foreach (var arm in match.Arms)
        {
            if (arm.Guard is null && arm.Pattern is IdentifierExpr)
            {
                // A no-guard identifier pattern (including `_`) catches all
                // inputs whatever the subject's sort.
                return true;
            }
        }
        return false;
    }

    private static (string? BaseType, string? DeclaredTypeName) ResolveSubjectType(
        MatchExpr match, FunctionDecl fn, ModuleAnalysis analysis)
    {
        // Day-1 resolution: the subject is a bare identifier referencing a
        // function parameter. Anything more sophisticated (member access,
        // local let, expression result) skips silently. Refined-type
        // aliases collapse to their primitive base so the sort gate above
        // doesn't reject e.g. `PositiveInt` (alias for Integer); the declared
        // name is kept so the alias chain's checks can constrain the subject
        // domain (#458b).
        if (match.Subject is not IdentifierExpr id) return (null, null);
        foreach (var param in fn.Params)
        {
            if (param.Name == id.Name)
                return (analysis.ResolveBaseTypeName(param.Type.Name), param.Type.Name);
        }
        return (null, null);
    }

    private static void BindPattern(
        AstNode pattern, Expr subject, Dictionary<string, Expr> env)
    {
        // The only pattern form day-1 binds is a plain identifier, where the
        // identifier name becomes a local alias for the subject value. Other
        // pattern forms cause an EncoderUnknownException downstream when the
        // guard references a name we never bound.
        if (pattern is IdentifierExpr id)
        {
            env[id.Name] = subject;
        }
    }

    /// <summary>
    /// Walks a function body collecting every match expression we encounter.
    /// </summary>
    private sealed class MatchSiteCollector
    {
        public readonly struct Site
        {
            public Site(MatchExpr match) => Match = match;
            public MatchExpr Match { get; }
        }

        private readonly List<Site> _sites = new();
        public IReadOnlyList<Site> Sites => _sites;

        public MatchSiteCollector(FunctionDecl _) { }

        public void Visit(AstNode? node)
        {
            if (node is null) return;
            switch (node)
            {
                case MatchExpr m:
                    _sites.Add(new Site(m));
                    Visit(m.Subject);
                    foreach (var arm in m.Arms)
                    {
                        if (arm.Guard is not null) Visit(arm.Guard);
                        Visit(arm.Body);
                    }
                    break;
                case Block b:
                    foreach (var s in b.Statements) Visit(s);
                    if (b.TrailingExpr is not null) Visit(b.TrailingExpr);
                    break;
                case IfStatement ifs:
                    Visit(ifs.Condition); Visit(ifs.ThenBlock);
                    if (ifs.ElseBlock is not null) Visit(ifs.ElseBlock);
                    break;
                case ReturnStatement r: Visit(r.Value); break;
                case LetStatement let: Visit(let.Value); break;
                case BinaryExpr be: Visit(be.Left); Visit(be.Right); break;
                case UnaryExpr u: Visit(u.Operand); break;
                case IfExpr ie:
                    Visit(ie.Condition); Visit(ie.ThenBranch); Visit(ie.ElseBranch); break;
                case MemberAccessExpr ma: Visit(ma.Object); break;
                case CallExpr c:
                    Visit(c.Target);
                    foreach (var a in c.Arguments) Visit(a);
                    break;
                case ExprStatement es: Visit(es.Expression); break;
                case EmitStatement em: Visit(em.Event); break;
                case RejectStatement rej: Visit(rej.Error); break;
                // Compound expression containers — a match nested inside any
                // of these would otherwise be invisible to the site list
                // and silently under-verified.
                case ListExpr le:
                    foreach (var e in le.Elements) Visit(e); break;
                case IndexExpr ix: Visit(ix.Collection); Visit(ix.Index); break;
                case WithExpr we:
                    Visit(we.Base);
                    foreach (var asn in we.Assignments) Visit(asn);
                    break;
                case FieldAssignment fa: Visit(fa.Value); break;
                case ConstructExpr ce:
                    foreach (var asn in ce.Assignments) Visit(asn); break;
                case SomeExpr se: Visit(se.Value); break;
                case LambdaExpr la: Visit(la.Body); break;
                case RoundedDivisionExpr rde: Visit(rde.Left); Visit(rde.Right); break;
                case TableExpr te:
                    foreach (var iv in te.InputVars) Visit(iv);
                    foreach (var row in te.Rows)
                    {
                        foreach (var p in row.Patterns) Visit(p);
                        Visit(row.Result);
                    }
                    break;
                case QualifiedIdentifierExpr:
                case IdentifierExpr:
                case LiteralExpr:
                case NoneExpr:
                    break;
            }
        }
    }
}
