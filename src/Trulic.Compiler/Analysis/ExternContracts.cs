using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Analysis;

internal static class ExternContracts
{
    private static readonly WrittenType ExternFaultType = WrittenType.Simple("ExternFault");

    internal static WrittenType? GetEffectiveRejects(FunctionDeclarationSyntax func)
    {
        if (func.FunctionKind != FunctionKind.Extern)
            return func.Rejects is { } rejects ? WrittenType.Of(rejects) : null;

        if (TryGetExternResultErrorType(func, out var errorType))
            return errorType;

        return ExternFaultType;
    }

    internal static string? GetEffectiveRejectsName(FunctionDeclarationSyntax func)
    {
        if (func.FunctionKind != FunctionKind.Extern)
            return func.Rejects?.Name;

        if (TryGetExternResultTypeArgs(func, out _, out var errorType) && errorType?.Name is { } name)
            return name;

        return ExternFaultType.Head;
    }

    /// <summary>The name of the error type each function of <paramref name="modules"/> that rejects rejects with, by
    /// function name; the first function of a name wins.</summary>
    internal static Dictionary<string, string> RejectingFunctions(IEnumerable<ModuleSyntax> modules)
    {
        var rejecting = new Dictionary<string, string>();
        foreach (var module in modules)
            foreach (var function in module.Declarations.OfType<FunctionDeclarationSyntax>())
                if (function.Name is { } name
                    && GetEffectiveRejectsName(function) is { } rejects
                    && !rejecting.ContainsKey(name))
                    rejecting[name] = rejects;
        return rejecting;
    }

    /// <summary>The name of the error type each function of <paramref name="modules"/> that rejects rejects with, by
    /// function name; the first function of a name wins.</summary>
    internal static Dictionary<string, string> RejectingFunctions(IEnumerable<ModuleDecl> modules)
    {
        var rejecting = new Dictionary<string, string>();
        foreach (var module in modules)
        {
            if (VariantDomains.TryModuleSyntax(module) is not { } syntax)
                continue;
            foreach (var function in syntax.Declarations.OfType<FunctionDeclarationSyntax>())
                if (function.Name is { } name
                    && GetEffectiveRejectsName(function) is { } rejects
                    && !rejecting.ContainsKey(name))
                    rejecting[name] = rejects;
        }
        return rejecting;
    }

    internal static bool WritesResult(FunctionDeclarationSyntax func) =>
        func.FunctionKind == FunctionKind.Extern && TryGetExternResultTypeArgs(func, out _, out _);

    internal static bool ReturnsResult(FunctionDeclarationSyntax func) =>
        func.Rejects is not null || func.FunctionKind == FunctionKind.Extern;

    internal static WrittenType GetSuccessType(FunctionDeclarationSyntax func)
    {
        if (TryGetExternResultTypeArgs(func, out var successType, out _) && successType is not null)
            return WrittenType.Of(successType);

        return func.ReturnType is { } ret
            ? WrittenType.Of(ret)
            : WrittenType.Simple("", func.Location);
    }

    internal static (string Module, string Name)? InjectedError(
        ModuleDecl externModule, FunctionDeclarationSyntax func, Func<string, ModuleDecl?> moduleByName)
    {
        if (externModule is null) throw new ArgumentNullException(nameof(externModule));
        if (func is null) throw new ArgumentNullException(nameof(func));
        if (moduleByName is null) throw new ArgumentNullException(nameof(moduleByName));
        if (func.FunctionKind != FunctionKind.Extern
            || !TryGetExternResultTypeArgs(func, out _, out var errorType)
            || errorType?.Name is not { Length: > 0 } errorName)
            return null;

        return InjectedErrorForSpelling(externModule, errorName, moduleByName);
    }

    internal static (string Module, string Name)? InjectedError(
        ModuleDecl externModule, BoundFunctionDecl func, Func<string, ModuleDecl?> moduleByName)
    {
        if (externModule is null) throw new ArgumentNullException(nameof(externModule));
        if (func is null) throw new ArgumentNullException(nameof(func));
        if (moduleByName is null) throw new ArgumentNullException(nameof(moduleByName));
        if (func.Kind != FunctionKind.Extern
            || func.ReturnType is not { Head: "Result", Arity: 2 } returnType)
            return null;

        return InjectedErrorForSpelling(externModule, returnType.Arguments[1].Head, moduleByName);
    }

    private static (string Module, string Name)? InjectedErrorForSpelling(
        ModuleDecl externModule, string spelling, Func<string, ModuleDecl?> moduleByName)
    {
        var split = spelling.LastIndexOf('.');
        var name = split < 0 ? spelling : spelling.Substring(split + 1);
        var qualifier = split < 0 ? null : spelling.Substring(0, split);

        if (qualifier is null && DeclaresError(externModule, name))
            return (externModule.Name, name);
        if (VariantDomains.TryModuleSyntax(externModule) is not { } externSyntax)
            return null;
        foreach (var import in externSyntax.Imports)
        {
            if (import.ModulePath is not { } path)
                continue;
            if (qualifier is null
                ? import.TypeList.Count > 0 && !import.TypeList.Contains(name, StringComparer.Ordinal)
                : !ImportBindings.QualifiersOf(import).Contains(qualifier, StringComparer.Ordinal))
                continue;
            if (moduleByName(path) is { } source && DeclaresError(source, name))
                return (source.Name, name);
        }
        return null;
    }

