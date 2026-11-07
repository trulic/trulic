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
/// <para>Scope: a subject the tier can give a domain — an integer or
/// <c>Decimal</c>, or a UNION the binder types — whose arms carry patterns
/// the shared encoder states: the wildcard <c>_</c>, a literal, and a
/// variant with or without payload bindings. The disjunction of the per-arm
/// (pattern &#8743; guard) conditions is SAT-checked under negation; SAT means an
/// uncovered input exists. Subjects of other sorts (shapes, strings) are
/// skipped, and an arm carrying a pattern the encoder does not state — a
/// nested pattern, a payload sub-pattern — refuses with the form named.</para>
///
/// <para><b>What a Verified exhaustiveness promises over a union</b> (#898
/// condition 2). The domain asserted is the EFFECTIVE variant set
/// <see cref="ModuleAnalysis.EffectiveVariantsOf"/> answers, which carries an
/// extern's injected <c>Unexpected</c>. So <c>Verified</c> says the arms cover every
/// constructor that list holds, no more: a variant the binder cannot pin
/// answers null and the subject is skipped, and a variant ADDED to the union
/// later reddens the VC rather than being silently covered. The promise is
/// about the constructor set the encoder built, and that set comes from the
/// variant-domain owner rather than from the arms.</para>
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
    /// integer / decimal / union match no unguarded arm closes. Sites come from the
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
        foreach (var root in CodeRootEnumerator.Enumerate(module, analysis.BuiltOver))
        {
            // A decorating clause's copy on another arrow (#744, Q5) owes
            // what the clause as written owes, under its one name; a copy
            // that reads it at other types owes its own, named apart.
            if (root.Copy) continue;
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
        // lookup. That difference is load-bearing: a collection lambda
        // parameter takes the receiver's element type, while an unowned lambda
        // parameter stays untyped. Reading `fn.Params` here could instead reuse
        // a shadowed outer declaration and verify a match over the wrong domain.
        // No entry in scope means no positive typing, so the site is skipped.
        // Sort gating: an integer / Decimal subject (resolved through the
        // alias chain so refined types like `PositiveInt` count; the explicit
        // integer widths encode to the same SMT sort as `Integer`), or a UNION
        // the binder can pin.
        //
        // The union's domain comes from the EFFECTIVE variant list the
        // variant-domain owner answers with, never from a declaration's own
        // variant list: the effective list carries an extern's injected
        // `Unexpected`, and a short list would assert the subject
        // is not a variant the type has — which certifies an open match as
        // covered and suppresses the obligation. A union the binder cannot pin
        // answers null, and a subject with no domain is skipped rather than
        // guessed at.
        if (MatchArmSubsumption.GuardCoverSubjectOf(match, site, analysis) is not { } modeled) return;
        var declaredTypeName = modeled.DeclaredTypeName;
        var subjectType = modeled.TypeName;
        var subjectVariants = modeled.Variants;

        // Skip matches the structural pass already closes — the module-VC
        // claim's contract is to fire only on the remaining gap. The totality
        // question belongs to MatchArmSubsumption.ClosedByUnguardedArms, the
        // single owner of "what closes a match" (#601): asking it here is what
        // keeps this tier, the emitter's dead-arm drop, TRULIC2086 and
        // TRULIC2097 reasoning over one definition.
        //
        // The union closer is supplied where the subject HAS one: a full
        // unguarded variant cover closes the match syntactically, and this tier
        // fires only on what is left. Over an integer or Decimal the variant
        // list is null and an unguarded `_` is the only closer — the third row
        // of TRULIC2097's coverage table. Boolean is still supplied as
        // inapplicable, and that stays a POSITIVE answer: the sort gate admits
        // no Boolean subject, so no `true`/`false` pair exists.
        //
        // The names come from the effective list, for the reason the gate
        // above states: a short list would report a match closed that is not.
        if (MatchArmSubsumption.ClosedByUnguardedArms(
                match,
                subjectVariants?.Select(v => v.Name).ToList(),
                subjectIsBoolean: false))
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
        // yet reports an uncovered input.
        //
        // Three sources, and the third is the reason the first two are not a
        // complete list on their own:
        //
        //   * PATH GUARDS — enclosing if/match/table narrowing, an early exit,
        //     plus the entry preconditions CodeRootEnumerator attaches to the
        //     root (a function body runs only under its `check` clauses) —
        //     each one that reads the subject or a guard name. One over other
        //     names only constrains no value this claim reads (#751).
        //   * A LET-BOUND SUBJECT — its defining equality lives in site.Lets;
        //     without it the constant is free.
        //   * ANY OTHER MENTION OF THE SUBJECT IN THIS ROOT. `site.Guards`
        //     records the narrowing the binder can attribute to an enclosing
        //     if/match/table, and since #751 an early-exit guard clause
        //     (`if (n <= 5) { return xs; }` narrows what follows to `n > 5`, as
        //     an explicit `else` does). Other flow-sensitive narrowing is not
        //     recorded, and reading "no recorded guard" as "no narrowing" made
        //     the tier's verdict depend on which form the author wrote, which
        //     is how the guard clause was first missed. So the question asked is not "did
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
        var unmodelledContext = MatchArmSubsumption.GuardCoverContextDecline(
            match, modeled, site, root.ContextName);

        // The other names a guard reads, each a free value of its declared
        // type. Leaving one unconstrained beyond what its type implies widens
        // the search, so it can only report a gap, never hide one (#605).
        var otherNames = MatchArmSubsumption.GuardCoverOtherNames(match, modeled, site)
            .Select(name => (Name: name, DeclaredTypeName: site.Scope[name]))
            .ToList();

        subjects.Add(new ModuleVcSubject(
            EntryName: $"vc.match.{root.EntryScope ?? root.ContextName}.{match.Location.Line}_{match.Location.Column}",
            SourceFile: sourceFile,
            Line: match.Location.Line,
            Column: match.Location.Column,
            TargetFunction: root.TargetFqn,
            Claim: ModuleVcClaim.MatchExhaustivenessUnderGuards,
            Tier: VcTier.Fast,
            Discharge: (s, ctx) => DischargeMatch(
                s, analysis, root.ContextName, match, modeled.Name, subjectType,
                declaredTypeName, subjectVariants, otherNames, unmodelledContext, ctx.Diagnostics)));
    }

    private static VerificationResult DischargeMatch(
        ModuleVcSubject subject,
        ModuleAnalysis analysis,
        string contextName,
        MatchExpr match,
        string subjectName,
        string subjectType,
        string declaredTypeName,
        IReadOnlyList<EffectiveVariant>? subjectVariants,
        IReadOnlyList<(string Name, string DeclaredTypeName)> otherNames,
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

            using var ctx = new Context(new Dictionary<string, string> { ["model"] = "true" });
            var sort = SmtTypeMapping.SortFor(ctx, subjectType);
            var subjectConst = ctx.MkConst("__match_subject", sort);
            // The proof tier's inliner: an arm guard may call a same-module
            // function, and a guard this tier cannot state refuses the whole
            // coverage question (#897).
            var encoder = SmtEncoder.ForModuleVc(ctx, analysis);

            // The subject is in scope under its own name for every arm's
            // guard (#601). A name an arm binds at the top is the subject too
            // (#1241, D16); the arm's own pattern predicate binds it.
            encoder.NoteInput(subjectConst, subjectType);
            var env = new Dictionary<string, Expr> { [subjectName] = subjectConst };
            var otherConsts = new List<(Expr Const, string DeclaredTypeName)>();
            foreach (var (name, otherDeclared) in otherNames)
            {
                var otherConst = ctx.MkConst(
                    $"__guard_{name}", SmtTypeMapping.SortFor(ctx, analysis.BaseTypeName(otherDeclared)));
                encoder.NoteInput(otherConst, analysis.BaseTypeName(otherDeclared));
                env[name] = otherConst;
                otherConsts.Add((otherConst, otherDeclared));
            }

            // One owner for "what does an arm cover". The shared encoder's
            // `PatternPredicate` answers it for the value-producing tier too,
            // so an arm cannot be exhaustive here and select a different branch
            // there. A pattern the encoder does not state — a nested pattern,
            // a payload sub-pattern — throws with the form named, and the
            // whole coverage question Refuses rather than dropping a condition
            // and reporting a gap the program does not have.
            //
            // The union the SUBJECT's type names is what the domain is asserted
            // over, not the union the arms happen to mention, which is what
            // makes a Verified row a promise about the effective constructor
            // set (#898 condition 2).
            var coverage = encoder.ArmCoverage(
                match, subjectConst, env,
                subjectVariants is null ? null : subjectType,
                subjectVariants);

            using var solver = SolverBounds.NewSolver(ctx);
            // #458(b) — a refined-alias subject only ranges over the values
            // its inherited `check` clauses admit. Assert them alongside the
            // negated coverage so an "uncovered input" the type excludes
            // (e.g. n = 0 for `PositiveInt`) is not reported as a gap.
            // Every value a guard reads ranges over what its type admits: the
            // inherited `check` clauses, and the width or magnitude a run can
            // hold, so a guard only a value past the `Integer` range fails is not a gap.
            var legalInputs = new List<BoolExpr>();
            foreach (var (term, typeName) in otherConsts.Prepend((subjectConst, declaredTypeName)))
            {
                var valueEnv = new Dictionary<string, Expr> { ["value"] = term };
                foreach (var clause in analysis.CollectInheritedChecks(typeName))
                    legalInputs.Add(encoder.EncodeBool(clause.Condition, valueEnv));
                if (encoder.RepresentableRange(term, analysis.BaseTypeName(typeName)) is { } range)
                    legalInputs.Add(range);
            }
            // #500 — domain axioms recorded while encoding the guards (e.g.
            // `Length >= 0` for a heuristic-fallback size projection) restrict
            // the uncovered-input search to values that can exist.
            foreach (var axiom in encoder.DomainAxioms)
            {
                solver.Assert(axiom);
            }
            solver.Assert(legalInputs.ToArray());
            solver.Assert(ctx.MkNot(coverage));
            var recognisers = subjectVariants is null
                ? Array.Empty<Expr>()
                : subjectVariants.Select(variant =>
                    (Expr)ctx.MkApp(encoder.RecogniserFor(subjectConst, subjectType, variant.Name), subjectConst))
                    .ToArray();
            var status = encoder.CheckWitness(solver, legalInputs.Concat(encoder.DomainAxioms), [.. recognisers, .. env.Values]);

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
                    // Over a union the model picks a recogniser, so the row can
                    // say WHICH constructor is uncovered rather than only that
                    // one is. That name is what an author acts on: a count
                    // sends them to read every arm.
                    var uncovered = subjectVariants is not null
                        ? encoder.VariantInModel(solver.Model, subjectConst, subjectType, subjectVariants)
                        : null;
                    result = new VerificationResult(
                        EntryName: entryName,
                        SourceFile: sourceFile,
                        Line: subject.Line,
                        Column: subject.Column,
                        State: VerificationState.Failed,
                        Message: uncovered is null
                            ? $"match in `{contextName}` has uncovered input under guards (subject: {subjectType})"
                            // Named the way an AUTHOR spells a variant
                            // (`Side.Centre`), not the way the rewriter
                            // qualifies it internally: the row is read by
                            // someone about to edit the arms.
                            : $"match in `{contextName}` has uncovered input under guards: no arm covers "
                              + $"`{subjectType}.{uncovered}`",
                        TargetFunction: target,
                        Claim: ModuleVcClaim.MatchExhaustivenessUnderGuards,
                        Reason: VerificationFailureReason.MatchInputUncovered,
                        Witness: new WitnessModel(WitnessKind.Shape, Fields: env.ToDictionary(pair => pair.Key,
                            pair => new WitnessModel(WitnessKind.Primitive, PrimitiveValue: solver.Model.Eval(pair.Value)))),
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
        catch (EncoderUnknownException ex) when (ex is not EncoderResourceException)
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
            if (ex is EncoderResourceException) throw;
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
