using System.Text;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.CodeGen;

/// <summary>
/// Emits shape declarations as sealed record types with trait implementations and examples.
/// </summary>
public static class ShapeEmitter
{
    public static string Emit(ShapeDecl decl, IReadOnlyList<TraitDecl>? traits = null, IReadOnlyDictionary<string, TagDecl>? tagDecls = null)
    {
        var sb = new StringBuilder();
        var name = decl.Name;
        var typeParamStr = decl.TypeParams.Count > 0
            ? $"<{string.Join(", ", decl.TypeParams)}>"
            : "";

        // Record parameters
        var paramList = string.Join(",\n    ",
            decl.Fields.Select(f =>
            {
                var tagAttrs = EmitTagAttributes(f.Tags, tagDecls);
                return $"{tagAttrs}{CommonEmitter.ResolveType(f.Type)} {f.Name}";
            }));

        // Base types (traits)
        var baseTypes = decl.TraitImpls.Select(t => $"I{t.Name}").ToList();
        var baseClause = baseTypes.Count > 0
            ? $" : {string.Join(", ", baseTypes)}"
            : "";

        sb.Append(CommonEmitter.EmitDocComment(decl.Doc));
        sb.AppendLine($"public sealed record {name}{typeParamStr}(");
        sb.AppendLine($"    {paramList}){baseClause}");
        sb.AppendLine("{");

        // Explicit interface implementations for aliased trait fields
        EmitAliasedTraitFields(sb, decl, traits);

        // Validate method
        if (decl.Checks.Count > 0)
        {
            EmitValidateMethod(sb, decl);
        }

        // Example static properties
        foreach (var example in decl.Examples)
        {
            EmitExample(sb, name, example);
        }

        sb.AppendLine("}");
        return sb.ToString();
    }

    private static void EmitAliasedTraitFields(
        StringBuilder sb, ShapeDecl decl, IReadOnlyList<TraitDecl>? traits)
    {
        if (traits is null || decl.ImplementBlocks.Count == 0)
            return;

        var traitLookup = traits.ToDictionary(t => t.Name);

        foreach (var impl in decl.ImplementBlocks)
        {
            if (!traitLookup.TryGetValue(impl.TraitName, out var trait))
                continue;

            var traitFieldTypes = trait.Fields.ToDictionary(f => f.Name, f => f.Type);

            foreach (var mapping in impl.Mappings)
            {
                if (!traitFieldTypes.TryGetValue(mapping.TraitField, out var fieldType))
                    continue;

                var csharpType = CommonEmitter.ResolveType(fieldType);
                var sourcePath = string.Join(".", mapping.SourcePath);
                sb.AppendLine($"    {csharpType} I{impl.TraitName}.{mapping.TraitField} => {sourcePath};");
            }
        }
    }

    private static void EmitValidateMethod(StringBuilder sb, ShapeDecl decl)
    {
        sb.AppendLine($"    public IReadOnlyList<string> Validate()");
        sb.AppendLine("    {");
        sb.AppendLine("        var errors = new List<string>();");
        foreach (var check in decl.Checks)
        {
            var condition = ExpressionEmitter.Emit(check.Condition);
            var message = CommonEmitter.EscapeStringLiteral(check.Because ?? "Validation failed");
            sb.AppendLine($"        if (!({condition})) errors.Add(\"{message}\");");
        }
        sb.AppendLine("        return errors;");
        sb.AppendLine("    }");
        sb.AppendLine();
    }

    private static void EmitExample(StringBuilder sb, string shapeName, ExampleBlock example)
    {
        sb.AppendLine($"    /// <summary>Example: {example.Name}{(example.Description is not null ? $" - {example.Description}" : "")}</summary>");
        sb.AppendLine($"    public static readonly {shapeName} {example.Name} = new(");

        var assignments = example.Assignments.Select(a =>
        {
            var path = string.Join(".", a.Path);
            return $"        {path}: {ExpressionEmitter.Emit(a.Value)}";
        });
        sb.AppendLine(string.Join(",\n", assignments));
        sb.AppendLine("    );");
        sb.AppendLine();
    }

    private static string EmitTagAttributes(IReadOnlyList<TagApplication> tags, IReadOnlyDictionary<string, TagDecl>? tagDecls = null)
    {
        if (tags.Count == 0) return "";
        var parts = new List<string>();
        foreach (var t in tags)
        {
            // Unified TrulicTag attribute (carries governance metadata at runtime)
            var trulicArgs = new List<string> { $"\"{t.Name}\"" };
            if (tagDecls != null && tagDecls.TryGetValue(t.Name, out var decl))
            {
                if (decl.Propagates)
                    trulicArgs.Add("Propagates = true");
                if (decl.Blocks.Count > 0)
                {
                    var blocksLiteral = string.Join(", ", decl.Blocks.Select(b => $"\"{b}\""));
                    trulicArgs.Add($"Blocks = new[] {{ {blocksLiteral} }}");
                }
            }
            parts.Add($"[property: TrulicTag({string.Join(", ", trulicArgs)})]");

            // Per-tag attribute (supports custom fields and typed construction)
            if (t.Args.Count == 0)
                parts.Add($"[{t.Name}]");
            else
            {
                var args = string.Join(", ", t.Args.Select(a =>
                    $"{string.Join(".", a.Path)} = {ExpressionEmitter.Emit(a.Value)}"));
                parts.Add($"[{t.Name}({args})]");
            }
        }
        return string.Join(" ", parts) + " ";
    }
}
