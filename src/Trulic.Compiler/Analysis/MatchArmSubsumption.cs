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
/// </summary>
internal static class MatchArmSubsumption
{
    /// <summary>
    /// The arms actually emitted, dropping statically-unreachable ones: an arm
    /// after an unguarded wildcard, or an arm whose variant an earlier
    /// <b>unguarded total</b> arm of the same variant already matches in full.
    /// These are exactly the arms flagged dead by TRULIC2049 (wildcard-shadowed)
    /// and TRULIC2086 (variant-duplicate). Original arm indices are preserved so
    /// branch-outcome ids stay stable. Literal collisions are never dropped here
    /// — they are refused up front (TRULIC2087, fail-closed).
    /// </summary>
    public static List<(MatchArm Arm, int Index)> LiveArms(MatchExpr match)
    {
        var live = new List<(MatchArm Arm, int Index)>();
        var sawUnguardedWildcard = false;
        var coveredVariants = new HashSet<string>(System.StringComparer.Ordinal);
        for (int i = 0; i < match.Arms.Count; i++)
        {
            var arm = match.Arms[i];
            if (sawUnguardedWildcard)
                continue;

            var isWildcard = ExpressionTypes.IsWildcard(arm.Pattern);
            var variant = VariantName(arm.Pattern);
            if (variant is not null && coveredVariants.Contains(variant))
                continue;

            live.Add((arm, i));

            if (arm.Guard is null)
            {
                if (isWildcard)
                    sawUnguardedWildcard = true;
                // Only an unguarded *total* variant pattern subsumes later arms;
                // a partial destructuring (`Rect { Width: 1 }`) matches only its
                // subset, so a later arm on the same variant stays reachable.
                else if (variant is not null && IsTotalVariantPattern(arm.Pattern))
                    coveredVariants.Add(variant);
            }
        }
        return live;
    }

    /// <summary>
    /// The reachable prefix of a match: every arm up to and <b>including</b> the
    /// first unguarded wildcard (which catches all remaining values). Arms after
    /// it are statically dead — already reported by TRULIC2049 and dropped by
    /// <see cref="LiveArms"/> — so redundancy (TRULIC2086) and literal-collision
    /// (TRULIC2087) diagnostics scan only this prefix and never double-diagnose an
    /// already-unreachable arm (nor escalate a warning-only dead arm into a
    /// fail-closed error). Indices are the arms' positions in the full match.
    /// </summary>
    public static IEnumerable<(MatchArm Arm, int Index)> ReachablePrefix(MatchExpr match)
    {
        for (int i = 0; i < match.Arms.Count; i++)
        {
            var arm = match.Arms[i];
            yield return (arm, i);
            if (arm.Guard is null && ExpressionTypes.IsWildcard(arm.Pattern))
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
        var wantVariants = subjectVariants is { Count: > 0 };
        HashSet<string>? covered = null;
        var sawTrue = false;
        var sawFalse = false;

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

        return subjectIsBoolean && sawTrue && sawFalse;
    }
}
