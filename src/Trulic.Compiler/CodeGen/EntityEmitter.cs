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
        IReadOnlyList<TraitDecl>? traits = null,
        IReadOnlyDictionary<string, TagDecl>? tagDecls = null,
        ParserEmitter.Registry? parserRegistry = null,
        IReadOnlyList<CheckClause>? docChecks = null)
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
                var tagAttrs = CommonEmitter.EmitFieldTagAttributes(f.Tags, tagDecls);
                return $"{tagAttrs}{CommonEmitter.ResolveType(f.Type)} {f.Name}";
            }));

        // Base types (traits)
        var baseTypes = decl.TraitImpls.Select(t => EmittedTypeNames.ForTrait(t.Name)).ToList();
        var baseClause = baseTypes.Count > 0
            ? $" : {string.Join(", ", baseTypes)}"
            : "";

        sb.Append(CommonEmitter.EmitXmlDocWithRemarks(decl.Doc, BuildRemarks(decl, identityFields, docChecks)));
        sb.AppendLine(CommonEmitter.CoverageExclusionAttribute);
        sb.AppendLine($"public sealed record {name}{typeParamStr}(");
        sb.AppendLine($"    {paramList}){baseClause}");
        sb.AppendLine("{");

        // Explicit interface implementations for aliased trait fields
        EmitAliasedTraitFields(sb, decl, traits);

        // Identity-based equality overrides — skipped when identity resolution failed
        // (semantic analysis will have already reported a diagnostic). Falling back to
        // the record's default structural equality keeps the emitted C# compilable even
        // for invalid entities, so the user sees the semantic error, not a codegen crash.
        if (identityFields.Count > 0)
        {
            EmitEquality(sb, name, typeParamStr, identityFields, decl.Fields);
        }

        // Validate method
        if (decl.Checks.Count > 0)
        {
            EmitValidateMethod(sb, decl);
        }

        // Example static properties. Emit with the full parameterized name
        // (e.g. Page<T>, not Page) so examples on generic entities compile.
        var exampleTypeName = $"{name}{typeParamStr}";
        foreach (var example in decl.Examples)
        {
            EmitExample(sb, exampleTypeName, example, decl.Fields);
        }

        // Accumulating boundary parsers (#269/#270)
        if (parserRegistry is not null && ParserEmitter.EmitMembers(decl, parserRegistry) is { } parsers)
        {
            sb.AppendLine();
            sb.Append(parsers);
        }

        sb.AppendLine("}");
        return sb.ToString();
    }

    /// <summary>Build the <c>&lt;remarks&gt;</c> sections for an entity:
    /// the identity field(s) (inline), constraint checks, named examples,
    /// and a one-line summary per declared (and forbidden) transition. The
    /// transition summary uses unicode arrows so the IDE renders them
    /// readably without needing Mermaid support.</summary>
    private static List<RemarksSection> BuildRemarks(
        EntityDecl decl,
        IReadOnlyList<string> identityFields,
        IReadOnlyList<CheckClause>? docChecks)
    {
        var sections = new List<RemarksSection>();
        if (identityFields.Count > 0)
        {
            sections.Add(new RemarksInlineSection(
                "Identity",
                string.Join(", ", identityFields)));
        }
        sections.Add(new RemarksBulletSection(
            "Constraints",
            [.. (docChecks ?? decl.Checks).Select(c => new RemarkBullet(null, CommonEmitter.FormatCheckClauseForDoc(c)))]));
        sections.Add(new RemarksBulletSection(
            "Examples",
            [.. decl.Examples.Select(e => new RemarkBullet(e.Name, e.Description ?? ""))]));
        if (decl.Transitions is not null)
        {
            var bullets = new List<RemarkBullet>();
            foreach (var entry in decl.Transitions.Entries)
            {
                // Render the transition signature with its declared
                // parameters so the IDE tooltip matches the method
                // `TransitionEmitter` actually generates — `Pay()` is
                // misleading for a transition declared as `Pay(amount:
                // Money)`.
                var paramList = entry.Params.Count == 0
                    ? ""
                    : string.Join(", ",
                        entry.Params.Select(p => $"{p.Name}: {CommonEmitter.ResolveType(p.Type)}"));
                var signature = $"{entry.Name}({paramList})";
                foreach (var arrow in entry.Arrows)
                {
                    var sources = string.Join(" | ", arrow.SourceVariants);
                    var target = CommonEmitter.ResolveVariantName(arrow.TargetVariant);
                    bullets.Add(new RemarkBullet(
                        signature,
                        $"{sources} → {target}"));
                }
            }
            foreach (var forbidden in decl.Transitions.Forbidden)
            {
                var sources = string.Join(" | ", forbidden.SourceVariants);
                var head = $"forbidden: {sources} → {forbidden.TargetVariant}";
                bullets.Add(new RemarkBullet(
                    null,
                    forbidden.Because is null ? head : $"{head} — {forbidden.Because}"));
            }
            sections.Add(new RemarksBulletSection("Transitions", bullets));
        }
        return sections;
    }

    private static void EmitEquality(
        StringBuilder sb,
        string name,
        string typeParamStr,
        IReadOnlyList<string> identityFields,
        IReadOnlyList<FieldDecl> allFields)
    {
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

        // GetHashCode based on identity field(s). HashCode.Combine and HashCode.Add
        // already hash their inputs via value?.GetHashCode() ?? 0, so passing the
        // field directly is both null-safe and avoids double-hashing. The single-
        // field branch cannot use HashCode.Combine (which adds diffusion overhead
        // for one value), so it routes through EqualityComparer<T>.Default to stay
        // null-safe and consistent with the Equals implementation above.
        // HashCode.Combine has overloads up to 8 arguments, so composite keys with
        // more than 8 identity fields use HashCode.Add via a HashCode builder.
        sb.AppendLine("    public override int GetHashCode()");
        sb.AppendLine("    {");
        if (identityFields.Count == 1)
        {
            var field = identityFields[0];
            var fieldType = ResolveFieldType(field, allFields);
            sb.AppendLine($"        return EqualityComparer<{fieldType}>.Default.GetHashCode({field}!);");
        }
        else if (identityFields.Count <= 8)
        {
            sb.AppendLine($"        return HashCode.Combine({string.Join(", ", identityFields)});");
        }
        else
        {
            sb.AppendLine("        var hash = new HashCode();");
            foreach (var f in identityFields)
            {
                sb.AppendLine($"        hash.Add({f});");
            }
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

    private static void EmitExample(StringBuilder sb, string entityName, ExampleBlock example,
        IReadOnlyList<FieldDecl> fields)
    {
        // Name/description flow into an XML `<summary>`; route both through the
        // XML-escape helper (#503) so a `<`, `>`, or `&` cannot produce malformed
        // generated doc comments.
        var exampleDesc = example.Description is not null
            ? $" - {CommonEmitter.EscapeXmlText(example.Description)}"
            : "";
        sb.AppendLine($"    /// <summary>Example: {CommonEmitter.EscapeXmlText(example.Name)}{exampleDesc}</summary>");
        sb.AppendLine($"    public static readonly {entityName} {example.Name} = new(");

        var assignments = example.Assignments.Select(a =>
        {
            var path = string.Join(".", a.Path);
            var fieldType = a.Path.Count == 1
                ? fields.FirstOrDefault(f => f.Name == a.Path[0])?.Type
                : null;
            return $"        {path}: {ExpressionEmitter.EmitCoerced(a.Value, fieldType)}";
        });
        sb.AppendLine(string.Join(",\n", assignments));
        sb.AppendLine("    );");
        sb.AppendLine();
    }

}
