using System.Text;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Lowering;
using Trulic.Compiler.Naming;

namespace Trulic.Compiler.CodeGen;

internal static class WireFormWriter
{
    internal static string? EmitWrite(Hir.BoundUnionDecl decl, ParserEmitter.Registry registry)
    {
        if (registry.Analysis.BindTypeNamed(decl.Name, decl.Location) is not { } union
            || registry.Analysis.DeclarationOf(union) is not { } declaration)
            return null;
        var writers = new Writers(registry);
        var self = registry.Render(union);
        var sb = new StringBuilder();
        sb.AppendLine($"    public override void Write({EmittedFrameworkTypeNames.Utf8JsonWriter} writer, {self} value, {EmittedFrameworkTypeNames.JsonSerializerOptions} options)");
        sb.AppendLine("    {");
        writers.TaggedBody(sb, "        ", union, declaration);
        sb.AppendLine("    }");
        writers.EmitMethods(sb);
        return sb.ToString();
    }

    internal static (string Attribute, string Class)? RecordConverter(Hir.BoundRecordDecl decl, ParserEmitter.Registry? registry)
    {
        if (registry is null
            || registry.Analysis.BindTypeNamed(decl.Name, decl.Location) is not { Identity: BoundTypeIdentity.Declared declared } head)
            return null;
        var typeParams = decl.TypeParameters;
        var typeArguments = typeParams.Select(p => BoundType.Made(
            p, new BoundTypeIdentity.TypeParameter(declared.ModuleName, declared.Name, p), [], decl.Location)).ToList();
        var record = typeParams.Length == 0
            ? head
            : BoundType.Made(head.Name.Head, declared, typeArguments, head.Location);
        var arguments = ConverterTypeParameters(typeParams);
        string? Substitute(string source) => arguments.TryGetValue(source, out var emitted) ? emitted : null;
        var self = registry.Render(record, Substitute);
        var name = ConverterName([decl.Name], "WireForm");
        var writers = new Writers(registry, Substitute);
        var root = typeParams.Length > 0 ? "document.RootElement.Clone()" : "document.RootElement";
        var argParsers = ArgumentParsers(arguments.Values);
        var fastWrite = writers.Write(record, "value", IntegerFormatting.Field);
        var hostWrite = BuildHostOptionsFieldsWrite(decl.Fields, self, registry, writers, Substitute);
        var classes = new StringBuilder();
        EmitConverterClass(
            classes,
            $"{name}{GenericParameters(arguments)}",
            self,
            $"(options.PropertyNamingPolicy is not null || options.Converters.Count > 0 ? ReadWithHostOptions({root}, options) : ({EmittedTypeNames.TrulicJson}.GetRestorationToken(options) is {{ }} __rt ? {self}.__RestoreAt({root}, \"\", __rt{argParsers}) : {self}.ParseAt({root}, \"\", false{argParsers})))",
            decl.Name,
            $"if (options.PropertyNamingPolicy is not null || options.Converters.Count > 0) WriteWithHostOptions(writer, value, options); else {{ {fastWrite} }}",
            writers,
            extraMembers: sb =>
            {
                EmitHostOptionsFieldsRead(sb, decl.ProtectedFields(), self, $"{self}.ParseAt", $"{self}.__RestoreAt", argParsers, registry, Substitute, isCaseParser: false);
                sb.Append(hostWrite);
            },
            guardAliasWrite: true);
        if (typeParams.Length > 0)
        {
            EmitFactory(classes, name, typeParams.Length);
            name += "Factory";
        }
        return ($"[{EmittedFrameworkTypeNames.JsonConverterAttribute}(typeof({name}))]", classes.ToString());
    }

    private static bool IsDirectTrulicRecord(BoundType type, ModuleAnalysis analysis) =>
        type.Identity is BoundTypeIdentity.Declared
        && analysis.DeclarationOf(type)?.Kind is TypeDeclarationKind.Shape or TypeDeclarationKind.Entity;

    private static bool AcceptsHostConverterField(BoundType type, ModuleAnalysis analysis) =>
        type.Identity is BoundTypeIdentity.Declared
        && analysis.DeclarationOf(type)?.Kind is TypeDeclarationKind.Union or TypeDeclarationKind.Error;

    private static void EmitHostOptionsFieldsRead(
        StringBuilder sb,
        IReadOnlyList<Hir.BoundField> fields,
        string self,
        string parseMethod,
        string restoreMethod,
        string argParsers,
        ParserEmitter.Registry registry,
        Func<string, string?> substitute,
        bool isCaseParser)
    {
        var applyPolicy = registry.Boundary.Casing == Config.BoundaryCasing.Pascal;
        var wireNames = fields.Select(f => UnionEmitter.Quote(registry.WireName(f.Name))).ToArray();
        if (applyPolicy && wireNames.Length > 0)
        {
            sb.AppendLine();
            sb.AppendLine($"    private static readonly string[] __WireNames = new string[] {{ {string.Join(", ", wireNames)} }};");
        }
        sb.AppendLine();
        sb.AppendLine($"    private static {EmittedTypeNames.ParseResult}<{self}> ReadWithHostOptions({EmittedFrameworkTypeNames.JsonElement} root, {EmittedFrameworkTypeNames.JsonSerializerOptions} options)");
        sb.AppendLine("    {");
        var nonObjectCall = isCaseParser
            ? $"{parseMethod}(root, \"\", false, {EmittedTypeNames.TrulicJson}.GetRestorationToken(options){argParsers})"
            : $"({EmittedTypeNames.TrulicJson}.GetRestorationToken(options) is {{ }} __rt0 ? {restoreMethod}(root, \"\", __rt0{argParsers}) : {parseMethod}(root, \"\", false{argParsers}))";
        sb.AppendLine($"        if (root.ValueKind != {EmittedFrameworkTypeNames.JsonValueKind}.Object) return {nonObjectCall};");
        sb.AppendLine($"        {EmittedFrameworkTypeNames.Dictionary}<string, object?> __map = new {EmittedFrameworkTypeNames.Dictionary}<string, object?>({fields.Count}, {EmittedFrameworkTypeNames.StringComparer}.Ordinal);");
        foreach (var field in fields)
        {
            var wire = registry.WireName(field.Name);
            var wireLit = UnionEmitter.Quote(wire);
            var lookup = applyPolicy
                ? $"(options.PropertyNamingPolicy is not null ? options.PropertyNamingPolicy.ConvertName({wireLit}) : {wireLit})"
                : wireLit;
            var keyVar = "__k_" + field.Name;
            var propVar = "__p_" + field.Name;
            sb.AppendLine($"        string {keyVar} = {lookup};");
            sb.AppendLine($"        if (root.TryGetProperty({keyVar}, out {EmittedFrameworkTypeNames.JsonElement} {propVar}))");
            sb.AppendLine("        {");
            if (field.Type.Type is { } ft)
            {
                var fieldCs = registry.Render(ft, substitute);
                var redactArg = registry.ShouldRedact(field.Tags) ? ", redact: true" : "";
                if (AcceptsHostConverterField(ft, registry.Analysis))
                {
                    sb.AppendLine($"            if (options.Converters.Count > 0 && {EmittedTypeNames.TrulicJson}.TryGetHostConverter(options, typeof({fieldCs}), out {EmittedFrameworkTypeNames.JsonConverterOf}? __hc_{field.Name}))");
                    sb.AppendLine($"                __map[{wireLit}] = {EmittedTypeNames.TrulicJson}.WrapHostValue<{fieldCs}>({EmittedTypeNames.TrulicJson}.ReadWithHostConverter<{fieldCs}>({propVar}, __hc_{field.Name}!, options, {keyVar}, false{redactArg}));");
                    sb.AppendLine($"            else __map[{wireLit}] = {propVar};");
                }
                else if (IsDirectTrulicRecord(ft, registry.Analysis))
                {
                    sb.AppendLine($"            if ({propVar}.ValueKind == {EmittedFrameworkTypeNames.JsonValueKind}.Null) __map[{wireLit}] = {propVar};");
                    sb.AppendLine($"            else __map[{wireLit}] = {EmittedTypeNames.TrulicJson}.WrapHostValue<{fieldCs}>({EmittedTypeNames.TrulicJson}.ReadDirectRecord<{fieldCs}>({propVar}, options, {keyVar}{redactArg}));");
                }
                else
                {
                    sb.AppendLine($"            __map[{wireLit}] = {propVar};");
                }
            }
            else
            {
                sb.AppendLine($"            __map[{wireLit}] = {propVar};");
            }
            sb.AppendLine("        }");
        }
        sb.AppendLine($"        {EmittedTypeNames.ParseResult}<{self}> __parsed;");
        sb.AppendLine($"        using ({EmittedTypeNames.TrulicJson}.HostJsonReadScope __scope = {EmittedTypeNames.TrulicJson}.BeginHostJsonRead())");
        var mapCall = isCaseParser
            ? $"{parseMethod}(__map, \"\", false, {EmittedTypeNames.TrulicJson}.GetRestorationToken(options){argParsers})"
            : $"({EmittedTypeNames.TrulicJson}.GetRestorationToken(options) is {{ }} __rt ? {restoreMethod}(__map, \"\", __rt{argParsers}) : {parseMethod}(__map, \"\", false{argParsers}))";
        sb.AppendLine($"            __parsed = {mapCall};");
        if (applyPolicy && wireNames.Length > 0)
        {
            sb.AppendLine("        if (!__parsed.IsSuccess && options.PropertyNamingPolicy is not null)");
            sb.AppendLine($"            return {EmittedTypeNames.ParseResult}.Failure<{self}>({EmittedTypeNames.TrulicJson}.ApplyNamingPolicy(__parsed.Errors, options.PropertyNamingPolicy, __WireNames));");
        }
        sb.AppendLine("        return __parsed;");
        sb.AppendLine("    }");
    }

