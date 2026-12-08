using System.Text;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.CodeGen;

internal static class WireFormWriter
{
    internal static string? EmitWrite(UnionDecl decl, ParserEmitter.Registry registry)
    {
        if (registry.Bind(new TypeRef(decl.Name, [], decl.Location)) is not { } union)
            return null;
        var writers = new Writers(registry);
        var self = registry.Render(union);
        var sb = new StringBuilder();
        sb.AppendLine($"    public override void Write({EmittedFrameworkTypeNames.Utf8JsonWriter} writer, {self} value, {EmittedFrameworkTypeNames.JsonSerializerOptions} options)");
        sb.AppendLine("    {");
        writers.TaggedBody(sb, "        ", union, decl);
        sb.AppendLine("    }");
        writers.EmitMethods(sb);
        return sb.ToString();
    }

    internal static (string Attribute, string Class)? UnionConverter(UnionDecl decl, ParserEmitter.Registry? registry)
    {
        if (registry is null || (decl.TypeCases.Count == 0 && decl.TypeParams.Count > 0)
            || registry.Bind(new TypeRef(decl.Name, [], decl.Location)) is not { Identity: BoundTypeIdentity.Declared declared } head)
            return null;
        var typeParams = decl.TypeParams;
        var union = typeParams.Count == 0
            ? head
            : new BoundType(
                new TypeRef(decl.Name, typeParams.Select(p => new TypeRef(p, [], decl.Location)).ToList(), decl.Location),
                declared,
                typeParams.Select(p => new BoundType(
                    new TypeRef(p, [], decl.Location),
                    new BoundTypeIdentity.TypeParameter(declared.ModuleName, declared.Name, p),
                    [])).ToList());
        var arguments = typeParams
            .Select((source, index) => (source, emitted: "__T" + index.ToString(System.Globalization.CultureInfo.InvariantCulture)))
            .ToDictionary(pair => pair.source, pair => pair.emitted, StringComparer.Ordinal);
        string? Substitute(string source) => arguments.TryGetValue(source, out var emitted) ? emitted : null;
        var generic = typeParams.Count > 0 ? $"<{string.Join(", ", arguments.Values)}>" : "";
        var open = typeParams.Count > 0 ? $"<{new string(',', typeParams.Count - 1)}>" : "";
        var self = registry.Render(union, Substitute);
        var name = ConverterName([decl.Name], "WireForm");
        var writers = new Writers(registry, Substitute);
        var argumentParsers = string.Concat(arguments.Values.Select(emitted =>
            $", (object? __raw, string __path, bool __draft) => ReadArgument<{emitted}>(__raw, __path, options)"));
        var root = typeParams.Count > 0 ? "document.RootElement.Clone()" : "document.RootElement";
        var classes = new StringBuilder();
        EmitConverterClass(
            classes,
            $"{name}{generic}",
            self,
            $"{self}.ParseAt({root}, \"\", false{argumentParsers})",
            decl.Name,
            writers.Write(union, "value"),
            writers,
            extraMembers: typeParams.Count > 0 ? EmitReadArgument : null);
        if (typeParams.Count > 0)
        {
            EmitFactory(classes, name, open);
            name += "Factory";
        }
        return ($"[{EmittedFrameworkTypeNames.JsonConverterAttribute}(typeof({name}))]", classes.ToString());
    }

