using System.Text;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.CodeGen;

/// <summary>
/// Emits union and error declarations as abstract record hierarchies.
/// </summary>
public static class UnionEmitter
{
    public static string EmitUnion(UnionDecl decl, bool isDomainEvent = false, ParserEmitter.Registry? parserRegistry = null)
    {
        var parsers = parserRegistry is not null ? ParserEmitter.EmitMembers(decl, parserRegistry) : null;
        return EmitAbstractUnion(decl.Name, decl.TypeParams, decl.Variants, decl.Doc, isDomainEvent, parsers);
    }

    public static string EmitError(ErrorDecl decl)
    {
        // Errors are never IDomainEvent — they are only ever returned via Result.Error,
        // never carried in DomainOutcome.Intents.
        return EmitAbstractUnion(decl.Name, [], decl.Variants, decl.Doc, isDomainEvent: false, extraMembers: null);
    }

    private static string EmitAbstractUnion(
        string name,
        IReadOnlyList<string> typeParams,
        IReadOnlyList<UnionVariant> variants,
        DocComment? doc,
        bool isDomainEvent,
        string? extraMembers)
    {
        var sb = new StringBuilder();
        var typeParamStr = typeParams.Count > 0
            ? $"<{string.Join(", ", typeParams)}>"
            : "";

        sb.Append(CommonEmitter.EmitXmlDocWithRemarks(doc, BuildRemarks(variants)));
        var baseList = isDomainEvent ? " : IDomainEvent" : "";
        sb.AppendLine($"public abstract record {name}{typeParamStr}{baseList}");
        sb.AppendLine("{");
        sb.AppendLine($"    private {name}() {{ }}");
        sb.AppendLine();

        // Emit variant records, each with its own per-variant <summary> so
        // hovering on the inner type in the IDE surfaces the variant doc
        // (e.g. `Draft — Customer is still editing.`). Uses the
        // XML-escaping helper so a variant doc containing `<`, `&`, or
        // `>` (e.g. `List<T>`) can't break the host compilation.
        foreach (var variant in variants)
        {
            var variantClassName = $"{variant.Name}_";
            sb.Append(CommonEmitter.EmitXmlDocWithRemarks(variant.Doc, [], "    "));
            if (variant.Fields.Count > 0)
            {
                var fields = string.Join(", ", variant.Fields.Select(f =>
                    $"{CommonEmitter.ResolveType(f.Type)} {f.Name}"));
                sb.AppendLine($"    public sealed record {variantClassName}({fields}) : {name}{typeParamStr};");
            }
            else
            {
                sb.AppendLine($"    public sealed record {variantClassName}() : {name}{typeParamStr};");
            }
        }

        sb.AppendLine();

        // Emit static factory members
        foreach (var variant in variants)
        {
            if (variant.Fields.Count > 0)
            {
                var paramList = string.Join(", ", variant.Fields.Select(f =>
                    $"{CommonEmitter.ResolveType(f.Type)} {CommonEmitter.EscapeCSharpIdentifier(CommonEmitter.ToCamelCase(f.Name))}"));
                var argList = string.Join(", ", variant.Fields.Select(f =>
                    CommonEmitter.EscapeCSharpIdentifier(CommonEmitter.ToCamelCase(f.Name))));
                sb.AppendLine($"    public static {name}{typeParamStr} {variant.Name}({paramList}) => new {variant.Name}_({argList});");
            }
            else
            {
                sb.AppendLine($"    public static readonly {name}{typeParamStr} {variant.Name} = new {variant.Name}_();");
            }
        }

        // Accumulating boundary parsers (#269/#270)
        if (extraMembers is not null)
        {
            sb.AppendLine();
            sb.Append(extraMembers);
        }

        sb.AppendLine("}");
        return sb.ToString();
    }

    /// <summary>Build the parent type's <c>&lt;remarks&gt;</c> Variants
    /// section. Each variant becomes a bullet of the form
    /// <c>&lt;c&gt;Name(field: T)&lt;/c&gt; — variant doc</c>, so consumers
    /// hovering the union see the full enum at a glance.</summary>
    private static IReadOnlyList<RemarksSection> BuildRemarks(IReadOnlyList<UnionVariant> variants) =>
    [
        new RemarksBulletSection(
            "Variants",
            [.. variants.Select(v => new RemarkBullet(
                FormatVariantSignature(v),
                v.Doc?.Text.Trim().Replace('\n', ' ') ?? ""))]),
    ];

    private static string FormatVariantSignature(UnionVariant variant)
    {
        if (variant.Fields.Count == 0) return variant.Name;
        var fields = string.Join(", ",
            variant.Fields.Select(f => $"{f.Name}: {CommonEmitter.ResolveType(f.Type)}"));
        return $"{variant.Name}({fields})";
    }
}