    private static string BuildHostOptionsFieldsWrite(
        IReadOnlyList<Hir.BoundField> fields,
        string self,
        ParserEmitter.Registry registry,
        Writers writers,
        Func<string, string?> substitute)
    {
        var applyPolicy = registry.Boundary.Casing == Config.BoundaryCasing.Pascal;
        var sb = new StringBuilder();
        sb.AppendLine();
        sb.AppendLine($"    private static void WriteWithHostOptions({EmittedFrameworkTypeNames.Utf8JsonWriter} writer, {self} value, {EmittedFrameworkTypeNames.JsonSerializerOptions} options)");
        sb.AppendLine("    {");
        sb.AppendLine("        writer.WriteStartObject();");
        foreach (var field in fields)
        {
            var wire = registry.WireName(field.Name);
            var wireLit = UnionEmitter.Quote(wire);
            var propVar = "__wprop_" + field.Name;
            var propExpr = applyPolicy
                ? $"(options.PropertyNamingPolicy is not null ? options.PropertyNamingPolicy.ConvertName({wireLit}) : {wireLit})"
                : wireLit;
            var member = $"value.{CSharpSpelling.EscapeCSharpIdentifier(field.Name)}";
            sb.AppendLine($"        string {propVar} = {propExpr};");
            sb.AppendLine($"        writer.WritePropertyName({propVar});");
            if (field.Type.Type is { } ft)
            {
                var fieldCs = registry.Render(ft, substitute);
                var formatting = DeclaredFieldFormatting(ft, registry.Analysis);
                var fallback = writers.Write(ft, member, formatting, ft);
                if (AcceptsHostConverterField(ft, registry.Analysis))
                {
                    sb.AppendLine($"        if (options.Converters.Count > 0 && {EmittedTypeNames.TrulicJson}.TryGetHostConverter(options, typeof({fieldCs}), out {EmittedFrameworkTypeNames.JsonConverterOf}? __hc_{field.Name}))");
                    sb.AppendLine($"            {EmittedTypeNames.TrulicJson}.WriteWithHostConverter<{fieldCs}>(writer, {member}, __hc_{field.Name}!, options, {propVar});");
                    sb.AppendLine($"        else {{ {fallback} }}");
                }
                else if (IsDirectTrulicRecord(ft, registry.Analysis))
                {
                    sb.AppendLine($"        {EmittedTypeNames.TrulicJson}.WriteDirectRecord<{fieldCs}>(writer, {member}, options, {propVar});");
                }
                else
                {
                    sb.AppendLine($"        {fallback}");
                }
            }
            else
            {
                sb.AppendLine($"        {EmittedFrameworkTypeNames.JsonSerializer}.Serialize(writer, {member}, {EmittedTypeNames.ParseSupportClass}.ExactOptions(options));");
            }
        }
        sb.AppendLine("        writer.WriteEndObject();");
        sb.AppendLine("    }");
        return sb.ToString();
    }

    internal static (Func<string, string?> Attributes, string Classes) CaseRecordConverters(
        string ownerName,
        IReadOnlyList<string> typeParams,
        IReadOnlyList<Hir.BoundVariant> variants,
        ParserEmitter.Registry? registry,
        bool governed = false,
        string? initState = null)
    {
        if (registry is null || variants.Count == 0)
            return (_ => null, "");
        var attributes = new Dictionary<string, string>(StringComparer.Ordinal);
        var classes = new StringBuilder();
        var arguments = ConverterTypeParameters(typeParams);
        string? Substitute(string source) => arguments.TryGetValue(source, out var emitted) ? emitted : null;
        var ownerSelf = typeParams.Count == 0
            ? registry.Session.Expressions.QualifiedInEmittingModule(ownerName)
            : $"{registry.Session.Expressions.QualifiedInEmittingModule(ownerName)}<{string.Join(", ", arguments.Values)}>";
        var root = typeParams.Count > 0 ? "document.RootElement.Clone()" : "document.RootElement";
        var argParsers = ArgumentParsers(arguments.Values);
        foreach (var variant in variants)
        {
            var name = ConverterName([ownerName, variant.Name], "CaseWireForm");
            var self = $"{ownerSelf}.Variants.{variant.Name}";
            var writers = new Writers(registry, Substitute);
            var writeBody = new StringBuilder();
            writeBody.Append("writer.WriteStartObject();");
            foreach (var field in variant.Fields)
            {
                var wire = registry.WireName(field.Name);
                var member = $"value.{CSharpSpelling.EscapeCSharpIdentifier(field.Name)}";
                writeBody.Append($" writer.WritePropertyName({UnionEmitter.Quote(wire)}); ");
                if (field.Type.Type is { } ft)
                {
                    var formatting = DeclaredFieldFormatting(ft, registry.Analysis);
                    writeBody.Append(writers.Write(ft, member, formatting, ft));
                }
                else
                {
                    writeBody.Append($"{EmittedFrameworkTypeNames.JsonSerializer}.Serialize(writer, {member}, {EmittedTypeNames.ParseSupportClass}.ExactOptions(options));");
                }
            }
            writeBody.Append(" writer.WriteEndObject();");

            var hasFields = variant.Fields.Length > 0;
            var hostWrite = hasFields
                ? BuildHostOptionsFieldsWrite(variant.Fields, self, registry, writers, Substitute)
                : "";
            var readCall = hasFields
                ? $"(options.PropertyNamingPolicy is not null || options.Converters.Count > 0 ? ReadWithHostOptions({root}, options) : ParseCase({root}, \"\", false, {EmittedTypeNames.TrulicJson}.GetRestorationToken(options){argParsers}))"
                : $"ParseCase({root}, \"\", false, {EmittedTypeNames.TrulicJson}.GetRestorationToken(options){argParsers})";
            var writeCall = hasFields
                ? $"if (options.PropertyNamingPolicy is not null || options.Converters.Count > 0) WriteWithHostOptions(writer, value, options); else {{ {writeBody} }}"
                : writeBody.ToString();

            EmitConverterClass(
                classes,
                $"{name}{GenericParameters(arguments)}",
                self,
                readCall,
                $"{ownerName}.{variant.Name}",
                writeCall,
                writers,
                extraMembers: sb =>
                {
                    sb.AppendLine();
                    sb.Append(ParserEmitter.EmitCaseRecordParser(variant, self, ownerSelf, typeParams, registry, Substitute, governed, initState));
                    if (hasFields)
                    {
                        EmitHostOptionsFieldsRead(sb, variant.Fields, self, "ParseCase", "ParseCase", argParsers, registry, Substitute, isCaseParser: true);
                        sb.Append(hostWrite);
                    }
                },
                guardAliasWrite: true);
            if (typeParams.Count > 0)
            {
                EmitFactory(classes, name, typeParams.Count);
                name += "Factory";
            }
            attributes[variant.Name] = $"[{EmittedFrameworkTypeNames.JsonConverterAttribute}(typeof({name}))]";
        }
        return (variantName => attributes.TryGetValue(variantName, out var attr) ? attr : null, classes.ToString());
    }

