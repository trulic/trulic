using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// The single source of truth for when one <c>match</c> arm subsumes another by
/// union variant (#377). Shared by <see cref="TransitionAnalyzer"/>'s
/// redundant-arm warning (TRULIC2086), <c>ExpressionEmitter</c>'s dead-arm drop,
/// and the verification-obligation counters (<see cref="ComplexityAnalyzer"/> /
/// <see cref="BranchSites"/>) so all four reason over exactly the arms codegen
/// executes — an arm the emitter drops must be one the analyzer flags and one the
/// obligation count excludes, so codegen never silently deletes a live arm and
/// the trace-coverage requirement never exceeds what the emitted code can produce.
/// <para>
/// It answers three related but distinct questions, and keeping them apart is
/// the point: <see cref="ClosingArmIndex"/> — where do the arms stop being
/// reachable; <see cref="ClosedByUnguardedArms"/> — is the TRULIC match total;
/// and <see cref="ExhaustsEmittedSwitch"/> — is the emitted C# switch total. The
/// last two genuinely differ, because a full variant cover closes a Trulic match
/// but not a C# one (#602).
/// </para>
/// </summary>
internal static class MatchArmSubsumption
{
    /// <summary>
    /// The arms actually emitted, dropping statically-unreachable ones: an arm
    /// past the point the match CLOSES (<see cref="ClosingArmIndex"/>), or an
    /// arm whose variant an earlier <b>unguarded total</b> arm of the same
    /// variant already matches in full. These are exactly the arms flagged dead
    /// by TRULIC2049 (past the closer) and TRULIC2086 (variant-duplicate).
    /// Original arm indices are preserved so branch-outcome ids stay stable.
    /// Literal collisions are never dropped here — they are refused up front
    /// (TRULIC2087, fail-closed). That stays true across the Boolean closer:
    /// TRULIC2087 admits String and Decimal literals only, so a Boolean
    /// subject's arms are outside its domain by construction, and
    /// <see cref="ReachablePrefix"/> no longer reads the emission closer at
    /// all — its boundary is the unguarded wildcard.
    /// </summary>
    public static List<(MatchArm Arm, int Index)> LiveArms(MatchExpr match) =>
        LiveArmsUnder(match, match.SubjectIsBoolean);

    /// <summary>
    /// The same arm set for a caller that has POSITIVELY typed the subject
    /// itself. The rewriter's annotation and the caller's resolution are two
    /// determinations of one fact, unioned here: neither ever asserts "not
    /// Boolean", so the union is sound whenever either answers. Without it the
    /// two entry points disagree about which arms exist for
    /// <c>match b { true  false  "a" }</c>.
    /// </summary>
    public static List<(MatchArm Arm, int Index)> LiveArms(MatchExpr match, bool subjectIsBoolean)
    {
        if (match is null) throw new System.ArgumentNullException(nameof(match));
        return LiveArmsUnder(match, subjectIsBoolean || match.SubjectIsBoolean);
    }

    /// <summary>Taken literally, with no union against the tree's annotation:
    /// <see cref="BooleanClosureUndetermined"/> asks this under both typings to
    /// compute their difference.</summary>
    private static List<(MatchArm Arm, int Index)> LiveArmsUnder(MatchExpr match, bool subjectIsBoolean)
    {
        var live = new List<(MatchArm Arm, int Index)>();
        var closingIndex = ClosingArmIndex(match, subjectIsBoolean);
        var coveredVariants = new HashSet<string>(System.StringComparer.Ordinal);
        for (int i = 0; i < match.Arms.Count; i++)
        {
            var arm = match.Arms[i];
            if (closingIndex >= 0 && i > closingIndex)
                continue;

            var variant = VariantName(arm.Pattern);
            if (variant is not null && coveredVariants.Contains(variant))
                continue;

            live.Add((arm, i));

            // Only an unguarded *total* variant pattern subsumes later arms;
            // a partial destructuring (`Rect { Width: 1 }`) matches only its
            // subset, so a later arm on the same variant stays reachable.
            if (arm.Guard is null && variant is not null && IsTotalVariantPattern(arm.Pattern))
                coveredVariants.Add(variant);
        }
        return live;
    }

