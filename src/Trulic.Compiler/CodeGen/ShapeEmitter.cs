using System.Text;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.CodeGen;

public static class ShapeEmitter
{
    internal static readonly IReadOnlyCollection<string> ReservedNames = new HashSet<string>(StringComparer.Ordinal)
    {
        "Equals", "GetHashCode", "ToString", "PrintMembers", "EqualityContract", "Deconstruct",
        "Parse", "ParseDraft", "ParseAt", "Create",
    };

    internal static IEnumerable<string> EmittedMemberNames(ShapeDecl decl) =>
        RecordMemberNames(ReservedNames, decl.Name, decl.Fields, decl.Checks, decl.Examples);

    internal static IEnumerable<string> RecordMemberNames(
        IReadOnlyCollection<string> reserved,
        string name,
        IReadOnlyList<FieldDecl> fields,
        IReadOnlyList<CheckClause> checks,
        IReadOnlyList<ExampleBlock> examples) =>
        reserved
            .Concat(examples.Select(example => example.Name))
            .Concat(TypeEmitter.RejectionMemberNames(name, checks))
            .Concat(fields
                .Where(field => !(field.Type.TypeArgs.Count == 0
                    && string.Equals(field.Type.Name, field.Name, StringComparison.Ordinal)))
                .Select(field => field.Name));

    public static string Emit(ShapeDecl decl, IReadOnlyList<TraitDecl>? traits = null, IReadOnlyDictionary<string, TagDecl>? tagDecls = null, ParserEmitter.Registry? parserRegistry = null, IReadOnlyDictionary<string, string>? docCrefs = null, EmitContext? context = null, IReadOnlyDictionary<string, string>? genericParameterNames = null, string? nestedMembers = null, Func<AstNode, string?>? rejectionIdentity = null)
    {
        context ??= new EmitContext(
            traits is null
                ? new HashSet<string>(StringComparer.Ordinal)
                : new HashSet<string>(traits.Select(t => t.Name), StringComparer.Ordinal),
            tagDecls ?? new Dictionary<string, TagDecl>());
        var sb = new StringBuilder();
        var name = decl.Name;
        genericParameterNames ??= GenericParameterEmission.For(decl, parserRegistry is not null);
        using var typeParameters = CommonEmitter.EmittingTypeParameters(decl.Name, genericParameterNames);
        var typeParamStr = GenericParameterEmission.TypeParameterList(decl.TypeParams, genericParameterNames);
        string? SubstituteTypeParameter(string source) =>
            GenericParameterEmission.Substitute(genericParameterNames, source);

        var converters = WireFormWriter.FieldConverters([name], decl.TypeParams, decl.Fields, parserRegistry);
        string PropertyAttributes(FieldDecl f) => CommonEmitter.EmitFieldTagAttributes(f.Tags, tagDecls)
            + (converters.Attributes.TryGetValue(f.Name, out var converter) ? converter : "");
        var paramList = string.Join(",\n    ",
            decl.Fields.Select(f =>
                $"{CommonEmitter.PositionalPropertyAttributes(f, PropertyAttributes)}{CommonEmitter.ResolveType(f.Type, context, SubstituteTypeParameter)} {f.Name}"));

        // Base types (traits)
        var baseTypes = decl.TraitImpls.Select(t => CommonEmitter.ResolveType(t, context)).ToList();
        baseTypes.Add($"{EmittedFrameworkTypeNames.IComparable}<{name}{typeParamStr}>");
        if (ExpressionEmitter.DeclarationVerifies(decl))
            baseTypes.Add(ExpressionEmitter.RecheckedInterface);
        var baseClause = baseTypes.Count > 0
            ? $" : {string.Join(", ", baseTypes)}"
            : "";

        sb.Append(CommonEmitter.EmitDocComment(decl.Doc, crefs: docCrefs));
        sb.AppendLine(CommonEmitter.CoverageExclusionAttribute);
        sb.AppendLine($"{decl.Visibility.CSharpAccessibility()} sealed record {name}{typeParamStr}(");
        sb.AppendLine($"    {paramList}){baseClause}");
        sb.AppendLine("{");

        CommonEmitter.EmitInstantNormalization(sb, decl.Fields, attributes: PropertyAttributes);

        var fieldNames = decl.Fields.Select(f => f.Name).ToList();
        var members = decl.Fields
            .Select(f => (Name: f.Name, Type: CommonEmitter.ResolveType(f.Type, context, SubstituteTypeParameter)))
            .ToList();
        CommonEmitter.EmitValueEquality(sb, $"{name}{typeParamStr}", members, derived: false);
        CommonEmitter.EmitValueRendering(sb, fieldNames, derived: false);
        EmitComparison(sb, name + typeParamStr, members);

        // Explicit interface implementations for aliased trait fields
        EmitAliasedTraitFields(sb, decl, traits, context, SubstituteTypeParameter);

        EmitGuard(sb, name, name + typeParamStr, decl.TypeParams, members, decl.Checks, rejectionIdentity);
        // The walk an entry point re-checks a host's value with (Q1 = B).
        if (ExpressionEmitter.EmittingModuleName is { } module)
            ExpressionEmitter.EmitDeclarationVerify(sb, module, decl, name + typeParamStr, decl.Checks.Count > 0);

        // Example static properties
        if (decl.TypeParams.Count == 0)
        {
            foreach (var example in decl.Examples)
            {
                EmitExample(sb, name, example, decl.Fields, docCrefs);
            }
        }

        // Accumulating boundary parsers (#269/#270)
        if (parserRegistry is not null && ParserEmitter.EmitMembers(decl, parserRegistry, genericParameterNames) is { } parsers)
        {
            sb.AppendLine();
            sb.Append(parsers);
        }

        if (!string.IsNullOrEmpty(nestedMembers))
        {
            sb.AppendLine();
            sb.Append(nestedMembers);
        }

        sb.AppendLine("}");
        EmitExampleCompanion(sb, name, decl.Visibility, decl.TypeParams, decl.Examples, decl.Fields, context, docCrefs);
        EmitRejectionCompanion(sb, name, decl.Visibility, decl.TypeParams, decl.Checks, decl.Examples.Count > 0);
        sb.Append(converters.Classes);
        return sb.ToString();
    }

