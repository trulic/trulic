using System.Collections.Generic;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Ast;

/// <summary>What a pattern's syntax alone says: whether it is the wildcard or a binder, the case it tests, and the
/// names it binds.</summary>
internal static class PatternSyntax
{
    public static bool IsWildcard(AstNode pattern) => pattern is IdentifierExpr { Name: "_" };

    /// <summary>A name that starts lowercase names a value; a name that starts uppercase names a type or a case.</summary>
    public static bool IsValueName(string name) => name.Length > 0 && !char.IsUpper(name[0]);

    public static bool IsBinder(AstNode pattern) =>
        pattern is IdentifierExpr { Name: not "_" } id && IsValueName(id.Name);

    /// <summary>The case <c>Case name</c> tests, or the pattern itself.</summary>
    public static AstNode CaseOf(AstNode pattern) => pattern is BindingPattern binding ? binding.Case : pattern;

    /// <summary>The name <c>_ name</c> binds the whole value to.</summary>
    public static IdentifierExpr? TopBinder(AstNode pattern) =>
        pattern is BindingPattern { Case: IdentifierExpr { Name: "_" } } binding ? binding.Name : null;

    /// <summary>Every name the pattern binds, nested binders first, in written order.</summary>
    public static IEnumerable<IdentifierExpr> BindingIdentifiers(AstNode pattern)
    {
        switch (pattern)
        {
            case IdentifierExpr top when IsBinder(top):
                yield return top;
                break;
            case BindingPattern binding:
                foreach (var nested in BindingIdentifiers(binding.Case))
                    yield return nested;
                yield return binding.Name;
                break;
            case SomeExpr some:
                // `Some(x)` parses to its own node, not a call over `Some`.
                foreach (var nested in BindingIdentifiers(some.Value))
                    yield return nested;
                break;
            case CallExpr call:
                foreach (var argument in call.Arguments)
                    foreach (var nested in BindingIdentifiers(argument))
                        yield return nested;
                break;
            case ConstructExpr construct:
                foreach (var assignment in construct.Assignments)
                    foreach (var nested in BindingIdentifiers(assignment.Value))
                        yield return nested;
                break;
        }
    }

    public static IEnumerable<string> BoundNames(AstNode pattern)
    {
        foreach (var binding in BindingIdentifiers(pattern))
            yield return binding.Name;
    }
}