    private static (string Module, string Name)? InjectedErrorForSpelling(
        ModuleSyntax externModule, string spelling, Dictionary<string, ModuleSyntax> byName)
    {
        var split = spelling.LastIndexOf('.');
        var name = split < 0 ? spelling : spelling.Substring(split + 1);
        var qualifier = split < 0 ? null : spelling.Substring(0, split);

        if (qualifier is null && DeclaresError(externModule, name))
            return (externModule.Name ?? "", name);
        foreach (var import in externModule.Imports)
        {
            if (import.ModulePath is not { } path)
                continue;
            if (qualifier is null
                ? import.TypeList.Count > 0 && !import.TypeList.Contains(name, StringComparer.Ordinal)
                : !ImportBindings.QualifiersOf(import).Contains(qualifier, StringComparer.Ordinal))
                continue;
            if (byName.TryGetValue(path, out var source) && DeclaresError(source, name))
                return (source.Name ?? "", name);
        }
        return null;
    }

    internal static HashSet<(string Module, string Name)> InjectedErrors(IEnumerable<ModuleSyntax> modules)
    {
        if (modules is null) throw new ArgumentNullException(nameof(modules));
        var list = modules as IReadOnlyList<ModuleSyntax> ?? modules.ToList();
        var byName = new Dictionary<string, ModuleSyntax>(StringComparer.Ordinal);
        foreach (var module in list)
        {
            var moduleName = module.Name ?? "";
            if (!byName.ContainsKey(moduleName))
                byName[moduleName] = module;
        }
        var injected = new HashSet<(string, string)>();
        foreach (var module in list)
            foreach (var func in module.Declarations.OfType<FunctionDeclarationSyntax>())
                if (func.FunctionKind == FunctionKind.Extern
                    && TryGetExternResultTypeArgs(func, out _, out var errorType)
                    && errorType?.Name is { } errorName
                    && InjectedErrorForSpelling(module, errorName, byName) is { } target)
                    injected.Add(target);
        return injected;
    }

    internal static HashSet<(string Module, string Name)> InjectedErrors(IEnumerable<ModuleDecl> modules)
    {
        if (modules is null) throw new ArgumentNullException(nameof(modules));
        var list = modules as IReadOnlyList<ModuleDecl> ?? modules.ToList();
        var byName = new Dictionary<string, ModuleDecl>(StringComparer.Ordinal);
        foreach (var module in list)
            if (!byName.ContainsKey(module.Name))
                byName[module.Name] = module;
        ModuleDecl? Lookup(string n) => byName.TryGetValue(n, out var found) ? found : null;
        var injected = new HashSet<(string, string)>();
        foreach (var module in list)
        {
            if (VariantDomains.TryModuleSyntax(module) is not { } syntax)
                continue;
            foreach (var func in syntax.Declarations.OfType<FunctionDeclarationSyntax>())
                if (func.FunctionKind == FunctionKind.Extern
                    && TryGetExternResultTypeArgs(func, out _, out var errorType)
                    && errorType?.Name is { } errorName
                    && InjectedErrorForSpelling(module, errorName, Lookup) is { } target)
                    injected.Add(target);
        }
        return injected;
    }

    private static bool DeclaresError(ModuleDecl module, string name) =>
        VariantDomains.TryModuleSyntax(module) is { } syntax && DeclaresError(syntax, name);

    private static bool DeclaresError(ModuleSyntax syntax, string name)
    {
        var declarations = syntax.Declarations;
        for (var i = 0; i < declarations.Count; i++)
            if (declarations[i] is ErrorDeclarationSyntax e && string.Equals(e.Name, name, StringComparison.Ordinal))
                return true;
        return false;
    }

    internal static IReadOnlyList<VariantCase> GetEffectiveErrorVariants(
        string declaringModule,
        string errorTypeName,
        IReadOnlyList<VariantCase> declaredVariants,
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
        IReadOnlyList<VariantCase> declaredVariants,
        HashSet<(string Module, string Name)> injected) =>
        [.. GetEffectiveErrorVariants(declaringModule, errorTypeName, declaredVariants, injected).Select(v => v.Name)];

    internal static bool HasUnexpectedVariant(
        string declaringModule, string errorTypeName, HashSet<(string Module, string Name)> injected)
    {
        if (injected is null) throw new ArgumentNullException(nameof(injected));
        return string.Equals(errorTypeName, ExternFaultType.Head, StringComparison.Ordinal)
            || injected.Contains((declaringModule, errorTypeName));
    }

    internal static bool TryGetExternResultErrorType(FunctionDeclarationSyntax func, out WrittenType errorType)
    {
        if (TryGetExternResultTypeArgs(func, out _, out var errorSyntax) && errorSyntax is not null)
        {
            errorType = WrittenType.Of(errorSyntax);
            return true;
        }

        errorType = ExternFaultType;
        return false;
    }

    private static bool TryGetExternResultTypeArgs(
        FunctionDeclarationSyntax func, out TypeReferenceSyntax? successType, out TypeReferenceSyntax? errorType)
    {
        if (func.FunctionKind == FunctionKind.Extern
            && func.ReturnType is { Name: "Result", TypeArgs: { Count: 2 } args })
        {
            successType = args[0];
            errorType = args[1];
            return true;
        }

        successType = func.ReturnType;
        errorType = null;
        return false;
    }

    internal static VariantCase BuildUnexpectedVariant() =>
        new(
            "Unexpected",
            [
                new VariantField("Extern", WrittenType.Simple("String"), [], null, new SourceLocation(0, 0)),
                new VariantField("ExceptionType", WrittenType.Simple("String"), [], null, new SourceLocation(0, 0)),
                new VariantField("Detail", WrittenType.Simple("String"), [], null, new SourceLocation(0, 0)),
            ],
            null,
            new SourceLocation(0, 0));
}
