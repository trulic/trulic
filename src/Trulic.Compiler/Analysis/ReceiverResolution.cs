using System;
using System.Collections.Generic;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Naming;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Views;
using ModuleDecl = Trulic.Compiler.Ast.ModuleDecl;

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

    internal static bool ResolvesOnReceiver(
        FunctionDeclarationSyntax function, TypeName receiverType, IReadOnlyList<TypeName> receiverTraits,
        EmitContext emitContext) =>
        function.Params.Count > 0
        && function.Params[0].Type is { } firstType
        && ResolvesOnReceiver(function.FunctionKind, TypeName.Of(firstType), receiverType, receiverTraits, emitContext);

    internal static bool ResolvesOnReceiver(
        FunctionDeclarationSyntax function, TypeName receiverType, IReadOnlyList<TypeReferenceSyntax> receiverTraits,
        EmitContext emitContext)
    {
        if (function.Params.Count == 0 || function.Params[0].Type is not { } firstType)
            return false;
        var first = TypeName.Of(firstType);
        if (LowersUfcsCallee(function.FunctionKind, first) && receiverType.Equals(first))
            return true;
        if (function.FunctionKind == FunctionKind.Extern)
            return false;
        if (!EmitsAsExtensionMethod(function.FunctionKind, first, emitContext))
            return false;
        if (receiverType.Equals(first))
            return true;
        for (var i = 0; i < receiverTraits.Count; i++)
            if (TypeReferenceSyntax.StructurallyEquals(receiverTraits[i], firstType))
                return true;
        return false;
    }

    internal static bool ResolvesOnReceiver(
        FunctionDeclarationSyntax function, TypeReferenceSyntax receiverType, IReadOnlyList<TypeReferenceSyntax> receiverTraits,
        EmitContext emitContext) =>
        ResolvesOnReceiver(function, TypeName.Of(receiverType), receiverTraits, emitContext);

    internal static bool ResolvesOnReceiver(
        BoundFunctionDecl function, TypeName receiverType, IReadOnlyList<TypeName> receiverTraits,
        EmitContext emitContext) =>
        function.Parameters.Length > 0
        && ResolvesOnReceiver(function.Kind, function.Parameters[0].Type.TypeName, receiverType, receiverTraits, emitContext);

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
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var callees = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (decl, _) in ModuleVisibility.VisibleDeclarations(module, allModules, moduleLookup))
            if (decl is FunctionDeclarationSyntax { Name: { } name } function
                && seen.Add(name)
                && LowersUfcsCallee(function))
                callees.Add(name);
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
}
