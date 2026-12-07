using System.Text;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.CodeGen;

/// <summary>
/// The writing half of a type union's wire form (#1241, D8): the
/// <c>Write</c> of its JSON converter writes each case's value in the form
/// the union's parser reads, so that a value written by the host's
/// <c>JsonSerializer</c> reads back through <c>Parse</c>, <c>ParseDraft</c>
/// and <c>JsonSerializer</c> alike. The host's own serialization of a value
/// is not that form: an alias is a record with a <c>Value</c> property, an
/// inline union is a record without its <c>$type</c> tag, an enum is its
/// number. So the writer follows the parser type by type: a scalar as its
/// parser reads it; an alias as its base; a shape or an entity as the map of
/// its fields; an enum as its wire string; an inline union tagged with
/// <c>$type</c> beside its payload fields; a union with type cases as
/// <c>{ "case": …, "value": … }</c>; a list, a map and an option through
/// their elements. A type the parser reads only as a host value (a trait, an
/// error) is written as the host writes it.
/// </summary>
internal static class WireFormWriter
{
    /// <summary>The <c>Write</c> override of the converter of
    /// <paramref name="decl"/>, and the writers it calls; null when the
    /// union does not bind in the registry's module.</summary>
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

    internal static (string Attribute, string Class)? InlineUnionConverter(UnionDecl decl, ParserEmitter.Registry? registry)
    {
        if (registry is null || decl.TypeParams.Count != 0
            || registry.Bind(new TypeRef(decl.Name, [], decl.Location)) is not { } union)
            return null;
        var self = registry.Render(union);
        var name = ConverterName([decl.Name], "WireForm");
        var writers = new Writers(registry);
        var classes = new StringBuilder();
        EmitConverterClass(classes, name, self,
            $"{self}.ParseAt(document.RootElement, \"\", false)", decl.Name,
            writers.Write(union, "value"), writers);
        return ($"[{EmittedFrameworkTypeNames.JsonConverterAttribute}(typeof({name}))]", classes.ToString());
    }

