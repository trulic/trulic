using Trulic.Compiler.Ast;
using Trulic.Compiler.Naming;

namespace Trulic.Compiler.CodeGen;

/// <summary>Writes an entity as a C# record through <see cref="ShapeEmitter.EmitRecord"/>, with equality over its
/// identity fields.</summary>
internal static class EntityEmitter
{
    internal static IEnumerable<string> EmittedMemberNames(EntityDecl decl) =>
        ShapeEmitter.RecordMemberNames(ReservedMemberNames.EntityReservedNames, decl.Name, decl.Fields, decl.Checks, decl.Examples);

    internal static string Emit(
        EntityDecl decl,
        IReadOnlyList<string> identityFields,
        IReadOnlyList<TraitDecl>? traits,
        IReadOnlyDictionary<string, TagDecl>? tagDecls,
        ParserEmitter.Registry? parserRegistry,
        IReadOnlyDictionary<string, string>? docCrefs,
        EmitContext? context,
        IReadOnlyDictionary<string, string>? genericParameterNames,
        string? nestedMembers,
        Func<AstNode, string?>? rejectionIdentity,
        CodeGenSession session) =>
        ShapeEmitter.EmitRecord(
            decl, decl.Name, decl.Visibility, decl.Doc, decl.TypeParams, decl.Fields, decl.TraitImpls,
            decl.ImplementBlocks, decl.Checks, decl.Examples,
            identityFields, traits, tagDecls, parserRegistry, docCrefs, context, genericParameterNames,
            nestedMembers, rejectionIdentity, session);
}