    internal static void EmitExampleCompanion(
        StringBuilder sb,
        string name,
        Visibility visibility,
        IReadOnlyList<string> typeParams,
        IReadOnlyList<ExampleBlock> examples,
        IReadOnlyList<FieldDecl> fields,
        EmitContext context,
        IReadOnlyDictionary<string, string>? crefs = null)
    {
        if (typeParams.Count == 0 || examples.Count == 0)
            return;

        sb.AppendLine();
        sb.AppendLine($"/// <summary>The examples of the generic <c>{name}</c>.</summary>");
        sb.AppendLine(CommonEmitter.CoverageExclusionAttribute);
        sb.AppendLine($"{visibility.CSharpAccessibility()} static partial class {name}");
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
            EmitExample(sb, CommonEmitter.ResolveType(spelled, context), example, substituted, crefs);
        }
        sb.AppendLine("}");
    }

    internal static void EmitRejectionCompanion(
        StringBuilder sb, string name, Visibility visibility, IReadOnlyList<string> typeParams, IReadOnlyList<CheckClause> checks,
        bool hasExamples)
    {
        if (typeParams.Count == 0 || checks.Count == 0)
            return;
        var members = new StringBuilder();
        TypeEmitter.EmitInlineRejections(members, name, checks);
        members.Append(RecordGuardEmitter.CreateErrorOf(name, checks, generic: true).Members);
        if (members.Length == 0)
            return;

        sb.AppendLine();
        sb.AppendLine($"/// <summary>The rejections the checks of the generic <c>{name}</c> name.</summary>");
        if (!hasExamples)
            sb.AppendLine(CommonEmitter.CoverageExclusionAttribute);
        sb.AppendLine($"{visibility.CSharpAccessibility()} static partial class {name}");
        sb.AppendLine("{");
        sb.Append(members);
        sb.AppendLine("}");
    }

    internal static void EmitGuard(
        StringBuilder sb, string name, string type, IReadOnlyList<string> typeParams,
        IReadOnlyList<(string Name, string Type)> fields, IReadOnlyList<CheckClause> checks,
        Func<AstNode, string?>? rejectionIdentity)
    {
        if (checks.Count == 0)
            return;
        var generic = typeParams.Count > 0;
        var (createError, createMembers) = RecordGuardEmitter.CreateErrorOf(name, checks, generic);
        if (!generic)
        {
            sb.AppendLine();
            TypeEmitter.EmitInlineRejections(sb, name, checks);
            sb.Append(createMembers);
        }
        RecordGuardEmitter.Emit(sb, name, type, fields, checks, createError, null, rejectionIdentity);
    }

    private static TypeRef Substitute(TypeRef type, IReadOnlyDictionary<string, TypeRef> arguments) =>
        type.TypeArgs.Count == 0 && arguments.TryGetValue(type.Name, out var argument)
            ? argument
            : type with { TypeArgs = type.TypeArgs.Select(a => Substitute(a, arguments)).ToList() };

    private static void EmitComparison(
        StringBuilder sb, string typeName, List<(string Name, string Type)> fields)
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
                $"        int {local} = "
                + $"{CommonEmitter.OrderingCall(field.Type, $"this.{field.Name}", $"other.{field.Name}")};");
            sb.AppendLine($"        if ({local} != 0) return {local};");
        }
        sb.AppendLine("        return 0;");
        sb.AppendLine("    }");
    }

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

    internal static void EmitExample(StringBuilder sb, string shapeName, ExampleBlock example,
        IReadOnlyList<FieldDecl> fields, IReadOnlyDictionary<string, string>? crefs = null)
    {
        var exampleDoc = example.Doc is null ? "" : DocCommentNormalizer.Normalize(example.Doc.Text);
        var summary = exampleDoc.Length == 0
            ? $"Example: {example.Name}"
            : $"Example: {example.Name} - {exampleDoc}";
        sb.Append(CommonEmitter.EmitDocComment(new DocComment(summary, example.Location), "    ", crefs));
        var cache = ExampleCacheField(example.Name);
        sb.AppendLine($"    public static {shapeName} {example.Name} => {cache} ??= new(");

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
        sb.AppendLine($"    private static {shapeName}? {cache};");
        sb.AppendLine();
    }

    internal static string ExampleCacheField(string exampleName) => $"__example_{exampleName}";

}
