using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;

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

/// <summary>A type the binder resolved: what it is (<see cref="Identity"/>), its arguments, and how it is spelled
/// (<see cref="Name"/>).</summary>
internal sealed record BoundType
{
    private BoundType(TypeName name, TypeRef type, BoundTypeIdentity identity, IReadOnlyList<BoundType> typeArguments)
    {
        Name = name;
        Type = type;
        Identity = identity;
        TypeArguments = typeArguments;
    }

    private BoundType(BoundType original)
    {
        Name = original.Name;
        Type = original.Type;
        Identity = original.Identity;
        TypeArguments = original.TypeArguments;
        BoundTypeOrigins.Copy(original, this);
    }

    public TypeName Name { get; }

    /// <summary>Temporary (#1651): the Ast node this type was bound from, or one made for it, for readers that
    /// still take a <see cref="TypeRef"/>. <see cref="ModuleAnalysis"/> caches a bound type by the reference of
    /// this node, so a reader that binds it again gets this type back. Its location is where the type was
    /// written or made. <see cref="Name"/> is always <see cref="TypeName.Of"/> of it.</summary>
    public TypeRef Type { get; }

    public BoundTypeIdentity Identity { get; init; }

    public IReadOnlyList<BoundType> TypeArguments { get; init; }

    /// <summary>A type bound from <paramref name="type"/>, which stays its <see cref="Type"/>.</summary>
    public static BoundType Of(TypeRef type, BoundTypeIdentity identity, IReadOnlyList<BoundType> typeArguments) =>
        new(TypeName.Of(type), type, identity, typeArguments);

    /// <summary>A type the compiler makes: <paramref name="head"/> over <paramref name="typeArguments"/>, with a
    /// <see cref="Type"/> made at <paramref name="location"/> from the arguments' own.</summary>
    public static BoundType Made(
        string head, BoundTypeIdentity identity, IReadOnlyList<BoundType> typeArguments, SourceLocation location) =>
        new(
            new TypeName(head, typeArguments.Count == 0 ? [] : [.. typeArguments.Select(argument => argument.Name)]),
            new TypeRef(head, typeArguments.Count == 0 ? [] : [.. typeArguments.Select(argument => argument.Type)], location),
            identity,
            typeArguments);

    /// <summary>This type's arguments, spelled <paramref name="head"/> where it is written or made.</summary>
    public BoundType Respelled(string head, BoundTypeIdentity identity) =>
        new(new TypeName(head, Name.Arguments), new TypeRef(head, Type.TypeArgs, Type.Location), identity, TypeArguments);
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
