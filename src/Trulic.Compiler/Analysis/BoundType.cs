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

/// <summary>What kind of type declaration a <see cref="BoundTypeDeclaration"/> is.</summary>
internal enum TypeDeclarationKind
{
    Alias,
    Shape,
    Entity,
    Union,
    Error,
    Enum,
    Trait,
}

/// <summary>The declaration a declared type names, in the module that declares it. A reader outside
/// <c>Analysis/</c> reads its facts, not <see cref="Declaration"/>, which stays the written node until <c>Ast/</c>
/// goes (#1651).</summary>
internal sealed record BoundTypeDeclaration(
    ModuleDecl Module,
    AstNode Declaration,
    int Arity)
{
    public TypeDeclarationKind Kind => Declaration switch
    {
        TypeAliasDecl => TypeDeclarationKind.Alias,
        ShapeDecl => TypeDeclarationKind.Shape,
        EntityDecl => TypeDeclarationKind.Entity,
        UnionDecl => TypeDeclarationKind.Union,
        ErrorDecl => TypeDeclarationKind.Error,
        EnumDecl => TypeDeclarationKind.Enum,
        TraitDecl => TypeDeclarationKind.Trait,
        _ => throw new InvalidOperationException($"{Declaration.GetType().Name} declares no type"),
    };

    /// <summary>A shape or an entity.</summary>
    public bool IsRecord => Declaration is ShapeDecl or EntityDecl;

    public string Name => LogicHasher.DeclName(Declaration) ?? string.Empty;

    /// <summary>The name of the module that declares the type.</summary>
    public string ModuleName => Module.Name;

    /// <summary>Another module can import the declaration.</summary>
    public bool IsImportable => VisibilityRules.IsImportable(Declaration);

    public Visibility Visibility => Declaration switch
    {
        TypeAliasDecl alias => alias.Visibility,
        ShapeDecl shape => shape.Visibility,
        EntityDecl entity => entity.Visibility,
        UnionDecl union => union.Visibility,
        ErrorDecl error => error.Visibility,
        EnumDecl @enum => @enum.Visibility,
        TraitDecl trait => trait.Visibility,
        _ => Visibility.Public,
    };

    /// <summary>The number of type cases a union lists; zero for any other declaration.</summary>
    public int TypeCaseCount => Declaration is UnionDecl union ? union.TypeCases.Count : 0;

    /// <summary>The fields of a shape, an entity or a trait, by name, in declaration order; empty for any other
    /// declaration.</summary>
    public IReadOnlyList<string> FieldNames => Declaration switch
    {
        ShapeDecl shape => [.. shape.Fields.Select(declared => declared.Name)],
        EntityDecl entity => [.. entity.Fields.Select(declared => declared.Name)],
        TraitDecl trait => [.. trait.Fields.Select(declared => declared.Name)],
        _ => [],
    };

    /// <summary>The name each type case of a union is read by, in declaration order; empty for any other declaration.</summary>
    public IReadOnlyList<string> TypeCaseNames =>
        Declaration is UnionDecl union ? [.. union.TypeCases.Select(UnionCases.NameOf)] : [];

    /// <summary>The cases of a union or an error, by name, in declaration order; empty for any other declaration.</summary>
    public IReadOnlyList<string> CaseNames => Declaration switch
    {
        UnionDecl union => [.. union.Variants.Select(variant => variant.Name)],
        ErrorDecl error => [.. error.Variants.Select(variant => variant.Name)],
        _ => [],
    };

    /// <summary>The fields of the case <paramref name="caseName"/> of a union or an error, by name, in declaration order;
    /// null when the declaration has no such case.</summary>
    public IReadOnlyList<string>? CaseFieldNames(string caseName) =>
        (Declaration switch
        {
            UnionDecl union => union.Variants,
            ErrorDecl error => error.Variants,
            _ => null,
        })?.FirstOrDefault(variant => string.Equals(variant.Name, caseName, StringComparison.Ordinal)) is { } found
            ? [.. found.Fields.Select(declared => declared.Name)]
            : null;

    /// <summary>The checks an alias, a shape or an entity runs, as a checked type; null for a record without checks and
    /// for any other declaration.</summary>
    public CheckedType? Checked => Declaration is TypeAliasDecl alias ? CheckedType.Of(alias) : CheckedType.OfRecord(Declaration);

    /// <summary>The declaration runs at least one check.</summary>
    public bool HasChecks => Checked is { Checks.Count: > 0 };

    /// <summary>The capabilities the <c>transitions</c> block of a union states; empty for any other declaration.</summary>
    public IReadOnlyList<string> TransitionCapabilities =>
        Declaration is UnionDecl { Transitions: { } block } ? block.Capabilities : [];
}
