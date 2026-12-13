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

/// <summary>A type the binder resolved: what it is (<see cref="Identity"/>), its arguments, how it is spelled
/// (<see cref="Name"/>) and where it was written or made (<see cref="Location"/>).</summary>
internal sealed record BoundType
{
    private BoundType(TypeName name, SourceLocation location, BoundTypeIdentity identity, IReadOnlyList<BoundType> typeArguments)
    {
        Name = name;
        Location = location;
        Identity = identity;
        TypeArguments = typeArguments;
    }

    private BoundType(BoundType original)
    {
        Name = original.Name;
        Location = original.Location;
        Identity = original.Identity;
        TypeArguments = original.TypeArguments;
        BoundTypeOrigins.Copy(original, this);
        BoundTypeWrittenScopes.Copy(original, this);
    }

    public TypeName Name { get; }

    /// <summary>Where the type was written, or where the compiler made it.</summary>
    public SourceLocation Location { get; }

    public BoundTypeIdentity Identity { get; init; }

    public IReadOnlyList<BoundType> TypeArguments { get; init; }

    /// <summary>A type bound from the written <paramref name="type"/>, spelled and placed as it is written.</summary>
    public static BoundType Of(TypeRef type, BoundTypeIdentity identity, IReadOnlyList<BoundType> typeArguments) =>
        new(TypeName.Of(type), type.Location, identity, typeArguments);

    /// <summary>A type the compiler makes: <paramref name="head"/> over <paramref name="typeArguments"/>, at
    /// <paramref name="location"/>.</summary>
    public static BoundType Made(
        string head, BoundTypeIdentity identity, IReadOnlyList<BoundType> typeArguments, SourceLocation location) =>
        new(
            new TypeName(head, typeArguments.Count == 0 ? [] : [.. typeArguments.Select(argument => argument.Name)]),
            location,
            identity,
            typeArguments);

    /// <summary>A type the compiler makes and spells <paramref name="name"/>, which need not spell its
    /// <paramref name="typeArguments"/>, at <paramref name="location"/>.</summary>
    public static BoundType Named(
        TypeName name, BoundTypeIdentity identity, IReadOnlyList<BoundType> typeArguments, SourceLocation location) =>
        new(name, location, identity, typeArguments);

    /// <summary>This type's arguments, spelled <paramref name="head"/> where it is written or made.</summary>
    public BoundType Respelled(string head, BoundTypeIdentity identity) =>
        new(new TypeName(head, Name.Arguments), Location, identity, TypeArguments);

    /// <summary>This type, spelled and placed the same, over <paramref name="typeArguments"/>, which spell as its
    /// own arguments do. It keeps no origin of this type.</summary>
    internal BoundType Over(IReadOnlyList<BoundType> typeArguments)
    {
        var fresh = new BoundType(Name, Location, Identity, typeArguments);
        BoundTypeWrittenScopes.Copy(this, fresh);
        return fresh;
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
