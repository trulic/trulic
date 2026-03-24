using System.Text;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.CodeGen;

/// <summary>
/// Emits union and error declarations as abstract record hierarchies.
/// </summary>
public static class UnionEmitter
{
    public static string EmitUnion(UnionDecl decl)
    {
        return EmitAbstractUnion(decl.Name, decl.TypeParams, decl.Variants, decl.Doc);
    }

    public static string EmitError(ErrorDecl decl)
    {
        return EmitAbstractUnion(decl.Name, [], decl.Variants, decl.Doc);
    }

    private static string EmitAbstractUnion(
        string name,
        IReadOnlyList<string> typeParams,
        IReadOnlyList<UnionVariant> variants,
        DocComment? doc)
    {
        var sb = new StringBuilder();
        var typeParamStr = typeParams.Count > 0
            ? $"<{string.Join(", ", typeParams)}>"
            : "";

        sb.Append(CommonEmitter.EmitDocComment(doc));
        sb.AppendLine($"public abstract record {name}{typeParamStr}");
        sb.AppendLine("{");
        sb.AppendLine($"    private {name}() {{ }}");
        sb.AppendLine();

        // Emit variant records
        foreach (var variant in variants)
        {
            var variantClassName = $"{variant.Name}_";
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
                    $"{CommonEmitter.ResolveType(f.Type)} {CommonEmitter.ToCamelCase(f.Name)}"));
                var argList = string.Join(", ", variant.Fields.Select(f =>
                    CommonEmitter.ToCamelCase(f.Name)));
                sb.AppendLine($"    public static {name}{typeParamStr} {variant.Name}({paramList}) => new {variant.Name}_({argList});");
            }
            else
            {
                sb.AppendLine($"    public static readonly {name}{typeParamStr} {variant.Name} = new {variant.Name}_();");
            }
        }

        sb.AppendLine("}");
        return sb.ToString();
    }
}
