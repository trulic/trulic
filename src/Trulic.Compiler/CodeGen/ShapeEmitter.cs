using System.Text;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CoreIr;
using Trulic.Compiler.Naming;
using Trulic.Compiler.Docs;

namespace Trulic.Compiler.CodeGen;

/// <summary>Writes a shape or an entity as a C# record on an <see cref="IndentedCodeWriter"/>. Its checks and its
/// examples come from the record's <see cref="CoreRecordDecl"/>; field types, values and attributes from the
/// syntax each core node lowers.</summary>
internal static class ShapeEmitter
{
    internal static IEnumerable<string> EmittedMemberNames(ShapeDecl decl) =>
        RecordMemberNames(ReservedMemberNames.ShapeReservedNames, decl.Name, decl.Fields, decl.Checks, decl.Examples);

    internal static IEnumerable<string> RecordMemberNames(
        IReadOnlyCollection<string> reserved,
        string name,
        IReadOnlyList<FieldDecl> fields,
        IReadOnlyList<CheckClause> checks,
        IReadOnlyList<ExampleBlock> examples) =>
        reserved
            .Concat(examples.Select(example => example.Name))
            .Concat(ReservedMemberNames.RejectionMemberNames(name, checks))
            .Concat(fields
                .Where(field => !(field.Type.TypeArgs.Count == 0
                    && string.Equals(field.Type.Name, field.Name, StringComparison.Ordinal)))
                .Select(field => field.Name));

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
        var writer = new IndentedCodeWriter();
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

        var members = fields
            .Select(f => (Name: f.Name, Type: session.Common.ResolveType(f.Type, context, SubstituteTypeParameter)))
            .ToList();
        var owner = CheckOwnerEmitter.OfRecord(session, name, checks, members);
        var coreExamples = ExamplesOf(session, name, examples);

