using System.Collections.Immutable;
using System.Text;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CoreIr;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Naming;
using Trulic.Compiler.Docs;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.CodeGen;

/// <summary>Writes a shape or an entity as a C# record on an <see cref="IndentedCodeWriter"/>. Its checks and its
/// examples come from the record's <see cref="CoreRecordDecl"/>; field types, values and attributes from the typed
/// declaration.</summary>
internal static class ShapeEmitter
{
    internal static IEnumerable<string> EmittedMemberNames(BoundShapeDecl decl) =>
        RecordMemberNames(ReservedMemberNames.ShapeReservedNames, decl);

    internal static IEnumerable<string> RecordMemberNames(IReadOnlyCollection<string> reserved, BoundRecordDecl decl) =>
        reserved
            .Concat(decl.Examples.Select(example => example.Name))
            .Concat(ReservedMemberNames.RejectionMemberNames(decl.Name, decl.Checks))
            .Concat(decl.Fields
                .Where(field => !(field.Type.Arity == 0
                    && string.Equals(field.Type.Head, field.Name, StringComparison.Ordinal)))
                .Select(field => field.Name));

    internal static string Emit(BoundShapeDecl decl, IReadOnlyList<TraitDecl>? traits, IReadOnlyDictionary<string, TagDecl>? tagDecls, ParserEmitter.Registry? parserRegistry, IReadOnlyDictionary<string, string>? docCrefs, EmitContext? context, IReadOnlyDictionary<string, string>? genericParameterNames, string? nestedMembers, Func<BoundCheck, string?>? rejectionIdentity, CodeGenSession session) =>
        EmitRecord(
            decl, identityFields: null, traits, tagDecls, parserRegistry, docCrefs, context, genericParameterNames,
            nestedMembers, rejectionIdentity, session);