    internal static (string Attribute, string Class)? UnionConverter(Hir.BoundUnionDecl decl, ParserEmitter.Registry? registry)
    {
        if (registry is null
            || registry.Analysis.BindTypeNamed(decl.Name, decl.Location) is not { Identity: BoundTypeIdentity.Declared declared } head)
            return null;
        var typeParams = decl.TypeParameters;
        var typeArguments = typeParams.Select(p => BoundType.Made(
            p, new BoundTypeIdentity.TypeParameter(declared.ModuleName, declared.Name, p), [], decl.Location)).ToList();
        var union = typeParams.Length == 0
            ? head
            : BoundType.Made(head.Name.Head, declared, typeArguments, head.Location);
        var arguments = ConverterTypeParameters(typeParams);
        string? Substitute(string source) => arguments.TryGetValue(source, out var emitted) ? emitted : null;
        var self = registry.Render(union, Substitute);
        var name = ConverterName([decl.Name], "WireForm");
        var writers = new Writers(registry, Substitute, decl);
        var root = typeParams.Length > 0 ? "document.RootElement.Clone()" : "document.RootElement";
        var classes = new StringBuilder();
        EmitConverterClass(
            classes,
            $"{name}{GenericParameters(arguments)}",
            self,
            $"({EmittedTypeNames.TrulicJson}.GetRestorationToken(options) is {{ }} __rt ? {self}.__RestoreAt({root}, \"\", __rt{ArgumentParsers(arguments.Values)}) : {self}.ParseAt({root}, \"\", false{ArgumentParsers(arguments.Values)}))",
            decl.Name,
            writers.Write(union, "value"),
            writers,
            handleNull: decl.Transitions is not null);
        if (typeParams.Length > 0)
        {
            EmitFactory(classes, name, typeParams.Length);
            name += "Factory";
        }
        return ($"[{EmittedFrameworkTypeNames.JsonConverterAttribute}(typeof({name}))]", classes.ToString());
    }

    /// <summary>A member the wire form reads and writes: a record's field or a command's parameter, under the name
    /// the C# member has.</summary>
    internal sealed record WireField(string Name, Hir.BoundTypeRef Type, System.Collections.Immutable.ImmutableArray<Hir.BoundTag> Tags)
    {
        public static WireField Of(Hir.BoundField field) => new(field.Name, field.Type, field.Tags);
    }

    internal static (IReadOnlyDictionary<string, string> Attributes, string Classes) FieldConverters(
        IReadOnlyList<string> declaration, IReadOnlyList<string> typeParams, IReadOnlyList<WireField> fields, ParserEmitter.Registry? registry,
        string? label = null, bool timeOnly = false, bool genericCase = false)
    {
        var attributes = new Dictionary<string, string>(StringComparer.Ordinal);
        var classes = new StringBuilder();
        if (registry is null)
            return (attributes, "");
        foreach (var field in fields)
        {
            if (field.Type.Type is not { } type)
                continue;
            if (!TakesConverter(field.Type, type, registry.Analysis, timeOnly, genericCase))
                continue;
            // An escaped keyword (`@lock`) is a member name, not part of a type name.
            var fieldName = field.Name.TrimStart('@');
            var name = ConverterName([.. declaration, fieldName], "Form");
            var errorLabel = $"{label ?? string.Join(".", declaration)}.{fieldName}";
            if (timeOnly && type.Identity is BoundTypeIdentity.TypeParameter)
            {
                EmitArgumentPassthrough(classes, name);
                EmitFactory(classes, name, 1);
                attributes[field.Name] = $"[property: {EmittedFrameworkTypeNames.JsonConverterAttribute}(typeof({name}Factory))] ";
                continue;
            }
            var inlineUnion = InlineUnionOf(type, registry.Analysis);
            if (inlineUnion is { Arity: 0 })
            {
                EmitNullGuardConverter(classes, name, registry.Render(type), errorLabel);
                attributes[field.Name] = $"[property: {EmittedFrameworkTypeNames.JsonConverterAttribute}(typeof({name}))] ";
                continue;
            }
            var used = typeParams.Where(p => field.Type.WrittenNames.Contains(p, StringComparer.Ordinal)).ToList();
            var arguments = ConverterTypeParameters(used);
            string? Substitute(string source) => arguments.TryGetValue(source, out var emitted) ? emitted : null;
            var self = registry.Render(type, Substitute);
            var writers = new Writers(registry, Substitute);
            var redact = registry.ShouldRedact(field.Tags);
            var handleNull = type.Identity is BoundTypeIdentity.BuiltIn { Name: "String" }
                || inlineUnion is not null;
            EmitConverterClass(
                classes,
                $"{name}{GenericParameters(arguments)}",
                self,
                $"ParseValue({EmittedTypeNames.ParseSupportClass}.Unwrap(document.RootElement.Clone()), \"\", false{ArgumentParsers(arguments.Values)}, {EmittedTypeNames.TrulicJson}.GetRestorationToken(options))",
                errorLabel,
                writers.Write(type, "value", timeOnly ? IntegerFormatting.Canonical : DeclaredFieldFormatting(type, registry.Analysis)),
                writers,
                sb =>
                {
                    sb.AppendLine();
                    sb.Append(ParserEmitter.EmitValueParser(field.Type, registry, redact, used, Substitute));
                }, handleNull: handleNull);
            if (used.Count > 0)
            {
                EmitFactory(classes, name, used.Count);
                name += "Factory";
            }
            attributes[field.Name] = $"[property: {EmittedFrameworkTypeNames.JsonConverterAttribute}(typeof({name}))] ";
        }
        return (attributes, classes.ToString());
    }

    private enum IntegerFormatting { Canonical, Field, ListElement }

    // Keep the canonical writer on paths that already used it before boundary field converters.
    private static IntegerFormatting DeclaredFieldFormatting(BoundType type, ModuleAnalysis analysis) =>
        ReadingOf(type, analysis).TakesFieldConverter ? IntegerFormatting.Canonical : IntegerFormatting.Field;

    internal static (Func<string, string, string> Attributes, string Classes) RecordConverters(
        IReadOnlyList<string> owner, string labelPrefix, IReadOnlyList<string> typeParams,
        IEnumerable<(string Name, IReadOnlyList<WireField> Fields)> records,
        ParserEmitter.Registry? registry, bool unionCases = false)
    {
        if (registry is null)
            return ((_, _) => "", "");
        var attributes = new Dictionary<(string Record, string Field), string>();
        var classes = new StringBuilder();
        foreach (var (recordName, fields) in records)
        {
            var (fieldAttributes, fieldClasses) = FieldConverters(
                [.. owner, recordName], typeParams, fields, registry, $"{labelPrefix}.{recordName}",
                timeOnly: true, genericCase: unionCases && typeParams.Count > 0);
            foreach (var pair in fieldAttributes)
                attributes[(recordName, pair.Key)] = pair.Value;
            classes.Append(fieldClasses);
        }
        return ((record, field) => attributes.TryGetValue((record, field), out var attribute) ? attribute : "",
            classes.ToString());
    }

