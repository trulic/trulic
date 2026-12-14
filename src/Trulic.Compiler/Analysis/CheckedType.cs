using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Hir;

namespace Trulic.Compiler.Analysis;

internal sealed class CheckedType : IEquatable<CheckedType>
{
    private CheckedType(
        AstNode declaration, string name, IReadOnlyList<CheckClause> checks, IReadOnlyList<FieldDecl> fields, bool isRecord)
    {
        Declaration = declaration;
        Name = name;
        Checks = checks;
        Fields = fields;
        IsRecord = isRecord;
    }

    public AstNode Declaration { get; }

    public string Name { get; }

    public IReadOnlyList<CheckClause> Checks { get; }

    public IReadOnlyList<FieldDecl> Fields { get; }

    public TypeAliasDecl? Alias => Declaration as TypeAliasDecl;

    public bool IsRecord { get; }

    public static CheckedType Of(TypeAliasDecl alias) => new(alias, alias.Name, alias.Checks, [], isRecord: false);

    public static CheckedType Of(BoundTypeAliasDecl alias) =>
        !alias.Synthesized
            ? Of(alias.Written)
            : new(alias.Syntax, alias.Name,
                [.. alias.Checks.Where(check => !check.Synthesized).Select(check => check.Written)], [], isRecord: false);

    public static CheckedType? OfRecord(AstNode? declaration) => declaration switch
    {
        ShapeDecl { Checks.Count: > 0 } shape => new(shape, shape.Name, shape.Checks, shape.Fields, isRecord: true),
        EntityDecl { Checks.Count: > 0 } entity => new(entity, entity.Name, entity.Checks, entity.Fields, isRecord: true),
        _ => null,
    };

    public static CheckedType? OfRecord(BoundRecordDecl? record) =>
        record is not { Checks.Length: > 0 } ? null
        : !record.Synthesized ? OfRecord(record.Syntax)
        : new(record.Syntax, record.Name,
            [.. record.Checks.Where(check => !check.Synthesized).Select(check => check.Written)],
            [.. record.Fields.Where(field => !field.Synthesized).Select(field => field.Written)], isRecord: true);

    public static CheckedType? Of(BoundDecl? declaration) => declaration switch
    {
        BoundTypeAliasDecl alias => Of(alias),
        BoundRecordDecl record => OfRecord(record),
        _ => null,
    };

    public bool Equals(CheckedType? other) => other is not null && ReferenceEquals(Declaration, other.Declaration);

    public override bool Equals(object? obj) => Equals(obj as CheckedType);

    public override int GetHashCode() => RuntimeHelpers.GetHashCode(Declaration);

    public override string ToString() => Name;
}