    /// <remarks>A trait the record implements is read from its written declaration, which may be another module's
    /// (#1651).</remarks>
    internal static string EmitRecord(
        BoundRecordDecl decl,
        IReadOnlyList<string>? identityFields,
        IReadOnlyList<TraitDecl>? traits,
        IReadOnlyDictionary<string, TagDecl>? tagDecls,
        ParserEmitter.Registry? parserRegistry,
        IReadOnlyDictionary<string, string>? docCrefs,
        EmitContext? context,
        IReadOnlyDictionary<string, string>? genericParameterNames,
        string? nestedMembers,
        Func<BoundCheck, string?>? rejectionIdentity,
        CodeGenSession session)
    {
        var name = decl.Name;
        var visibility = decl.Visibility;
        var typeParams = decl.TypeParameters;
        var fields = decl.Fields;
        var checks = decl.Checks;
        var isEntity = identityFields is not null;
        context ??= new EmitContext(
            traits is null
                ? new HashSet<string>(StringComparer.Ordinal)
                : new HashSet<string>(traits.Select(t => t.Name), StringComparer.Ordinal),
            tagDecls ?? new Dictionary<string, TagDecl>());
        var writer = new IndentedCodeWriter();
        genericParameterNames ??= GenericParameterEmission.For(decl, parserRegistry is not null);
        using var typeParameters = session.Common.EmittingTypeParameters(name, genericParameterNames);
        var typeParamStr = GenericParameterEmission.TypeParameterList(typeParams, genericParameterNames);
        string? SubstituteTypeParameter(string source) =>
            GenericParameterEmission.Substitute(genericParameterNames, source);

        // The wire form still reads the written fields (#1651).
        var converters = WireFormWriter.FieldConverters([name], typeParams, [.. fields.Select(WireFormWriter.WireField.Of)], parserRegistry);
        string PropertyAttributes(BoundField f) => session.Common.EmitFieldTagAttributes(f.Tags, tagDecls)
            + (converters.Attributes.TryGetValue(f.Name, out var converter) ? converter : "");
        var positionalAttrs = !isEntity || identityFields!.Count > 0;
        var paramList = string.Join(",\n    ",
            fields.Select(f =>
                $"{(positionalAttrs ? CommonEmitter.PositionalPropertyAttributes(f, PropertyAttributes) : PropertyAttributes(f))}{session.Common.ResolveType(f.Type, context, SubstituteTypeParameter)} {f.Name}"));

        var baseTypes = decl.Traits.Select(t => session.Common.ResolveType(t, context)).ToList();
        if (!isEntity)
            baseTypes.Add($"{EmittedFrameworkTypeNames.IComparable}<{name}{typeParamStr}>");
        if (session.Expressions.DeclarationVerifies(decl))
            baseTypes.Add(ExpressionEmitSession.RecheckedInterface);
        var baseClause = baseTypes.Count > 0 ? $" : {string.Join(", ", baseTypes)}" : "";

        var members = fields
            .Select(f => (Name: f.Name, Type: session.Common.ResolveType(f.Type, context, SubstituteTypeParameter)))
            .ToList();
        var owner = CheckOwnerEmitter.OfRecord(session, name, checks, members);
        var coreExamples = ExamplesOf(session, name, decl.Examples);

        writer.WriteRendered(CommonEmitter.EmitDocText(decl.Doc, crefs: docCrefs));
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
                WriteAliasedTraitFields(session, writer, decl.Implementations, decl.Traits, traits, context, SubstituteTypeParameter);
            }
            else
            {
                WriteAliasedTraitFields(session, writer, decl.Implementations, decl.Traits, traits, context, SubstituteTypeParameter);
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
                WriteRendered(writer, sb => session.Expressions.EmitDeclarationVerify(sb, module, decl, name + typeParamStr, checks.Length > 0));

            if (typeParams.Length == 0)
                foreach (var (core, example) in coreExamples)
                    WriteExample(session, writer, name, core, example, docCrefs);

            if (parserRegistry is not null)
            {
                // The boundary parsers still read the written record (#1651).
                var parsers = ParserEmitter.EmitMembers(decl.Syntax, parserRegistry, genericParameterNames);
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
        WriteExampleCompanion(session, writer, name, visibility, typeParams, coreExamples, context, docCrefs);
        WriteRejectionCompanion(session, writer, name, visibility, typeParams, checks, decl.Examples.Length > 0);
        writer.WriteRendered(converters.Classes);
        return writer.ToString();
    }

    /// <summary>The examples of the record <paramref name="name"/> from its core IR, each paired with the block it
    /// lowers.</summary>
    private static List<(CoreExample Core, BoundExample Declared)> ExamplesOf(
        CodeGenSession session, string name, ImmutableArray<BoundExample> examples)
    {
        var core = session.Core?.DeclarationsOf<CoreRecordDecl>()
                .FirstOrDefault(record => string.Equals(record.Name, name, StringComparison.Ordinal))
            ?? throw new InvalidOperationException($"'{name}' has no core IR in the module being emitted");
        if (core.Examples.Length != examples.Length)
            throw new InvalidOperationException($"'{name}' declares {examples.Length} examples and lowers {core.Examples.Length}");
        return [.. core.Examples.Select((example, i) =>
            example.Origin.Location == examples[i].Location && example.Fields.Length == examples[i].Fields.Length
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
        List<(CoreExample Core, BoundExample Declared)> examples,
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
                if (example.Type is not { } spelled || spelled.Arity != typeParams.Count)
                    continue;
                WriteExample(session, writer, session.Common.ResolveType(spelled, context), core, example, crefs);
            }
        }
    }

    private static void WriteRejectionCompanion(
        CodeGenSession session,
        IndentedCodeWriter writer, string name, Visibility visibility, IReadOnlyList<string> typeParams, ImmutableArray<BoundCheck> checks,
        bool hasExamples)
    {
        if (typeParams.Count == 0 || checks.Length == 0)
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
        Func<BoundCheck, string?>? rejectionIdentity)
    {
        if (owner.Checks.Count == 0)
            return;
        var checks = owner.Checks.Select(check => check.Declared).ToList();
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
        IndentedCodeWriter writer, ImmutableArray<BoundImplementation> implementBlocks, ImmutableArray<BoundTypeRef> traitImpls,
        IReadOnlyList<TraitDecl>? traits, EmitContext context, Func<string, string?> substituteTypeParameter)
    {
        if (traits is null || implementBlocks.Length == 0)
            return;

        var traitLookup = traits.ToDictionary(t => t.Name);

        foreach (var impl in implementBlocks)
        {
            if (!traitLookup.TryGetValue(impl.Trait, out var trait))
                continue;

            var traitFieldTypes = trait.Fields.ToDictionary(f => f.Name, f => f.Type);

            foreach (var mapping in impl.Mappings)
            {
                if (!traitFieldTypes.TryGetValue(mapping.TraitField, out var fieldType))
                    continue;

                var csharpType = session.Common.ResolveType(fieldType, context, substituteTypeParameter);
                var sourcePath = string.Join(".", mapping.Source);
                var traitType = traitImpls.FirstOrDefault(t =>
                    string.Equals(t.Head, impl.Trait, StringComparison.Ordinal));
                var traitName = traitType is null
                    ? EmittedTypeNames.ForTrait(impl.Trait)
                    : session.Common.ResolveType(traitType, context);
                writer.WriteLine($"{csharpType} {traitName}.{mapping.TraitField} => {sourcePath};");
            }
        }
    }

    /// <summary>Writes the cached member of an example: each field its core IR names takes its core IR value.</summary>
    private static void WriteExample(CodeGenSession session, IndentedCodeWriter writer, string shapeName, CoreExample core,
        BoundExample example, IReadOnlyDictionary<string, string>? crefs)
    {
        var exampleDoc = example.Doc is null ? "" : DocCommentNormalizer.Normalize(example.Doc);
        var summary = exampleDoc.Length == 0
            ? $"Example: {core.Name}"
            : $"Example: {core.Name} - {exampleDoc}";
        writer.WriteRendered(CommonEmitter.EmitDocText(summary, writer.CurrentIndent, crefs));
        var cache = ExampleCacheField(core.Name);
        writer.WriteLine($"public static {shapeName} {core.Name} => {cache} ??= new(");

        var assignments = core.Fields.Select((field, i) =>
        {
            var path = string.Join(".", example.Fields[i].Path);
            if (!string.Equals(field.Field, path, StringComparison.Ordinal))
                throw new InvalidOperationException($"the field '{path}' of the example '{core.Name}' lowers to '{field.Field}'");
            return $"{field.Field}: {session.Expressions.Value(field.Value)}";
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