    /// <summary>
    /// The index of the arm that CLOSES the match — after which no later arm can
    /// ever fire, whatever the values — or <c>-1</c> when nothing closes it.
    /// The single owner of the "everything after here is dead" boundary, shared
    /// by <see cref="LiveArms"/> (which drops those arms), by
    /// <see cref="ReachablePrefix"/> (which stops there, so the redundancy
    /// checks never double-diagnose an already-dead arm) and by
    /// <c>TransitionAnalyzer</c>'s TRULIC2049, which reports them — the emitter
    /// must never drop an arm the analyzer leaves unflagged.
    /// <para>
    /// Two closers, both decidable, and both a PREFIX property (the boundary is
    /// the arm at which the closer completes): an unguarded wildcard <c>_</c>,
    /// and the later of an unguarded <c>true</c> and an unguarded <c>false</c>
    /// arm. A full unguarded variant cover deliberately does NOT close the match
    /// here: it closes it in Trulic, but the emitted C# switch still needs its
    /// fallback (a type pattern does not match null), so treating it as a closer
    /// would drop arms the emitted switch keeps.
    /// </para>
    /// <para>
    /// The Boolean closer requires the subject to be POSITIVELY typed
    /// (<see cref="MatchExpr.SubjectIsBoolean"/>). Two unguarded literal arms
    /// do not close a match whose subject is not Boolean, and reading the arms
    /// alone therefore reports an arm dead that a user can plainly see is
    /// reachable — TRULIC2049 saying so out loud, in the editor, on a program
    /// whose real error is elsewhere (#602). "It fails to compile anyway" does
    /// not make the claim true; the test is whether the answer is determined.
    /// </para>
    /// <para>
    /// Consumers agree because they are all handed the same typed AST, not
    /// because the question was made type-free: <c>TraceCoverageChecker</c>
    /// rewrites the modules it is given before asking, so the emitter's arm set
    /// and the trace requirement come from one tree. That is what makes the type
    /// gate affordable here; asking it of a tree that has not been rewritten
    /// counts arms codegen drops.
    /// </para>
    /// </summary>
    public static int ClosingArmIndex(MatchExpr match) =>
        ClosingArmIndex(match, match.SubjectIsBoolean);

    private static int ClosingArmIndex(MatchExpr match, bool subjectIsBoolean)
    {
        var sawTrue = false;
        var sawFalse = false;
        for (var i = 0; i < match.Arms.Count; i++)
        {
            var arm = match.Arms[i];
            // A guard is an arbitrary runtime predicate: a guarded arm may fail
            // to fire, so it never closes anything.
            if (arm.Guard is not null)
                continue;

            if (ExpressionTypes.IsWildcard(arm.Pattern))
                return i;

            if (subjectIsBoolean && arm.Pattern is LiteralExpr { Kind: LiteralKind.Boolean } lit)
            {
                if (string.Equals(lit.RawValue, "true", System.StringComparison.Ordinal))
                    sawTrue = true;
                else if (string.Equals(lit.RawValue, "false", System.StringComparison.Ordinal))
                    sawFalse = true;
                if (sawTrue && sawFalse)
                    return i;
            }
        }
        return -1;
    }

