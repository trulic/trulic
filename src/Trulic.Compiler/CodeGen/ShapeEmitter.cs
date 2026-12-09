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

    public static string Emit(ShapeDecl decl, IReadOnlyList<TraitDecl>? traits = null, IReadOnlyDictionary<string, TagDecl>? tagDecls = null, ParserEmitter.Registry? parserRegistry = null, IReadOnlyDictionary<string, string>? docCrefs = null, EmitContext? context = null, IReadOnlyDictionary<string, string>? genericParameterNames = null, string? nestedMembers = null, Func<AstNode, string?>? rejectionIdentity = null) =>
        Emit(decl, traits, tagDecls, parserRegistry, docCrefs, context, genericParameterNames, nestedMembers, rejectionIdentity,
            parserRegistry?.Session ?? new CodeGenSession());

    internal static string Emit(ShapeDecl decl, IReadOnlyList<TraitDecl>? traits, IReadOnlyDictionary<string, TagDecl>? tagDecls, ParserEmitter.Registry? parserRegistry, IReadOnlyDictionary<string, string>? docCrefs, EmitContext? context, IReadOnlyDictionary<string, string>? genericParameterNames, string? nestedMembers, Func<AstNode, string?>? rejectionIdentity, CodeGenSession session)
    {
        return EmitRecord(
            decl, decl.Name, decl.Visibility, decl.Doc, decl.TypeParams, decl.Fields, decl.TraitImpls,
            decl.ImplementBlocks, decl.Checks, decl.Examples,
            identityFields: null, traits, tagDecls, parserRegistry, docCrefs, context, genericParameterNames,
            nestedMembers, rejectionIdentity, session);
    }

    internal static string EmitRecord(
        AstNode decl,
        string name,
        Visibility visibility,
        DocComment? doc,
        IReadOnlyList<string> typeParams,
        IReadOnlyList<FieldDecl> fields,
        IReadOnlyList<TypeRef> traitImpls,
        IReadOnlyList<ImplementBlock> implementBlocks,
        IReadOnlyList<CheckClause> checks,
        IReadOnlyList<ExampleBlock> examples,
        IReadOnlyList<string>? identityFields,
        IReadOnlyList<TraitDecl>? traits,
        IReadOnlyDictionary<string, TagDecl>? tagDecls,
        ParserEmitter.Registry? parserRegistry,
        IReadOnlyDictionary<string, string>? docCrefs,
        EmitContext? context,
        IReadOnlyDictionary<string, string>? genericParameterNames,
        string? nestedMembers,
        Func<AstNode, string?>? rejectionIdentity,
        CodeGenSession session)
    {
        var isEntity = identityFields is not null;
        context ??= new EmitContext(
            traits is null
                ? new HashSet<string>(StringComparer.Ordinal)
                : new HashSet<string>(traits.Select(t => t.Name), StringComparer.Ordinal),
            tagDecls ?? new Dictionary<string, TagDecl>());
        var sb = new StringBuilder();
        genericParameterNames ??= decl is ShapeDecl sDecl
            ? GenericParameterEmission.For(sDecl, parserRegistry is not null)
            : GenericParameterEmission.For((EntityDecl)decl, parserRegistry is not null);
        using var typeParameters = session.Common.EmittingTypeParameters(name, genericParameterNames);
        var typeParamStr = GenericParameterEmission.TypeParameterList(typeParams, genericParameterNames);
        string? SubstituteTypeParameter(string source) =>
            GenericParameterEmission.Substitute(genericParameterNames, source);

        var converters = WireFormWriter.FieldConverters([name], typeParams, fields, parserRegistry);
        string PropertyAttributes(FieldDecl f) => session.Common.EmitFieldTagAttributes(f.Tags, tagDecls)
            + (converters.Attributes.TryGetValue(f.Name, out var converter) ? converter : "");
        var positionalAttrs = !isEntity || identityFields!.Count > 0;
        var paramList = string.Join(",\n    ",
            fields.Select(f =>
                $"{(positionalAttrs ? CommonEmitter.PositionalPropertyAttributes(f, PropertyAttributes) : PropertyAttributes(f))}{session.Common.ResolveType(f.Type, context, SubstituteTypeParameter)} {f.Name}"));

        var baseTypes = traitImpls.Select(t => session.Common.ResolveType(t, context)).ToList();
        if (!isEntity)
            baseTypes.Add($"{EmittedFrameworkTypeNames.IComparable}<{name}{typeParamStr}>");
        if (session.Expressions.DeclarationVerifies(decl))
            baseTypes.Add(ExpressionEmitSession.RecheckedInterface);
        var baseClause = baseTypes.Count > 0 ? $" : {string.Join(", ", baseTypes)}" : "";

        sb.Append(CommonEmitter.EmitDocComment(doc, crefs: docCrefs));
        sb.AppendLine(CommonEmitter.CoverageExclusionAttribute);
        sb.AppendLine($"{visibility.CSharpAccessibility()} sealed record {name}{typeParamStr}(");
        sb.AppendLine($"    {paramList}){baseClause}");
        sb.AppendLine("{");

        var fieldNames = fields.Select(f => f.Name).ToList();
        var members = fields
            .Select(f => (Name: f.Name, Type: session.Common.ResolveType(f.Type, context, SubstituteTypeParameter)))
            .ToList();

        if (!isEntity)
        {
            CommonEmitter.EmitInstantNormalization(sb, fields, attributes: PropertyAttributes);
            CommonEmitter.EmitValueEquality(sb, $"{name}{typeParamStr}", members, derived: false);
            CommonEmitter.EmitValueRendering(sb, fieldNames, derived: false);
            EmitComparison(sb, name + typeParamStr, members);
            EmitAliasedTraitFields(session, sb, implementBlocks, traitImpls, traits, context, SubstituteTypeParameter);
        }
        else
        {
            EmitAliasedTraitFields(session, sb, implementBlocks, traitImpls, traits, context, SubstituteTypeParameter);
            if (identityFields!.Count > 0)
            {
                CommonEmitter.EmitInstantNormalization(sb, fields, attributes: PropertyAttributes);
                var idMembers = identityFields
                    .Select(id => (id, session.Common.ResolveType(fields.First(f => f.Name == id).Type, context, SubstituteTypeParameter)))
                    .ToList();
                CommonEmitter.EmitValueEquality(sb, $"{name}{typeParamStr}", idMembers, derived: false);
                CommonEmitter.EmitValueRendering(sb, fieldNames, derived: false);
            }
        }

        EmitGuard(session, sb, name, name + typeParamStr, typeParams, members, checks, rejectionIdentity);
        if (session.Expressions.EmittingModuleName is { } module)
            session.Expressions.EmitDeclarationVerify(sb, module, decl, name + typeParamStr, checks.Count > 0);

        if (typeParams.Count == 0)
            foreach (var example in examples)
                EmitExample(session, sb, name, example, fields, docCrefs);

        if (parserRegistry is not null)
        {
            var parsers = decl is ShapeDecl sd
                ? ParserEmitter.EmitMembers(sd, parserRegistry, genericParameterNames)
                : ParserEmitter.EmitMembers((EntityDecl)decl, parserRegistry, genericParameterNames);
            if (parsers is not null)
            {
                sb.AppendLine();
                sb.Append(parsers);
            }
        }

        if (!string.IsNullOrEmpty(nestedMembers))
        {
            sb.AppendLine();
            sb.Append(nestedMembers);
        }

        sb.AppendLine("}");
        EmitExampleCompanion(session, sb, name, visibility, typeParams, examples, fields, context, docCrefs);
        EmitRejectionCompanion(session, sb, name, visibility, typeParams, checks, examples.Count > 0);
        sb.Append(converters.Classes);
        return sb.ToString();
    }

    internal static void EmitExampleCompanion(
        CodeGenSession session,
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
            EmitExample(session, sb, session.Common.ResolveType(spelled, context), example, substituted, crefs);
        }
        sb.AppendLine("}");
    }

    internal static void EmitRejectionCompanion(
        CodeGenSession session,
        StringBuilder sb, string name, Visibility visibility, IReadOnlyList<string> typeParams, IReadOnlyList<CheckClause> checks,
        bool hasExamples)
    {
        if (typeParams.Count == 0 || checks.Count == 0)
            return;
        var members = new StringBuilder();
        TypeEmitter.EmitInlineRejections(members, name, checks);
        members.Append(RecordGuardEmitter.CreateErrorOf(session, name, checks, generic: true).Members);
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
        CodeGenSession session,
        StringBuilder sb, string name, string type, IReadOnlyList<string> typeParams,
        IReadOnlyList<(string Name, string Type)> fields, IReadOnlyList<CheckClause> checks,
        Func<AstNode, string?>? rejectionIdentity)
    {
        if (checks.Count == 0)
            return;
        var generic = typeParams.Count > 0;
        var (createError, createMembers) = RecordGuardEmitter.CreateErrorOf(session, name, checks, generic);
        if (!generic)
        {
            sb.AppendLine();
            TypeEmitter.EmitInlineRejections(sb, name, checks);
            sb.Append(createMembers);
        }
        RecordGuardEmitter.Emit(session, sb, name, type, fields, checks, createError, null, rejectionIdentity);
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
        CodeGenSession session,
        StringBuilder sb, IReadOnlyList<ImplementBlock> implementBlocks, IReadOnlyList<TypeRef> traitImpls,
        IReadOnlyList<TraitDecl>? traits, EmitContext context, Func<string, string?> substituteTypeParameter)
    {
        if (traits is null || implementBlocks.Count == 0)
            return;

        var traitLookup = traits.ToDictionary(t => t.Name);

        foreach (var impl in implementBlocks)
        {
            if (!traitLookup.TryGetValue(impl.TraitName, out var trait))
                continue;

            var traitFieldTypes = trait.Fields.ToDictionary(f => f.Name, f => f.Type);

            foreach (var mapping in impl.Mappings)
            {
                if (!traitFieldTypes.TryGetValue(mapping.TraitField, out var fieldType))
                    continue;

                var csharpType = session.Common.ResolveType(fieldType, context, substituteTypeParameter);
                var sourcePath = string.Join(".", mapping.SourcePath);
                var traitType = traitImpls.FirstOrDefault(t =>
                    string.Equals(t.Name, impl.TraitName, StringComparison.Ordinal));
                var traitName = traitType is null
                    ? EmittedTypeNames.ForTrait(impl.TraitName)
                    : session.Common.ResolveType(traitType, context);
                sb.AppendLine($"    {csharpType} {traitName}.{mapping.TraitField} => {sourcePath};");
            }
        }
    }

    internal static void EmitExample(CodeGenSession session, StringBuilder sb, string shapeName, ExampleBlock example,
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
            return $"        {path}: {session.Expressions.EmitCoerced(a.Value, fieldType)}";
        });
        sb.AppendLine(string.Join(",\n", assignments));
        sb.AppendLine("    );");
        sb.AppendLine($"    private static {shapeName}? {cache};");
        sb.AppendLine();
    }

    internal static string ExampleCacheField(string exampleName) => $"__example_{exampleName}";

}