        writer.WriteRendered(CommonEmitter.EmitDocComment(doc, crefs: docCrefs));
        writer.WriteLine(CommonEmitter.CoverageExclusionAttribute);
        writer.WriteLine($"{visibility.CSharpAccessibility()} sealed record {name}{typeParamStr}(");
        using (writer.Indent())
            writer.WriteRenderedLine($"{paramList}){baseClause}");
        using (writer.Block())
        {
            var fieldNames = fields.Select(f => f.Name).ToList();
            if (!isEntity)
            {
                WriteRendered(writer, sb => CommonEmitter.EmitInstantNormalization(sb, fields, attributes: PropertyAttributes));
                WriteRendered(writer, sb => CommonEmitter.EmitValueEquality(sb, $"{name}{typeParamStr}", members, derived: false));
                WriteRendered(writer, sb => CommonEmitter.EmitValueRendering(sb, fieldNames, derived: false));
                WriteComparison(writer, name + typeParamStr, members);
                WriteAliasedTraitFields(session, writer, implementBlocks, traitImpls, traits, context, SubstituteTypeParameter);
            }
            else
            {
                WriteAliasedTraitFields(session, writer, implementBlocks, traitImpls, traits, context, SubstituteTypeParameter);
                if (identityFields!.Count > 0)
                {
                    WriteRendered(writer, sb => CommonEmitter.EmitInstantNormalization(sb, fields, attributes: PropertyAttributes));
                    var idMembers = identityFields
                        .Select(id => (id, session.Common.ResolveType(fields.First(f => f.Name == id).Type, context, SubstituteTypeParameter)))
                        .ToList();
                    WriteRendered(writer, sb => CommonEmitter.EmitValueEquality(sb, $"{name}{typeParamStr}", idMembers, derived: false));
                    WriteRendered(writer, sb => CommonEmitter.EmitValueRendering(sb, fieldNames, derived: false));
                }
            }

            WriteGuard(session, writer, owner, name + typeParamStr, typeParams, rejectionIdentity);
            if (session.Expressions.EmittingModuleName is { } module)
                WriteRendered(writer, sb => session.Expressions.EmitDeclarationVerify(sb, module, decl, name + typeParamStr, checks.Count > 0));

            if (typeParams.Count == 0)
                foreach (var (core, example) in coreExamples)
                    WriteExample(session, writer, name, core, example, fields, docCrefs);

            if (parserRegistry is not null)
            {
                var parsers = decl is ShapeDecl sd
                    ? ParserEmitter.EmitMembers(sd, parserRegistry, genericParameterNames)
                    : ParserEmitter.EmitMembers((EntityDecl)decl, parserRegistry, genericParameterNames);
                if (parsers is not null)
                {
                    writer.WriteLine();
                    writer.WriteRendered(parsers);
                }
            }

            if (!string.IsNullOrEmpty(nestedMembers))
            {
                writer.WriteLine();
                writer.WriteRendered(nestedMembers!);
            }
        }
        WriteExampleCompanion(session, writer, name, visibility, typeParams, coreExamples, fields, context, docCrefs);
        WriteRejectionCompanion(session, writer, name, visibility, typeParams, checks, examples.Count > 0);
        writer.WriteRendered(converters.Classes);
        return writer.ToString();
    }

    /// <summary>The examples of the record <paramref name="name"/> from its core IR, each paired with the block it
    /// lowers.</summary>
    private static List<(CoreExample Core, ExampleBlock Written)> ExamplesOf(
        CodeGenSession session, string name, IReadOnlyList<ExampleBlock> examples)
    {
        var core = session.Core?.DeclarationsOf<CoreRecordDecl>()
                .FirstOrDefault(record => string.Equals(record.Name, name, StringComparison.Ordinal))
            ?? throw new InvalidOperationException($"'{name}' has no core IR in the module being emitted");
        if (core.Examples.Length != examples.Count)
            throw new InvalidOperationException($"'{name}' declares {examples.Count} examples and lowers {core.Examples.Length}");
        return [.. core.Examples.Select((example, i) =>
            example.Origin.Location == examples[i].Location && example.Fields.Length == examples[i].Assignments.Count
                ? (example, examples[i])
                : throw new InvalidOperationException($"the example '{examples[i].Name}' at {examples[i].Location} lowers to '{example.Name}'"))];
    }

    private static void WriteRendered(IndentedCodeWriter writer, Action<StringBuilder> render)
    {
        var sb = new StringBuilder();
        render(sb);
        writer.WriteRendered(sb.ToString());
    }

    private static void WriteExampleCompanion(
        CodeGenSession session,
        IndentedCodeWriter writer,
        string name,
        Visibility visibility,
        IReadOnlyList<string> typeParams,
        List<(CoreExample Core, ExampleBlock Written)> examples,
        IReadOnlyList<FieldDecl> fields,
        EmitContext context,
        IReadOnlyDictionary<string, string>? crefs)
    {
        if (typeParams.Count == 0 || examples.Count == 0)
            return;

        writer.WriteLine();
        writer.WriteLine($"/// <summary>The examples of the generic <c>{name}</c>.</summary>");
        writer.WriteLine(CommonEmitter.CoverageExclusionAttribute);
        writer.WriteLine($"{visibility.CSharpAccessibility()} static partial class {name}");
        using (writer.Block())
        {
            foreach (var (core, example) in examples)
            {
                if (example.Type is not { } spelled || spelled.TypeArgs.Count != typeParams.Count)
                    continue;
                var arguments = new Dictionary<string, TypeRef>(StringComparer.Ordinal);
                for (var i = 0; i < typeParams.Count; i++)
                    arguments[typeParams[i]] = spelled.TypeArgs[i];
                var substituted = fields
                    .Select(f => f with { Type = Substitute(f.Type, arguments) })
                    .ToList();
                WriteExample(session, writer, session.Common.ResolveType(spelled, context), core, example, substituted, crefs);
            }
        }
    }

    private static void WriteRejectionCompanion(
        CodeGenSession session,
        IndentedCodeWriter writer, string name, Visibility visibility, IReadOnlyList<string> typeParams, IReadOnlyList<CheckClause> checks,
        bool hasExamples)
    {
        if (typeParams.Count == 0 || checks.Count == 0)
            return;
        var members = new IndentedCodeWriter(level: 1);
        TypeEmitter.WriteInlineRejections(members, name, checks);
        members.WriteRendered(RecordGuardEmitter.CreateErrorOf(session, name, checks, generic: true).Members);
        if (members.ToString().Length == 0)
            return;

        writer.WriteLine();
        writer.WriteLine($"/// <summary>The rejections the checks of the generic <c>{name}</c> name.</summary>");
        if (!hasExamples)
            writer.WriteLine(CommonEmitter.CoverageExclusionAttribute);
        writer.WriteLine($"{visibility.CSharpAccessibility()} static partial class {name}");
        using (writer.Block())
            writer.WriteRendered(members.ToString());
    }

    private static void WriteGuard(
        CodeGenSession session,
        IndentedCodeWriter writer, CheckOwnerEmitter owner, string type, IReadOnlyList<string> typeParams,
        Func<AstNode, string?>? rejectionIdentity)
    {
        if (owner.Checks.Count == 0)
            return;
        var checks = owner.Checks.Select(check => check.Written).ToList();
        var generic = typeParams.Count > 0;
        var (createError, createMembers) = RecordGuardEmitter.CreateErrorOf(session, owner.Name, checks, generic);
        if (!generic)
        {
            writer.WriteLine();
            TypeEmitter.WriteInlineRejections(writer, owner.Name, checks);
            writer.WriteRendered(createMembers);
        }
        RecordGuardEmitter.Write(session, writer, owner, type, createError, rejectionIdentity);
    }

    private static TypeRef Substitute(TypeRef type, IReadOnlyDictionary<string, TypeRef> arguments) =>
        type.TypeArgs.Count == 0 && arguments.TryGetValue(type.Name, out var argument)
            ? argument
            : type with { TypeArgs = type.TypeArgs.Select(a => Substitute(a, arguments)).ToList() };

    private static void WriteComparison(
        IndentedCodeWriter writer, string typeName, List<(string Name, string Type)> fields)
    {
        writer.WriteLine();
        using (writer.Block($"int {EmittedFrameworkTypeNames.IComparable}<{typeName}>.CompareTo({typeName}? other)"))
        {
            writer.WriteLine("if (other is null) return 1;");
            for (var i = 0; i < fields.Count; i++)
            {
                var field = fields[i];
                var local = $"comparison{i}";
                writer.WriteLine(
                    $"int {local} = "
                    + $"{CSharpSpelling.OrderingCall(field.Type, $"this.{field.Name}", $"other.{field.Name}")};");
                writer.WriteLine($"if ({local} != 0) return {local};");
            }
            writer.WriteLine("return 0;");
        }
    }

    private static void WriteAliasedTraitFields(
        CodeGenSession session,
        IndentedCodeWriter writer, IReadOnlyList<ImplementBlock> implementBlocks, IReadOnlyList<TypeRef> traitImpls,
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
                writer.WriteLine($"{csharpType} {traitName}.{mapping.TraitField} => {sourcePath};");
            }
        }
    }

    /// <summary>Writes the cached member of an example: each field its core IR names takes the value of the assignment
    /// it lowers.</summary>
    private static void WriteExample(CodeGenSession session, IndentedCodeWriter writer, string shapeName, CoreExample core,
        ExampleBlock example, IReadOnlyList<FieldDecl> fields, IReadOnlyDictionary<string, string>? crefs)
    {
        var exampleDoc = example.Doc is null ? "" : DocCommentNormalizer.Normalize(example.Doc.Text);
        var summary = exampleDoc.Length == 0
            ? $"Example: {core.Name}"
            : $"Example: {core.Name} - {exampleDoc}";
        writer.WriteRendered(CommonEmitter.EmitDocComment(new DocComment(summary, example.Location), writer.CurrentIndent, crefs));
        var cache = ExampleCacheField(core.Name);
        writer.WriteLine($"public static {shapeName} {core.Name} => {cache} ??= new(");

        var assignments = core.Fields.Select((field, i) =>
        {
            var written = example.Assignments[i];
            var path = string.Join(".", written.Path);
            if (!string.Equals(field.Field, path, StringComparison.Ordinal))
                throw new InvalidOperationException($"the field '{path}' of the example '{core.Name}' lowers to '{field.Field}'");
            var fieldType = written.Path.Count == 1
                ? fields.FirstOrDefault(f => f.Name == written.Path[0])?.Type
                : null;
            return $"{field.Field}: {session.Expressions.EmitCoerced(written.Value, fieldType)}";
        });
        if (core.Fields.Length == 0)
            writer.WriteLine();
        else
            using (writer.Indent())
                writer.WriteRenderedLine(string.Join(",\n" + writer.CurrentIndent, assignments));
        writer.WriteLine(");");
        writer.WriteLine($"private static {shapeName}? {cache};");
        writer.WriteLine();
    }

    internal static string ExampleCacheField(string exampleName) => $"__example_{exampleName}";
}
