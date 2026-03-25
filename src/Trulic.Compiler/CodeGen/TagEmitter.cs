using System.Text;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.CodeGen;

/// <summary>
/// Emits tag declarations as C# Attribute classes.
/// V0.1: metadata-only attributes with no runtime behavior.
/// </summary>
public static class TagEmitter
{
    public static string Emit(TagDecl decl)
    {
        var sb = new StringBuilder();
        var name = decl.Name;
        var attrTargets = BuildAttributeTargets(decl.Blocks);

        sb.AppendLine($"[AttributeUsage({attrTargets}, AllowMultiple = false)]");

        if (decl.Fields.Count > 0)
        {
            var paramList = string.Join(", ", decl.Fields.Select(f =>
                $"{CommonEmitter.ResolveType(f.Type)} {CommonEmitter.ToCamelCase(f.Name)}"));
            var propAssignments = decl.Fields.Select(f =>
                $"    public {CommonEmitter.ResolveType(f.Type)} {f.Name} {{ get; }} = {CommonEmitter.ToCamelCase(f.Name)};");

            sb.AppendLine($"public sealed class {name}Attribute({paramList}) : Attribute");
            sb.AppendLine("{");
            foreach (var prop in propAssignments)
                sb.AppendLine(prop);
            if (decl.Propagates)
            {
                sb.AppendLine();
                sb.AppendLine("    public bool Propagates => true;");
            }
            sb.AppendLine("}");
        }
        else
        {
            sb.AppendLine($"public sealed class {name}Attribute : Attribute");
            sb.AppendLine("{");
            if (decl.Propagates)
                sb.AppendLine("    public bool Propagates => true;");
            sb.AppendLine("}");
        }

        return sb.ToString();
    }

    private static string BuildAttributeTargets(IReadOnlyList<string> blocks)
    {
        if (blocks.Count == 0)
            return "AttributeTargets.Property | AttributeTargets.Class";

        var targets = blocks.Select(b => b.ToLowerInvariant() switch
        {
            "shape" or "shapes" => "AttributeTargets.Class",
            "field" or "fields" => "AttributeTargets.Property",
            "function" or "functions" => "AttributeTargets.Method",
            _ => "AttributeTargets.All"
        }).Distinct();

        return string.Join(" | ", targets);
    }
}
