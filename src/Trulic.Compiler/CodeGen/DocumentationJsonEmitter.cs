using System.Text;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.CodeGen;

/// <summary>
/// Emits structured JSON documentation from analyzed modules.
/// v0.4: living documentation for governance tools.
/// </summary>
public static class DocumentationJsonEmitter
{
    /// <summary>
    /// Emit JSON documentation for the given modules.
    /// TODO: Migrate to System.Text.Json.Utf8JsonWriter for correctness guarantees.
    /// </summary>
    public static string Emit(
        IReadOnlyList<ModuleDecl> modules,
        AnalysisResult result,
        DateTimeOffset? timestamp = null)
    {
        _ = result; // Reserved for future use (e.g., diagnostics/graph proofs in documentation JSON)
        var ts = timestamp ?? DateTimeOffset.UtcNow;
        var sb = new StringBuilder();
        sb.AppendLine("{");
        sb.AppendLine("  \"version\": \"0.4\",");
        sb.AppendLine($"  \"generatedAt\": \"{ts:O}\",");
        sb.AppendLine("  \"modules\": [");

        for (var i = 0; i < modules.Count; i++)
        {
            EmitModule(sb, modules[i], "    ");
            if (i < modules.Count - 1)
                sb.AppendLine(",");
            else
                sb.AppendLine();
        }

        sb.AppendLine("  ]");
        sb.AppendLine("}");
        return sb.ToString();
    }

    private static void EmitModule(StringBuilder sb, ModuleDecl module, string indent)
    {
        sb.AppendLine($"{indent}{{");
        sb.AppendLine($"{indent}  \"name\": {JsonString(module.Name)},");

        if (module.Rationale is not null)
            sb.AppendLine($"{indent}  \"rationale\": {JsonString(module.Rationale.Text.Trim())},");

        // Tags
        var tags = module.Declarations.OfType<TagDecl>().ToList();
        sb.AppendLine($"{indent}  \"tags\": [");
        for (var i = 0; i < tags.Count; i++)
        {
            EmitTag(sb, tags[i], indent + "    ");
            sb.AppendLine(i < tags.Count - 1 ? "," : "");
        }
        sb.AppendLine($"{indent}  ],");

        // Types
        var types = module.Declarations.OfType<TypeAliasDecl>().ToList();
        sb.AppendLine($"{indent}  \"types\": [");
        for (var i = 0; i < types.Count; i++)
        {
            sb.Append($"{indent}    {{ \"name\": {JsonString(types[i].Name)}, \"baseType\": {JsonString(types[i].BaseType.Name)} }}");
            sb.AppendLine(i < types.Count - 1 ? "," : "");
        }
        sb.AppendLine($"{indent}  ],");

        // Unions
        var unions = module.Declarations.OfType<UnionDecl>().ToList();
        sb.AppendLine($"{indent}  \"unions\": [");
        for (var i = 0; i < unions.Count; i++)
        {
            EmitUnion(sb, unions[i], indent + "    ");
            sb.AppendLine(i < unions.Count - 1 ? "," : "");
        }
        sb.AppendLine($"{indent}  ],");

        // Errors
        var errors = module.Declarations.OfType<ErrorDecl>().ToList();
        sb.AppendLine($"{indent}  \"errors\": [");
        for (var i = 0; i < errors.Count; i++)
        {
            EmitError(sb, errors[i], indent + "    ");
            sb.AppendLine(i < errors.Count - 1 ? "," : "");
        }
        sb.AppendLine($"{indent}  ],");

        // Shapes
        var shapes = module.Declarations.OfType<ShapeDecl>().ToList();
        sb.AppendLine($"{indent}  \"shapes\": [");
        for (var i = 0; i < shapes.Count; i++)
        {
            EmitShape(sb, shapes[i], indent + "    ");
            sb.AppendLine(i < shapes.Count - 1 ? "," : "");
        }
        sb.AppendLine($"{indent}  ],");

        // Functions
        var functions = module.Declarations.OfType<FunctionDecl>().ToList();
        sb.AppendLine($"{indent}  \"functions\": [");
        for (var i = 0; i < functions.Count; i++)
        {
            EmitFunction(sb, functions[i], indent + "    ");
            sb.AppendLine(i < functions.Count - 1 ? "," : "");
        }
        sb.AppendLine($"{indent}  ]");

        sb.Append($"{indent}}}");
    }