    /// <summary>
    /// Whether this match's arm set turns on a Boolean typing the rewrite did
    /// NOT record — the one input to <see cref="LiveArms"/> that a partial
    /// module set can leave unanswered, and therefore the one thing that makes
    /// an arm-derived count (TCC, <c>RequiredDistinctTraces</c>) undetermined
    /// rather than merely conservative.
    /// <para>
    /// Determined by DIFFERENCE over the quantity the count actually consumes:
    /// <see cref="LiveArms"/> is computed under both typings and the two arm
    /// sets compared. The requirement is a pure function of that set — TCC
    /// reads its size and recurses into exactly its members' guards and bodies,
    /// and the table walk mirrors it — so equal sets mean an equal requirement,
    /// and this predicate is EXACT rather than a bound.
    /// </para>
    /// <para>
    /// The closing BOUNDARY is not that quantity. A terminal unguarded
    /// <c>true</c>/<c>false</c> pair moves the boundary (the pair's index
    /// versus <c>-1</c>) and moves no arm, because nothing sits past it to
    /// drop; comparing boundaries declines on a requirement that was never in
    /// doubt. A proxy for the thing is not the thing.
    /// </para>
    /// <para>
    /// <see cref="MatchExpr.SubjectIsBoolean"/> means "not determined" rather
    /// than "determined not Boolean", so a legal program reaching the
    /// difference is one whose subject type the caller's module set could not
    /// resolve.
    /// </para>
    /// </summary>
    public static bool BooleanClosureUndetermined(MatchExpr match)
    {
        if (match.SubjectIsBoolean) return false;

        var asBoolean = LiveArmsUnder(match, subjectIsBoolean: true);
        var asUntyped = LiveArmsUnder(match, subjectIsBoolean: false);
        if (asBoolean.Count != asUntyped.Count) return true;

        // Arm INDICES, not just the count: the count recurses into each live
        // arm's own guard and body, so two sets of equal size drawn from
        // different arms are different requirements.
        for (var i = 0; i < asBoolean.Count; i++)
        {
            if (asBoolean[i].Index != asUntyped[i].Index)
                return true;
        }

        return false;
    }

    /// <summary>
    /// Whether the C# <c>switch</c> the emitter builds from this match is
    /// already EXHAUSTIVE over its scrutinee, so appending the synthesised
    /// <c>_ =&gt; throw new InvalidOperationException("Non-exhaustive match")</c>
    /// arm would be an unreachable pattern Roslyn refuses (CS8510, #602).
    /// <para>
    /// Asks <see cref="ClosedByUnguardedArms"/> — the owner — with no variant
    /// domain, because a variant cover does not exhaust the emitted switch:
    /// the arms are type patterns over the union's backing records and <c>_</c>
    /// still catches null, so the fallback is reachable and load-bearing there.
    /// Boolean is the one domain both languages agree is exhausted.
    /// </para>
    /// </summary>
    public static bool ExhaustsEmittedSwitch(MatchExpr match) =>
        ClosedByUnguardedArms(match, subjectVariants: null, subjectIsBoolean: false);

    /// <summary>
    /// The reachable prefix of a match: every arm up to and <b>including</b> an
    /// unguarded WILDCARD. Arms after a catch-all are statically dead — already
    /// reported by TRULIC2049 and dropped by <see cref="LiveArms"/> — so
    /// redundancy (TRULIC2086) and literal-collision (TRULIC2087) diagnostics
    /// scan only this prefix and never double-diagnose an already-unreachable
    /// arm, nor escalate a warning-only dead arm into a fail-closed error.
    /// Indices are the arms' positions in the full match.
    /// <para>
    /// THE BOUNDARY IS THE WILDCARD, NOT <see cref="ClosingArmIndex"/>. The two
    /// answer different questions and only coincided until the Boolean domain
    /// became a closer: `ClosingArmIndex` governs EMISSION — which arms the C#
    /// switch can still reach — and `match flag { true => 1  false => 2  true
    /// => 3 }` is closed at arm 2 there. Reading that as a DIAGNOSTIC boundary
    /// silently stopped TRULIC2087's literal-collision scan before the
    /// duplicate `true`, degrading a fail-closed error to a TRULIC2049 warning
    /// on the very shape the error exists for (#638 review). A widening made
    /// for the emitter must not move a diagnostic's scope; the two boundaries
    /// are now separate by construction.
    /// </para>
    /// </summary>
    public static IEnumerable<(MatchArm Arm, int Index)> ReachablePrefix(MatchExpr match)
    {
        for (int i = 0; i < match.Arms.Count; i++)
        {
            yield return (match.Arms[i], i);
            if (match.Arms[i].Guard is null && ExpressionTypes.IsWildcard(match.Arms[i].Pattern))
                yield break;
        }
    }

