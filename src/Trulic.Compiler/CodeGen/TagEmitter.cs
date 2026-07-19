using System.Text;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.CodeGen;

/// <summary>
/// Emits tag declarations as C# Attribute classes with full governance metadata.
/// </summary>
public static class TagEmitter
{
    public static string Emit(TagDecl decl)
    {
        var sb = new StringBuilder();
        var name = decl.Name;

        sb.AppendLine("[AttributeUsage(AttributeTargets.Property | AttributeTargets.Parameter | AttributeTargets.Class, AllowMultiple = false)]");
        sb.AppendLine(CommonEmitter.CoverageExclusionAttribute);

        if (decl.Fields.Count > 0)
        {
            var paramList = string.Join(", ", decl.Fields.Select(f =>
                $"{CommonEmitter.ResolveType(f.Type)} {CommonEmitter.ToCamelCase(f.Name)}"));
            var propAssignments = decl.Fields.Select(f =>
                $"    public {CommonEmitter.ResolveType(f.Type)} {f.Name} {{ get; }} = {CommonEmitter.ToCamelCase(f.Name)};");

            sb.AppendLine($"public sealed class {EmittedTypeNames.ForTag(name)}({paramList}) : Attribute");
            sb.AppendLine("{");
            foreach (var prop in propAssignments)
                sb.AppendLine(prop);
            if (decl.Propagates)
            {
                sb.AppendLine();
                sb.AppendLine("    public bool Propagates => true;");
            }
            if (decl.Blocks.Count > 0)
            {
                var blocksLiteral = string.Join(", ", decl.Blocks.Select(b => $"\"{b}\""));
                sb.AppendLine();
                sb.AppendLine($"    public string[] Blocks => new[] {{ {blocksLiteral} }};");
            }
            sb.AppendLine("}");
        }
        else
        {
            sb.AppendLine($"public sealed class {EmittedTypeNames.ForTag(name)} : Attribute");
            sb.AppendLine("{");
            if (decl.Propagates)
                sb.AppendLine("    public bool Propagates => true;");
            if (decl.Blocks.Count > 0)
            {
                var blocksLiteral = string.Join(", ", decl.Blocks.Select(b => $"\"{b}\""));
                sb.AppendLine($"    public string[] Blocks => new[] {{ {blocksLiteral} }};");
            }
            sb.AppendLine("}");
        }

        return sb.ToString();
    }
}
