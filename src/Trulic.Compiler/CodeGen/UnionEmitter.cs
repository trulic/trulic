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
        var baseTypes = new List<string>();
        if (isDomainEvent) baseTypes.Add(EmittedTypeNames.IDomainEvent);
        baseTypes.Add($"{EmittedFrameworkTypeNames.IComparable}<{name}{typeParamStr}>");
        var baseList = $" : {string.Join(", ", baseTypes)}";
        sb.AppendLine(CommonEmitter.CoverageExclusionAttribute);
        sb.AppendLine($"public abstract record {name}{typeParamStr}{baseList}");
        sb.AppendLine("{");
        sb.AppendLine($"    private {name}() {{ }}");
        sb.AppendLine();

        // Emit the backing records inside a nested `Variants` holder (#402).
        // Decorating the bare name with a trailing `_` (the old scheme) leaked a
        // codegen detail into extern-impl pattern matches and error messages;
        // nesting keeps the declared variant name free for the public factory
        // member while giving the backing type a non-leaking, fully-qualified
        // home (`Union.Variants.Name`). The records carry no type parameters of
        // their own — `Variants` is nested in the (possibly generic) union, so
        // the enclosing type's parameters are already in scope and the backing
        // type closes over them via `Union<T>.Variants.Name`. Each record keeps
        // its per-variant <summary> so hovering the inner type in the IDE still
        // surfaces the variant doc; the XML-escaping helper guards docs
        // containing `<`, `&`, or `>`.
        sb.AppendLine("    /// <summary>");
        sb.AppendLine("    /// Backing records for each variant. Nested so the public surface —");
        sb.AppendLine("    /// factory members and <c>match</c> patterns — uses the declared");
        sb.AppendLine("    /// variant name (<c>Name</c>), never a decorated codegen detail.");
        sb.AppendLine("    /// </summary>");
        sb.AppendLine("    public static class Variants");
        sb.AppendLine("    {");
        foreach (var variant in variants)
        {
            sb.Append(CommonEmitter.EmitXmlDocWithRemarks(variant.Doc, [], "        "));
            if (variant.Fields.Count > 0)
            {
                var fields = string.Join(", ", variant.Fields.Select(f =>
                    $"{CommonEmitter.ResolveType(f.Type)} {f.Name}"));
                sb.AppendLine($"        public sealed record {variant.Name}({fields}) : {name}{typeParamStr}");
                sb.AppendLine("        {");
                CommonEmitter.EmitInstantNormalization(sb, variant.Fields, indent: "            ");
                var variantFields = variant.Fields.Select(f => f.Name).ToList();
                CommonEmitter.EmitValueEquality(
                    sb, variant.Name, variantFields, derived: true, indent: "            ");
                CommonEmitter.EmitValueRendering(
                    sb, variantFields, derived: true, indent: "            ");
                sb.AppendLine("        }");
            }
            else
            {
                sb.AppendLine($"        public sealed record {variant.Name}() : {name}{typeParamStr};");
            }
        }

        sb.AppendLine("    }");

        sb.AppendLine();

        EmitComparison(sb, name + typeParamStr, variants);
        sb.AppendLine();

        // Emit static factory members — these keep the declared variant name and
        // construct the nested backing record.
        foreach (var variant in variants)
        {
            if (variant.Fields.Count > 0)
            {
                var paramList = string.Join(", ", variant.Fields.Select(f =>
                    $"{CommonEmitter.ResolveType(f.Type)} {CommonEmitter.EscapeCSharpIdentifier(CommonEmitter.ToCamelCase(f.Name))}"));
                var argList = string.Join(", ", variant.Fields.Select(f =>
                    CommonEmitter.EscapeCSharpIdentifier(CommonEmitter.ToCamelCase(f.Name))));
                sb.AppendLine($"    public static {name}{typeParamStr} {variant.Name}({paramList}) => new Variants.{variant.Name}({argList});");
            }
            else
            {
                sb.AppendLine($"    public static readonly {name}{typeParamStr} {variant.Name} = new Variants.{variant.Name}();");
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

    private static void EmitComparison(
        StringBuilder sb, string typeName, IReadOnlyList<UnionVariant> variants)
    {
        sb.AppendLine();
        sb.AppendLine($"    int {EmittedFrameworkTypeNames.IComparable}<{typeName}>.CompareTo({typeName}? other)");
        sb.AppendLine("    {");
        sb.AppendLine("        if (other is null) return 1;");
        sb.AppendLine("        var leftRank = this switch");
        sb.AppendLine("        {");
        for (var i = 0; i < variants.Count; i++)
            sb.AppendLine($"            Variants.{variants[i].Name} _ => {i},");
        sb.AppendLine($"            _ => throw new {EmittedFrameworkTypeNames.InvalidOperationException}()\n        }};");
        sb.AppendLine("        var rightRank = other switch");
        sb.AppendLine("        {");
        for (var i = 0; i < variants.Count; i++)
            sb.AppendLine($"            Variants.{variants[i].Name} _ => {i},");
        sb.AppendLine($"            _ => throw new {EmittedFrameworkTypeNames.InvalidOperationException}()\n        }};");
        sb.AppendLine("        if (leftRank != rightRank) return leftRank < rightRank ? -1 : 1;");
        sb.AppendLine("        return (this, other) switch");
        sb.AppendLine("        {");
        for (var i = 0; i < variants.Count; i++)
        {
            var variant = variants[i];
            sb.AppendLine($"            (Variants.{variant.Name} left, Variants.{variant.Name} right) => CompareVariant{i}(left, right),");
        }
        sb.AppendLine("            _ => 0\n        };");

        for (var variantIndex = 0; variantIndex < variants.Count; variantIndex++)
        {
            var variant = variants[variantIndex];
            sb.AppendLine();
            sb.AppendLine($"        static int CompareVariant{variantIndex}(Variants.{variant.Name} left, Variants.{variant.Name} right)");
            sb.AppendLine("        {");
            for (var i = 0; i < variant.Fields.Count; i++)
            {
                var field = variant.Fields[i];
                var local = $"comparison{i}";
                sb.AppendLine($"            var {local} = {CommonEmitter.OrderingCall(null, $"left.{field.Name}", $"right.{field.Name}")};");
                sb.AppendLine($"            if ({local} != 0) return {local};");
            }
            sb.AppendLine("            return 0;");
            sb.AppendLine("        }");
        }
        sb.AppendLine("    }");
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
