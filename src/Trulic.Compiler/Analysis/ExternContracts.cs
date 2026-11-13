using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis;

internal static class ExternContracts
{
    private static readonly TypeRef ExternFaultType = TypeRef.Simple("ExternFault");

    internal static TypeRef? GetEffectiveRejects(FunctionDecl func)
    {
        if (func.Kind != FunctionKind.Extern)
            return func.Rejects;

        if (TryGetExternResultErrorType(func, out var errorType))
            return errorType;

        return ExternFaultType;
    }

    /// <summary>
    /// Whether an extern WRITES <c>Result&lt;T, E&gt;</c> as its return, by
    /// source form — <c>Result&lt;T, ExternFault&gt;</c> included. The
    /// effective error (<see cref="GetEffectiveRejects"/>) cannot tell this
    /// apart from a bare return, which also rejects with <c>ExternFault</c>:
    /// checks are legal on the first and TRULIC2064 on the second.
    /// </summary>
    internal static bool WritesResult(FunctionDecl func) =>
        func.Kind == FunctionKind.Extern && TryGetExternResultTypeArgs(func, out _, out _);

    internal static bool ReturnsResult(FunctionDecl func) =>
        func.Rejects is not null || func.Kind == FunctionKind.Extern;

    internal static TypeRef GetSuccessType(FunctionDecl func)
    {
        if (TryGetExternResultTypeArgs(func, out var successType, out _))
            return successType;

        return func.ReturnType;
    }

    /// <summary>
    /// The error declaration, as (declaring module, name), that the
    /// <c>Result&lt;T, E&gt;</c> of the extern <paramref name="func"/> in
    /// <paramref name="externModule"/> names, resolved from that module as its
    /// own code resolves <c>E</c>: its own error of that name first, then an
    /// error of an import that the import reaches (its type list, when it has
    /// one), and a qualified <c>Q.E</c> through the import that
    /// <c>Q</c> names (<see cref="ImportBindings.QualifiersOf"/>). Null when
    /// <paramref name="func"/> is no extern with a <c>Result</c>, or when
    /// <c>E</c> names no error the module reaches. The extern injects
    /// <c>Unexpected</c> into that one declaration and into no other error
    /// that shares its name (#1014).
    /// </summary>
    internal static (string Module, string Name)? InjectedError(
        ModuleDecl externModule, FunctionDecl func, Func<string, ModuleDecl?> moduleByName)
    {
        if (externModule is null) throw new ArgumentNullException(nameof(externModule));
        if (func is null) throw new ArgumentNullException(nameof(func));
        if (moduleByName is null) throw new ArgumentNullException(nameof(moduleByName));
        if (func.Kind != FunctionKind.Extern || !TryGetExternResultTypeArgs(func, out _, out var errorType))
            return null;

        var spelling = errorType.Name;
        var split = spelling.LastIndexOf('.');
        var name = split < 0 ? spelling : spelling[(split + 1)..];
        var qualifier = split < 0 ? null : spelling[..split];
        static bool DeclaresError(ModuleDecl module, string name) =>
            module.Declarations.Any(d => d is ErrorDecl e && string.Equals(e.Name, name, StringComparison.Ordinal));

        if (qualifier is null && DeclaresError(externModule, name))
            return (externModule.Name, name);
        foreach (var import in externModule.Imports)
        {
            if (qualifier is null
                ? import.TypeList.Count > 0 && !import.TypeList.Contains(name, StringComparer.Ordinal)
                : !ImportBindings.QualifiersOf(import).Contains(qualifier, StringComparer.Ordinal))
                continue;
            if (moduleByName(import.ModulePath) is { } source && DeclaresError(source, name))
                return (source.Name, name);
        }
        return null;
    }

