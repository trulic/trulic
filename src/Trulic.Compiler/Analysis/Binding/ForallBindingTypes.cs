using System;
using System.Linq;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Hir;

namespace Trulic.Compiler.Analysis.Binding;

internal static class ForallBindingTypes
{
    internal static TypeRef? BeforeTyping(ForallBinding binding, FunctionDecl function) =>
        BeforeTyping(binding, name => function.Params
            .FirstOrDefault(parameter => string.Equals(parameter.Name, name, StringComparison.Ordinal))?.Type);

    internal static TypeRef? BeforeTyping(
        ForallBinding binding, Func<string, TypeRef?> inheritedType) =>
        binding.Type ?? inheritedType(binding.Name);

    internal static TypeRef? Resolved(ForallBinding binding, BoundFacts typed) =>
        binding.Type ?? typed.TypeOf(binding)?.Type;
}