    internal static (IReadOnlyDictionary<string, string> Attributes, string Classes) FieldConverters(
        IReadOnlyList<string> declaration, IReadOnlyList<string> typeParams, IReadOnlyList<FieldDecl> fields, ParserEmitter.Registry? registry,
        string? label = null, bool timeOnly = false, bool genericCase = false)
    {
        var attributes = new Dictionary<string, string>(StringComparer.Ordinal);
        var classes = new StringBuilder();
        if (registry is null)
            return (attributes, "");
        foreach (var field in fields)
        {
            if (registry.Bind(field.Type) is not { } type)
                continue;
            var used = typeParams.Where(p => Uses(field.Type, p)).ToList();
            if (!TakesConverter(field, type, registry.Analysis, timeOnly, genericCase))
                continue;
            var arguments = used
                .Select((source, index) => (source, emitted: "__T" + index.ToString(System.Globalization.CultureInfo.InvariantCulture)))
                .ToDictionary(pair => pair.source, pair => pair.emitted, StringComparer.Ordinal);
            string? Substitute(string source) => arguments.TryGetValue(source, out var emitted) ? emitted : null;
            var generic = used.Count > 0 ? $"<{string.Join(", ", arguments.Values)}>" : "";
            var open = used.Count > 0 ? $"<{new string(',', used.Count - 1)}>" : "";
            // An escaped keyword (`@lock`) is a member name, not part of a type name.
            var fieldName = field.Name.TrimStart('@');
            var name = ConverterName([.. declaration, fieldName], "Form");
            if (timeOnly && type.Identity is BoundTypeIdentity.TypeParameter)
            {
                EmitArgumentPassthrough(classes, name);
                EmitFactory(classes, name, open);
                attributes[field.Name] = $"[property: {EmittedFrameworkTypeNames.JsonConverterAttribute}(typeof({name}Factory))] ";
                continue;
            }
            if (IsPlainInlineUnion(type, registry.Analysis))
            {
                EmitNullGuardConverter(classes, name, registry.Render(type), $"{label ?? string.Join(".", declaration)}.{fieldName}");
                attributes[field.Name] = $"[property: {EmittedFrameworkTypeNames.JsonConverterAttribute}(typeof({name}))] ";
                continue;
            }
            var self = registry.Render(type, Substitute);
            var writers = new Writers(registry, Substitute);
            var redact = field.Tags.Any(t => string.Equals(t.Name, "PII", StringComparison.Ordinal));
            var argumentParsers = string.Concat(arguments.Values.Select(emitted =>
                $", (object? __raw, string __path, bool __draft) => ReadArgument<{emitted}>(__raw, __path, options)"));
            var handleNull = type.Identity is BoundTypeIdentity.BuiltIn { Name: "String" }
                || IsInlineUnion(type, registry.Analysis);
            EmitConverterClass(
                classes,
                $"{name}{generic}",
                self,
                $"ParseValue({EmittedTypeNames.ParseSupportClass}.Unwrap(document.RootElement.Clone()), \"\", false{argumentParsers})",
                $"{label ?? string.Join(".", declaration)}.{fieldName}",
                writers.Write(type, "value", timeOnly ? IntegerFormatting.Canonical : DeclaredFieldFormatting(type, registry.Analysis)),
                writers,
                sb =>
                {
                    sb.AppendLine();
                    sb.Append(ParserEmitter.EmitValueParser(field.Type, registry, redact, used, Substitute));
                    if (used.Count > 0)
                        EmitReadArgument(sb);
                }, handleNull: handleNull);
            if (used.Count > 0)
            {
                EmitFactory(classes, name, open);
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
        IEnumerable<(string Name, IReadOnlyList<FieldDecl> Fields)> records,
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

    private static string ConverterName(IReadOnlyList<string> parts, string suffix) =>
        "__Trulic" + string.Concat(parts.Select(part => part.Length.ToString(System.Globalization.CultureInfo.InvariantCulture) + part)) + suffix;

    internal static bool HasFieldConverters(IEnumerable<FieldDecl> fields, ParserEmitter.Registry? registry, bool timeOnly = false) =>
        registry is not null
        && fields.Any(field => registry.Bind(field.Type) is { } type
            && TakesConverter(field, type, registry.Analysis, timeOnly));

    private static bool IsInlineUnion(BoundType type, ModuleAnalysis analysis) =>
        type.Identity is BoundTypeIdentity.Declared
        && analysis.DeclarationOf(type)?.Declaration is UnionDecl { TypeCases.Count: 0 };

    private static bool IsPlainInlineUnion(BoundType type, ModuleAnalysis analysis) =>
        type.Identity is BoundTypeIdentity.Declared
        && analysis.DeclarationOf(type)?.Declaration is UnionDecl { TypeCases.Count: 0, TypeParams.Count: 0 };

    private static bool TakesConverter(FieldDecl field, BoundType type, ModuleAnalysis analysis, bool timeOnly, bool genericCase = false)
    {
        var reading = ReadingOf(type, analysis);
        var readsField = type.Identity is BoundTypeIdentity.BuiltIn { Name: var name }
            && TypeMappingPolicy.TypeMappingPolicyFunctions.NeedsBoundaryFieldConverter(name, genericCase)
            && reading.ParserReads;
        var readsUnion = reading.NeedsUnionConverter && reading.ParserReads;
        var plainInlineUnion = IsPlainInlineUnion(type, analysis);
        if (!timeOnly)
            return readsField || reading.TakesFieldConverter || plainInlineUnion
                || (readsUnion && BoundaryParserTypeAnalyzer.HasBoundaryParser(field.Type, analysis));
        return type.Identity is BoundTypeIdentity.TypeParameter
            || (genericCase && plainInlineUnion)
            || ((reading.ReadsTime || (genericCase && (readsField || readsUnion)))
                && BoundaryParserTypeAnalyzer.HasBoundaryParser(field.Type, analysis));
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
        sb.AppendLine($"        {self}? value = Resolve(options).Read(ref reader, typeToConvert, options);");
        sb.AppendLine("        if (value is not null) return value;");
        sb.AppendLine($"        throw new {EmittedFrameworkTypeNames.JsonException}(\"not a {errorLabel}\");");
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
        sb.AppendLine($"        for ({EmittedFrameworkTypeNames.Type}? cursor = converter.GetType(); cursor is not null; cursor = cursor.BaseType)");
        sb.AppendLine("        {");
        sb.AppendLine($"            if (cursor.IsGenericType && cursor.GetGenericTypeDefinition() == typeof({EmittedFrameworkTypeNames.JsonConverterOf}<>))");
        sb.AppendLine($"                return ({EmittedFrameworkTypeNames.JsonConverterOf}<{self}>){EmittedFrameworkTypeNames.Activator}.CreateInstance(typeof(Bridge<>).MakeGenericType(cursor.GetGenericArguments()[0]), converter)!;");
        sb.AppendLine("        }");
        sb.AppendLine($"        throw new {EmittedFrameworkTypeNames.NotSupportedException}();");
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

    internal static (string Attribute, string Class)? AliasConverter(TypeAliasDecl decl, ParserEmitter.Registry? registry)
    {
        if (registry is null || registry.Bind(decl.BaseType) is not { } baseType
            || registry.Bind(new TypeRef(decl.Name, [], decl.Location)) is not { Identity: BoundTypeIdentity.Declared } alias
            || !(ReadingOf(alias, registry.Analysis).ReadsTime || IsConstrainedScalar(alias, registry.Analysis)))
            return null;
        var name = ConverterName([decl.Name], "WireForm");
        var self = registry.Render(alias);
        var writers = new Writers(registry);
        var classes = new StringBuilder();
        EmitConverterClass(
            classes,
            name,
            self,
            $"{self}.ParseAt({EmittedTypeNames.ParseSupportClass}.Unwrap(document.RootElement.Clone()), \"\", false)",
            decl.Name,
            writers.Write(baseType, "value.Value"),
            writers);
        return ($"[{EmittedFrameworkTypeNames.JsonConverterAttribute}(typeof({name}))]", classes.ToString());
    }

    private static bool IsConstrainedScalar(BoundType alias, ModuleAnalysis analysis) =>
        analysis.ResolveBaseType(alias) is { Base: { Identity: BoundTypeIdentity.BuiltIn { Name: var name }, TypeArguments.Count: 0 } }
        && ParserEmitter.HasScalarParser(name) && analysis.AliasChecksOf(alias).Count > 0;

    private static void EmitConverterClass(
        StringBuilder sb, string className, string self, string parseCall, string errorLabel,
        string writeStatement, Writers writers, Action<StringBuilder>? extraMembers = null, bool handleNull = false)
    {
        sb.AppendLine();
        sb.AppendLine(CommonEmitter.CoverageExclusionAttribute);
        sb.AppendLine($"internal sealed class {className} : {EmittedFrameworkTypeNames.JsonConverterOf}<{self}>");
        sb.AppendLine("{");
        if (handleNull)
            sb.AppendLine("    public override bool HandleNull => true;");
        sb.AppendLine($"    public override {self} Read(ref {EmittedFrameworkTypeNames.Utf8JsonReader} reader, {EmittedFrameworkTypeNames.Type} typeToConvert, {EmittedFrameworkTypeNames.JsonSerializerOptions} options)");
        sb.AppendLine("    {");
        sb.AppendLine($"        using {EmittedFrameworkTypeNames.JsonDocument} document = {EmittedFrameworkTypeNames.JsonDocument}.ParseValue(ref reader);");
        sb.AppendLine($"        {EmittedTypeNames.ParseResult}<{self}> parsed = {parseCall};");
        sb.AppendLine("        if (parsed.IsSuccess) return parsed.Value;");
        sb.AppendLine($"        throw new {EmittedFrameworkTypeNames.JsonException}(\"not a {errorLabel}\");");
        sb.AppendLine("    }");
        sb.AppendLine();
        sb.AppendLine($"    public override void Write({EmittedFrameworkTypeNames.Utf8JsonWriter} writer, {self} value, {EmittedFrameworkTypeNames.JsonSerializerOptions} options)");
        sb.AppendLine("    {");
        if (handleNull)
            sb.AppendLine($"        if (value is null) throw new {EmittedFrameworkTypeNames.JsonException}(\"not a {errorLabel}\");");
        sb.AppendLine($"        {writeStatement}");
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
                    NeedsBaseConverter: TypeMappingPolicy.TypeMappingPolicyFunctions.NeedsFieldConverter(type.Type.Name, opaque: true),
                    HoldsTime: false,
                    ParserReads: true);
            case BoundTypeIdentity.BuiltIn { Name: var name } when type.TypeArguments.Count == 0:
            {
                var isTime = TypeMappingPolicy.TypeMappingPolicyFunctions.IsTimeScalar(name);
                var needsBase = !isTime && TypeMappingPolicy.TypeMappingPolicyFunctions.NeedsFieldConverter(name, opaque: false);
                return new(needsBase, isTime, ParserEmitter.HasScalarParser(name));
            }
            case BoundTypeIdentity.BuiltIn { Name: var name }:
            {
                var needsBase = TypeMappingPolicy.TypeMappingPolicyFunctions.NeedsFieldConverter(name, opaque: false);
                return ArgumentsOf(type, analysis, activeAliases, needsBase, reads: name is "Option" or "List" or "Map");
            }
        }
        var declaration = analysis.DeclarationOf(type);
        if (declaration?.Declaration is not TypeAliasDecl alias)
        {
            var needsUnion = declaration?.Declaration is UnionDecl { TypeParams.Count: > 0 };
            return ArgumentsOf(type, analysis, activeAliases, needsBase: false,
                reads: ParserEmitter.ParserDeclarationOf(type, analysis) is not null,
                needsUnion: needsUnion);
        }
        if (!activeAliases.Add(type.Identity))
            return new(NeedsBaseConverter: false, HoldsTime: false, ParserReads: true);
        try
        {
            if (analysis.BindTypeIn(alias.BaseType, declaration.Module.Name) is not { } aliasBase)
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

    private static void EmitReadArgument(StringBuilder sb)
    {
        sb.AppendLine();
        sb.AppendLine($"    private static {EmittedTypeNames.ParseResult}<__TArgument> ReadArgument<__TArgument>(object? raw, string path, {EmittedFrameworkTypeNames.JsonSerializerOptions} options)");
        sb.AppendLine("    {");
        sb.AppendLine("        try");
        sb.AppendLine("        {");
        sb.AppendLine($"            using {EmittedTypeNames.TrulicJson}.CivilTimeOperation __civilTime = {EmittedTypeNames.ParseSupportClass}.BeginJsonOperation();");
        sb.AppendLine($"            {EmittedFrameworkTypeNames.JsonSerializerOptions} exact = {EmittedTypeNames.ParseSupportClass}.OptionsFor(options, typeof(__TArgument));");
        sb.AppendLine($"            byte[] json = raw is {EmittedFrameworkTypeNames.JsonElement} element");
        sb.AppendLine($"                ? {EmittedFrameworkTypeNames.Encoding}.UTF8.GetBytes(element.GetRawText())");
        sb.AppendLine($"                : {EmittedFrameworkTypeNames.JsonSerializer}.SerializeToUtf8Bytes<object?>(raw, exact);");
        sb.AppendLine($"            __TArgument? value = {EmittedFrameworkTypeNames.JsonSerializer}.Deserialize<__TArgument>(new {EmittedFrameworkTypeNames.ReadOnlySpan}<byte>(json), exact);");
        sb.AppendLine($"            if (value is not null) return {EmittedTypeNames.ParseResult}.Success<__TArgument>(value);");
        sb.AppendLine("        }");
        sb.AppendLine($"        catch ({EmittedFrameworkTypeNames.JsonException})");
        sb.AppendLine("        {");
        sb.AppendLine("        }");
        sb.AppendLine($"        catch ({EmittedFrameworkTypeNames.NotSupportedException})");
        sb.AppendLine("        {");
        sb.AppendLine("        }");
        sb.AppendLine($"        return {EmittedTypeNames.ParseResult}.Failure<__TArgument>(new {EmittedTypeNames.ParseError}(path, \"InvalidFormat\"));");
        sb.AppendLine("    }");

    }

    private static void EmitFactory(StringBuilder sb, string converter, string open)
    {
        var definition = $"typeof({converter}{open})";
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

    private static bool Uses(TypeRef type, string parameter) =>
        string.Equals(type.Name, parameter, StringComparison.Ordinal) || type.TypeArgs.Any(t => Uses(t, parameter));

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

    private sealed class Writers(ParserEmitter.Registry registry, Func<string, string?>? substitute = null)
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
                    case "List" when type.TypeArguments.Count == 1:
                    {
                        var element = Local();
                        var formatting = declaredFields ? IntegerFormatting.ListElement : IntegerFormatting.Canonical;
                        sb.AppendLine($"{ind}writer.WriteStartArray();");
                        sb.AppendLine($"{ind}foreach ({Render(type.TypeArguments[0])} {element} in value) {{ {Write(type.TypeArguments[0], element, formatting, declaredType?.TypeArguments[0])} }}");
                        sb.AppendLine($"{ind}writer.WriteEndArray();");
                        return;
                    }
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
            var node = declaration?.Declaration;
            switch (KindOf(node))
            {
                case Kind.Alias when _analysis.BindTypeIn(((TypeAliasDecl)node!).BaseType, declaration!.Module.Name) is { } aliasBase:
                    sb.AppendLine($"{ind}{Write(aliasBase, "value.Value")}");
                    return;
                case Kind.Record:
                    Fields(sb, ind, type, FieldsOf(node!), declaration!.Module.Name, declaredFields, declaredType);
                    return;
                case Kind.Enum:
                    sb.AppendLine($"{ind}writer.WriteStringValue({EmittedTypeNames.ForEnumBoundary(Render(type))}.Format(value));");
                    return;
                case Kind.TypeUnion:
                    TaggedBody(sb, ind, type, (UnionDecl)node!, declaredType);
                    return;
                case Kind.InlineUnion:
                    InlineBody(sb, ind, type, (UnionDecl)node!, declaration!.Module.Name, declaredType);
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

        private static Kind KindOf(AstNode? declaration) => declaration switch
        {
            TypeAliasDecl => Kind.Alias,
            ShapeDecl or EntityDecl => Kind.Record,
            EnumDecl => Kind.Enum,
            UnionDecl { TypeCases.Count: > 0 } => Kind.TypeUnion,
            UnionDecl => Kind.InlineUnion,
            _ => Kind.Other,
        };

        private static IReadOnlyList<FieldDecl> FieldsOf(AstNode record) =>
            record is ShapeDecl shape ? shape.Fields : ((EntityDecl)record).Fields;

        public void TaggedBody(StringBuilder sb, string ind, BoundType union, UnionDecl decl, BoundType? declaredUnion = null)
        {
            var module = _analysis.DeclaringModuleOf(union)?.Name;
            var self = Render(union);
            var scope = _analysis.VariantInjectionScope();
            sb.AppendLine($"{ind}writer.WriteStartObject();");
            sb.AppendLine($"{ind}writer.WriteString(\"case\", value.Case);");
            sb.AppendLine($"{ind}writer.WritePropertyName(\"value\");");
            sb.AppendLine($"{ind}switch (value.Case)");
            sb.AppendLine($"{ind}{{");
            foreach (var typeCase in decl.TypeCases)
            {
                var tag = UnionCases.NameOf(typeCase);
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
            foreach (var variant in decl.Variants)
            {
                var held = Local();
                sb.AppendLine($"{ind}    case {Quote(variant.Name)}:");
                sb.AppendLine($"{ind}        value.TryGet(out {self}.Variants.{variant.Name} {held});");
                sb.AppendLine($"{ind}        writer.WriteStartObject();");
                Payload(sb, ind + "        ", union, variant, held, module, declaredUnion);
                sb.AppendLine($"{ind}        writer.WriteEndObject();");
                sb.AppendLine($"{ind}        break;");
            }
            sb.AppendLine($"{ind}    default:");
            sb.AppendLine($"{ind}        writer.WriteNullValue();");
            sb.AppendLine($"{ind}        break;");
            sb.AppendLine($"{ind}}}");
            sb.AppendLine($"{ind}writer.WriteEndObject();");
        }

        private void InlineBody(StringBuilder sb, string ind, BoundType union, UnionDecl decl, string module,
            BoundType? declaredUnion)
        {
            var self = Render(union);
            sb.AppendLine($"{ind}writer.WriteStartObject();");
            sb.AppendLine($"{ind}switch (value)");
            sb.AppendLine($"{ind}{{");
            foreach (var variant in decl.Variants)
            {
                var held = Local();
                sb.AppendLine($"{ind}    case {self}.Variants.{variant.Name} {held}:");
                sb.AppendLine($"{ind}        writer.WriteString(\"$type\", {Quote(variant.Name)});");
                Payload(sb, ind + "        ", union, variant, held, module, declaredUnion);
                sb.AppendLine($"{ind}        break;");
            }
            sb.AppendLine($"{ind}}}");
            sb.AppendLine($"{ind}writer.WriteEndObject();");
        }

        private void Payload(StringBuilder sb, string ind, BoundType union, UnionVariant variant, string held,
            string? module, BoundType? declaredUnion)
        {
            foreach (var field in variant.Fields)
            {
                var member = $"{held}.{CommonEmitter.EscapeCSharpIdentifier(field.Name)}";
                sb.AppendLine($"{ind}writer.WritePropertyName({Quote(field.Name)});");
                if (_analysis.BindTypeIn(field.Type, module) is { } bound)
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

        private void Fields(StringBuilder sb, string ind, BoundType type, IReadOnlyList<FieldDecl> fields, string module,
            bool declaredFields, BoundType? declaredType)
        {
            sb.AppendLine($"{ind}writer.WriteStartObject();");
            foreach (var field in fields)
            {
                var member = $"value.{CommonEmitter.EscapeCSharpIdentifier(field.Name)}";
                sb.AppendLine($"{ind}writer.WritePropertyName({Quote(field.Name)});");
                var declaredField = declaredFields ? _analysis.BindTypeIn(field.Type, module)
                    : declaredType is null ? null : _analysis.MemberTypeOf(declaredType, field.Name);
                var formatting = declaredFields && declaredField is not null
                    ? DeclaredFieldFormatting(declaredField, _analysis)
                    : IntegerFormatting.Canonical;
                sb.AppendLine(_analysis.MemberTypeOf(type, field.Name) is { } fieldType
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
                && _analysis.DeclarationOf(type) is { Declaration: TypeAliasDecl alias } declaration
                && _analysis.BindTypeIn(alias.BaseType, declaration.Module.Name) is { } aliasBase)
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
