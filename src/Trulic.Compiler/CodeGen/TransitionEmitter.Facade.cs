using System.Collections.Generic;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Naming;

namespace Trulic.Compiler.CodeGen;

public static class TransitionEmitter
{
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

    internal static IEnumerable<string> EmittedMemberNames(ModuleDecl module) =>
        TransitionEmitSession.EmittedMemberNames(module);
}
