using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Analysis;

internal sealed class CheckedType : IEquatable<CheckedType>
{
    private CheckedType(
        SyntaxNode declaration, string name, IReadOnlyList<CheckClauseSyntax> checks, IReadOnlyList<FieldDeclarationSyntax> fields, bool isRecord)
    {
        Declaration = declaration;
        Name = name;
        Checks = checks;
        Fields = fields;
        IsRecord = isRecord;
    }

    public SyntaxNode Declaration { get; }

    public string Name { get; }

    public IReadOnlyList<CheckClauseSyntax> Checks { get; }

    public IReadOnlyList<FieldDeclarationSyntax> Fields { get; }

    public TypeAliasDeclarationSyntax? Alias => SyntaxView.Of(Declaration) as TypeAliasDeclarationSyntax;

    public bool IsRecord { get; }

    public static CheckedType Of(TypeAliasDeclarationSyntax alias) =>
        new(alias.Node, alias.Name ?? "", alias.Checks, [], isRecord: false);

    public static CheckedType Of(BoundTypeAliasDecl alias) =>
        !alias.Synthesized && alias.WrittenSyntax is { } written
            ? Of(written)
            : new(alias.Syntax, alias.Name,
                [.. alias.Checks.Select(check => check.WrittenSyntax).OfType<CheckClauseSyntax>()], [], isRecord: false);

    public static CheckedType? OfRecord(DeclarationSyntax? declaration) => declaration switch
    {
        RecordDeclarationSyntax { Checks.Count: > 0 } record =>
            new(record.Node, record.Name ?? "", record.Checks, record.Fields, isRecord: true),
        _ => null,
    };

    public static CheckedType? OfRecord(SyntaxNode? declaration) =>
        SyntaxView.Of(declaration) is DeclarationSyntax decl ? OfRecord(decl) : null;

    public static CheckedType? OfRecord(BoundRecordDecl? record) =>
        record is not { Checks.Length: > 0 } ? null
        : !record.Synthesized ? OfRecord(record.Syntax)
        : new(record.Syntax, record.Name,
            [.. record.Checks.Select(check => check.WrittenSyntax).OfType<CheckClauseSyntax>()],
            [.. record.Fields.Select(field => field.WrittenSyntax).OfType<FieldDeclarationSyntax>()], isRecord: true);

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
