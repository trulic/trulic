using System;
using System.Linq;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Analysis.Binding;

internal static class ForallBindingTypes
{
    internal static WrittenType? BeforeTyping(ForallBindingSyntax binding, FunctionDeclarationSyntax function) =>
        BeforeTyping(binding, name => function.Params
            .FirstOrDefault(parameter => string.Equals(parameter.Name, name, StringComparison.Ordinal))?.Type is { } paramType
                ? WrittenType.Of(paramType)
                : null);

    internal static WrittenType? BeforeTyping(
        ForallBindingSyntax binding, Func<string, WrittenType?> inheritedType) =>
        binding.Type is { } written ? WrittenType.Of(written)
        : binding.Name is { } name ? inheritedType(name)
        : null;

    /// <summary>The type <paramref name="binding"/> ranges over: the type written for it, or the one its uses give
    /// it.</summary>
    internal static ScopeType? Resolved(ForallBindingSyntax binding, BoundFacts typed) =>
        binding.Type is { } written ? ScopeType.Of(written)
        : typed.TypeOf(binding) is { } used ? ScopeType.Of(used)
        : null;
}
