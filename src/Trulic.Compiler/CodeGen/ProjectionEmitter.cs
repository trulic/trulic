using System.Text;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.CodeGen;

/// <summary>
/// Emits projection declarations as reducer classes with Apply and Initial.
/// </summary>
public static class ProjectionEmitter
{
    public static string Emit(ProjectionDecl decl)
    {
        var sb = new StringBuilder();
        var name = decl.Name;
        var eventType = CommonEmitter.ResolveType(decl.EventUnion);

        sb.AppendLine($"public static class {name}");
        sb.AppendLine("{");

        // Initial property from init block
        sb.AppendLine($"    public static {name}State Initial => new(");
        sb.Append(ExpressionEmitter.EmitBlock(decl.InitBlock, "        "));
        sb.AppendLine("    );");
        sb.AppendLine();

        // Apply method with switch expression over event variants
        sb.AppendLine($"    public static {name}State Apply({name}State state, {eventType} @event) => @event switch");
        sb.AppendLine("    {");

        foreach (var handler in decl.Handlers)
        {
            var variantPattern = $"{eventType}.{handler.EventVariantName}_ {handler.BindingName}";
            sb.AppendLine($"        {variantPattern} =>");
            sb.AppendLine("        {");
            sb.Append(ExpressionEmitter.EmitBlock(handler.Body, "            "));
            sb.AppendLine("        },");
        }

        sb.AppendLine($"        _ => state,");
        sb.AppendLine("    };");
        sb.AppendLine("}");

        return sb.ToString();
    }
}
