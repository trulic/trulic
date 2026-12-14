using System.Collections.Generic;
using Trulic.Compiler.Syntax.Tree;

namespace Trulic.Compiler.Syntax.Views;

/// <summary>What a pattern view's syntax alone says: whether it is the wildcard or a binder, the case it
/// tests, and the names it binds.</summary>
public static class SyntaxPatternHelpers
{
    public static bool IsWildcard(SyntaxView? pattern) => Unwrap(pattern) is WildcardPatternSyntax or NameExpressionSyntax { Name: "_" };

    /// <summary>A name that starts lowercase names a value; a name that starts uppercase names a type or a case.</summary>
    public static bool IsValueName(string name) => name.Length > 0 && !char.IsUpper(name[0]);

    public static bool IsBinder(SyntaxView? pattern) => Unwrap(pattern) switch
    {
        NamePatternSyntax { Name: { } name and not "_" } => IsValueName(name),
        NameExpressionSyntax { Name: { } name and not "_" } => IsValueName(name),
        _ => false,
    };

    /// <summary>The case <c>Case name</c> tests, or the pattern itself.</summary>
    public static SyntaxView? CaseOf(SyntaxView? pattern) =>
        Unwrap(pattern) is BoundCasePatternSyntax binding ? binding.Case : Unwrap(pattern);

    /// <summary>The name token that a bare binder <c>name</c> or <c>_ name</c> binds the whole value to.</summary>
    public static SyntaxToken? TopBinderToken(SyntaxView? pattern) => Unwrap(pattern) switch
    {
        NamePatternSyntax { Name: { } name and not "_" } named when IsValueName(name) => named.NameToken,
        BoundCasePatternSyntax { Case: WildcardPatternSyntax } binding => binding.NameToken,
        _ => null,
    };

    /// <summary>Every name token the pattern binds, nested binders first, in written order.</summary>
    public static IEnumerable<SyntaxToken> BindingTokens(SyntaxView? pattern)
    {
        switch (Unwrap(pattern))
        {
            case NamePatternSyntax { NameToken: { } tok } when tok.Value != "_" && IsValueName(tok.Value):
                yield return tok;
                break;
            case NameExpressionSyntax { NameToken: { } tok } when tok.Value != "_" && IsValueName(tok.Value):
                yield return tok;
                break;
            case BoundCasePatternSyntax binding:
                foreach (var nested in BindingTokens(binding.Case))
                    yield return nested;
                if (binding.Arguments is { } args)
                    foreach (var arg in args)
                        foreach (var nested in BindingTokens(arg))
                            yield return nested;
                if (binding.Fields is { } fields)
                    foreach (var field in fields)
                        foreach (var nested in BindingTokens(field.Value))
                            yield return nested;
                if (binding.NameToken is { } boundTok)
                    yield return boundTok;
                break;
            case SomePatternSyntax some:
                foreach (var nested in BindingTokens(some.Value))
                    yield return nested;
                break;
            case SomeExpressionSyntax someExpr:
                foreach (var nested in BindingTokens(someExpr.Value))
                    yield return nested;
                break;
            case CasePayloadPatternSyntax call:
                foreach (var arg in call.Arguments)
                    foreach (var nested in BindingTokens(arg))
                        yield return nested;
                break;
            case CallExpressionSyntax callExpr:
                foreach (var arg in callExpr.Arguments)
                    foreach (var nested in BindingTokens(arg))
                        yield return nested;
                break;
            case RecordPatternSyntax record:
                foreach (var field in record.Fields)
                    foreach (var nested in BindingTokens(field.Value))
                        yield return nested;
                break;
            case ConstructExpressionSyntax construct:
                foreach (var field in construct.Assignments)
                    foreach (var nested in BindingTokens(field.Value))
                        yield return nested;
                break;
        }
    }

    public static IEnumerable<string> BoundNames(SyntaxView? pattern)
    {
        foreach (var token in BindingTokens(pattern))
            yield return token.Value;
    }

    private static SyntaxView? Unwrap(SyntaxView? pattern)
    {
        while (true)
        {
            if (pattern is ParenthesizedPatternSyntax parenPat)
                pattern = parenPat.Pattern;
            else if (pattern is ParenthesizedExpressionSyntax parenExpr)
                pattern = parenExpr.Expression;
            else
                return pattern;
        }
    }
}
