using System.Text;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.CodeGen;

/// <summary>
/// Emits projection declarations as reducer classes with <c>Initial</c> and
/// <c>Apply</c>. A projection and its state shape share a name by convention
/// (see the language reference §3.14), so the reducer is emitted as a
/// separate <c><![CDATA[<Name>Projection]]></c> class to avoid colliding with
/// the state record.
/// </summary>
public static class ProjectionEmitter
{
    public static string Emit(ProjectionDecl decl)
    {
        var sb = new StringBuilder();
        var stateType = decl.Name;
        var className = EmittedTypeNames.ForProjection(decl.Name);
        var eventType = CommonEmitter.ResolveType(decl.EventUnion);

        sb.AppendLine(CommonEmitter.CoverageExclusionAttribute);
        sb.AppendLine($"public static class {className}");
        sb.AppendLine("{");

        // Initial state. The parser models `init { ... }` as a block whose
        // trailing expression is a ConstructExpr of the marker type `_Init`
        // carrying the field assignments; re-emit those as constructor
        // arguments of the state record.
        sb.AppendLine($"    public static {stateType} Initial => new {stateType}({EmitInitArgs(decl.Name, decl.InitBlock)});");
        sb.AppendLine();

        // Apply is a (state, event) -> state fold. It is emitted as a switch
        // *statement* rather than a switch expression because each handler
        // body is a statement block (it ends in `return`), which is not a
        // valid switch-expression arm.
        sb.AppendLine($"    public static {stateType} Apply({stateType} state, {eventType} @event)");
        sb.AppendLine("    {");
        sb.AppendLine("        switch (@event)");
        sb.AppendLine("        {");

        foreach (var handler in decl.Handlers)
        {
            sb.AppendLine($"            case {CommonEmitter.VariantBackingType($"{eventType}.{handler.EventVariantName}")} {handler.BindingName}:");
            sb.AppendLine("            {");
            sb.Append(ExpressionEmitter.EmitBlock(handler.Body, "                "));
            sb.AppendLine("            }");
        }

        sb.AppendLine("            default:");
        sb.AppendLine("                return state;");
        sb.AppendLine("        }");
        sb.AppendLine("    }");
        sb.AppendLine("}");

        return sb.ToString();
    }

    private static string EmitInitArgs(string stateTypeName, Block initBlock)
    {
        if (initBlock.TrailingExpr is not ConstructExpr ctor)
            return "";
        return string.Join(", ", ctor.Assignments.Select(a =>
        {
            // #502: the init block constructs the state shape — coerce each
            // value to the state field's declared type (date/uuid string
            // literals, Bytes/typed list literals), like any construct.
            var fieldType = a.Path.Count == 1
                ? ExpressionEmitter.LookupFieldType(stateTypeName, a.Path[0])
                : null;
            return $"{string.Join(".", a.Path)}: {ExpressionEmitter.EmitCoerced(a.Value, fieldType)}";
        }));
    }
}
