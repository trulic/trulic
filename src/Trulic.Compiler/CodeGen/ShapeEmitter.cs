using System.Text;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.CodeGen;

/// <summary>
/// Emits shape declarations as sealed record types with trait implementations and examples.
/// </summary>
public static class ShapeEmitter
{
    /// <param name="docChecks">
    /// The declaration's <c>check</c> clauses as WRITTEN, used for the rendered
    /// <c>&lt;remarks&gt;</c> constraints. The <paramref name="decl"/> reaching
    /// an emitter has been through <c>UfcsRewriter</c>, which lowers
    /// <c>value.Positive()</c> to a qualified call into the module's functions
    /// class — correct for the emitted code, wrong for a doc comment, which must
    /// read like the source (and match the Markdown/JSON doc artifacts, rendered
    /// from the un-rewritten AST). Defaults to the declaration's own checks.
    /// </param>
    public static string Emit(ShapeDecl decl, IReadOnlyList<TraitDecl>? traits = null, IReadOnlyDictionary<string, TagDecl>? tagDecls = null, ParserEmitter.Registry? parserRegistry = null, IReadOnlyList<CheckClause>? docChecks = null, EmitContext? context = null, IReadOnlyDictionary<string, string>? genericParameterNames = null)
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

        // Record parameters
        var paramList = string.Join(",\n    ",
            decl.Fields.Select(f =>
            {
                var tagAttrs = CommonEmitter.EmitFieldTagAttributes(f.Tags, tagDecls);
                return $"{tagAttrs}{CommonEmitter.ResolveType(f.Type, context, SubstituteTypeParameter)} {f.Name}";
            }));

        // Base types (traits)
        var baseTypes = decl.TraitImpls.Select(t => CommonEmitter.ResolveType(t, context)).ToList();
        baseTypes.Add($"{EmittedFrameworkTypeNames.IComparable}<{name}{typeParamStr}>");
        var baseClause = baseTypes.Count > 0
            ? $" : {string.Join(", ", baseTypes)}"
            : "";

        sb.Append(CommonEmitter.EmitXmlDocWithRemarks(decl.Doc, BuildRemarks(decl, docChecks)));
        sb.AppendLine(CommonEmitter.CoverageExclusionAttribute);
        sb.AppendLine($"public sealed record {name}{typeParamStr}(");
        sb.AppendLine($"    {paramList}){baseClause}");
        sb.AppendLine("{");

        CommonEmitter.EmitInstantNormalization(sb, decl.Fields);

        var fieldNames = decl.Fields.Select(f => f.Name).ToList();
        CommonEmitter.EmitValueEquality(sb, $"{name}{typeParamStr}", fieldNames, derived: false);
        CommonEmitter.EmitValueRendering(sb, fieldNames, derived: false);
        EmitComparison(sb, name + typeParamStr, decl.Fields);

        // Explicit interface implementations for aliased trait fields
        EmitAliasedTraitFields(sb, decl, traits, context, SubstituteTypeParameter);

        // Validate method
        if (decl.Checks.Count > 0)
        {
            EmitValidateMethod(sb, decl);
        }

        // Example static properties
        if (decl.TypeParams.Count == 0)
        {
            foreach (var example in decl.Examples)
            {
                EmitExample(sb, name, example, decl.Fields);
            }
        }

        // Accumulating boundary parsers (#269/#270)
        if (parserRegistry is not null && ParserEmitter.EmitMembers(decl, parserRegistry, genericParameterNames) is { } parsers)
        {
            sb.AppendLine();
            sb.Append(parsers);
        }