    /// <summary>The converter of a union or a record named <paramref name="name"/>: a name no Trulic declaration can take.</summary>
    internal static string UnionConverterName(string name) => ConverterName([name], "WireForm");

    private static string ConverterName(IReadOnlyList<string> parts, string suffix) =>
        "__Trulic" + string.Concat(parts.Select(part => part.Length.ToString(System.Globalization.CultureInfo.InvariantCulture) + part)) + suffix;

    private static BoundTypeDeclaration? InlineUnionOf(BoundType type, ModuleAnalysis analysis) =>
        analysis.DeclarationOf(type) is { Kind: TypeDeclarationKind.Union or TypeDeclarationKind.Error, TypeCaseCount: 0 } union ? union : null;

    private static bool TakesConverter(Hir.BoundTypeRef written, BoundType type, ModuleAnalysis analysis, bool timeOnly, bool genericCase = false)
    {
        var reading = ReadingOf(type, analysis);
        var readsField = type.Identity is BoundTypeIdentity.BuiltIn { Name: var name }
            && Naming.TypeMappingPolicy.TypeMappingPolicyFunctions.NeedsBoundaryFieldConverter(name, genericCase)
            && reading.ParserReads;
        var readsUnion = reading.NeedsUnionConverter && reading.ParserReads;
        var plainInlineUnion = InlineUnionOf(type, analysis) is { Arity: 0 };
        if (!timeOnly)
            return readsField || reading.TakesFieldConverter || plainInlineUnion
                || (readsUnion && BoundaryParserTypeAnalyzer.HasBoundaryParser(written, analysis));
        return type.Identity is BoundTypeIdentity.TypeParameter
            || (genericCase && plainInlineUnion)
            || ((reading.ReadsTime || (genericCase && (readsField || readsUnion)))
                && BoundaryParserTypeAnalyzer.HasBoundaryParser(written, analysis));
    }

    private static void EmitNullGuardConverter(StringBuilder sb, string className, string self, string errorLabel)
    {
        sb.AppendLine();
        sb.AppendLine(CommonEmitter.CoverageExclusionAttribute);
        sb.AppendLine($"internal sealed class {className} : {EmittedFrameworkTypeNames.JsonConverterOf}<{self}>");
        sb.AppendLine("{");
        sb.AppendLine("    public override bool HandleNull => true;");
        sb.AppendLine($"    public override {self} Read(ref {EmittedFrameworkTypeNames.Utf8JsonReader} reader, {EmittedFrameworkTypeNames.Type} typeToConvert, {EmittedFrameworkTypeNames.JsonSerializerOptions} options)");
        sb.AppendLine("    {");
        sb.AppendLine($"        if (reader.TokenType == {EmittedFrameworkTypeNames.JsonTokenType}.Null) throw new {EmittedFrameworkTypeNames.JsonException}(\"not a {errorLabel}\");");
        sb.AppendLine("        return Resolve(options).Read(ref reader, typeToConvert, options)");
        sb.AppendLine($"            ?? throw new {EmittedFrameworkTypeNames.JsonException}(\"not a {errorLabel}\");");
        sb.AppendLine("    }");
        sb.AppendLine();
        sb.AppendLine($"    public override void Write({EmittedFrameworkTypeNames.Utf8JsonWriter} writer, {self} value, {EmittedFrameworkTypeNames.JsonSerializerOptions} options)");
        sb.AppendLine("    {");
        sb.AppendLine($"        if (value is null) throw new {EmittedFrameworkTypeNames.JsonException}(\"not a {errorLabel}\");");
        sb.AppendLine("        Resolve(options).Write(writer, value, options);");
        sb.AppendLine("    }");
        sb.AppendLine();
        sb.AppendLine($"    private static {EmittedFrameworkTypeNames.JsonConverterOf}<{self}> Resolve({EmittedFrameworkTypeNames.JsonSerializerOptions} options)");
        sb.AppendLine("    {");
        sb.AppendLine($"        {EmittedFrameworkTypeNames.JsonConverterOf} converter = options.GetConverter(typeof({self}));");
        sb.AppendLine($"        if (converter is {EmittedFrameworkTypeNames.JsonConverterOf}<{self}> typed) return typed;");
        // GetConverter resolves factories before returning the concrete JsonConverter<T>.
        sb.AppendLine($"        {EmittedFrameworkTypeNames.Type} cursor = converter.GetType();");
        sb.AppendLine($"        while (!cursor.IsGenericType || cursor.GetGenericTypeDefinition() != typeof({EmittedFrameworkTypeNames.JsonConverterOf}<>))");
        sb.AppendLine("            cursor = cursor.BaseType!;");
        sb.AppendLine($"        return ({EmittedFrameworkTypeNames.JsonConverterOf}<{self}>){EmittedFrameworkTypeNames.Activator}.CreateInstance(typeof(Bridge<>).MakeGenericType(cursor.GetGenericArguments()[0]), converter)!;");
        sb.AppendLine("    }");
        sb.AppendLine();
        sb.AppendLine($"    {CommonEmitter.CoverageExclusionAttribute}");
        sb.AppendLine($"    private sealed class Bridge<__TBase> : {EmittedFrameworkTypeNames.JsonConverterOf}<{self}>");
        sb.AppendLine("    {");
        sb.AppendLine($"        private readonly {EmittedFrameworkTypeNames.JsonConverterOf}<__TBase> _inner;");
        sb.AppendLine($"        public Bridge({EmittedFrameworkTypeNames.JsonConverterOf}<__TBase> inner) => _inner = inner;");
        sb.AppendLine($"        public override {self}? Read(ref {EmittedFrameworkTypeNames.Utf8JsonReader} reader, {EmittedFrameworkTypeNames.Type} typeToConvert, {EmittedFrameworkTypeNames.JsonSerializerOptions} options) =>");
        sb.AppendLine($"            ({self}?)(object?)_inner.Read(ref reader, typeToConvert, options);");
        sb.AppendLine($"        public override void Write({EmittedFrameworkTypeNames.Utf8JsonWriter} writer, {self} value, {EmittedFrameworkTypeNames.JsonSerializerOptions} options) =>");
        sb.AppendLine("            _inner.Write(writer, (__TBase)(object)value, options);");
        sb.AppendLine("    }");
        sb.AppendLine("}");
    }

    private static void EmitArgumentPassthrough(StringBuilder sb, string name)
    {
        var options = $"{EmittedTypeNames.ParseSupportClass}.ArgumentOptions(options, typeof(__T0))";
        sb.AppendLine();
        sb.AppendLine(CommonEmitter.CoverageExclusionAttribute);
        sb.AppendLine($"internal sealed class {name}<__T0> : {EmittedFrameworkTypeNames.JsonConverterOf}<__T0>");
        sb.AppendLine("{");
        sb.AppendLine($"    public override __T0 Read(ref {EmittedFrameworkTypeNames.Utf8JsonReader} reader, {EmittedFrameworkTypeNames.Type} typeToConvert, {EmittedFrameworkTypeNames.JsonSerializerOptions} options)");
        sb.AppendLine("    {");
        sb.AppendLine($"        using {EmittedTypeNames.TrulicJson}.CivilTimeOperation __civilTime = {EmittedTypeNames.ParseSupportClass}.BeginJsonOperation();");
        sb.AppendLine($"        return {EmittedFrameworkTypeNames.JsonSerializer}.Deserialize<__T0>(ref reader, {options})!;");
        sb.AppendLine("    }");
        sb.AppendLine();
        sb.AppendLine($"    public override void Write({EmittedFrameworkTypeNames.Utf8JsonWriter} writer, __T0 value, {EmittedFrameworkTypeNames.JsonSerializerOptions} options)");
        sb.AppendLine("    {");
        sb.AppendLine($"        using {EmittedTypeNames.TrulicJson}.CivilTimeOperation __civilTime = {EmittedTypeNames.ParseSupportClass}.BeginJsonOperation();");
        sb.AppendLine($"        {EmittedFrameworkTypeNames.JsonSerializer}.Serialize<__T0>(writer, value, {options});");
        sb.AppendLine("    }");
        sb.AppendLine("}");
    }