    private static void EmitTag(StringBuilder sb, TagDecl tag, string indent)
    {
        sb.Append($"{indent}{{ \"name\": {JsonString(tag.Name)}, \"propagates\": {(tag.Propagates ? "true" : "false")}");
        if (tag.Blocks.Count > 0)
        {
            sb.Append(", \"blocks\": [");
            sb.Append(string.Join(", ", tag.Blocks.Select(JsonString)));
            sb.Append(']');
        }
        sb.Append(" }"); // keep as string - contains space
    }

    private static void EmitError(StringBuilder sb, ErrorDecl error, string indent)
    {
        sb.AppendLine($"{indent}{{");
        sb.AppendLine($"{indent}  \"name\": {JsonString(error.Name)},");
        sb.AppendLine($"{indent}  \"variants\": [");
        for (var i = 0; i < error.Variants.Count; i++)
        {
            var v = error.Variants[i];
            sb.Append($"{indent}    {{ \"name\": {JsonString(v.Name)}");
            if (v.Fields.Count > 0)
            {
                sb.Append(", \"fields\": [");
                sb.Append(string.Join(", ", v.Fields.Select(f =>
                    $"{{ \"name\": {JsonString(f.Name)}, \"type\": {JsonString(f.Type.Name)} }}")));
                sb.Append(']');
            }
            sb.Append(" }"); // keep as string - contains space
            sb.AppendLine(i < error.Variants.Count - 1 ? "," : "");
        }
        sb.AppendLine($"{indent}  ]");
        sb.Append($"{indent}}}");
    }

    private static void EmitUnion(StringBuilder sb, UnionDecl union, string indent)
    {
        sb.AppendLine($"{indent}{{");
        sb.AppendLine($"{indent}  \"name\": {JsonString(union.Name)},");
        sb.AppendLine($"{indent}  \"variants\": [");
        for (var i = 0; i < union.Variants.Count; i++)
        {
            var v = union.Variants[i];
            sb.Append($"{indent}    {{ \"name\": {JsonString(v.Name)}");
            if (v.Fields.Count > 0)
            {
                sb.Append(", \"fields\": [");
                sb.Append(string.Join(", ", v.Fields.Select(f =>
                    $"{{ \"name\": {JsonString(f.Name)}, \"type\": {JsonString(f.Type.Name)} }}")));
                sb.Append(']');
            }
            sb.Append(" }"); // keep as string - contains space
            sb.AppendLine(i < union.Variants.Count - 1 ? "," : "");
        }
        sb.AppendLine($"{indent}  ]");
        sb.Append($"{indent}}}");
    }

    private static void EmitShape(StringBuilder sb, ShapeDecl shape, string indent)
    {
        sb.AppendLine($"{indent}{{");
        sb.AppendLine($"{indent}  \"name\": {JsonString(shape.Name)},");

        // Fields
        sb.AppendLine($"{indent}  \"fields\": [");
        for (var i = 0; i < shape.Fields.Count; i++)
        {
            var f = shape.Fields[i];
            sb.Append($"{indent}    {{ \"name\": {JsonString(f.Name)}, \"type\": {JsonString(f.Type.Name)}");
            if (f.Tags.Count > 0)
            {
                sb.Append(", \"tags\": [");
                sb.Append(string.Join(", ", f.Tags.Select(t => JsonString(t.Name))));
                sb.Append(']');
            }
            sb.Append(" }"); // keep as string - contains space
            sb.AppendLine(i < shape.Fields.Count - 1 ? "," : "");
        }
        sb.AppendLine($"{indent}  ],");

        // Examples
        sb.AppendLine($"{indent}  \"examples\": [");
        for (var i = 0; i < shape.Examples.Count; i++)
        {
            sb.Append($"{indent}    {{ \"name\": {JsonString(shape.Examples[i].Name)} }}");
            sb.AppendLine(i < shape.Examples.Count - 1 ? "," : "");
        }
        sb.AppendLine($"{indent}  ],");

        // Transition graph
        if (shape.Transitions is not null)
        {
            EmitTransitionGraph(sb, shape.Transitions, indent + "  ");
            sb.AppendLine();
        }
        else
        {
            sb.AppendLine($"{indent}  \"transitionGraph\": null");
        }

        sb.Append($"{indent}}}");
    }

