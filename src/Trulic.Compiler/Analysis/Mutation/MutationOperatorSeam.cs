namespace Trulic.Compiler.Analysis.Mutation;

/// <summary>
/// The ONE seam between <see cref="MutationOp"/> and the AST's operator
/// strings. Every operator-string rewrite a mutation performs is produced
/// here — the generator never writes an operator string of its own — so the
/// dual spellings the AST carries (<c>and</c>/<c>&amp;&amp;</c>,
/// <c>or</c>/<c>||</c>, <c>not</c>/<c>!</c>) are normalized in exactly one
/// place and a swap preserves the family the author wrote.
/// </summary>
internal static class MutationOperatorSeam
{
    /// <summary>
    /// The operator string <paramref name="op"/> rewrites
    /// <paramref name="original"/> to, or null when the op does not rewrite
    /// that string. A decline returns NOTHING: an op handed an operator
    /// outside its domain (or an op that is not an operator-string edit at
    /// all) answers null, never the input — falling through with the original
    /// would silently generate an identity "variant" that no oracle can ever
    /// distinguish.
    /// </summary>
    public static string? Rewrite(MutationOp op, string original)
    {
        switch (op)
        {
            case MutationOp.RelationalSwap:
                switch (original)
                {
                    case "<": return "<=";
                    case "<=": return "<";
                    case ">": return ">=";
                    case ">=": return ">";
                    case "==": return "!=";
                    case "!=": return "==";
                    default: return null;
                }
            case MutationOp.ArithmeticSwap:
                switch (original)
                {
                    case "+": return "-";
                    case "-": return "+";
                    case "*": return "/";
                    case "/": return "*";
                    default: return null;
                }
            case MutationOp.BooleanConnectiveSwap:
                switch (original)
                {
                    case "&&": return "||";
                    case "||": return "&&";
                    case "and": return "or";
                    case "or": return "and";
                    default: return null;
                }
            case MutationOp.RoundingModeFlip:
                switch (original)
                {
                    case "Ceiling": return "Floor";
                    case "Floor": return "Ceiling";
                    case "HalfUp": return "HalfDown";
                    case "HalfDown": return "HalfUp";
                    // Banker's rounding's classic confusion partner is
                    // arithmetic rounding, not a mirror of its own tie rule.
                    case "HalfEven": return "HalfUp";
                    case "Truncate": return "Away";
                    case "Away": return "Truncate";
                    default: return null;
                }
            default:
                // NegationRemoval, RejectionKindSwap, TableCellFlip,
                // MatchArmResultStep, IntrinsicCallReplacement and
                // CollationCapabilityElision are node-shape edits, not
                // operator-string edits — they own no string mapping, so the
                // seam declines them.
                return null;
        }
    }

    /// <summary>Whether <paramref name="op"/> spells a boolean negation, in
    /// either of its dual spellings.</summary>
    public static bool IsNegation(string op) => op is "!" or "not";
}