    /// <summary>
    /// Every error declaration some extern of <paramref name="modules"/>
    /// injects <c>Unexpected</c> into (<see cref="InjectedError"/>), with
    /// imports resolved within <paramref name="modules"/>.
    /// </summary>
    internal static HashSet<(string Module, string Name)> InjectedErrors(IEnumerable<ModuleDecl> modules)
    {
        if (modules is null) throw new ArgumentNullException(nameof(modules));
        var list = modules as IReadOnlyList<ModuleDecl> ?? modules.ToList();
        var byName = new Dictionary<string, ModuleDecl>(StringComparer.Ordinal);
        foreach (var module in list)
            if (!byName.ContainsKey(module.Name))
                byName[module.Name] = module;
        var injected = new HashSet<(string, string)>();
        foreach (var module in list)
            foreach (var func in module.Declarations.OfType<FunctionDecl>())
                if (InjectedError(module, func, n => byName.TryGetValue(n, out var found) ? found : null) is { } target)
                    injected.Add(target);
        return injected;
    }

    /// <summary>
    /// The variants of the error <paramref name="errorTypeName"/> declared in
    /// <paramref name="declaringModule"/>: its <paramref name="declaredVariants"/>,
    /// plus <c>Unexpected</c> when an extern injects it
    /// (<paramref name="injected"/>, from <see cref="InjectedErrors"/>).
    /// </summary>
    internal static IReadOnlyList<UnionVariant> GetEffectiveErrorVariants(
        string declaringModule,
        string errorTypeName,
        IReadOnlyList<UnionVariant> declaredVariants,
        HashSet<(string Module, string Name)> injected)
    {
        var variants = declaredVariants.ToList();
        if (HasUnexpectedVariant(declaringModule, errorTypeName, injected)
            && !variants.Any(v => string.Equals(v.Name, "Unexpected", StringComparison.Ordinal)))
            variants.Add(BuildUnexpectedVariant());
        return variants;
    }

    internal static HashSet<string> GetEffectiveErrorVariantNames(
        string declaringModule,
        string errorTypeName,
        IReadOnlyList<UnionVariant> declaredVariants,
        HashSet<(string Module, string Name)> injected) =>
        [.. GetEffectiveErrorVariants(declaringModule, errorTypeName, declaredVariants, injected).Select(v => v.Name)];

    /// <summary>Whether the error <paramref name="errorTypeName"/> of
    /// <paramref name="declaringModule"/> carries <c>Unexpected</c>: the
    /// built-in <c>ExternFault</c> always does.</summary>
    internal static bool HasUnexpectedVariant(
        string declaringModule, string errorTypeName, HashSet<(string Module, string Name)> injected)
    {
        if (injected is null) throw new ArgumentNullException(nameof(injected));
        return string.Equals(errorTypeName, ExternFaultType.Name, StringComparison.Ordinal)
            || injected.Contains((declaringModule, errorTypeName));
    }

    internal static bool TryGetExternResultErrorType(FunctionDecl func, out TypeRef errorType)
    {
        if (TryGetExternResultTypeArgs(func, out _, out errorType))
            return true;

        errorType = ExternFaultType;
        return false;
    }

    private static bool TryGetExternResultTypeArgs(FunctionDecl func, out TypeRef successType, out TypeRef errorType)
    {
        if (func.Kind == FunctionKind.Extern
            && func.ReturnType is { Name: "Result", TypeArgs: { Count: 2 } args })
        {
            successType = args[0];
            errorType = args[1];
            return true;
        }

        successType = func.ReturnType;
        errorType = ExternFaultType;
        return false;
    }

    private static UnionVariant BuildUnexpectedVariant() =>
        new(
            "Unexpected",
            [
                new FieldDecl("Extern", TypeRef.Simple("String"), [], null, null, new SourceLocation(0, 0)),
                new FieldDecl("ExceptionType", TypeRef.Simple("String"), [], null, null, new SourceLocation(0, 0)),
                new FieldDecl("Detail", TypeRef.Simple("String"), [], null, null, new SourceLocation(0, 0))
            ],
            null,
            new SourceLocation(0, 0));
}
