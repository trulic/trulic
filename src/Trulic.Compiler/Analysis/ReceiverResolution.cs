using System;
using System.Collections.Generic;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Naming;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// Which visible functions a receiver call <c>x.f(...)</c> resolves to: the
/// functions that lower as a call on their first parameter, and the members a
/// receiver type answers by name.
/// </summary>
internal static class ReceiverResolution
{
    [Flags]
    internal enum ReceiverMember
    {
        None = 0,
        Field = 1,
        Function = 2,
    }

    internal static bool LowersUfcsCallee(FunctionDeclarationSyntax function) =>
        function.Params.Count > 0
        && function.Params[0].Type is { } firstType
        && LowersUfcsCallee(function.FunctionKind, TypeName.Of(firstType));

    internal static bool LowersUfcsCallee(BoundFunctionDecl function) =>
        function.Parameters.Length > 0
        && LowersUfcsCallee(function.Kind, function.Parameters[0].Type.TypeName);

    internal static bool LowersUfcsCallee(FunctionDecl function) =>
        function.Params.Count > 0
        && LowersUfcsCallee(function.Kind, TypeName.Of(function.Params[0].Type));

    internal static bool LowersUfcsCall(FunctionDeclarationSyntax function, TypeName receiverType) =>
        function.Params.Count > 0
        && function.Params[0].Type is { } firstType
        && TypeName.Of(firstType) is var firstName
        && LowersUfcsCallee(function.FunctionKind, firstName)
        && receiverType.Equals(firstName);

    internal static bool LowersUfcsCall(BoundFunctionDecl function, TypeName receiverType) =>
        function.Parameters.Length > 0
        && LowersUfcsCallee(function.Kind, function.Parameters[0].Type.TypeName)
        && receiverType.Equals(function.Parameters[0].Type.TypeName);

    internal static bool LowersUfcsCall(FunctionDecl function, TypeRef receiverType) =>
        LowersUfcsCallee(function)
        && TypeRef.StructurallyEquals(receiverType, function.Params[0].Type);

    internal static bool ResolvesOnReceiver(
        FunctionDeclarationSyntax function, TypeName receiverType, IReadOnlyList<TypeName> receiverTraits,
        EmitContext emitContext) =>
        function.Params.Count > 0
        && function.Params[0].Type is { } firstType
        && ResolvesOnReceiver(function.FunctionKind, TypeName.Of(firstType), receiverType, receiverTraits, emitContext);

    internal static bool ResolvesOnReceiver(
        BoundFunctionDecl function, TypeName receiverType, IReadOnlyList<TypeName> receiverTraits,
        EmitContext emitContext) =>
        function.Parameters.Length > 0
        && ResolvesOnReceiver(function.Kind, function.Parameters[0].Type.TypeName, receiverType, receiverTraits, emitContext);

    internal static bool ResolvesOnReceiver(
        FunctionDecl function, TypeRef receiverType, IReadOnlyList<TypeRef> receiverTraits,
        EmitContext emitContext) =>
        ResolvesOnReceiver(function, TypeName.Of(receiverType), receiverTraits, emitContext);

    /// <summary>Whether <paramref name="function"/> resolves on a receiver spelled <paramref name="receiverType"/>.</summary>
    internal static bool ResolvesOnReceiver(
        FunctionDecl function, TypeName receiverType, IReadOnlyList<TypeRef> receiverTraits,
        EmitContext emitContext)
    {
        if (function.Params.Count == 0)
            return false;
        var first = TypeName.Of(function.Params[0].Type);
        if (LowersUfcsCallee(function.Kind, first) && receiverType.Equals(first))
            return true;
        if (function.Kind == FunctionKind.Extern)
            return false;
        if (!EmitsAsExtensionMethod(function.Kind, first, emitContext))
            return false;
        if (receiverType.Equals(first))
            return true;
        for (var i = 0; i < receiverTraits.Count; i++)
            if (TypeRef.StructurallyEquals(receiverTraits[i], function.Params[0].Type))
                return true;
        return false;
    }

    internal static Dictionary<string, ReceiverMember> MembersResolvingOn(
        TypeName receiverType,
        IReadOnlyList<TypeName> receiverTraits,
        IReadOnlyList<FieldDeclarationSyntax> receiverFields,
        IEnumerable<FunctionDeclarationSyntax> visibleFunctions,
        EmitContext emitContext)
    {
        var members = new Dictionary<string, ReceiverMember>(StringComparer.Ordinal);
        foreach (var field in receiverFields)
            if (field.Name is { } fieldName)
                members[fieldName] = AddMember(members, fieldName, ReceiverMember.Field);
        foreach (var function in visibleFunctions)
            if (function.Name is { } fnName && ResolvesOnReceiver(function, receiverType, receiverTraits, emitContext))
                members[fnName] = AddMember(members, fnName, ReceiverMember.Function);
        return members;
    }

