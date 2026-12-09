using System.Collections.Generic;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.CodeGen;

public static class TransitionEmitter
{
    internal const string StateParameterName = TransitionEmitSession.StateParameterName;

    internal static readonly IReadOnlyCollection<string> ReservedCommandNames = TransitionEmitSession.ReservedCommandNames;

    public static string Emit(ShapeDecl shape, EmitContext? context = null,
        IReadOnlyDictionary<string, IReadOnlyList<string>>? calleeCapabilities = null,
        IReadOnlyDictionary<string, string>? declarationTypeParameterNames = null,
        UnionDecl? stateUnion = null) =>
        new CodeGenSession().Transitions.Emit(shape, context, calleeCapabilities, declarationTypeParameterNames, stateUnion);

    public static string Emit(EntityDecl entity, EmitContext? context = null,
        IReadOnlyDictionary<string, IReadOnlyList<string>>? calleeCapabilities = null,
        IReadOnlyDictionary<string, string>? declarationTypeParameterNames = null,
        UnionDecl? stateUnion = null) =>
        new CodeGenSession().Transitions.Emit(entity, context, calleeCapabilities, declarationTypeParameterNames, stateUnion);

    public static string Emit(UnionDecl union, EmitContext? context = null,
        IReadOnlyDictionary<string, IReadOnlyList<string>>? calleeCapabilities = null) =>
        new CodeGenSession().Transitions.Emit(union, context, calleeCapabilities);

    public static (string Members, string Classes) EmitCommands(
        IReadOnlyList<string> typeParams, TransitionsBlock? transitions, EmitContext? context,
        string owner, ParserEmitter.Registry? registry) =>
        new CodeGenSession().Transitions.EmitCommands(typeParams, transitions, context, owner, registry);

    internal static UnionDecl? GovernedUnion(
        IReadOnlyList<FieldDecl> fields,
        TransitionsBlock? transitions,
        ModuleDecl module,
        IReadOnlyDictionary<string, ModuleDecl> moduleLookup) =>
        TransitionEmitSession.GovernedUnion(fields, transitions, module, moduleLookup);

    internal static TransitionEmitSession.BlockPlan PlanOf(IReadOnlyList<string> typeParams, TransitionsBlock block) =>
        TransitionEmitSession.PlanOf(typeParams, block);

    internal static IReadOnlyDictionary<string, string> EmittedBlockMembers(
        string declName, IReadOnlyList<string> typeParams, TransitionsBlock block) =>
        TransitionEmitSession.EmittedBlockMembers(declName, typeParams, block);

    internal enum EntryArgumentKind { State, Parameter, Capability }

    internal static IEnumerable<(EntryArgumentKind Kind, int Index)> EntryArguments(
        TransitionEntry entry, IReadOnlyList<string> capabilities) =>
        TransitionEmitSession.EntryArguments(entry, capabilities);

    internal static bool EmitsParameterlessMethod(
        TransitionEntry entry, IReadOnlyList<string> typeParams, TransitionsBlock block) =>
        TransitionEmitSession.EmitsParameterlessMethod(entry, typeParams, block);

    internal static IEnumerable<string> EmittedMemberNames(ModuleDecl module) =>
        TransitionEmitSession.EmittedMemberNames(module);

    internal static string CommandField(TransitionEntry entry, ParamDecl parameter) =>
        TransitionEmitSession.CommandField(entry, parameter);
}