        sb.AppendLine("}");
        EmitExampleCompanion(sb, name, decl.TypeParams, decl.Examples, decl.Fields, context);
        return sb.ToString();
    }

    /// <summary>
    /// A generic declaration's examples are values of one instantiation each
    /// (<c>example One: Box&lt;Integer&gt;</c>), so they live in a non-generic
    /// <c>static partial class</c> of the same name, where <c>Box.One</c>
    /// resolves. Each field takes the type the spelled arguments give it.
    /// </summary>
    internal static void EmitExampleCompanion(
        StringBuilder sb,
        string name,
        IReadOnlyList<string> typeParams,
        IReadOnlyList<ExampleBlock> examples,
        IReadOnlyList<FieldDecl> fields,
        EmitContext context)
    {
        if (typeParams.Count == 0 || examples.Count == 0)
            return;

        sb.AppendLine();
        sb.AppendLine($"/// <summary>The examples of the generic <c>{name}</c>.</summary>");
        sb.AppendLine(CommonEmitter.CoverageExclusionAttribute);
        sb.AppendLine($"public static partial class {name}");
        sb.AppendLine("{");
        foreach (var example in examples)
        {
            if (example.Type is not { } spelled || spelled.TypeArgs.Count != typeParams.Count)
                continue;
            var arguments = new Dictionary<string, TypeRef>(StringComparer.Ordinal);
            for (var i = 0; i < typeParams.Count; i++)
                arguments[typeParams[i]] = spelled.TypeArgs[i];
            var substituted = fields
                .Select(f => f with { Type = Substitute(f.Type, arguments) })
                .ToList();
            EmitExample(sb, CommonEmitter.ResolveType(spelled, context), example, substituted);
        }
        sb.AppendLine("}");
    }

    private static TypeRef Substitute(TypeRef type, IReadOnlyDictionary<string, TypeRef> arguments) =>
        type.TypeArgs.Count == 0 && arguments.TryGetValue(type.Name, out var argument)
            ? argument
            : type with { TypeArgs = type.TypeArgs.Select(a => Substitute(a, arguments)).ToList() };

    private static void EmitComparison(
        StringBuilder sb, string typeName, IReadOnlyList<FieldDecl> fields)
    {
        sb.AppendLine();
        sb.AppendLine($"    int {EmittedFrameworkTypeNames.IComparable}<{typeName}>.CompareTo({typeName}? other)");
        sb.AppendLine("    {");
        sb.AppendLine("        if (other is null) return 1;");
        for (var i = 0; i < fields.Count; i++)
        {
            var field = fields[i];
            var local = $"comparison{i}";
            sb.AppendLine(
                $"        var {local} = "
                + $"{CommonEmitter.OrderingCall(null, $"this.{field.Name}", $"other.{field.Name}")};");
            sb.AppendLine($"        if ({local} != 0) return {local};");
        }
        sb.AppendLine("        return 0;");
        sb.AppendLine("    }");
    }

    /// <summary>Build the <c>&lt;remarks&gt;</c> sections for a shape:
    /// constraint checks (with their <c>because</c> rationale) and a list
    /// of named examples. Mirrors the JSON doc artifact's content for the
    /// shape so the IDE tooltip matches.</summary>
    private static IReadOnlyList<RemarksSection> BuildRemarks(
        ShapeDecl decl, IReadOnlyList<CheckClause>? docChecks) =>
    [
        new RemarksBulletSection(
            "Constraints",
            [.. (docChecks ?? decl.Checks).Select(c => new RemarkBullet(null, CommonEmitter.FormatCheckClauseForDoc(c)))]),
        new RemarksBulletSection(
            "Examples",
            [.. decl.Examples.Select(e => new RemarkBullet(
                e.Name, e.Doc is null ? "" : DocCommentNormalizer.Normalize(e.Doc.Text)))]),
    ];

    private static void EmitAliasedTraitFields(
        StringBuilder sb, ShapeDecl decl, IReadOnlyList<TraitDecl>? traits, EmitContext context,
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

    private static void EmitValidateMethod(StringBuilder sb, ShapeDecl decl)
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

    internal static void EmitExample(StringBuilder sb, string shapeName, ExampleBlock example,
        IReadOnlyList<FieldDecl> fields)
    {
        var exampleDoc = example.Doc is null ? "" : DocCommentNormalizer.Normalize(example.Doc.Text);
        var prefix = $"<summary>Example: {CommonEmitter.EscapeXmlText(example.Name)}"
            + (exampleDoc.Length == 0 ? "" : " - ");
        CommonEmitter.AppendXmlDocText(sb, "    ", prefix, exampleDoc, "</summary>");
        sb.AppendLine($"    public static readonly {shapeName} {example.Name} = new(");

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