    internal static (string Attribute, string Class)? AliasConverter(Hir.BoundTypeAliasDecl decl, ParserEmitter.Registry? registry)
    {
        if (registry is null || decl.Base.Type is not { } baseType
            || registry.Analysis.BindTypeNamed(decl.Name, decl.Location) is not { Identity: BoundTypeIdentity.Declared } alias)
            return null;
        var constrained = AliasDefaultClassifier.ChainHasChecks(alias, registry.Analysis);
        var hasParser = ReadingOf(alias, registry.Analysis).ParserReads
            || BoundaryParserTypeAnalyzer.HasBoundaryParser(decl.Base, registry.Analysis);
        var isOptionBase = registry.Analysis.ResolveBaseType(alias)?.Base is { Identity: BoundTypeIdentity.BuiltIn { Name: "Option" } };
        if (!(ReadingOf(alias, registry.Analysis).ReadsTime || IsConstrainedScalar(alias, registry.Analysis) || ((constrained || isOptionBase) && hasParser)))
            return null;
        var name = ConverterName([decl.Name], "WireForm");
        var self = registry.Render(alias);
        var writers = new Writers(registry);
        var classes = new StringBuilder();
        EmitConverterClass(
            classes,
            name,
            self,
            $"({EmittedTypeNames.TrulicJson}.GetRestorationToken(options) is {{ }} __rt ? {self}.__RestoreAt({EmittedTypeNames.ParseSupportClass}.Unwrap(document.RootElement.Clone()), \"\", __rt) : {self}.ParseAt({EmittedTypeNames.ParseSupportClass}.Unwrap(document.RootElement.Clone()), \"\", false))",
            decl.Name,
            writers.Write(baseType, "value.Value"),
            writers,
            handleNull: isOptionBase,
            guardAliasWrite: constrained,
            isValueType: true);
        return ($"[{EmittedFrameworkTypeNames.JsonConverterAttribute}(typeof({name}))]", classes.ToString());
    }

    private static bool IsConstrainedScalar(BoundType alias, ModuleAnalysis analysis) =>
        analysis.ResolveBaseType(alias) is { Base: { Identity: BoundTypeIdentity.BuiltIn { Name: var name }, TypeArguments.Count: 0 } }
        && ParserSurface.HasScalarParser(name) && analysis.AliasChecksOf(alias).Count > 0;

    private static void EmitConverterClass(
        StringBuilder sb, string className, string self, string parseCall, string errorLabel,
        string writeStatement, Writers writers, Action<StringBuilder>? extraMembers = null, bool handleNull = false,
        bool guardAliasWrite = false, bool isValueType = false)
    {
        sb.AppendLine();
        sb.AppendLine(CommonEmitter.CoverageExclusionAttribute);
        sb.AppendLine($"internal sealed class {className} : {EmittedFrameworkTypeNames.JsonConverterOf}<{self}>");
        sb.AppendLine("{");
        if (handleNull)
            sb.AppendLine("    public override bool HandleNull => true;");
        sb.AppendLine($"    public override {self} Read(ref {EmittedFrameworkTypeNames.Utf8JsonReader} reader, {EmittedFrameworkTypeNames.Type} typeToConvert, {EmittedFrameworkTypeNames.JsonSerializerOptions} options)");
        sb.AppendLine("    {");
        sb.AppendLine("        int __depth = reader.CurrentDepth;");
        sb.AppendLine($"        using {EmittedFrameworkTypeNames.JsonDocument} document = {EmittedFrameworkTypeNames.JsonDocument}.ParseValue(ref reader);");
        sb.AppendLine($"        {EmittedTypeNames.ParseResult}<{self}> parsed;");
        sb.AppendLine("        try");
        sb.AppendLine("        {");
        sb.AppendLine($"            parsed = {parseCall};");
        sb.AppendLine("        }");
        sb.AppendLine($"        catch ({EmittedFrameworkTypeNames.JsonException} __jex) when (__depth > 0)");
        sb.AppendLine("        {");
        sb.AppendLine($"            throw {EmittedTypeNames.TrulicJson}.PrepareBoundaryException(__jex, nestedInHost: true);");
        sb.AppendLine("        }");
        sb.AppendLine("        if (parsed.IsSuccess) return parsed.Value;");
        sb.AppendLine($"        throw {EmittedTypeNames.TrulicJson}.ThrowParseFailure({UnionEmitter.Quote(errorLabel)}, parsed.Errors, __depth > 0);");
        sb.AppendLine("    }");
        sb.AppendLine();
        sb.AppendLine($"    public override void Write({EmittedFrameworkTypeNames.Utf8JsonWriter} writer, {self} value, {EmittedFrameworkTypeNames.JsonSerializerOptions} options)");
        sb.AppendLine("    {");
        if (handleNull && !isValueType)
            sb.AppendLine($"        if (value is null) throw new {EmittedFrameworkTypeNames.JsonException}(\"not a {errorLabel}\");");
        if (guardAliasWrite)
        {
            sb.AppendLine("        try");
            sb.AppendLine("        {");
            sb.AppendLine($"            {writeStatement}");
            sb.AppendLine("        }");
            sb.AppendLine($"        catch ({EmittedTypeNames.AliasValidationException})");
            sb.AppendLine("        {");
            sb.AppendLine($"            throw new {EmittedFrameworkTypeNames.JsonException}(\"Cannot serialize invalid {errorLabel}.\");");
            sb.AppendLine("        }");
        }
        else
        {
            sb.AppendLine($"        {writeStatement}");
        }
        sb.AppendLine("    }");
        extraMembers?.Invoke(sb);
        writers.EmitMethods(sb);
        sb.AppendLine("}");
    }

    private readonly record struct TypeReading(
        bool NeedsBaseConverter, bool HoldsTime, bool ParserReads, bool ReachesOptionAlias = false,
        bool NeedsUnionConverter = false)
    {
        public bool ReadsTime => HoldsTime && ParserReads;

        public bool TakesFieldConverter => NeedsBaseConverter || (HoldsTime && !ReachesOptionAlias);
    }

    private static TypeReading ReadingOf(BoundType type, ModuleAnalysis analysis, HashSet<BoundTypeIdentity>? activeAliases = null)
    {
        activeAliases ??= [];
        switch (type.Identity)
        {
            case BoundTypeIdentity.TypeParameter:
                return new(
                    NeedsBaseConverter: Naming.TypeMappingPolicy.TypeMappingPolicyFunctions.NeedsFieldConverter(type.Name.Head, opaque: true),
                    HoldsTime: false,
                    ParserReads: true);
            case BoundTypeIdentity.BuiltIn { Name: var name } when type.TypeArguments.Count == 0:
            {
                var isTime = Naming.TypeMappingPolicy.TypeMappingPolicyFunctions.IsTimeScalar(name);
                var needsBase = !isTime && Naming.TypeMappingPolicy.TypeMappingPolicyFunctions.NeedsFieldConverter(name, opaque: false);
                return new(needsBase, isTime, ParserSurface.HasScalarParser(name));
            }
            case BoundTypeIdentity.BuiltIn { Name: var name }:
            {
                var needsBase = Naming.TypeMappingPolicy.TypeMappingPolicyFunctions.NeedsFieldConverter(name, opaque: false);
                return ArgumentsOf(type, analysis, activeAliases, needsBase, reads: name is "Option" or "List" or "Set" or "Map" or MapEntry.TypeName);
            }
        }
        var declaration = analysis.DeclarationOf(type);
        if (declaration is not { Kind: TypeDeclarationKind.Alias })
        {
            var needsUnion = declaration is { Kind: TypeDeclarationKind.Union, Arity: > 0 };
            return ArgumentsOf(type, analysis, activeAliases, needsBase: false,
                reads: ParserSurface.ParserDeclarationOf(type, analysis) is not null,
                needsUnion: needsUnion);
        }
        if (!activeAliases.Add(type.Identity))
            return new(NeedsBaseConverter: false, HoldsTime: false, ParserReads: true);
        try
        {
            if (analysis.AliasBaseOf(declaration) is not { } aliasBase)
                return new(NeedsBaseConverter: false, HoldsTime: false, ParserReads: false);
            var reading = ReadingOf(aliasBase, analysis, activeAliases);
            return aliasBase.Identity is BoundTypeIdentity.BuiltIn { Name: "Option" }
                ? reading with { ParserReads = false, ReachesOptionAlias = true }
                : reading;
        }
        finally
        {
            activeAliases.Remove(type.Identity);
        }
    }

