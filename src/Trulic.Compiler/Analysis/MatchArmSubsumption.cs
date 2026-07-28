using System.Collections.Generic;
using System.Linq;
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

            var isWildcard = arm.Pattern is IdentifierExpr { Name: "_" };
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
            if (arm.Guard is null && arm.Pattern is IdentifierExpr { Name: "_" })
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
    /// <b>total</b> arm for every variant of some union the subject may be
    /// (<paramref name="candidateVariantSets"/>); and both Boolean literals when
    /// the subject may be Boolean (<paramref name="subjectIsBoolean"/>).
    /// </para>
    /// <para>
    /// Both subject parameters express what the caller COULD DETERMINE, not what
    /// is true, and both fail OPEN on ignorance — the single rule this owner
    /// enforces. <paramref name="candidateVariantSets"/> holds every union the
    /// subject might be: exactly one when it was pinned, several when the arm
    /// names are consistent with more than one union (two unions sharing variant
    /// names is ordinary domain modelling, and the #470 ambiguity guard refuses
    /// to pick), none when the subject is not a union. Covering ANY candidate
    /// closes the match, because a gap must hold under every consistent reading
    /// to be a gap at all. Likewise <paramref name="subjectIsBoolean"/> is
    /// tri-state and <c>null</c> ("cannot tell") credits the Boolean pair.
    /// </para>
    /// <para>
    /// Failing open is what keeps a hard, NON-OVERRIDABLE error honest: refusing
    /// an exhaustive match the author cannot even suppress is strictly worse than
    /// missing one. It is also narrow — it only ever applies to a match whose
    /// unguarded arms ALREADY form a total cover of some domain the subject could
    /// have. A positively-known domain still decides normally, so `true`/`false`
    /// arms over an Integer are not blessed, and a pinned union missing a variant
    /// still fires.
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
        IReadOnlyCollection<IReadOnlyCollection<string>> candidateVariantSets,
        bool? subjectIsBoolean)
    {
        var unguarded = match.Arms.Where(a => a.Guard is null).ToList();

        // An unguarded `_` matches every value, so nothing else need be known.
        if (unguarded.Any(a => a.Pattern is IdentifierExpr { Name: "_" }))
            return true;

        if (candidateVariantSets.Count > 0)
        {
            var covered = new HashSet<string>(System.StringComparer.Ordinal);
            foreach (var arm in unguarded)
            {
                var variant = VariantName(arm.Pattern);
                if (variant is not null && IsTotalVariantPattern(arm.Pattern))
                    covered.Add(variant);
            }
            // ANY candidate fully covered closes it: a gap the subject might not
            // have is not a gap we can charge a hard error for.
            if (candidateVariantSets.Any(set => set.Count > 0 && set.All(covered.Contains)))
                return true;
        }

        // `true` (known Boolean) and null (untypeable) both credit the pair;
        // only a positively-known non-Boolean subject declines it.
        if (subjectIsBoolean != false)
        {
            var sawTrue = false;
            var sawFalse = false;
            foreach (var arm in unguarded)
            {
                if (arm.Pattern is not LiteralExpr { Kind: LiteralKind.Boolean } lit)
                    continue;
                if (string.Equals(lit.RawValue, "true", System.StringComparison.Ordinal))
                    sawTrue = true;
                else if (string.Equals(lit.RawValue, "false", System.StringComparison.Ordinal))
                    sawFalse = true;
            }
            if (sawTrue && sawFalse)
                return true;
        }

        return false;
    }
}
