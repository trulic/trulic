using System.Linq;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// The single source of truth for when one <c>match</c> arm subsumes another by
/// union variant (#377). Shared by <see cref="TransitionAnalyzer"/>'s
/// redundant-arm warning (TRULIC2086) and <c>ExpressionEmitter</c>'s dead-arm
/// drop so the two can never disagree — an arm the emitter drops must be one the
/// analyzer flags, so codegen never silently deletes a live arm.
/// </summary>
internal static class MatchArmSubsumption
{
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
}