    private static TypeReading ArgumentsOf(
        BoundType type, ModuleAnalysis analysis, HashSet<BoundTypeIdentity> activeAliases, bool needsBase, bool reads,
        bool needsUnion = false)
    {
        var holds = false;
        var optionAlias = false;
        foreach (var argument in type.TypeArguments)
        {
            var reading = ReadingOf(argument, analysis, activeAliases);
            needsBase |= reading.NeedsBaseConverter;
            holds |= reading.HoldsTime;
            reads &= reading.ParserReads;
            optionAlias |= reading.ReachesOptionAlias;
            needsUnion |= reading.NeedsUnionConverter;
        }
        return new(needsBase, holds, reads, optionAlias, needsUnion);
    }

    private static Dictionary<string, string> ConverterTypeParameters(IReadOnlyList<string> parameters) =>
        parameters.Select((source, index) => (source, emitted: "__T" + index.ToString(System.Globalization.CultureInfo.InvariantCulture)))
            .ToDictionary(pair => pair.source, pair => pair.emitted, StringComparer.Ordinal);

    private static string GenericParameters(Dictionary<string, string> parameters) =>
        parameters.Count == 0 ? "" : $"<{string.Join(", ", parameters.Values)}>";

    private static string ArgumentParsers(IEnumerable<string> parameters) =>
        string.Concat(parameters.Select(emitted =>
            $", (object? __raw, string __path, bool __draft) => {EmittedTypeNames.ParseSupportClass}.ReadArgument<{emitted}>(__raw, __path, options)"));

    private static void EmitFactory(StringBuilder sb, string converter, int parameterCount)
    {
        var definition = $"typeof({converter}<{new string(',', parameterCount - 1)}>)";
        sb.AppendLine();
        sb.AppendLine(CommonEmitter.CoverageExclusionAttribute);
        sb.AppendLine($"internal sealed class {converter}Factory : {EmittedFrameworkTypeNames.JsonConverterFactory}");
        sb.AppendLine("{");
        sb.AppendLine($"    public override bool CanConvert({EmittedFrameworkTypeNames.Type} typeToConvert) => Arguments(typeToConvert) is not null;");
        sb.AppendLine();
        sb.AppendLine($"    public override {EmittedFrameworkTypeNames.JsonConverterOf}? CreateConverter({EmittedFrameworkTypeNames.Type} typeToConvert, {EmittedFrameworkTypeNames.JsonSerializerOptions} options) =>");
        sb.AppendLine($"        ({EmittedFrameworkTypeNames.JsonConverterOf}){EmittedFrameworkTypeNames.Activator}.CreateInstance({definition}.MakeGenericType(Arguments(typeToConvert)!))!;");
        sb.AppendLine();
        sb.AppendLine($"    private static {EmittedFrameworkTypeNames.Type}[]? Arguments({EmittedFrameworkTypeNames.Type} closed)");
        sb.AppendLine("    {");
        sb.AppendLine($"        {EmittedFrameworkTypeNames.Type} field = {definition}.BaseType!.GetGenericArguments()[0];");
        sb.AppendLine($"        {EmittedFrameworkTypeNames.Type}?[] arguments = new {EmittedFrameworkTypeNames.Type}?[{definition}.GetGenericArguments().Length];");
        sb.AppendLine("        if (!Match(field, closed, arguments)) return null;");
        sb.AppendLine($"        {EmittedFrameworkTypeNames.Type}[] bound = new {EmittedFrameworkTypeNames.Type}[arguments.Length];");
        sb.AppendLine("        for (int i = 0; i < arguments.Length; i++)");
        sb.AppendLine("        {");
        sb.AppendLine("            if (arguments[i] is null) return null;");
        sb.AppendLine("            bound[i] = arguments[i]!;");
        sb.AppendLine("        }");
        sb.AppendLine("        return bound;");
        sb.AppendLine("    }");
        sb.AppendLine();
        sb.AppendLine($"    private static bool Match({EmittedFrameworkTypeNames.Type} open, {EmittedFrameworkTypeNames.Type} closed, {EmittedFrameworkTypeNames.Type}?[] arguments)");
        sb.AppendLine("    {");
        sb.AppendLine("        if (open.IsGenericParameter)");
        sb.AppendLine("        {");
        sb.AppendLine("            int position = open.GenericParameterPosition;");
        sb.AppendLine("            if (arguments[position] is null) arguments[position] = closed;");
        sb.AppendLine("            return arguments[position] == closed;");
        sb.AppendLine("        }");
        sb.AppendLine("        if (!open.IsGenericType) return open == closed;");
        sb.AppendLine("        if (!closed.IsGenericType || open.GetGenericTypeDefinition() != closed.GetGenericTypeDefinition()) return false;");
        sb.AppendLine($"        {EmittedFrameworkTypeNames.Type}[] openArguments = open.GetGenericArguments();");
        sb.AppendLine($"        {EmittedFrameworkTypeNames.Type}[] closedArguments = closed.GetGenericArguments();");
        sb.AppendLine("        for (int i = 0; i < openArguments.Length; i++)");
        sb.AppendLine("            if (!Match(openArguments[i], closedArguments[i], arguments)) return false;");
        sb.AppendLine("        return true;");
        sb.AppendLine("    }");
        sb.AppendLine("}");
    }

    private static string? ScalarText(string scalar, string expr) =>
        ScalarTexts.TryGetValue(scalar, out var text) ? text(expr) : null;

    private static readonly Dictionary<string, Func<string, string>> ScalarTexts = new(StringComparer.Ordinal)
    {
        ["String"] = expr => expr,
        ["Rational"] = expr => $"{expr}.ToString()",
        ["Uuid"] = expr => $"{expr}.ToString()",
        ["Instant"] = expr => $"{EmittedTypeNames.TrulicJson}.FormatInstant({expr})",
        ["LocalDateTime"] = expr => $"{EmittedTypeNames.TrulicText}.Of({expr})",
        ["Date"] = expr => $"{EmittedTypeNames.TrulicText}.Of({expr})",
        ["Time"] = expr => $"{EmittedTypeNames.TrulicText}.Of({expr})",
        ["Duration"] = expr => $"{EmittedTypeNames.TrulicText}.Of({expr})",
        ["Bytes"] = expr => $"{EmittedFrameworkTypeNames.Convert}.ToBase64String({expr}.ToArray())",
    };

    private sealed class Writers(ParserEmitter.Registry registry, Func<string, string?>? substitute = null, Hir.BoundUnionDecl? own = null)
    {
        private string Render(BoundType type) => registry.Render(type, substitute);

        private readonly ModuleAnalysis _analysis = registry.Analysis;
        private readonly Dictionary<(string Type, bool Key, bool DeclaredFields, string? Arguments), string> _names = [];
        private readonly List<(string Name, BoundType Type, bool Key, bool DeclaredFields, BoundType? DeclaredType)> _pending = [];
        private int _locals;

