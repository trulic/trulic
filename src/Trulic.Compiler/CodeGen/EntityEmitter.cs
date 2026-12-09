using Trulic.Compiler.Ast;

namespace Trulic.Compiler.CodeGen;

public static class EntityEmitter
{
    internal static readonly IReadOnlyCollection<string> ReservedNames = ShapeEmitter.ReservedNames;

    internal static IEnumerable<string> EmittedMemberNames(EntityDecl decl) =>
        ShapeEmitter.RecordMemberNames(ReservedNames, decl.Name, decl.Fields, decl.Checks, decl.Examples);

    public static string Emit(
        EntityDecl decl,
        IReadOnlyList<string> identityFields,
        IReadOnlyList<TraitDecl>? traits = null,
        IReadOnlyDictionary<string, TagDecl>? tagDecls = null,
        ParserEmitter.Registry? parserRegistry = null,
        IReadOnlyDictionary<string, string>? docCrefs = null,
        EmitContext? context = null,
        IReadOnlyDictionary<string, string>? genericParameterNames = null,
        string? nestedMembers = null,
        Func<AstNode, string?>? rejectionIdentity = null) =>
        Emit(decl, identityFields, traits, tagDecls, parserRegistry, docCrefs, context, genericParameterNames,
            nestedMembers, rejectionIdentity, parserRegistry?.Session ?? new CodeGenSession());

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
