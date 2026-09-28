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
        IReadOnlyList<CheckClause>? docChecks = null,
        EmitContext? context = null,
        IReadOnlyDictionary<string, string>? genericParameterNames = null)
    {
        context ??= new EmitContext(
            traits is null
                ? new HashSet<string>(StringComparer.Ordinal)
                : new HashSet<string>(traits.Select(t => t.Name), StringComparer.Ordinal),
            tagDecls ?? new Dictionary<string, TagDecl>());
        var sb = new StringBuilder();
        var name = decl.Name;
        genericParameterNames ??= GenericParameterEmission.For(decl, parserRegistry is not null);
        var typeParamStr = GenericParameterEmission.TypeParameterList(decl.TypeParams, genericParameterNames);
        string? SubstituteTypeParameter(string source) =>
            GenericParameterEmission.Substitute(genericParameterNames, source);

        // Record parameters (positional constructor)
        var paramList = string.Join(",\n    ",
            decl.Fields.Select(f =>
            {
                var tagAttrs = CommonEmitter.EmitFieldTagAttributes(f.Tags, tagDecls);
                return $"{tagAttrs}{CommonEmitter.ResolveType(f.Type, context, SubstituteTypeParameter)} {f.Name}";
            }));

        // Base types (traits)
        var baseTypes = decl.TraitImpls.Select(t => CommonEmitter.ResolveType(t, context)).ToList();
        var baseClause = baseTypes.Count > 0
            ? $" : {string.Join(", ", baseTypes)}"
            : "";

        sb.Append(CommonEmitter.EmitXmlDocWithRemarks(decl.Doc, BuildRemarks(decl, identityFields, docChecks)));
        sb.AppendLine(CommonEmitter.CoverageExclusionAttribute);
        sb.AppendLine($"public sealed record {name}{typeParamStr}(");
        sb.AppendLine($"    {paramList}){baseClause}");
        sb.AppendLine("{");

        // Explicit interface implementations for aliased trait fields
        EmitAliasedTraitFields(sb, decl, traits, context, SubstituteTypeParameter);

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
        if (parserRegistry is not null && ParserEmitter.EmitMembers(decl, parserRegistry, genericParameterNames) is { } parsers)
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
            [.. decl.Examples.Select(e => new RemarkBullet(
                e.Name, e.Doc is null ? "" : DocCommentNormalizer.Normalize(e.Doc.Text)))]));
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
        CommonEmitter.EmitInstantNormalization(sb, allFields);

        // An entity is equal by IDENTITY, so only the identity fields reach the
        // comparison — the domain rule, and the one the SMT model reads through
        // `ModuleAnalysis.AggregateEquality`.
        CommonEmitter.EmitValueEquality(
            sb, $"{name}{typeParamStr}", identityFields, derived: false);
        CommonEmitter.EmitValueRendering(
            sb, allFields.Select(f => f.Name).ToList(), derived: false);
    }

    private static string ResolveFieldType(string fieldName, IReadOnlyList<FieldDecl> fields)
    {
        var field = fields.FirstOrDefault(f => f.Name == fieldName);
        return field is not null ? CommonEmitter.ResolveType(field.Type) : "object";
    }

    private static void EmitAliasedTraitFields(
        StringBuilder sb, EntityDecl decl, IReadOnlyList<TraitDecl>? traits, EmitContext context,
        Func<string, string?> substituteTypeParameter)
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

                var csharpType = CommonEmitter.ResolveType(fieldType, context, substituteTypeParameter);
                var sourcePath = string.Join(".", mapping.SourcePath);
                var traitType = decl.TraitImpls.FirstOrDefault(t =>
                    string.Equals(t.Name, impl.TraitName, StringComparison.Ordinal));
                var traitName = traitType is null
                    ? EmittedTypeNames.ForTrait(impl.TraitName)
                    : CommonEmitter.ResolveType(traitType, context);
                sb.AppendLine($"    {csharpType} {traitName}.{mapping.TraitField} => {sourcePath};");
            }
        }
    }

    private static void EmitValidateMethod(StringBuilder sb, EntityDecl decl)
    {
        sb.AppendLine($"    public {EmittedFrameworkTypeNames.IReadOnlyList}<string> Validate()");
        sb.AppendLine("    {");
        sb.AppendLine($"        var errors = new {EmittedFrameworkTypeNames.List}<string>();");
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
        var exampleDoc = example.Doc is null ? "" : DocCommentNormalizer.Normalize(example.Doc.Text);
        var prefix = $"<summary>Example: {CommonEmitter.EscapeXmlText(example.Name)}"
            + (exampleDoc.Length == 0 ? "" : " - ");
        CommonEmitter.AppendXmlDocText(sb, "    ", prefix, exampleDoc, "</summary>");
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
