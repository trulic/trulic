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
/// where the arms are structurally acceptable but their GUARDS leave some
/// input uncovered. One universal VC per match not closed by an unguarded
/// arm, as <see cref="MatchArmSubsumption.ClosedByUnguardedArms"/> decides
/// (an unguarded <c>_</c>, a full unguarded variant cover, or both Boolean
/// literals). A guarded <c>_</c> does NOT close a match, which is why the
/// scope below is a wildcard arm carrying a guard rather than no wildcard
/// at all.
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
    /// integer/decimal match no unguarded arm closes. Sites come from the
    /// binder: <see cref="CodeRootEnumerator"/> supplies every code root a
    /// declaration lowers together with the scope and entry preconditions the
    /// EMITTED code enforces there, and <see cref="BoundSites"/> threads
    /// let-bindings, lambda parameters and path narrowing through it. The
    /// gating is Z3-free, so a site the gate rejects yields no subject at all
    /// (#311).
    /// </summary>
    public static IReadOnlyList<ModuleVcSubject> CollectSubjects(
        ModuleDecl module,
        string sourceFile,
        ModuleAnalysis analysis)
    {
        var subjects = new List<ModuleVcSubject>();
        foreach (var root in CodeRootEnumerator.Enumerate(module))
        {
            foreach (var site in BoundSites.Collect(root, analysis, static n => n is MatchExpr))
                CollectMatch(sourceFile, analysis, root, site, (MatchExpr)site.Node, subjects);
        }
        return subjects;
    }

    private static void CollectMatch(
        string sourceFile,
        ModuleAnalysis analysis,
        CodeRoot root,
        BoundSite site,
        MatchExpr match,
        List<ModuleVcSubject> subjects)
    {
        // Day-1 subject shape: a bare identifier. Its declared type comes from
        // the BINDER's scope at this site, never from a re-derived parameter
        // lookup. That difference is load-bearing, not stylistic: a lambda
        // parameter shadowing an outer name (`xs.filter(n => match n { … })`)
        // is a DIFFERENT value of a DIFFERENT type, and BoundSites deliberately
        // UN-TYPES a shadowing lambda parameter so a consumer declines instead
        // of reasoning over the outer type. Reading `fn.Params` here typed such
        // a subject `Integer` while the real subject was a `Decimal`, over
        // which the same guards are not total — a FALSE `Verified` on a match
        // that throws at run time (#601 review). No entry in scope means no
        // positive typing, so the site is skipped.
        if (match.Subject is not IdentifierExpr subjectId) return;
        if (!site.Scope.TryGetValue(subjectId.Name, out var declaredTypeName)) return;
        var subjectType = analysis.ResolveBaseTypeName(declaredTypeName);

        // Day-1 sort gating: only integer / Decimal subjects (resolved
        // through the alias chain so refined types like `PositiveInt`
        // count). The explicit integer widths encode to the same SMT sort
        // as `Integer`, so they get the same exhaustiveness VC. Unions go
        // through the structural pass; widening to encoded unions is a follow-up.
        if (subjectType is not ("Integer" or "Int32" or "Int64" or "Decimal")) return;

        // Skip matches the structural pass already closes — the module-VC
        // claim's contract is to fire only on the remaining gap. The totality
        // question belongs to MatchArmSubsumption.ClosedByUnguardedArms, the
        // single owner of "what closes a match" (#601): asking it here is what
        // keeps this tier, the emitter's dead-arm drop, TRULIC2086 and
        // TRULIC2097 reasoning over one definition.
        //
        // Both non-wildcard closers are supplied as inapplicable, and that is a
        // POSITIVE answer rather than a decline: the sort gate above has
        // already established that the subject is an integer or decimal, so it
        // is neither a union (no variant cover exists) nor Boolean (no
        // `true`/`false` pair exists). Over such an open domain an unguarded
        // `_` is the only closer — the third row of TRULIC2097's coverage
        // table. Widening the sort gate to unions or Boolean means supplying
        // the domain HERE, and the variants must come from the EFFECTIVE
        // variant helper (ExternContracts.GetEffectiveErrorVariants) — reading
        // `UnionDecl`/`ErrorDecl` variants raw misses extern faults and the
        // injected `InvalidState`, under-reports the domain, and would certify
        // an open match as covered, suppressing the obligation exactly as the
        // bug this replaced did (#598 round 3).
        if (MatchArmSubsumption.ClosedByUnguardedArms(
                match, subjectVariants: null, subjectIsBoolean: false))
            return;

        // Skip matches with no guards — they cannot be the under-guards case.
        var anyGuard = false;
        foreach (var arm in match.Arms)
        {
            if (arm.Guard is not null) { anyGuard = true; break; }
        }
        if (!anyGuard) return;

        // Context that NARROWS the subject's domain but that this tier does not
        // model. The VC asks "is there a value of the subject satisfying no
        // guard"; every antecedent left unasserted widens that search, so an
        // unmodelled narrowing yields a SPURIOUS `Failed` on a correct program
        // — `if (n > 5) { match n { _ when n > 3 => … } }` cannot fall through,
        // yet reports an uncovered input (#601 review).
        //
        // Three sources, and the third is the reason the first two are not a
        // complete list on their own:
        //
        //   * PATH GUARDS — enclosing if/match/table narrowing plus the entry
        //     preconditions CodeRootEnumerator attaches to the root (a function
        //     body runs only under its `check` clauses).
        //   * A LET-BOUND SUBJECT — its defining equality lives in site.Lets;
        //     without it the constant is free.
        //   * ANY OTHER MENTION OF THE SUBJECT IN THIS ROOT. `site.Guards` is
        //     LEXICAL: it records the narrowing the binder can attribute to an
        //     enclosing if/match/table. Narrowing that is FLOW-SENSITIVE is not
        //     recorded at all — after an early-exit guard clause
        //     (`if (n <= 5) { return xs; }`) everything below runs under
        //     `n > 5`, with no guard attached, while the identical program
        //     written with an explicit `else` has one. Reading "no recorded
        //     guard" as "no narrowing" made the tier's verdict depend on which
        //     of those two the author wrote. So the question asked is not "did
        //     the binder record a narrowing?" but "is there anything here that
        //     COULD have narrowed the subject, recorded or not?" — over-
        //     approximated as any reference to the subject's name elsewhere in
        //     the root. A match whose subject nothing else in the root mentions
        //     cannot have been narrowed by it, which is what keeps the family's
        //     live inputs (a lambda-nested match over an untouched parameter)
        //     answerable.
        //
        // All three REFUSE rather than being encoded. The tier that does encode
        // path guards is DecisionTableGenerator.CollectGuards, ~200 lines
        // carrying `self`-normalization, a relevance closure, refined-alias
        // const minting and first-match exclusion rules — all column-shaped and
        // not reusable here. A second, partial copy is the duplicate-definition
        // defect this very issue reports, and mis-asserting an antecedent is
        // the UNSOUND direction: a wrongly asserted guard suppresses a real
        // gap. Declining costs a true positive and states so in the row.
        //
        // This list is NOT claimed to be exhaustive. It is what has been
        // measured, and the third entry is deliberately a catch-all over the
        // shape of the question rather than an enumeration of narrowing forms,
        // because enumerating them is how the second revision missed the guard
        // clause.
        var unmodelledContext = site.Guards.Count > 0
            ? "the site is under a path guard this tier does not encode"
            : site.Lets.ContainsKey(subjectId.Name)
                ? $"the subject `{subjectId.Name}` is `let`-bound and its defining equality is not encoded"
                : FreeIdentifiers.ReferencesNameOutside(site.Root, match, subjectId.Name)
                    ? $"the subject `{subjectId.Name}` is referenced elsewhere in `{root.ContextName}`, "
                      + "so it may be narrowed by control flow this tier cannot see"
                    : null;

        subjects.Add(new ModuleVcSubject(
            EntryName: $"vc.match.{root.ContextName}.{match.Location.Line}_{match.Location.Column}",
            SourceFile: sourceFile,
            Line: match.Location.Line,
            Column: match.Location.Column,
            TargetFunction: root.TargetFqn,
            Claim: ModuleVcClaim.MatchExhaustivenessUnderGuards,
            Tier: VcTier.Fast,
            Discharge: (s, ctx) => DischargeMatch(
                s, analysis, root.ContextName, match, subjectId.Name, subjectType,
                declaredTypeName, unmodelledContext, ctx.Diagnostics)));
    }

    private static VerificationResult DischargeMatch(
        ModuleVcSubject subject,
        ModuleAnalysis analysis,
        string contextName,
        MatchExpr match,
        string subjectName,
        string subjectType,
        string declaredTypeName,
        string? unmodelledContext,
        List<Diagnostic> diagnostics)
    {
        var entryName = subject.EntryName;
        var sourceFile = subject.SourceFile;
        var target = subject.TargetFunction;
        VerificationResult? result = null;

        try
        {
            // Refuse before touching the solver when context this tier does not
            // model narrows the subject's domain — see CollectMatch. Answering
            // anyway would be a spurious `Failed` on a correct program.
            if (unmodelledContext is not null)
            {
                throw new EncoderUnknownException(
                    $"match exhaustiveness is not encoded here: {unmodelledContext}");
            }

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
            var valueEnv = new Dictionary<string, Expr> { ["value"] = subjectConst };
            foreach (var clause in analysis.CollectInheritedChecks(declaredTypeName))
            {
                solver.Assert(encoder.EncodeBool(clause.Condition, valueEnv));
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
                        Message: $"match in `{contextName}` has uncovered input under guards (subject: {subjectType})",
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

}