    /// <summary>
    /// The union variant a match-arm pattern concerns (whether it matches the
    /// whole variant or only a subset), or null for wildcard, comparison, and
    /// literal patterns. Handles the rewritten AST the emitter sees (UfcsRewriter
    /// qualifies variant patterns to <c>Union.Variants.Variant</c>), so the last
    /// dotted segment is the variant name.
    /// </summary>
    public static string? VariantName(AstNode pattern) => pattern switch
    {
        IdentifierExpr id when id.Name != "_" => id.Name,
        QualifiedIdentifierExpr q when q.Parts.Count >= 1 => q.Parts[^1],
        CallExpr call => VariantName(call.Target),
        ConstructExpr ctor => ctor.Type.Name.Split('.')[^1],
        _ => null
    };

    /// <summary>
    /// Whether a pattern matches <b>every</b> value of its variant — a bare
    /// variant (<c>Active</c>, <c>Status.Active</c>) or a destructuring whose
    /// every present field binds a plain name / discard (<c>Rect(w, h)</c>,
    /// <c>Rect { Width: w, Height: _ }</c>). A field carrying a literal or
    /// relational sub-pattern makes the match partial, so it does not subsume.
    /// Only a total pattern on an <b>unguarded</b> arm covers the variant; the
    /// guard/unguarded distinction is the caller's to apply.
    /// </summary>
    public static bool IsTotalVariantPattern(AstNode pattern) => pattern switch
    {
        IdentifierExpr id => id.Name != "_",
        QualifiedIdentifierExpr => true,
        CallExpr call => call.Arguments.All(IsBindingSubPattern) && IsTotalVariantPattern(call.Target),
        ConstructExpr ctor => ctor.Assignments.All(a => a is FieldAssignment fa && IsBindingSubPattern(fa.Value)),
        _ => false
    };

    /// <summary>A field/argument sub-pattern that binds rather than constrains: a
    /// plain identifier or the <c>_</c> discard.</summary>
    private static bool IsBindingSubPattern(AstNode node) => node is IdentifierExpr;

    // -----------------------------------------------------------------------
    // Totality (#587)
    // -----------------------------------------------------------------------

