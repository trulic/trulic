using Trulic.Compiler.Ast;
using Trulic.Compiler.Naming;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Lowering;

/// <summary>The C# method a function lowers to, which the analysis rules that guard its name and its
/// call form and the emitter that writes it both read.</summary>
internal static class FunctionSurface
{
    internal enum FunctionArgumentKind { Parameter, Capability }

    /// <summary>Whether the function lowers to an extension method on its first parameter: a host
    /// scalar cannot carry one, and an extern's wrapper never does. Without a spelling, the first
    /// parameter's type is spelled from its written form.</summary>
    public static bool EmitsAsExtensionMethod(
        FunctionDecl decl, EmitContext? context = null, Func<TypeRef, string>? spellType = null) =>
        decl.Kind != FunctionKind.Extern
        && decl.Params.Count > 0
        && !HostTypeMapping.IsHostScalarType(
            spellType?.Invoke(decl.Params[0].Type) ?? HostTypeMapping.SpellType(decl.Params[0].Type, context));

    /// <summary>Whether the function lowers to an extension method on its first parameter: a host
    /// scalar cannot carry one, and an extern's wrapper never does. Without a spelling, the first
    /// parameter's type is spelled from its written form.</summary>
    internal static bool EmitsAsExtensionMethod(
        FunctionDeclarationSyntax decl, EmitContext? context = null, Func<TypeReferenceSyntax, string>? spellType = null) =>
        decl.FunctionKind != FunctionKind.Extern
        && decl.Params.Count > 0
        && decl.Params[0].Type is { } firstType
        && !HostTypeMapping.IsHostScalarType(
            spellType?.Invoke(firstType) ?? HostTypeMapping.SpellType(Analysis.TypeName.Of(firstType), context));

    /// <summary>Whether the function lowers to an extension method on its first parameter, its type spelled by
    /// <paramref name="spellType"/>.</summary>
    internal static bool EmitsAsExtensionMethod(Hir.BoundFunctionDecl decl, Func<Hir.BoundTypeRef, string> spellType) =>
        decl.Kind != FunctionKind.Extern
        && decl.Parameters.Length > 0
        && !HostTypeMapping.IsHostScalarType(spellType(decl.Parameters[0].Type));

    /// <summary>Whether the function lowers to an extension method on its first parameter: a host
    /// scalar cannot carry one, and an extern's wrapper never does. The first parameter's type is
    /// spelled from its written form.</summary>
    internal static bool EmitsAsExtensionMethod(Hir.BoundFunctionDecl decl, EmitContext? context = null) =>
        EmitsAsExtensionMethod(decl, type => HostTypeMapping.SpellType(type, context));

    internal static IEnumerable<(FunctionArgumentKind Kind, int Index)> FunctionArguments(Hir.BoundFunctionDecl decl)
    {
        for (var i = 0; i < decl.Parameters.Length; i++)
            yield return (FunctionArgumentKind.Parameter, i);
        if (decl.Kind == FunctionKind.Contextual)
            for (var i = 0; i < decl.Capabilities.Length; i++)
                yield return (FunctionArgumentKind.Capability, i);
    }

    internal static IEnumerable<(FunctionArgumentKind Kind, int Index)> FunctionArguments(FunctionDeclarationSyntax decl)
    {
        for (var i = 0; i < decl.Params.Count; i++)
            yield return (FunctionArgumentKind.Parameter, i);
        if (decl.FunctionKind == FunctionKind.Contextual)
            for (var i = 0; i < decl.Capabilities.Count; i++)
                yield return (FunctionArgumentKind.Capability, i);
    }

    internal static bool EmitsParameterlessMethod(Hir.BoundFunctionDecl decl) => !FunctionArguments(decl).Any();

    internal static bool EmitsParameterlessMethod(FunctionDeclarationSyntax decl) => !FunctionArguments(decl).Any();
}
