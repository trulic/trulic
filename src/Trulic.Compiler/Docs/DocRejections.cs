using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Docs;

internal static class DocRejections
{
    public static string Text(AstNode payload, Func<AstNode, string?>? errorOf = null)
    {
        var text = TrulicExpressionFormatter.Format(payload);
        return errorOf?.Invoke(payload) is { } error ? $"{text}: {error}" : text;
    }
}
