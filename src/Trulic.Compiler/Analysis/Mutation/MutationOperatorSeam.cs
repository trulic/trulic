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
                // Every other op is a node-shape edit, not an operator-string
                // edit — it owns no string mapping, so the seam declines it.
                return null;
        }
    }

    /// <summary>
    /// The second rewrite of <paramref name="original"/> under
    /// <paramref name="op"/>, for an expression whose <see cref="Rewrite"/>
    /// changes its type: an <c>Integer</c> product has no <c>Integer</c>
    /// quotient, and its sum keeps the type (#1373). Null when there is none.
    /// </summary>
    public static string? TypeKeepingFallback(MutationOp op, string original) =>
        op == MutationOp.ArithmeticSwap && original == "*" ? "+" : null;

    /// <summary>Whether <paramref name="op"/> spells a boolean negation, in
    /// either of its dual spellings.</summary>
    public static bool IsNegation(string op) => op is "!" or "not";

    /// <summary>Whether <paramref name="op"/> spells an arithmetic negation.</summary>
    public static bool IsArithmeticNegation(string op) => op == "-";
}
