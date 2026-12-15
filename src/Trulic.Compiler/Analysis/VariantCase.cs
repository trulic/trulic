using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Analysis;

/// <summary>One field of a <see cref="VariantCase"/> (a union or error payload field, or a synthesized field such as
/// <c>Unexpected.Message</c>).</summary>
internal sealed record VariantField(
    string Name,
    WrittenType Type,
    IReadOnlyList<TagApplicationSyntax> Tags,
    string? Doc,
    SourceLocation Location,
    SourceLocation? End = null,
    FieldDeclarationSyntax? Syntax = null)
{
    public IReadOnlyList<string> TagNames => Tags.Count == 0 ? [] : [.. Tags.Select(t => t.Name ?? "")];

    public static VariantField Of(FieldDeclarationSyntax field) =>
        new(
            field.Name ?? "",
            field.Type is { } t ? WrittenType.Of(t) : WrittenType.Simple("", field.Location),
            field.Tags,
            field.Doc?.Text,
            field.Location,
            field.End,
            field);
}

/// <summary>One case of a <see cref="VariantDomain"/>: a declared union/error variant, a type-union case, an enum
/// member, an alias rejection kind, or an injected <c>Unexpected</c> case.</summary>
internal sealed record VariantCase(
    string Name,
    IReadOnlyList<VariantField> Fields,
    string? Doc,
    SourceLocation Location,
    SourceLocation? End = null,
    WrittenType? TypeCase = null,
    UnionVariantSyntax? Syntax = null)
{
    public static VariantCase Of(UnionVariantSyntax variant) =>
        new(
            variant.Name ?? "",
            variant.Fields.Count == 0 ? [] : [.. variant.Fields.Select(VariantField.Of)],
            variant.Doc?.Text,
            variant.Location,
            variant.End,
            TypeCase: null,
            Syntax: variant);

    public static VariantCase OfEnumMember(EnumMemberSyntax member) =>
        new(member.Name ?? "", [], member.Doc?.Text, member.Location, member.End);

    public static VariantCase OfTypeCase(TypeReferenceSyntax typeCase)
    {
        var written = WrittenType.Of(typeCase);
        return new VariantCase(
            typeCase.UnqualifiedName(),
            [],
            null,
            typeCase.Location,
            typeCase.End,
            TypeCase: written);
    }
}
