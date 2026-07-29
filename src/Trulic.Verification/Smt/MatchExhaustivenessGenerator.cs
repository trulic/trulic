using System.Collections.Generic;
using Microsoft.Z3;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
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
/// <para>Day-1 scope: integer / decimal subjects whose arms carry the
/// wildcard pattern <c>_</c> plus a guard over the subject's own name. The
/// disjunction of the per-arm guards is SAT-checked under negation; SAT
/// means an uncovered input exists. Subjects of other sorts (unions,
/// shapes, strings), and arms carrying any other pattern, are skipped or
/// refused — adding them is a follow-up that does not change the outcome
/// contract.</para>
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

            // Match sites come from the shared binder walk (the same traversal
            // that feeds decision-table VCs), so a match nested in ANY node kind
            // the walker covers — including an indexed with-assignment value the
            // old local collector missed — surfaces here. Scope/guards/lets are
            // unused by this day-1 generator (subject resolution stays
            // parameter-based below).
            foreach (var site in BoundSites.Collect(
                fn.Body, EmptyScope, analysis, System.Array.Empty<PathGuard>(),
                static n => n is MatchExpr))
            {
                CollectMatch(module, sourceFile, analysis, fn, (MatchExpr)site.Node, subjects);
            }
        }
        return subjects;
    }

    private static readonly IReadOnlyDictionary<string, string> EmptyScope =
        new Dictionary<string, string>(0);

    private static void CollectMatch(
        ModuleDecl module,
        string sourceFile,
        ModuleAnalysis analysis,
        FunctionDecl fn,
        MatchExpr match,
        List<ModuleVcSubject> subjects)
    {
        // Day-1 subject resolution: the subject must be a bare identifier
        // naming a function parameter, whose declared type resolves through
        // the alias chain. This is a POSITIVE typing — the precondition the
        // closer below requires.
        var (subjectType, declaredTypeName) = ResolveSubjectType(match, fn, analysis);

        // Skip matches the structural pass already closes — the module-VC
        // claim's contract is to fire only on the remaining gap. The totality
        // question belongs to MatchArmSubsumption.ClosedByUnguardedArms, the
        // single owner of "what closes a match" (#601): asking it here is what
        // keeps this tier, the emitter's dead-arm drop, TRULIC2086 and
        // TRULIC2097 reasoning over one definition.
        //
        // Boolean-ness comes from the subject's declared type after the alias
        // chain, so `type Flag: Boolean` is recognised. `subjectVariants` is
        // DECLINED, not guessed: there is no sound positive source for a
        // union's EFFECTIVE variants in this tier. Reading `UnionDecl`/
        // `ErrorDecl` variants raw is precisely PR #598's round-3 defect — it
        // misses an extern fault's variants and the injected `InvalidState`
        // (which needs SymbolTable.TransitionRejectionUnions, not reachable
        // from ModuleAnalysis), so it UNDER-reports the domain and would
        // certify an open match as covered, suppressing the obligation. Nor is
        // the union inferred from the arm names: two modules differing only in
        // a type name present identical arm names over an identical set of
        // visible unions while one match is total and the other is not, so no
        // predicate over inferred candidates can separate them (#598 review).
        //
        // CONSERVATIVE DIRECTION — and it is the OPPOSITE of TRULIC2097's. For
        // an analyzer emitting a non-overridable error, declining means NOT
        // REPORTING, because an unsuppressable false positive is the worse
        // failure. For a VC GENERATOR the unsafe answer is "closed": that
        // suppresses the obligation and the check disappears silently, which
        // is exactly the hole #601 reports. So an unknown domain must read as
        // OPEN — the obligation is produced and the discharge answers it in
        // the four-state vocabulary (Verified / Failed / Refused / Unverified),
        // where "we cannot encode this" is Refused, an honest answer rather
        // than a silent pass. When the sort gate below widens to unions, the
        // effective variants must be supplied POSITIVELY (via
        // ExternContracts.GetEffectiveErrorVariants) — never raw.
        if (MatchArmSubsumption.ClosedByUnguardedArms(
                match,
                subjectVariants: null,
                subjectIsBoolean: subjectType is "Boolean"))
            return;

        // Day-1 sort gating: only integer / Decimal subjects (resolved
        // through the alias chain so refined types like `PositiveInt`
        // count). The explicit integer widths encode to the same SMT sort
        // as `Integer`, so they get the same exhaustiveness VC. Unions go
        // through the structural pass; widening to encoded unions is a follow-up.
        if (subjectType is null) return;
        if (subjectType is not ("Integer" or "Int32" or "Int64" or "Decimal")) return;

        // Skip matches with no guards — they cannot be the under-guards case.
        var anyGuard = false;
        foreach (var arm in match.Arms)
        {
            if (arm.Guard is not null) { anyGuard = true; break; }
        }
        if (!anyGuard) return;

        // A non-null subjectType is only produced for the day-1 subject shape,
        // so the subject is a bare identifier naming a parameter — the name the
        // arms' guards read it by.
        var subjectName = ((IdentifierExpr)match.Subject).Name;

        subjects.Add(new ModuleVcSubject(
            EntryName: $"vc.match.{fn.Name}.{match.Location.Line}_{match.Location.Column}",
            SourceFile: sourceFile,
            Line: match.Location.Line,
            Column: match.Location.Column,
            TargetFunction: $"{module.Name}.{fn.Name}",
            Claim: ModuleVcClaim.MatchExhaustivenessUnderGuards,
            Tier: VcTier.Fast,
            Discharge: (s, ctx) => DischargeMatch(
                s, analysis, fn, match, subjectName, subjectType, declaredTypeName, ctx.Diagnostics)));
    }

    private static VerificationResult DischargeMatch(
        ModuleVcSubject subject,
        ModuleAnalysis analysis,
        FunctionDecl fn,
        MatchExpr match,
        string subjectName,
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
            var encoder = new SmtExprEncoder(
                ctx, fallback: null, analysis.MemberBaseTypeName, new DeclaredEqualityModel(analysis));

            // The subject is in scope under its own name for every arm's
            // guard. Trulic has no identifier BINDING pattern — the non-variant
            // arm grammar is `_`, comparison predicates and literals (language
            // reference §4.7.6) — so a guard reads the subject by the name the
            // enclosing declaration gave it, not by an arm-local alias (#601).
            var env = new Dictionary<string, Expr> { [subjectName] = subjectConst };

            var disjuncts = new List<BoolExpr>();
            foreach (var arm in match.Arms)
            {
                // Day-1 restriction: the only pattern this tier encodes is the
                // wildcard `_`, which matches every value so the arm's guard
                // alone decides. Every other form — a bare identifier (a union
                // VARIANT pattern), a literal, a comparison predicate, a
                // constructor pattern — needs its pattern-match predicate
                // encoded into coverage before the disjunction is sound;
                // refusing keeps the four-state contract honest until that
                // lands. The wildcard test is ExpressionTypes.IsWildcard, the
                // compiler's one definition of `_`.
                if (!ExpressionTypes.IsWildcard(arm.Pattern))
                {
                    throw new EncoderUnknownException(
                        $"match arm pattern `{arm.Pattern.GetType().Name}` is not encoded by the module-VC tier");
                }
                // An unguarded `_` fires over the subject's full domain, so the
                // remaining arms are unreachable and coverage is trivially
                // satisfied. CollectMatch's closer already suppresses this
                // shape, so the branch is belt-and-braces: the discharge stays
                // a sound function of the match on its own, and the two answers
                // can never disagree about coverage if the gate is ever moved.
                if (arm.Guard is null)
                {
                    disjuncts.Add(ctx.MkTrue());
                    break;
                }
                disjuncts.Add(encoder.EncodeBool(arm.Guard, env));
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
                Reason: ModuleVcGenerator.RefusalReasonFor(ex),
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
}
