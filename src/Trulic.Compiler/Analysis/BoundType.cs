using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis;

internal abstract record BoundTypeIdentity
{
    internal sealed record BuiltIn(string Name) : BoundTypeIdentity;
    internal sealed record Declared(string ModuleName, string Name) : BoundTypeIdentity;
    internal sealed record TypeParameter(
        string ModuleName,
        string DeclarationName,
        string Name) : BoundTypeIdentity;

    internal sealed record Case(
        string ModuleName,
        string UnionName,
        string CaseName) : BoundTypeIdentity;
}

internal sealed record BoundType(
    TypeRef Type,
    BoundTypeIdentity Identity,
    IReadOnlyList<BoundType> TypeArguments)
{
    private BoundType(BoundType original)
    {
        Type = original.Type;
        Identity = original.Identity;
        TypeArguments = original.TypeArguments;
        BoundTypeOrigins.Copy(original, this);
    }
}

internal sealed record ResolvedBoundType(
    BoundType Declared,
    BoundType Base,
    IReadOnlyList<BoundType> AliasPath)
{
    public int AliasHops => AliasPath.Count - 1;
}

internal sealed record BoundTypeConversion(
    BoundType Source,
    BoundType Target,
    ResolvedBoundType SourceResolution,
    ResolvedBoundType TargetResolution,
    int SourceUnwrapHops,
    IReadOnlyList<BoundType> TargetLandings);

internal sealed record BoundTypeDeclaration(
    ModuleDecl Module,
    AstNode Declaration,
    int Arity);