    /// <summary>
    /// Whether the match's <b>unguarded</b> arms alone cover every value of the
    /// subject — the only way a match can be total. A guard is an arbitrary
    /// runtime predicate, so a guarded arm may fail to fire and can never be
    /// counted towards the cover; when nothing else closes the match, every guard
    /// being false leaves no arm to run and the emitted <c>switch</c> throws.
    /// <para>
    /// Three closers, all decidable: an unguarded wildcard <c>_</c>; an unguarded
    /// <b>total</b> arm for every variant of the subject's union
    /// (<paramref name="subjectVariants"/>, null when the subject is not a
    /// union); and both Boolean literals when the subject is Boolean
    /// (<paramref name="subjectIsBoolean"/>).
    /// </para>
    /// <para>
    /// PRECONDITION: the caller must have <b>positively typed</b> the subject.
    /// Both parameters describe a known domain, never a guess, and the answer is
    /// sound in both directions only under that precondition. A caller that
    /// cannot type the subject must SKIP the question rather than approximate it
    /// — see <c>TransitionAnalyzer.CheckGuardedArmTotality</c> for the proof that
    /// no approximation exists: two modules identical but for one type name can
    /// present identical arm names over an identical set of visible unions while
    /// one match is total and the other is not, so no predicate over inferred
    /// candidates can separate them (#598 review).
    /// </para>
    /// <para>
    /// This is the single owner of "what closes a match": TransitionAnalyzer's
    /// TRULIC2097 asks it, and it deliberately reuses
    /// <see cref="IsTotalVariantPattern"/> so a partial destructuring
    /// (<c>Rect { Width: 1 }</c>) never counts as covering its variant — the same
    /// predicate the emitter's dead-arm drop and TRULIC2086 already share.
    /// </para>
    /// </summary>
    public static bool ClosedByUnguardedArms(
        MatchExpr match,
        IReadOnlyCollection<string>? subjectVariants,
        bool subjectIsBoolean)
    {
        // ONE pass, and deliberately allocation-free on the path that matters.
        // TransitionAnalyzer asks this for EVERY match in the codebase — the
        // reordering that made the `_` closer authoritative put it on a compile
        // hot path — and almost always with no domain at all, where the answer
        // is decided by the wildcard alone. Materializing the unguarded arms
        // first allocated a list (and a closure) per match to serve three
        // separate scans (Copilot, PR #608). Indexed access, not `foreach`:
        // `Arms` is an IReadOnlyList, so an enumerator would box.

        // Two positive determinations of the same fact, unioned in ONE place so
        // no consumer has to pick between them: the caller's, resolved from the
        // symbol table (TRULIC2097), and the annotation the rewriter records
        // when it types the subject (#602). Neither ever asserts "not Boolean" —
        // `false` means "not determined" on both sides — so the union is sound
        // whenever either side answers, and no caller can see one and miss the
        // other.
        subjectIsBoolean |= match.SubjectIsBoolean;

        var wantVariants = subjectVariants is { Count: > 0 };
        HashSet<string>? covered = null;
        var sawTrue = false;
        var sawFalse = false;
        // The Option closer needs no subject typing, unlike the Boolean one:
        // `true`/`false` are ordinary literals that any subject may carry,
        // while a Some/None pattern can only stand over an Option. Seeing both
        // unguarded IS the evidence (#729).
        var sawTotalSome = false;
        var sawNone = false;

        for (var i = 0; i < match.Arms.Count; i++)
        {
            var arm = match.Arms[i];

            // A guard is an arbitrary runtime predicate, so a guarded arm may
            // fail to fire and can never be counted towards the cover.
            if (arm.Guard is not null)
                continue;

            // An unguarded `_` matches every value, whatever the subject's
            // domain — nothing later can change that, so answer here.
            if (ExpressionTypes.IsWildcard(arm.Pattern))
                return true;

            // The two domain-specific closers accumulate only when the caller
            // actually supplied that domain; they are independent because a
            // subject is never both a union and Boolean, and making them an
            // if/else would couple two unrelated answers.
            if (wantVariants)
            {
                var variant = VariantName(arm.Pattern);
                if (variant is not null && IsTotalVariantPattern(arm.Pattern))
                    (covered ??= new HashSet<string>(System.StringComparer.Ordinal)).Add(variant);
            }

            // Only a payload that matches EVERY payload covers `Some`. A
            // literal payload (`Some(0)`) leaves the rest of the domain open,
            // so the fallback arm stays load-bearing.
            if (arm.Pattern is SomeExpr some && some.Value is IdentifierExpr)
                sawTotalSome = true;
            else if (arm.Pattern is NoneExpr)
                sawNone = true;

            if (subjectIsBoolean && arm.Pattern is LiteralExpr { Kind: LiteralKind.Boolean } lit)
            {
                if (string.Equals(lit.RawValue, "true", System.StringComparison.Ordinal))
                    sawTrue = true;
                else if (string.Equals(lit.RawValue, "false", System.StringComparison.Ordinal))
                    sawFalse = true;
            }
        }

        // `covered` stays null when nothing was credited, which cannot cover a
        // non-empty variant set — the same answer the old empty-set scan gave.
        if (wantVariants && covered is not null && subjectVariants!.All(covered.Contains))
            return true;

        if (sawTotalSome && sawNone)
            return true;

        return subjectIsBoolean && sawTrue && sawFalse;
    }
}
