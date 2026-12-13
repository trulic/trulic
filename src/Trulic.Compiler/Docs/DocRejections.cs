using Trulic.Compiler.Hir;

namespace Trulic.Compiler.Docs;

internal static class DocRejections
{
    public static string Text(BoundExpr payload, Func<BoundExpr, string?>? errorOf = null) =>
        errorOf?.Invoke(payload) is { } error ? $"{payload.Spelling}: {error}" : payload.Spelling;
}
