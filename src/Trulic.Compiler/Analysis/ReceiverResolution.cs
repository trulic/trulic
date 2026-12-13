using Trulic.Compiler.Ast;
using Trulic.Compiler.Lowering;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// Which visible functions a receiver call <c>x.f(...)</c> resolves to: the
/// functions that lower as a call on their first parameter, and the members a
/// receiver type answers by name.
/// </summary>
internal static class ReceiverResolution
{
    [System.Flags]
    internal enum ReceiverMember
    {
        None = 0,
        Field = 1,
        Function = 2,
    }

    internal static bool LowersUfcsCallee(FunctionDecl function) =>
        function.Params.Count > 0
        && function.Kind != FunctionKind.Extern
        && (function.Kind == FunctionKind.Pure
            || !FunctionSurface.EmitsAsExtensionMethod(function));

    internal static bool LowersUfcsCall(FunctionDecl function, TypeRef receiverType) =>
        LowersUfcsCallee(function)
        && TypeRef.StructurallyEquals(receiverType, function.Params[0].Type);

    internal static bool ResolvesOnReceiver(
        FunctionDecl function, TypeRef receiverType, IReadOnlyList<TypeRef> receiverTraits,
        Naming.EmitContext emitContext) =>
        ResolvesOnReceiver(function, TypeName.Of(receiverType), receiverTraits, emitContext);

    /// <summary>Whether <paramref name="function"/> resolves on a receiver spelled <paramref name="receiverType"/>.</summary>
    internal static bool ResolvesOnReceiver(
        FunctionDecl function, TypeName receiverType, IReadOnlyList<TypeRef> receiverTraits,
        Naming.EmitContext emitContext)
    {
        if (LowersUfcsCallee(function) && receiverType.Equals(TypeName.Of(function.Params[0].Type)))
            return true;
        if (function.Kind == FunctionKind.Extern || function.Params.Count == 0)
            return false;
        if (!FunctionSurface.EmitsAsExtensionMethod(function, emitContext))
            return false;
        if (receiverType.Equals(TypeName.Of(function.Params[0].Type)))
            return true;
        foreach (var trait in receiverTraits)
            if (TypeRef.StructurallyEquals(trait, function.Params[0].Type))
                return true;
        return false;
    }

    internal static Dictionary<string, ReceiverMember> MembersResolvingOn(
        TypeRef receiverType,
        IReadOnlyList<TypeRef> receiverTraits,
        IReadOnlyList<FieldDecl> receiverFields,
        IEnumerable<FunctionDecl> visibleFunctions,
        Naming.EmitContext emitContext)
    {
        var members = new Dictionary<string, ReceiverMember>(StringComparer.Ordinal);
        foreach (var field in receiverFields)
            members[field.Name] = Add(members, field.Name, ReceiverMember.Field);
        foreach (var function in visibleFunctions)
            if (ResolvesOnReceiver(function, receiverType, receiverTraits, emitContext))
                members[function.Name] = Add(members, function.Name, ReceiverMember.Function);
        return members;

        static ReceiverMember Add(
            Dictionary<string, ReceiverMember> map, string name, ReceiverMember kind) =>
            map.TryGetValue(name, out var existing) ? existing | kind : kind;
    }

    internal static IReadOnlyCollection<string> VisibleReceiverCallees(
        ModuleDecl module,
        IReadOnlyList<ModuleDecl>? allModules,
        IReadOnlyDictionary<string, ModuleDecl>? moduleLookup)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var callees = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (decl, _) in ModuleVisibility.VisibleDeclarations(module, allModules, moduleLookup))
            if (decl is FunctionDecl function && seen.Add(function.Name) && LowersUfcsCallee(function))
                callees.Add(function.Name);
        return callees;
    }
}
