using System.Runtime.CompilerServices;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// A type with checks a value lands at (#751): an alias, whose checks read
/// <c>value</c>, or a shape or an entity, whose checks read its fields. A
/// value lands at an alias where it enters the alias's slot, and at a record
/// where a literal or a <c>with</c> builds it; either way the type's checks
/// run there and a failure is a rejection. Two are the same type when they
/// name the same declaration.
/// </summary>
internal sealed class CheckedType : IEquatable<CheckedType>
{
    private CheckedType(AstNode declaration, string name, IReadOnlyList<CheckClause> checks, IReadOnlyList<FieldDecl> fields)
    {
        Declaration = declaration;
        Name = name;
        Checks = checks;
        Fields = fields;
    }

    /// <summary>The alias, shape or entity that declares the checks.</summary>
    public AstNode Declaration { get; }

    /// <summary>The type's name, which scopes its inline rejections.</summary>
    public string Name { get; }

    /// <summary>The checks, in the order the guard runs them.</summary>
    public IReadOnlyList<CheckClause> Checks { get; }

    /// <summary>A record's declared fields, which its checks read; empty for
    /// an alias.</summary>
    public IReadOnlyList<FieldDecl> Fields { get; }

    /// <summary>The alias, or null for a record.</summary>
    public TypeAliasDecl? Alias => Declaration as TypeAliasDecl;

    /// <summary>Whether the type is a shape or an entity.</summary>
    public bool IsRecord => Declaration is not TypeAliasDecl;

    /// <summary>An alias as a checked type, whether or not it has checks.</summary>
    public static CheckedType Of(TypeAliasDecl alias) => new(alias, alias.Name, alias.Checks, []);

    /// <summary>A shape or an entity that has checks, or null for any other
    /// declaration.</summary>
    public static CheckedType? OfRecord(AstNode? declaration) => declaration switch
    {
        ShapeDecl { Checks.Count: > 0 } shape => new(shape, shape.Name, shape.Checks, shape.Fields),
        EntityDecl { Checks.Count: > 0 } entity => new(entity, entity.Name, entity.Checks, entity.Fields),
        _ => null,
    };

    public bool Equals(CheckedType? other) => other is not null && ReferenceEquals(Declaration, other.Declaration);

    public override bool Equals(object? obj) => Equals(obj as CheckedType);

    public override int GetHashCode() => RuntimeHelpers.GetHashCode(Declaration);

    public override string ToString() => Name;
}
