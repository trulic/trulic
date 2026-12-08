using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.CodeGen;

internal static class DocRejections
{
    [ThreadStatic] private static Func<AstNode, string?>? _errorOf;

    public static IDisposable Use(Func<AstNode, string?> errorOf)
    {
        var previous = _errorOf;
        _errorOf = errorOf;
        return new Scope(previous);
    }

    public static string Text(AstNode payload)
    {
        var text = TrulicExpressionFormatter.Format(payload);
        return _errorOf?.Invoke(payload) is { } error ? $"{text}: {error}" : text;
    }

    private sealed class Scope(Func<AstNode, string?>? previous) : IDisposable
    {
        public void Dispose() => _errorOf = previous;
    }
}