        public void EmitMethods(StringBuilder sb)
        {
            for (var i = 0; i < _pending.Count; i++)
            {
                var (name, type, key, declaredFields, declaredType) = _pending[i];
                sb.AppendLine();
                if (key)
                {
                    sb.AppendLine($"    private static string {name}({Render(type)} value, {EmittedFrameworkTypeNames.JsonSerializerOptions} options)");
                    sb.AppendLine("    {");
                    sb.AppendLine($"        {EmittedFrameworkTypeNames.MemoryStream} buffer = new {EmittedFrameworkTypeNames.MemoryStream}();");
                    sb.AppendLine($"        using ({EmittedFrameworkTypeNames.Utf8JsonWriter} writer = new {EmittedFrameworkTypeNames.Utf8JsonWriter}(buffer)) {{ {Write(type, "value")} }}");
                    sb.AppendLine($"        return {EmittedFrameworkTypeNames.Encoding}.UTF8.GetString(buffer.ToArray());");
                    sb.AppendLine("    }");
                    continue;
                }
                sb.AppendLine($"    private static void {name}({EmittedFrameworkTypeNames.Utf8JsonWriter} writer, {Render(type)} value, {EmittedFrameworkTypeNames.JsonSerializerOptions} options)");
                sb.AppendLine("    {");
                Body(sb, "        ", type, declaredFields, declaredType);
                sb.AppendLine("    }");
            }
        }

        public string Write(BoundType type, string expr, IntegerFormatting formatting = IntegerFormatting.Canonical,
            BoundType? declaredType = null)
        {
            if (declaredType?.Identity is BoundTypeIdentity.TypeParameter)
            {
                // A substituted argument starts its own field policy inside the declared wire form.
                formatting = DeclaredFieldFormatting(type, _analysis);
                declaredType = null;
            }
            if (type.Identity is BoundTypeIdentity.BuiltIn { Name: var scalar } && type.TypeArguments.Count == 0)
            {
                switch (scalar)
                {
                    case "Integer" when formatting == IntegerFormatting.ListElement:
                        return $"{EmittedTypeNames.TrulicJson}.WriteInteger(writer, {expr}, options, listElement: true);";
                    case "Integer" when formatting == IntegerFormatting.Field:
                        return $"{EmittedTypeNames.TrulicJson}.WriteInteger(writer, {expr}, options);";
                    case "Integer":
                    case "Decimal":
                        return $"writer.WriteNumberValue({expr});";
                    case "Boolean":
                        return $"writer.WriteBooleanValue({expr});";
                }
                if (ScalarText(scalar, expr) is { } text)
                    return $"writer.WriteStringValue({text});";
            }
            return $"{Method(type, key: false, declaredFields: formatting != IntegerFormatting.Canonical, declaredType: declaredType)}(writer, {expr}, options);";
        }

        private string Method(BoundType type, bool key, bool declaredFields = false, BoundType? declaredType = null)
        {
            var arguments = declaredType is null ? null : ArgumentPositions(declaredType);
            var rendered = (Render(type), key, declaredFields, arguments);
            if (!_names.TryGetValue(rendered, out var name))
            {
                name = (key ? "__Key" : "__Write") + _names.Count.ToString(System.Globalization.CultureInfo.InvariantCulture);
                _names[rendered] = name;
                _pending.Add((name, type, key, declaredFields, arguments is null ? null : declaredType));
            }
            return name;
        }

        // The closed type is already in the helper key. Only the positions where its arguments start can differ.
        private static string? ArgumentPositions(BoundType type)
        {
            if (type.Identity is BoundTypeIdentity.TypeParameter)
                return "*";
            var arguments = type.TypeArguments.Select(ArgumentPositions).ToArray();
            return arguments.Any(argument => argument is not null) ? $"({string.Join(",", arguments)})" : null;
        }

        private void Body(StringBuilder sb, string ind, BoundType type, bool declaredFields, BoundType? declaredType)
        {
            if (type.Identity is BoundTypeIdentity.BuiltIn builtIn)
            {
                switch (builtIn.Name)
                {
                    case "Option" when type.TypeArguments.Count == 1:
                        // None is null, which the parser reads as None (#379).
                        sb.AppendLine($"{ind}if (value.IsSome) {{ {Write(type.TypeArguments[0], "value.Value", declaredType: declaredType?.TypeArguments[0])} }}");
                        sb.AppendLine($"{ind}else writer.WriteNullValue();");
                        return;
                    case "List" or "Set" when type.TypeArguments.Count == 1:
                    {
                        var element = Local();
                        var formatting = declaredFields ? IntegerFormatting.ListElement : IntegerFormatting.Canonical;
                        sb.AppendLine($"{ind}writer.WriteStartArray();");
                        sb.AppendLine($"{ind}foreach ({Render(type.TypeArguments[0])} {element} in value) {{ {Write(type.TypeArguments[0], element, formatting, declaredType?.TypeArguments[0])} }}");
                        sb.AppendLine($"{ind}writer.WriteEndArray();");
                        return;
                    }
                    case MapEntry.TypeName when type.TypeArguments.Count == 2:
                        sb.AppendLine($"{ind}writer.WriteStartObject();");
                        for (var i = 0; i < MapEntry.FieldNames.Count; i++)
                        {
                            var field = MapEntry.FieldNames[i];
                            sb.AppendLine($"{ind}writer.WritePropertyName(\"{field}\");");
                            sb.AppendLine($"{ind}{Write(type.TypeArguments[i], "value." + field, declaredType: declaredType?.TypeArguments[i])}");
                        }
                        sb.AppendLine($"{ind}writer.WriteEndObject();");
                        return;
                    case "Map" when type.TypeArguments.Count == 2:
                    {
                        var entry = Local();
                        sb.AppendLine($"{ind}writer.WriteStartObject();");
                        sb.AppendLine($"{ind}foreach ({EmittedFrameworkTypeNames.KeyValuePair}<{Render(type.TypeArguments[0])}, {Render(type.TypeArguments[1])}> {entry} in value)");
                        sb.AppendLine($"{ind}{{");
                        sb.AppendLine($"{ind}    writer.WritePropertyName({KeyText(type.TypeArguments[0], entry + ".Key")});");
                        sb.AppendLine($"{ind}    {Write(type.TypeArguments[1], entry + ".Value", declaredType: declaredType?.TypeArguments[1])}");
                        sb.AppendLine($"{ind}}}");
                        sb.AppendLine($"{ind}writer.WriteEndObject();");
                        return;
                    }
                }
                HostForm(sb, ind, type);
                return;
            }

            var declaration = type.Identity is BoundTypeIdentity.Declared ? _analysis.DeclarationOf(type) : null;
            switch (KindOf(declaration))
            {
                case Kind.Alias when _analysis.AliasBaseOf(declaration!) is { } aliasBase:
                    sb.AppendLine($"{ind}{Write(aliasBase, "value.Value")}");
                    return;
                case Kind.Record:
                    Fields(sb, ind, type, declaration!, declaredFields, declaredType);
                    return;
                case Kind.Enum:
                    sb.AppendLine($"{ind}writer.WriteStringValue({EmittedTypeNames.ForEnumBoundary(Render(type))}.Format(value));");
                    return;
                case Kind.TypeUnion:
                    TaggedBody(sb, ind, type, declaration!, declaredType);
                    return;
                case Kind.InlineUnion:
                    InlineBody(sb, ind, type, declaration!, declaredType);
                    return;
            }
            HostForm(sb, ind, type);
        }

        private enum Kind
        {
            Other,
            Alias,
            Record,
            Enum,
            TypeUnion,
            InlineUnion,
        }

        private Kind KindOf(BoundTypeDeclaration? declaration) => declaration?.Kind switch
        {
            TypeDeclarationKind.Alias => Kind.Alias,
            TypeDeclarationKind.Shape or TypeDeclarationKind.Entity => Kind.Record,
            TypeDeclarationKind.Enum => Kind.Enum,
            TypeDeclarationKind.Union when declaration.TypeCaseCount > 0 => Kind.TypeUnion,
            TypeDeclarationKind.Union => Kind.InlineUnion,
            // The converter of another error writes it: only the error's own module knows whether it carries `Unexpected`.
            TypeDeclarationKind.Error when ReferenceEquals(declaration.Declaration.Node, own?.Syntax) => Kind.InlineUnion,
            _ => Kind.Other,
        };

