using System.Runtime.CompilerServices;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis;

internal sealed class CheckedType : IEquatable<CheckedType>
{
    private CheckedType(AstNode declaration, string name, IReadOnlyList<CheckClause> checks, IReadOnlyList<FieldDecl> fields)
    {
        Declaration = declaration;
        Name = name;
        Checks = checks;
        Fields = fields;
    }

    public AstNode Declaration { get; }

    public string Name { get; }

    public IReadOnlyList<CheckClause> Checks { get; }

    public IReadOnlyList<FieldDecl> Fields { get; }

    public TypeAliasDecl? Alias => Declaration as TypeAliasDecl;

    public bool IsRecord => Declaration is not TypeAliasDecl;

    public static CheckedType Of(TypeAliasDecl alias) => new(alias, alias.Name, alias.Checks, []);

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