    private static void EmitTransitionGraph(StringBuilder sb, TransitionsBlock transitions, string indent)
    {
        sb.AppendLine($"{indent}\"transitionGraph\": {{");

        // Transitions
        sb.AppendLine($"{indent}  \"transitions\": [");
        var arrows = new List<(string Source, string Target, string Name)>();
        foreach (var entry in transitions.Entries)
        {
            foreach (var arrow in entry.Arrows)
            {
                var target = arrow.TargetVariant switch
                {
                    IdentifierExpr id => id.Name,
                    QualifiedIdentifierExpr qid => qid.Parts[qid.Parts.Count - 1],
                    _ => "Unknown"
                };
                foreach (var source in arrow.SourceVariants)
                    arrows.Add((source, target, entry.Name));
            }
        }
        for (var i = 0; i < arrows.Count; i++)
        {
            var (source, target, name) = arrows[i];
            sb.Append($"{indent}    {{ \"from\": {JsonString(source)}, \"to\": {JsonString(target)}, \"name\": {JsonString(name)} }}");
            sb.AppendLine(i < arrows.Count - 1 ? "," : "");
        }
        sb.AppendLine($"{indent}  ],");

        // Forbidden
        sb.AppendLine($"{indent}  \"forbidden\": [");
        var forbiddenList = new List<(string Source, string Target, string? Reason)>();
        foreach (var f in transitions.Forbidden)
        {
            foreach (var source in f.SourceVariants)
                forbiddenList.Add((source, f.TargetVariant, f.Because));
        }
        for (var i = 0; i < forbiddenList.Count; i++)
        {
            var (source, target, reason) = forbiddenList[i];
            sb.Append($"{indent}    {{ \"from\": {JsonString(source)}, \"to\": {JsonString(target)}");
            if (reason is not null)
                sb.Append($", \"reason\": {JsonString(reason)}");
            sb.Append(" }"); // keep as string - contains space
            sb.AppendLine(i < forbiddenList.Count - 1 ? "," : "");
        }
        sb.AppendLine($"{indent}  ]");

        sb.Append($"{indent}}}");
    }

    private static void EmitFunction(StringBuilder sb, FunctionDecl func, string indent)
    {
        sb.AppendLine($"{indent}{{");
        sb.AppendLine($"{indent}  \"name\": {JsonString(func.Name)},");
        sb.AppendLine($"{indent}  \"kind\": {JsonString(func.Kind.ToString().ToLowerInvariant())},");
        sb.AppendLine($"{indent}  \"returns\": {JsonString(func.ReturnType.Name)},");

        // Fulfills from function and verify blocks
        var allFulfills = func.Fulfills.Concat(func.VerifyBlocks.SelectMany(v => v.Fulfills)).Distinct().ToList();
        if (allFulfills.Count > 0)
        {
            sb.Append($"{indent}  \"fulfills\": [");
            sb.Append(string.Join(", ", allFulfills.Select(JsonString)));
            sb.AppendLine("],");
        }

        // Verifications
        sb.AppendLine($"{indent}  \"verifications\": [");
        for (var i = 0; i < func.VerifyBlocks.Count; i++)
        {
            var v = func.VerifyBlocks[i];
            sb.Append($"{indent}    {{ \"name\": {JsonString(v.Name)}, \"assertions\": {v.Assertions.Count}");
            if (v.Fulfills.Count > 0)
            {
                sb.Append(", \"fulfills\": [");
                sb.Append(string.Join(", ", v.Fulfills.Select(JsonString)));
                sb.Append(']');
            }
            sb.Append(" }"); // keep as string - contains space
            sb.AppendLine(i < func.VerifyBlocks.Count - 1 ? "," : "");
        }
        sb.AppendLine($"{indent}  ]");

        sb.Append($"{indent}}}");
    }

    private static string JsonString(string value)
    {
        return "\"" + value
            .Replace("\\", "\\\\")
            .Replace("\"", "\\\"")
            .Replace("\n", "\\n")
            .Replace("\r", "\\r")
            .Replace("\t", "\\t") + "\"";
    }
}