        public void TaggedBody(StringBuilder sb, string ind, BoundType union, BoundTypeDeclaration decl, BoundType? declaredUnion = null)
        {
            var self = Render(union);
            var scope = _analysis.VariantInjectionScope();
            sb.AppendLine($"{ind}writer.WriteStartObject();");
            sb.AppendLine($"{ind}writer.WriteString(\"case\", value.Case);");
            sb.AppendLine($"{ind}writer.WritePropertyName(\"value\");");
            sb.AppendLine($"{ind}switch (value.Case)");
            sb.AppendLine($"{ind}{{");
            foreach (var tag in decl.TypeCaseNames)
            {
                var held = Local();
                sb.AppendLine($"{ind}    case {Quote(tag)}:");
                if (_analysis.CaseTypeOf(union, tag, scope) is { } caseType)
                {
                    var declaredCase = declaredUnion is null ? null : _analysis.CaseTypeOf(declaredUnion, tag, scope);
                    sb.AppendLine($"{ind}        value.TryGet(out {Render(caseType)} {held});");
                    sb.AppendLine($"{ind}        {Write(caseType, held, declaredType: declaredCase)}");
                }
                else
                {
                    sb.AppendLine($"{ind}        {EmittedFrameworkTypeNames.JsonSerializer}.Serialize<object?>(writer, value.Value, {EmittedTypeNames.ParseSupportClass}.ExactOptions(options));");
                }
                sb.AppendLine($"{ind}        break;");
            }
            foreach (var variant in decl.CaseNames)
            {
                var held = Local();
                sb.AppendLine($"{ind}    case {Quote(variant)}:");
                sb.AppendLine($"{ind}        value.TryGet(out {self}.Variants.{variant} {held});");
                sb.AppendLine($"{ind}        writer.WriteStartObject();");
                Payload(sb, ind + "        ", union, decl, variant, held, declaredUnion);
                sb.AppendLine($"{ind}        writer.WriteEndObject();");
                sb.AppendLine($"{ind}        break;");
            }
            sb.AppendLine($"{ind}    default:");
            sb.AppendLine($"{ind}        writer.WriteNullValue();");
            sb.AppendLine($"{ind}        break;");
            sb.AppendLine($"{ind}}}");
            sb.AppendLine($"{ind}writer.WriteEndObject();");
        }

        private void InlineBody(StringBuilder sb, string ind, BoundType union, BoundTypeDeclaration decl, BoundType? declaredUnion)
        {
            var self = Render(union);
            sb.AppendLine($"{ind}if (value is null) throw new {EmittedFrameworkTypeNames.JsonException}({Quote($"not a {decl.Name}")});");
            sb.AppendLine($"{ind}writer.WriteStartObject();");
            sb.AppendLine($"{ind}switch ({CommonEmitter.OpenSubject("value", decl.CaseNames.Count)})");
            sb.AppendLine($"{ind}{{");
            foreach (var variant in decl.CaseNames)
            {
                var held = Local();
                sb.AppendLine($"{ind}    case {self}.Variants.{variant} {held}:");
                sb.AppendLine($"{ind}        writer.WriteString(\"$type\", {Quote(variant)});");
                Payload(sb, ind + "        ", union, decl, variant, held, declaredUnion);
                sb.AppendLine($"{ind}        break;");
            }
            foreach (var added in decl.Kind == TypeDeclarationKind.Error ? own!.Variants.Where(variant => !decl.CaseNames.Contains(variant.Name)) : [])
            {
                var held = Local();
                sb.AppendLine($"{ind}    case {self}.Variants.{added.Name} {held}:");
                sb.AppendLine($"{ind}        writer.WriteString(\"$type\", {Quote(added.Name)});");
                foreach (var field in added.Fields)
                {
                    sb.AppendLine($"{ind}        writer.WritePropertyName({Quote(registry.WireName(decl.Module.Name, field.Name))});");
                    sb.AppendLine($"{ind}        {Write(field.Type.Type!, $"{held}.{field.Name}")}");
                }
                sb.AppendLine($"{ind}        break;");
            }
            sb.AppendLine($"{ind}}}");
            sb.AppendLine($"{ind}writer.WriteEndObject();");
        }

        private void Payload(StringBuilder sb, string ind, BoundType union, BoundTypeDeclaration decl, string variant, string held,
            BoundType? declaredUnion)
        {
            foreach (var field in decl.CaseFieldNames(variant) ?? [])
            {
                var member = $"{held}.{CSharpSpelling.EscapeCSharpIdentifier(field)}";
                sb.AppendLine($"{ind}writer.WritePropertyName({Quote(registry.WireName(decl.Module.Name, field))});");
                if (_analysis.CaseFieldTypeIn(decl, variant, field) is { } bound)
                {
                    var declaredField = declaredUnion is null ? null : _analysis.Instantiated(bound, declaredUnion);
                    sb.AppendLine($"{ind}{Write(_analysis.Instantiated(bound, union), member, declaredType: declaredField)}");
                }
                else
                {
                    sb.AppendLine($"{ind}{EmittedFrameworkTypeNames.JsonSerializer}.Serialize(writer, {member}, {EmittedTypeNames.ParseSupportClass}.ExactOptions(options));");
                }
            }
        }

        private void Fields(StringBuilder sb, string ind, BoundType type, BoundTypeDeclaration record,
            bool declaredFields, BoundType? declaredType)
        {
            sb.AppendLine($"{ind}writer.WriteStartObject();");
            foreach (var field in record.FieldNames)
            {
                var member = $"value.{CSharpSpelling.EscapeCSharpIdentifier(field)}";
                sb.AppendLine($"{ind}writer.WritePropertyName({Quote(registry.WireName(record.Module.Name, field))});");
                var declaredField = declaredFields ? _analysis.FieldTypeIn(record, field)
                    : declaredType is null ? null : _analysis.MemberTypeOf(declaredType, field);
                var formatting = declaredFields && declaredField is not null
                    ? DeclaredFieldFormatting(declaredField, _analysis)
                    : IntegerFormatting.Canonical;
                sb.AppendLine(_analysis.MemberTypeOf(type, field) is { } fieldType
                    ? $"{ind}{Write(fieldType, member, formatting, declaredField)}"
                    : $"{ind}{EmittedFrameworkTypeNames.JsonSerializer}.Serialize(writer, {member}, {EmittedTypeNames.ParseSupportClass}.ExactOptions(options));");
            }
            sb.AppendLine($"{ind}writer.WriteEndObject();");
        }

        private string KeyText(BoundType type, string expr)
        {
            if (type.Identity is BoundTypeIdentity.BuiltIn { Name: var scalar } && type.TypeArguments.Count == 0)
            {
                switch (scalar)
                {
                    case "Integer":
                    case "Decimal":
                        return $"{expr}.ToString({EmittedFrameworkTypeNames.InvariantCulture})";
                    case "Boolean":
                        return $"({expr} ? \"true\" : \"false\")";
                }
                if (ScalarText(scalar, expr) is { } text)
                    return text;
            }
            // An enum is no map key: it does not order (TRULIC2125).
            if (type.Identity is BoundTypeIdentity.Declared
                && _analysis.DeclarationOf(type) is { Kind: TypeDeclarationKind.Alias } declaration
                && _analysis.AliasBaseOf(declaration) is { } aliasBase)
                return KeyText(aliasBase, expr + ".Value");
            return $"{Method(type, key: true)}({expr}, options)";
        }

        private void HostForm(StringBuilder sb, string ind, BoundType type)
        {
            sb.AppendLine($"{ind}using {EmittedTypeNames.TrulicJson}.CivilTimeOperation __civilTime = {EmittedTypeNames.ParseSupportClass}.BeginJsonOperation();");
            sb.AppendLine($"{ind}{EmittedFrameworkTypeNames.JsonSerializer}.Serialize<{Render(type)}>(writer, value, {EmittedTypeNames.ParseSupportClass}.OptionsFor(options, typeof({Render(type)})));");
        }

        private string Local() => "__w" + (_locals++).ToString(System.Globalization.CultureInfo.InvariantCulture);

        private static string Quote(string value) => UnionEmitter.Quote(value);
    }
}
