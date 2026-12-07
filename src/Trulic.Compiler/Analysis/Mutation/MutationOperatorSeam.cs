namespace Trulic.Compiler.Analysis.Mutation;

internal static class MutationOperatorSeam
{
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
                    case "HalfEven": return "HalfUp";
                    case "Truncate": return "Away";
                    case "Away": return "Truncate";
                    default: return null;
                }
            default:
                return null;
        }
    }

    public static string? TypeKeepingFallback(MutationOp op, string original) =>
        op == MutationOp.ArithmeticSwap && original == "*" ? "+" : null;

    public static bool IsNegation(string op) => op is "!" or "not";
}