    internal static Dictionary<string, ReceiverMember> MembersResolvingOn(
        TypeRef receiverType,
        IReadOnlyList<TypeRef> receiverTraits,
        IReadOnlyList<FieldDecl> receiverFields,
        IEnumerable<FunctionDecl> visibleFunctions,
        EmitContext emitContext)
    {
        var members = new Dictionary<string, ReceiverMember>(StringComparer.Ordinal);
        foreach (var field in receiverFields)
            members[field.Name] = AddMember(members, field.Name, ReceiverMember.Field);
        foreach (var function in visibleFunctions)
            if (ResolvesOnReceiver(function, receiverType, receiverTraits, emitContext))
                members[function.Name] = AddMember(members, function.Name, ReceiverMember.Function);
        return members;
    }

    internal static IReadOnlyCollection<string> VisibleReceiverCallees(
        ModuleSyntax module,
        IReadOnlyList<ModuleSyntax>? allModules,
        IReadOnlyDictionary<string, ModuleSyntax>? moduleLookup)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var callees = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (decl, _) in ModuleVisibility.VisibleDeclarations(module, allModules, moduleLookup))
            if (decl is FunctionDeclarationSyntax { Name: { } name } function
                && seen.Add(name)
                && LowersUfcsCallee(function))
                callees.Add(name);
        return callees;
    }

    internal static IReadOnlyCollection<string> VisibleReceiverCallees(
        ModuleDecl module,
        IReadOnlyList<ModuleDecl>? allModules,
        IReadOnlyDictionary<string, ModuleDecl>? moduleLookup)
    {
        if (TrySyntaxScope(module, allModules, moduleLookup) is { } scope)
            return VisibleReceiverCallees(scope.Module, null, scope.Lookup);

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var callees = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (decl, _) in ModuleVisibility.VisibleDeclarations(module, allModules, moduleLookup))
            if (decl is FunctionDecl function && seen.Add(function.Name) && LowersUfcsCallee(function))
                callees.Add(function.Name);
        return callees;
    }

    private static bool LowersUfcsCallee(FunctionKind kind, TypeName firstParamType) =>
        kind != FunctionKind.Extern
        && (kind == FunctionKind.Pure
            || !EmitsAsExtensionMethod(kind, firstParamType, emitContext: null));

    private static bool ResolvesOnReceiver(
        FunctionKind kind, TypeName firstParamType, TypeName receiverType,
        IReadOnlyList<TypeName> receiverTraits, EmitContext emitContext)
    {
        if (LowersUfcsCallee(kind, firstParamType) && receiverType.Equals(firstParamType))
            return true;
        if (kind == FunctionKind.Extern)
            return false;
        if (!EmitsAsExtensionMethod(kind, firstParamType, emitContext))
            return false;
        if (receiverType.Equals(firstParamType))
            return true;
        for (var i = 0; i < receiverTraits.Count; i++)
            if (receiverTraits[i].Equals(firstParamType))
                return true;
        return false;
    }

    private static bool EmitsAsExtensionMethod(FunctionKind kind, TypeName firstParamType, EmitContext? emitContext) =>
        kind != FunctionKind.Extern
        && !HostTypeMapping.IsHostScalarType(HostTypeMapping.SpellType(firstParamType, emitContext));

    private static ReceiverMember AddMember(
        Dictionary<string, ReceiverMember> map, string name, ReceiverMember kind) =>
        map.TryGetValue(name, out var existing) ? existing | kind : kind;

    private static ModuleSyntax? TryModuleSyntax(ModuleDecl module) =>
        module.SyntaxTree is { } tree
        && (tree.Module is null
            || (ReferenceEquals(module.Declarations, tree.Module.Declarations)
                && ReferenceEquals(module.Imports, tree.Module.Imports)))
            ? ModuleSyntax.Of(tree)
            : null;

    private static (ModuleSyntax Module, Dictionary<string, ModuleSyntax>? Lookup)? TrySyntaxScope(
        ModuleDecl module,
        IReadOnlyList<ModuleDecl>? allModules,
        IReadOnlyDictionary<string, ModuleDecl>? moduleLookup)
    {
        if (TryModuleSyntax(module) is not { } syntaxModule)
            return null;
        if (syntaxModule.Imports.Count == 0 || (moduleLookup is null && allModules is null))
            return (syntaxModule, null);

        var sourceLookup = moduleLookup ?? ModuleVisibility.BuildModuleLookup(allModules!);
        var syntaxLookup = new Dictionary<string, ModuleSyntax>(syntaxModule.Imports.Count, StringComparer.Ordinal);
        foreach (var import in syntaxModule.Imports)
        {
            if (import.ModulePath is not { } path || syntaxLookup.ContainsKey(path))
                continue;
            if (!sourceLookup.TryGetValue(path, out var imported))
                continue;
            if (TryModuleSyntax(imported) is not { } importedSyntax)
                return null;
            syntaxLookup[path] = importedSyntax;
        }
        return (syntaxModule, syntaxLookup);
    }
}
