using Trulic.Runtime;

namespace Trulic.Compiler.Analysis.Mutation;

internal static class MutationOperatorSeam
{
    // The enum parser also accepts member names such as "Less". Only the spelling in source is an operator.
    private static Option<SwapToken> Parse(string original)
    {
        var token = SwapTokenBoundary.TryParse(original);
        return token.IsSome && SwapTokenBoundary.Format(token.Value) == original ? token : default;
    }

    public static MutationOp? ClassifyBinaryOperator(string original)
    {
        var token = Parse(original);
        if (token.IsNone) return null;
        var kind = MutationFunctions.BinaryKind(token.Value);
        return kind.IsSome ? kind.Value : null;
    }

    public static string? Rewrite(MutationOp op, string original)
    {
        var token = Parse(original);
        if (token.IsNone) return null;
        var replacement = MutationFunctions.Rewrite(op, token.Value);
        return replacement == token.Value ? null : SwapTokenBoundary.Format(replacement);
    }

    public static string? TypeKeepingFallback(MutationOp op, string original)
    {
        var token = Parse(original);
        if (token.IsNone) return null;
        var fallback = MutationFunctions.TypeKeepingFallback(op, token.Value);
        return fallback.IsSome ? SwapTokenBoundary.Format(fallback.Value) : null;
    }
}
