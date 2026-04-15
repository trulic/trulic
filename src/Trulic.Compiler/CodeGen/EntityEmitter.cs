using System.Text;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.CodeGen;

/// <summary>
/// Emits entity declarations as sealed record types with identity-based equality.
/// The generated record overrides <c>Equals</c> and <c>GetHashCode</c> using only the
/// resolved identity field(s), making two instances equal when their identities match
/// regardless of other field values.
/// </summary>
public static class EntityEmitter
{
    public static string Emit(
        EntityDecl decl,
        IReadOnlyList<string> identityFields,
        IReadOnlyList<TraitDecl>? traits = null)
    {
        var sb = new StringBuilder();
        var name = decl.Name;
        var typeParamStr = decl.TypeParams.Count > 0
            ? $"<{string.Join(", ", decl.TypeParams)}>"
            : "";

        // Record parameters (positional constructor)
        var paramList = string.Join(",\n    ",
            decl.Fields.Select(f =>
            {
                var tagAttrs = EmitTagAttributes(f.Tags);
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

        // Identity-based equality overrides
        EmitEquality(sb, name, typeParamStr, identityFields, decl.Fields);

        // Validate method
        if (decl.Checks.Count > 0)
        {
            EmitValidateMethod(sb, decl);
        }

        // Example static properties
        foreach (var example in decl.Examples)
        {
            EmitExample(sb, $"{name}{typeParamStr}", example);
        }

        sb.AppendLine("}");
        return sb.ToString();
    }

    private static void EmitEquality(
        StringBuilder sb,
        string name,
        string typeParamStr,
        IReadOnlyList<string> identityFields,
        IReadOnlyList<FieldDecl> allFields)
    {
        if (identityFields.Count == 0)
            return;

        var fullName = $"{name}{typeParamStr}";

        // Override record's virtual Equals(T?) for identity-based equality
        sb.AppendLine($"    public bool Equals({fullName}? other)");
        sb.AppendLine("    {");
        sb.AppendLine("        if (other is null) return false;");
        sb.AppendLine("        if (ReferenceEquals(this, other)) return true;");

        var conditions = identityFields
            .Select(f => $"EqualityComparer<{ResolveFieldType(f, allFields)}>.Default.Equals({f}, other.{f})")
            .ToList();
        sb.AppendLine($"        return {string.Join(" && ", conditions)};");
        sb.AppendLine("    }");

        // GetHashCode based on identity field(s)
        sb.AppendLine("    public override int GetHashCode()");
        sb.AppendLine("    {");
        if (identityFields.Count == 1)
        {
            var typeName = ResolveFieldType(identityFields[0], allFields);
            sb.AppendLine($"        return EqualityComparer<{typeName}>.Default.GetHashCode({identityFields[0]});");
        }
        else if (identityFields.Count <= 8)
        {
            sb.AppendLine($"        return HashCode.Combine({string.Join(", ", identityFields)});");
        }
        else
        {
            sb.AppendLine("        var hash = new HashCode();");
            foreach (var field in identityFields)
                sb.AppendLine($"        hash.Add({field});");
            sb.AppendLine("        return hash.ToHashCode();");
        }
        sb.AppendLine("    }");
        sb.AppendLine();
    }

    private static string ResolveFieldType(string fieldName, IReadOnlyList<FieldDecl> fields)
    {
        var field = fields.FirstOrDefault(f => f.Name == fieldName);
        return field is not null ? CommonEmitter.ResolveType(field.Type) : "object";
    }

    private static void EmitAliasedTraitFields(
        StringBuilder sb, EntityDecl decl, IReadOnlyList<TraitDecl>? traits)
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

    private static void EmitValidateMethod(StringBuilder sb, EntityDecl decl)
    {
        sb.AppendLine("    public IReadOnlyList<string> Validate()");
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

    private static void EmitExample(StringBuilder sb, string entityName, ExampleBlock example)
    {
        sb.AppendLine($"    /// <summary>Example: {example.Name}{(example.Description is not null ? $" - {example.Description}" : "")}</summary>");
        sb.AppendLine($"    public static readonly {entityName} {example.Name} = new(");

        var assignments = example.Assignments.Select(a =>
        {
            var path = string.Join(".", a.Path);
            return $"        {path}: {ExpressionEmitter.Emit(a.Value)}";
        });
        sb.AppendLine(string.Join(",\n", assignments));
        sb.AppendLine("    );");
        sb.AppendLine();
    }

    private static string EmitTagAttributes(IReadOnlyList<TagApplication> tags)
    {
        if (tags.Count == 0) return "";
        var attrs = tags.Select(t =>
        {
            if (t.Args.Count == 0) return $"[{t.Name}]";
            var args = string.Join(", ", t.Args.Select(a =>
                $"{string.Join(".", a.Path)} = {ExpressionEmitter.Emit(a.Value)}"));
            return $"[{t.Name}({args})]";
        });
        return string.Join(" ", attrs) + " ";
    }
}
