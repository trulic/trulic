using Trulic.Compiler.Ast;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Naming;

namespace Trulic.Compiler.CodeGen;

/// <summary>Writes an entity as a C# record through <see cref="ShapeEmitter.EmitRecord"/>, with equality over its
/// identity fields.</summary>
internal static class EntityEmitter
{
    internal static IEnumerable<string> EmittedMemberNames(BoundEntityDecl decl) =>
        ShapeEmitter.RecordMemberNames(ReservedMemberNames.EntityReservedNames, decl);

    internal static string Emit(
        BoundEntityDecl decl,
        IReadOnlyList<TraitDecl>? traits,
        IReadOnlyDictionary<string, TagDecl>? tagDecls,
        ParserEmitter.Registry? parserRegistry,
        IReadOnlyDictionary<string, string>? docCrefs,
        EmitContext? context,
        IReadOnlyDictionary<string, string>? genericParameterNames,
        string? nestedMembers,
        Func<BoundCheck, string?>? rejectionIdentity,
        CodeGenSession session) =>
        ShapeEmitter.EmitRecord(
            decl, decl.Identity, traits, tagDecls, parserRegistry, docCrefs, context, genericParameterNames,
            nestedMembers, rejectionIdentity, session);
}
