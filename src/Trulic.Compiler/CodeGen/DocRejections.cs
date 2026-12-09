using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.CodeGen;

internal static class DocRejections
{
    public static string Text(AstNode payload, Func<AstNode, string?>? errorOf = null)
    {
        var text = TrulicExpressionFormatter.Format(payload);
        return errorOf?.Invoke(payload) is { } error ? $"{text}: {error}" : text;
    }
}
