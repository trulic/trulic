using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Views;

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
    public static BoundType Of(TypeReferenceSyntax type, BoundTypeIdentity identity, IReadOnlyList<BoundType> typeArguments) =>
        new(TypeName.Of(type), type.Location, identity, typeArguments);

    /// <summary>A type bound from the written <paramref name="type"/>, spelled and placed as it is written.</summary>
    public static BoundType Of(WrittenType type, BoundTypeIdentity identity, IReadOnlyList<BoundType> typeArguments) =>
        new(type.Name, type.Location, identity, typeArguments);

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

/// <summary>A type with the type its aliases end at. A type that names no alias is its own base.</summary>
internal sealed class ResolvedBoundType(BoundType declared, BoundType @base, IReadOnlyList<BoundType>? aliasPath)
{
    public BoundType Declared { get; } = declared;

    public BoundType Base { get; } = @base;

    /// <summary>The types from <see cref="Declared"/> to <see cref="Base"/>, both included.</summary>
    public IReadOnlyList<BoundType> AliasPath => aliasPath ?? [Declared];

    public int AliasHops => aliasPath is null ? 0 : aliasPath.Count - 1;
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

/// <summary>The declaration a declared type names, in the module that declares it.</summary>
internal sealed record BoundTypeDeclaration(
    ParsedModule Module,
    DeclarationSyntax Declaration,
    int Arity)
{
    public TypeDeclarationKind Kind => Declaration switch
    {
        TypeAliasDeclarationSyntax => TypeDeclarationKind.Alias,
        ShapeDeclarationSyntax => TypeDeclarationKind.Shape,
        EntityDeclarationSyntax => TypeDeclarationKind.Entity,
        UnionDeclarationSyntax => TypeDeclarationKind.Union,
        ErrorDeclarationSyntax => TypeDeclarationKind.Error,
        EnumDeclarationSyntax => TypeDeclarationKind.Enum,
        TraitDeclarationSyntax => TypeDeclarationKind.Trait,
        _ => throw new InvalidOperationException($"{Declaration.GetType().Name} declares no type"),
    };

    /// <summary>A shape or an entity.</summary>
    public bool IsRecord => Declaration is RecordDeclarationSyntax;

    public string Name => Declaration.Name ?? string.Empty;

    /// <summary>The name of the module that declares the type.</summary>
    public string ModuleName => Module.Name;

    /// <summary>Another module can import the declaration.</summary>
    public bool IsImportable => Declaration.Visibility.IsImportable();

    public Visibility Visibility => Declaration.Visibility;

    /// <summary>The number of type cases a union lists; zero for any other declaration.</summary>
    public int TypeCaseCount => Declaration is UnionDeclarationSyntax union ? union.TypeCases.Count : 0;

    /// <summary>The fields of a shape, an entity or a trait, by name, in declaration order; empty for any other
    /// declaration.</summary>
    public IReadOnlyList<string> FieldNames => Declaration switch
    {
        RecordDeclarationSyntax record => [.. record.Fields.Select(declared => declared.Name ?? string.Empty)],
        TraitDeclarationSyntax trait => [.. trait.Fields.Select(declared => declared.Name ?? string.Empty)],
        _ => [],
    };

    /// <summary>The name each type case of a union is read by, in declaration order; empty for any other declaration.</summary>
    public IReadOnlyList<string> TypeCaseNames =>
        Declaration is UnionDeclarationSyntax union ? [.. union.TypeCases.Select(UnionCases.NameOf)] : [];

    /// <summary>The cases of a union or an error, by name, in declaration order; empty for any other declaration.</summary>
    public IReadOnlyList<string> CaseNames => Declaration switch
    {
        UnionDeclarationSyntax union => [.. union.Variants.Select(variant => variant.Name ?? string.Empty)],
        ErrorDeclarationSyntax error => [.. error.Variants.Select(variant => variant.Name ?? string.Empty)],
        _ => [],
    };

    /// <summary>The fields of the case <paramref name="caseName"/> of a union or an error, by name, in declaration order;
    /// null when the declaration has no such case.</summary>
    public IReadOnlyList<string>? CaseFieldNames(string caseName) =>
        (Declaration switch
        {
            UnionDeclarationSyntax union => union.Variants,
            ErrorDeclarationSyntax error => error.Variants,
            _ => null,
        })?.FirstOrDefault(variant => string.Equals(variant.Name, caseName, StringComparison.Ordinal)) is { } found
            ? [.. found.Fields.Select(declared => declared.Name ?? string.Empty)]
            : null;

    /// <summary>The checks an alias, a shape or an entity runs, as a checked type; null for a record without checks and
    /// for any other declaration.</summary>
    public CheckedType? Checked => Declaration is TypeAliasDeclarationSyntax alias
        ? CheckedType.Of(alias)
        : CheckedType.OfRecord(Declaration);

    /// <summary>The declaration runs at least one check.</summary>
    public bool HasChecks => Checked is { Checks.Count: > 0 };

    /// <summary>The capabilities the <c>transitions</c> block of a union states; empty for any other declaration.</summary>
    public IReadOnlyList<string> TransitionCapabilities =>
        Declaration is UnionDeclarationSyntax { Transitions: { } block } ? block.Capabilities : [];
}
