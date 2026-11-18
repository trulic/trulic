using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.CodeGen;

/// <summary>
/// The text the generated docs show for a transition's rejection: its
/// spelling, and where the binder reads it as a value (D38, language
/// reference "Qualified names") the declared error it rejects with, as
/// <c>Kind.Bad: Fault</c>, so a page states the rejection its rows check.
/// The error comes from the module that writes the rejection
/// (<see cref="TransitionRejections.ValueErrorSpelling"/>).
/// </summary>
internal static class DocRejections
{
    [ThreadStatic] private static Func<AstNode, string?>? _errorOf;

    /// <summary>Renders each rejection with <paramref name="errorOf"/> until
    /// the scope is disposed.</summary>
    public static IDisposable Use(Func<AstNode, string?> errorOf)
    {
        var previous = _errorOf;
        _errorOf = errorOf;
        return new Scope(previous);
    }

    /// <summary>The spelling of <paramref name="payload"/>, followed by the
    /// error a value rejects with.</summary>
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