    /// <summary>
    /// The JSON converters of a shape's or an entity's fields whose type holds
    /// a type that requires its boundary parser, and the attribute that puts
    /// each on its field. The converter reads through that parser and writes
    /// its wire form.
    /// </summary>
    /// <remarks>
    /// A generic declaration's converter is generic over the type parameters
    /// its field's type uses, in declaration order (<c>__T0</c>, …), and the
    /// attribute names a factory that closes it over the arguments the
    /// field's type is instantiated with, since an attribute cannot name a
    /// type parameter. A field whose type uses none has a converter that is
    /// not generic, named by the attribute itself. A value of a type parameter is
    /// written and read as the host's <c>JsonSerializer</c> writes and reads
    /// the type argument, as it does a field of that type; a type parameter is
    /// never a map key (it orders nothing, TRULIC2125).
    /// </remarks>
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
            // The converter is generic over the parameters its field's type
            // uses, in declaration order, and over none when it uses none:
            // the factory closes it by matching the field's type, so a
            // parameter the type does not use has nothing to match.
            var used = typeParams.Where(p => Uses(field.Type, p)).ToList();
            if (!TakesConverter(field, type, registry.Analysis, timeOnly, genericCase && used.Count > 0))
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
            var self = registry.Render(type, Substitute);
            var writers = new Writers(registry, Substitute);
            var redact = field.Tags.Any(t => string.Equals(t.Name, "PII", StringComparison.Ordinal));
            var argumentParsers = string.Concat(arguments.Values.Select(emitted =>
                $", (object? __raw, string __path, bool __draft) => ReadArgument<{emitted}>(__raw, __path, options)"));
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
                }, handleNull: type.Identity is BoundTypeIdentity.BuiltIn { Name: "String" });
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

    /// <summary>
    /// The JSON converters for a family of nested records (inline union cases,
    /// error cases, or transition commands), on each field that holds a time
    /// value its parser reads, on a bare type parameter, and on an open
    /// container field of a generic union case. Returns a
    /// <c>(recordName, fieldName) -&gt; attribute</c> lookup and the converter
    /// classes to append beside the enclosing type.
    /// </summary>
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

    /// <summary>
    /// The name of a converter class, from the names of the declarations and
    /// the field it serves: each part prefixed with its length, so two lists
    /// of parts never give one name, though a Trulic name may hold <c>_</c>
    /// (<c>Ev</c>'s case <c>Seen</c> beside a shape <c>Ev_Seen</c>). A name
    /// starts with a letter or <c>_</c>, never a digit, so the length's digits
    /// end where the name begins.
    /// </summary>
    private static string ConverterName(IReadOnlyList<string> parts, string suffix) =>
        "__Trulic" + string.Concat(parts.Select(part => part.Length.ToString(System.Globalization.CultureInfo.InvariantCulture) + part)) + suffix;

    /// <summary>Whether any of <paramref name="fields"/> gets a JSON converter
    /// (<see cref="FieldConverters"/>).</summary>
    internal static bool HasFieldConverters(IEnumerable<FieldDecl> fields, ParserEmitter.Registry? registry, bool timeOnly = false) =>
        registry is not null
        && fields.Any(field => registry.Bind(field.Type) is { } type
            && TakesConverter(field, type, registry.Analysis, timeOnly));

    /// <summary>
    /// Whether <paramref name="field"/> gets a JSON converter. With
    /// <paramref name="timeOnly"/>, only a case, error or command field that
    /// holds a time value its parser reads, a bare type parameter, or an open
    /// container in a generic union case. Otherwise, a shape or entity field
    /// whose wire form requires the boundary parser.
    /// </summary>
    private static bool TakesConverter(FieldDecl field, BoundType type, ModuleAnalysis analysis, bool timeOnly, bool genericCase = false)
    {
        var reading = ReadingOf(type, analysis);
        var readsField = type.Identity is BoundTypeIdentity.BuiltIn { Name: var name }
            && TypeMappingPolicy.TypeMappingPolicyFunctions.NeedsBoundaryFieldConverter(name, genericCase)
            && reading.ParserReads;
        if (!timeOnly)
            return readsField || reading.TakesFieldConverter;
        return type.Identity is BoundTypeIdentity.TypeParameter
            || ((reading.ReadsTime || (genericCase && readsField)) && BoundaryParserTypeAnalyzer.HasBoundaryParser(field.Type, analysis));
    }

    /// <summary>
    /// The converter of a generic case's field whose type is the type
    /// parameter: a time argument is read and written by the parser's text
    /// rule (<c>OptionsFor</c>), and any other argument with the host's own
    /// options, unchanged, so it is read and written as the host's
    /// <c>JsonSerializer</c> does.
    /// </summary>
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

    /// <summary>
    /// The JSON converter and attribute for an alias that reads a time base
    /// or checks a scalar base. It reads and writes the base value directly.
    /// </summary>
    internal static (string Attribute, string Class)? AliasConverter(TypeAliasDecl decl, ParserEmitter.Registry? registry)
    {
        if (registry is null || registry.Bind(decl.BaseType) is not { } baseType
            || registry.Bind(new TypeRef(decl.Name, [], decl.Location)) is not { Identity: BoundTypeIdentity.Declared } alias
            || !(ReadingOf(alias, registry.Analysis).ReadsTime || IsConstrainedScalar(alias, registry.Analysis)))
            return null;
        var name = ConverterName([decl.Name], "WireForm");
        // The converter's members (`Read`, `Type`, …) hide an alias of that
        // name, so the alias is spelled as the registry spells a type, from
        // `global::`.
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

    /// <summary>What the wire-form policy and boundary parser make of a value
    /// of a type: whether the policy requires a non-time converter (a map, an
    /// exact number or a type parameter), whether it holds a time scalar,
    /// whether the parser reads it from boundary input rather than taking only
    /// a host value, and whether it reaches an alias over an <c>Option</c>,
    /// which the parser takes only as a host value.</summary>
    private readonly record struct TypeReading(
        bool NeedsBaseConverter, bool HoldsTime, bool ParserReads, bool ReachesOptionAlias = false)
    {
        /// <summary>A time value the parser reads, which a converter can
        /// read by the parser's text rule.</summary>
        public bool ReadsTime => HoldsTime && ParserReads;

        /// <summary>Whether a shape's or an entity's field of this type gets a
        /// converter: a map, an exact number or a type parameter, or a time
        /// value that does not reach an alias over an <c>Option</c>.</summary>
        public bool TakesFieldConverter => NeedsBaseConverter || (HoldsTime && !ReachesOptionAlias);
    }

    /// <summary>
    /// The single recursive walk over a type that answers
    /// <see cref="TypeReading"/>, through aliases, containers and type
    /// arguments. A scalar checks the policy
    /// (<see cref="TypeMappingPolicy.TypeMappingPolicyFunctions.NeedsFieldConverter"/>
    /// and <see cref="TypeMappingPolicy.TypeMappingPolicyFunctions.IsTimeScalar"/>)
    /// and whether it has a scalar parser; an <c>Option</c>, a <c>List</c> and
    /// a <c>Map</c> are read when their arguments are; an alias is what its
    /// base is, except an alias over an <c>Option</c>, which its parser takes
    /// only as a host value, so it and anything that holds it is not read;
    /// another declaration with a parser is read, and holds a time or
    /// converter-bearing type only through its type arguments (its own fields
    /// carry their own converters). Only an alias can reach itself, through its
    /// base, so only the aliases on the current path are tracked, and a cycle
    /// adds nothing.
    /// </summary>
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
            return ArgumentsOf(type, analysis, activeAliases, needsBase: false, reads: ParserEmitter.ParserDeclarationOf(type, analysis) is not null);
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
        BoundType type, ModuleAnalysis analysis, HashSet<BoundTypeIdentity> activeAliases, bool needsBase, bool reads)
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
        }
        return new(needsBase, holds, reads, optionAlias);
    }

    /// <summary>
    /// <c>ReadArgument</c>: a value of a type parameter read as the host's
    /// <c>JsonSerializer</c> reads the type argument, with the options
    /// <c>OptionsFor</c> gives it: a time argument by its boundary text rule,
    /// a host type by the host's. The value arrives as the parser hands it
    /// on, a scalar unwrapped or a JSON element.
    /// </summary>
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

    /// <summary>
    /// The factory the attribute of a generic declaration's map field names:
    /// it matches the field's type, as the converter writes it over its own
    /// type parameters, against the type the host asks for, and closes the
    /// converter over the arguments that match.
    /// </summary>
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

    /// <summary>Whether <paramref name="type"/> names the type parameter
    /// <paramref name="parameter"/>, itself or in a type argument.</summary>
    private static bool Uses(TypeRef type, string parameter) =>
        string.Equals(type.Name, parameter, StringComparison.Ordinal) || type.TypeArgs.Any(t => Uses(t, parameter));

    /// <summary>A scalar written as a JSON string, as its parser reads
    /// it; null for a scalar that is no string. <c>OptionsFor</c> writes a
    /// time value of a type parameter in the same text.</summary>
    private static string? ScalarText(string scalar, string expr) =>
        ScalarTexts.TryGetValue(scalar, out var text) ? text(expr) : null;

    /// <summary>Each scalar its parser reads from a JSON string, with the
    /// text it is written as. A table rather than a <c>switch</c>: a
    /// string switch compiles to hash and length tests whose
    /// combinations no input reaches.</summary>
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
                    // A shape or union key is the JSON text of its own form,
                    // which the map's parser reads back (ParseSupport.KeyValue).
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

        /// <summary>The statement that writes <paramref name="expr"/>, a
        /// value of <paramref name="type"/>.</summary>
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

        /// <summary>The generated method that writes a value of
        /// <paramref name="type"/>, or its text as a map key.</summary>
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

        /// <summary>What a declaration is written as. Read apart from the
        /// writing, so that no helper is reached from two declaration kinds
        /// of one dispatch.</summary>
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

        /// <summary>A union with type cases: <c>{ "case": tag, "value": … }</c>,
        /// the value in its own case's form and an inline case's value the
        /// map of its payload fields.</summary>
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

        /// <summary>An inline union: its <c>$type</c> tag beside the payload
        /// fields of its variant.</summary>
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

        /// <summary>A map key as the text its parser reads.</summary>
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
            // Every other key that orders is a shape, a union or an error:
            // the JSON text of the form Write gives it, which the boundary
            // parser reads back for a shape or a union (an error is read only
            // as a host value, as anywhere else).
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
