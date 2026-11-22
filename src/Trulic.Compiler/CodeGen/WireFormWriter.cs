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

    /// <summary>
    /// The JSON converters of a shape's or an entity's fields whose type holds
    /// a map, an exact number or a time value, and the attribute that puts each
    /// on its field (#1241). The host writes a <c>TrulicMap</c> as an array of
    /// <c>{ Key, Value }</c> objects, which no parser reads, and reads a time
    /// value by its own rule: an <c>Instant</c> without an offset takes the
    /// machine's, and an ISO 8601 <c>Duration</c> is refused. Through its
    /// converter such a field is written in the form its parser reads, a map
    /// as an object keyed by each key's text (as the wire form of a union with
    /// type cases writes it), and read back through that parser.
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
        string declaration, IReadOnlyList<string> typeParams, IReadOnlyList<FieldDecl> fields, ParserEmitter.Registry? registry,
        string? label = null, bool timeOnly = false)
    {
        var attributes = new Dictionary<string, string>(StringComparer.Ordinal);
        var classes = new StringBuilder();
        if (registry is null)
            return (attributes, "");
        foreach (var field in fields)
        {
            if (registry.Bind(field.Type) is not { } type
                || !(timeOnly ? TakesRecordConverter(field, type, registry.Analysis) : TakesFieldConverter(type, registry.Analysis)))
                continue;
            // The converter is generic over the parameters its field's type
            // uses, in declaration order, and over none when it uses none:
            // the factory closes it by matching the field's type, so a
            // parameter the type does not use has nothing to match.
            var used = typeParams.Where(p => Uses(field.Type, p)).ToList();
            var arguments = used
                .Select((source, index) => (source, emitted: "__T" + index.ToString(System.Globalization.CultureInfo.InvariantCulture)))
                .ToDictionary(pair => pair.source, pair => pair.emitted, StringComparer.Ordinal);
            string? Substitute(string source) => arguments.TryGetValue(source, out var emitted) ? emitted : null;
            var generic = used.Count > 0 ? $"<{string.Join(", ", arguments.Values)}>" : "";
            var open = used.Count > 0 ? $"<{new string(',', used.Count - 1)}>" : "";
            // An escaped keyword (`@lock`) is a member name, not part of a type name.
            var fieldName = field.Name.TrimStart('@');
            var name = $"__Trulic{declaration}_{fieldName}Form";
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
            classes.AppendLine();
            classes.AppendLine(CommonEmitter.CoverageExclusionAttribute);
            classes.AppendLine($"internal sealed class {name}{generic} : {EmittedFrameworkTypeNames.JsonConverterOf}<{self}>");
            classes.AppendLine("{");
            classes.AppendLine($"    public override {self} Read(ref {EmittedFrameworkTypeNames.Utf8JsonReader} reader, {EmittedFrameworkTypeNames.Type} typeToConvert, {EmittedFrameworkTypeNames.JsonSerializerOptions} options)");
            classes.AppendLine("    {");
            classes.AppendLine($"        using {EmittedFrameworkTypeNames.JsonDocument} document = {EmittedFrameworkTypeNames.JsonDocument}.ParseValue(ref reader);");
            classes.AppendLine($"        {EmittedTypeNames.ParseResult}<{self}> parsed = ParseValue({EmittedTypeNames.ParseSupportClass}.Unwrap(document.RootElement.Clone()), \"\", false{argumentParsers});");
            classes.AppendLine("        if (parsed.IsSuccess) return parsed.Value;");
            classes.AppendLine($"        throw new {EmittedFrameworkTypeNames.JsonException}(\"not a {label ?? declaration}.{fieldName}\");");
            classes.AppendLine("    }");
            classes.AppendLine();
            classes.AppendLine($"    public override void Write({EmittedFrameworkTypeNames.Utf8JsonWriter} writer, {self} value, {EmittedFrameworkTypeNames.JsonSerializerOptions} options)");
            classes.AppendLine("    {");
            classes.AppendLine($"        {writers.Write(type, "value")}");
            classes.AppendLine("    }");
            classes.AppendLine();
            classes.Append(ParserEmitter.EmitValueParser(field.Type, registry, redact, used, Substitute));
            if (used.Count > 0)
                EmitReadArgument(classes);
            writers.EmitMethods(classes);
            classes.AppendLine("}");
            if (used.Count > 0)
            {
                EmitFactory(classes, name, open);
                name += "Factory";
            }
            attributes[field.Name] = $"[property: {EmittedFrameworkTypeNames.JsonConverterAttribute}(typeof({name}))] ";
        }
        return (attributes, classes.ToString());
    }

    /// <summary>Whether any of <paramref name="fields"/> gets a JSON converter
    /// (<see cref="FieldConverters"/>).</summary>
    internal static bool HasFieldConverters(IEnumerable<FieldDecl> fields, ParserEmitter.Registry? registry, bool timeOnly = false) =>
        registry is not null
        && fields.Any(field => registry.Bind(field.Type) is { } type
            && (timeOnly ? TakesRecordConverter(field, type, registry.Analysis) : TakesFieldConverter(type, registry.Analysis)));

    /// <summary>
    /// Whether a shape's or an entity's field gets a converter: its type holds
    /// a map or an exact number, as before #1374, or a time value
    /// (<see cref="NeedsFieldConverter"/>). The converter for a time value is
    /// left off a type that reaches an alias over an <c>Option</c>
    /// (<see cref="ReadingOf"/>), whose parser takes only a host value, so it
    /// could write the value but not read it back; such a field keeps the form
    /// it had.
    /// </summary>
    private static bool TakesFieldConverter(BoundType type, ModuleAnalysis analysis) =>
        NeedsFieldConverter(type, analysis, timeValues: false)
        || (NeedsFieldConverter(type, analysis) && !ReadingOf(type, analysis).ReachesOptionAlias);

    /// <summary>
    /// The converter of a generic case's field whose type is the type
    /// parameter: a time argument is read and written by the parser's text
    /// rule (<c>OptionsFor</c>), and any other argument with the host's own
    /// options, unchanged, so it is read and written as the host's
    /// <c>JsonSerializer</c> does.
    /// </summary>
    private static void EmitArgumentPassthrough(StringBuilder sb, string name)
    {
        var options = $"{EmittedTypeNames.ParseSupportClass}.IsTimeValue(typeof(__T0)) ? {EmittedTypeNames.ParseSupportClass}.OptionsFor(options, typeof(__T0)) : options";
        sb.AppendLine();
        sb.AppendLine(CommonEmitter.CoverageExclusionAttribute);
        sb.AppendLine($"internal sealed class {name}<__T0> : {EmittedFrameworkTypeNames.JsonConverterOf}<__T0>");
        sb.AppendLine("{");
        sb.AppendLine($"    public override __T0 Read(ref {EmittedFrameworkTypeNames.Utf8JsonReader} reader, {EmittedFrameworkTypeNames.Type} typeToConvert, {EmittedFrameworkTypeNames.JsonSerializerOptions} options) =>");
        sb.AppendLine($"        {EmittedFrameworkTypeNames.JsonSerializer}.Deserialize<__T0>(ref reader, {options})!;");
        sb.AppendLine();
        sb.AppendLine($"    public override void Write({EmittedFrameworkTypeNames.Utf8JsonWriter} writer, __T0 value, {EmittedFrameworkTypeNames.JsonSerializerOptions} options) =>");
        sb.AppendLine($"        {EmittedFrameworkTypeNames.JsonSerializer}.Serialize<__T0>(writer, value, {options});");
        sb.AppendLine("}");
    }

    /// <summary>
    /// Whether a field of a case's record, an error case's or a command's gets
    /// a converter (#1374): one that holds a time value its parser reads
    /// (<see cref="ReadingOf"/>), where that parser can be built
    /// (<see cref="BoundaryParserTypeAnalyzer.HasBoundaryParser"/>), and a
    /// field whose type is a bare type parameter, whose converter reads a time
    /// argument by the parser's rule and any other argument with the host's
    /// own options (<see cref="EmitArgumentPassthrough"/>). Every other field
    /// keeps the host's form.
    /// </summary>
    private static bool TakesRecordConverter(FieldDecl field, BoundType type, ModuleAnalysis analysis) =>
        type.Identity is BoundTypeIdentity.TypeParameter
        || (ReadingOf(type, analysis).ReadsTime && BoundaryParserTypeAnalyzer.HasBoundaryParser(field.Type, analysis));

    /// <summary>
    /// The JSON converter of an alias whose base holds a time value its parser
    /// reads (<see cref="ReadingOf"/>), and the attribute that puts it on the
    /// alias's struct; null for any other
    /// alias, which keeps the host's form. The host reads the struct as <c>{ "Value": … }</c> by its own
    /// time rule; through the converter the alias is read in the form its
    /// parser reads, its base value (§3.5.3), by the parser's rule, and
    /// written in that form.
    /// </summary>
    internal static (string Attribute, string Class)? AliasConverter(TypeAliasDecl decl, ParserEmitter.Registry? registry)
    {
        if (registry is null || registry.Bind(decl.BaseType) is not { } baseType
            || registry.Bind(new TypeRef(decl.Name, [], decl.Location)) is not { Identity: BoundTypeIdentity.Declared } alias
            || !ReadingOf(alias, registry.Analysis).ReadsTime)
            return null;
        var name = $"__Trulic{decl.Name}_WireForm";
        // The converter's members (`Read`, `Type`, …) hide an alias of that
        // name, so the alias is spelled as the registry spells a type, from
        // `global::`.
        var self = registry.Render(alias);
        var writers = new Writers(registry);
        var classes = new StringBuilder();
        classes.AppendLine();
        classes.AppendLine(CommonEmitter.CoverageExclusionAttribute);
        classes.AppendLine($"internal sealed class {name} : {EmittedFrameworkTypeNames.JsonConverterOf}<{self}>");
        classes.AppendLine("{");
        classes.AppendLine($"    public override {self} Read(ref {EmittedFrameworkTypeNames.Utf8JsonReader} reader, {EmittedFrameworkTypeNames.Type} typeToConvert, {EmittedFrameworkTypeNames.JsonSerializerOptions} options)");
        classes.AppendLine("    {");
        classes.AppendLine($"        using {EmittedFrameworkTypeNames.JsonDocument} document = {EmittedFrameworkTypeNames.JsonDocument}.ParseValue(ref reader);");
        classes.AppendLine($"        {EmittedTypeNames.ParseResult}<{self}> parsed = {self}.ParseAt({EmittedTypeNames.ParseSupportClass}.Unwrap(document.RootElement.Clone()), \"\", false);");
        classes.AppendLine("        if (parsed.IsSuccess) return parsed.Value;");
        classes.AppendLine($"        throw new {EmittedFrameworkTypeNames.JsonException}(\"not a {decl.Name}\");");
        classes.AppendLine("    }");
        classes.AppendLine();
        classes.AppendLine($"    public override void Write({EmittedFrameworkTypeNames.Utf8JsonWriter} writer, {self} value, {EmittedFrameworkTypeNames.JsonSerializerOptions} options)");
        classes.AppendLine("    {");
        classes.AppendLine($"        {writers.Write(baseType, "value.Value")}");
        classes.AppendLine("    }");
        writers.EmitMethods(classes);
        classes.AppendLine("}");
        return ($"[{EmittedFrameworkTypeNames.JsonConverterAttribute}(typeof({name}))]", classes.ToString());
    }

    /// <summary>What the boundary parser makes of a value of a type: whether
    /// it holds a time scalar, whether the parser reads it from boundary
    /// input rather than taking only a host value of it, and whether it
    /// reaches an alias over an <c>Option</c>, which the parser takes only as
    /// a host value.</summary>
    private readonly record struct TimeReading(bool HoldsTime, bool ParserReads, bool ReachesOptionAlias = false)
    {
        /// <summary>A time value the parser reads, which a converter can
        /// read by the parser's text rule.</summary>
        public bool ReadsTime => HoldsTime && ParserReads;
    }

    /// <summary>
    /// The one walk over a type that answers both questions of
    /// <see cref="TimeReading"/>, through aliases, containers and type
    /// arguments. A scalar is a time scalar or not, and is read when it has a
    /// scalar parser; an <c>Option</c>, a <c>List</c> and a <c>Map</c> are
    /// read when their arguments are; an alias is what its base is, since its
    /// parser reads its base, except an alias over an <c>Option</c>, which its
    /// parser takes only as a host value, so it and anything that holds it is
    /// not read; another declaration with a parser is read, and
    /// holds a time only through its type arguments (its own fields carry
    /// their own converters). Only an alias can reach itself, through its
    /// base, so only the aliases on the current path are tracked, and a cycle
    /// adds nothing.
    /// </summary>
    private static TimeReading ReadingOf(BoundType type, ModuleAnalysis analysis, HashSet<BoundTypeIdentity>? activeAliases = null)
    {
        activeAliases ??= [];
        switch (type.Identity)
        {
            case BoundTypeIdentity.TypeParameter:
                return new(HoldsTime: false, ParserReads: true);
            case BoundTypeIdentity.BuiltIn { Name: var name } when type.TypeArguments.Count == 0:
                return new(TypeMappingPolicy.TypeMappingPolicyFunctions.IsTimeScalar(name), ParserEmitter.HasScalarParser(name));
            case BoundTypeIdentity.BuiltIn { Name: var name }:
                return ArgumentsOf(type, analysis, activeAliases, reads: name is "Option" or "List" or "Map");
        }
        var declaration = analysis.DeclarationOf(type);
        if (declaration?.Declaration is not TypeAliasDecl alias)
            return ArgumentsOf(type, analysis, activeAliases, reads: ParserEmitter.ParserDeclarationOf(type, analysis) is not null);
        if (!activeAliases.Add(type.Identity))
            return new(HoldsTime: false, ParserReads: true);
        try
        {
            if (analysis.BindTypeIn(alias.BaseType, declaration.Module.Name) is not { } aliasBase)
                return new(HoldsTime: false, ParserReads: false);
            var reading = ReadingOf(aliasBase, analysis, activeAliases);
            return analysis.ResolveBaseType(type)?.Base is { Identity: BoundTypeIdentity.BuiltIn { Name: "Option" } }
                ? reading with { ParserReads = false, ReachesOptionAlias = true }
                : reading;
        }
        finally
        {
            activeAliases.Remove(type.Identity);
        }
    }

    private static TimeReading ArgumentsOf(BoundType type, ModuleAnalysis analysis, HashSet<BoundTypeIdentity> activeAliases, bool reads)
    {
        var holds = false;
        var optionAlias = false;
        foreach (var argument in type.TypeArguments)
        {
            var reading = ReadingOf(argument, analysis, activeAliases);
            holds |= reading.HoldsTime;
            reads &= reading.ParserReads;
            optionAlias |= reading.ReachesOptionAlias;
        }
        return new(holds, reads, optionAlias);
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
    internal static string? ScalarText(string scalar, string expr) =>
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
        ["Instant"] = expr => $"{expr}.ToUniversalTime().ToString(\"yyyy-MM-dd'T'HH:mm:ss.FFFFFFF'Z'\", {EmittedFrameworkTypeNames.InvariantCulture})",
        ["LocalDateTime"] = expr => $"{expr}.ToString(\"yyyy-MM-dd'T'HH:mm:ss.FFFFFFF\", {EmittedFrameworkTypeNames.InvariantCulture})",
        ["Date"] = expr => $"{expr}.ToString(\"yyyy-MM-dd\", {EmittedFrameworkTypeNames.InvariantCulture})",
        ["Time"] = expr => $"{expr}.ToString(\"HH:mm:ss.FFFFFFF\", {EmittedFrameworkTypeNames.InvariantCulture})",
        ["Duration"] = expr => $"{expr}.ToString(\"c\", {EmittedFrameworkTypeNames.InvariantCulture})",
        ["Bytes"] = expr => $"{EmittedFrameworkTypeNames.Convert}.ToBase64String({expr}.ToArray())",
    };

    /// <summary>Whether a field of <paramref name="type"/> needs a converter
    /// by the policy (<see cref="TypeMappingPolicy.TypeMappingPolicyFunctions.NeedsFieldConverter"/>);
    /// without <paramref name="timeValues"/>, only for what it needed before
    /// #1374: a map, an exact number or a type parameter.</summary>
    private static bool NeedsFieldConverter(BoundType type, ModuleAnalysis analysis, bool timeValues = true)
    {
        bool Needs(string name, bool opaque) =>
            TypeMappingPolicy.TypeMappingPolicyFunctions.NeedsFieldConverter(name, opaque)
            && (timeValues || opaque || !TypeMappingPolicy.TypeMappingPolicyFunctions.IsTimeScalar(name));
        if (type.Identity is BoundTypeIdentity.TypeParameter)
            return Needs(type.Type.Name, true);
        return analysis.ResolveBaseType(type)?.Base is { } resolved
            && (Needs(resolved.Type.Name, resolved.Identity is BoundTypeIdentity.TypeParameter)
                || resolved.TypeArguments.Any(argument => NeedsFieldConverter(argument, analysis, timeValues)));
    }

    private sealed class Writers(ParserEmitter.Registry registry, Func<string, string?>? substitute = null)
    {
        private string Render(BoundType type) => registry.Render(type, substitute);

        private readonly ModuleAnalysis _analysis = registry.Analysis;
        private readonly Dictionary<string, string> _names = new(StringComparer.Ordinal);
        private readonly List<(string Name, BoundType Type, bool Key)> _pending = [];
        private int _locals;

        public void EmitMethods(StringBuilder sb)
        {
            for (var i = 0; i < _pending.Count; i++)
            {
                var (name, type, key) = _pending[i];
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
                Body(sb, "        ", type);
                sb.AppendLine("    }");
            }
        }

        /// <summary>The statement that writes <paramref name="expr"/>, a
        /// value of <paramref name="type"/>.</summary>
        public string Write(BoundType type, string expr)
        {
            if (type.Identity is BoundTypeIdentity.BuiltIn { Name: var scalar } && type.TypeArguments.Count == 0)
            {
                switch (scalar)
                {
                    case "Integer":
                    case "Decimal":
                        return $"writer.WriteNumberValue({expr});";
                    case "Boolean":
                        return $"writer.WriteBooleanValue({expr});";
                }
                if (ScalarText(scalar, expr) is { } text)
                    return $"writer.WriteStringValue({text});";
            }
            return $"{Method(type, key: false)}(writer, {expr}, options);";
        }

        /// <summary>The generated method that writes a value of
        /// <paramref name="type"/>, or its text as a map key.</summary>
        private string Method(BoundType type, bool key)
        {
            var rendered = (key ? "key " : "") + Render(type);
            if (!_names.TryGetValue(rendered, out var name))
            {
                name = (key ? "__Key" : "__Write") + _names.Count.ToString(System.Globalization.CultureInfo.InvariantCulture);
                _names[rendered] = name;
                _pending.Add((name, type, key));
            }
            return name;
        }

        private void Body(StringBuilder sb, string ind, BoundType type)
        {
            if (type.Identity is BoundTypeIdentity.BuiltIn builtIn)
            {
                switch (builtIn.Name)
                {
                    case "Option" when type.TypeArguments.Count == 1:
                        // None is null, which the parser reads as None (#379).
                        sb.AppendLine($"{ind}if (value.IsSome) {{ {Write(type.TypeArguments[0], "value.Value")} }}");
                        sb.AppendLine($"{ind}else writer.WriteNullValue();");
                        return;
                    case "List" when type.TypeArguments.Count == 1:
                    {
                        var element = Local();
                        sb.AppendLine($"{ind}writer.WriteStartArray();");
                        sb.AppendLine($"{ind}foreach ({Render(type.TypeArguments[0])} {element} in value) {{ {Write(type.TypeArguments[0], element)} }}");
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
                        sb.AppendLine($"{ind}    {Write(type.TypeArguments[1], entry + ".Value")}");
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
                    Fields(sb, ind, type, FieldsOf(node!));
                    return;
                case Kind.Enum:
                    sb.AppendLine($"{ind}writer.WriteStringValue({EmittedTypeNames.ForEnumBoundary(Render(type))}.Format(value));");
                    return;
                case Kind.TypeUnion:
                    TaggedBody(sb, ind, type, (UnionDecl)node!);
                    return;
                case Kind.InlineUnion:
                    InlineBody(sb, ind, type, (UnionDecl)node!, declaration!.Module.Name);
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
        public void TaggedBody(StringBuilder sb, string ind, BoundType union, UnionDecl decl)
        {
            var module = _analysis.DeclaringModuleOf(union)?.Name;
            var self = Render(union);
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
                if (_analysis.CaseTypeOf(union, tag, _analysis.VariantInjectionScope()) is { } caseType)
                {
                    sb.AppendLine($"{ind}        value.TryGet(out {Render(caseType)} {held});");
                    sb.AppendLine($"{ind}        {Write(caseType, held)}");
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
                Payload(sb, ind + "        ", union, variant, held, module);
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
        private void InlineBody(StringBuilder sb, string ind, BoundType union, UnionDecl decl, string module)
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
                Payload(sb, ind + "        ", union, variant, held, module);
                sb.AppendLine($"{ind}        break;");
            }
            sb.AppendLine($"{ind}}}");
            sb.AppendLine($"{ind}writer.WriteEndObject();");
        }

        private void Payload(StringBuilder sb, string ind, BoundType union, UnionVariant variant, string held, string? module)
        {
            foreach (var field in variant.Fields)
            {
                sb.AppendLine($"{ind}writer.WritePropertyName({Quote(field.Name)});");
                sb.AppendLine(_analysis.BindTypeIn(field.Type, module) is { } bound
                    ? $"{ind}{Write(_analysis.Instantiated(bound, union), $"{held}.{CommonEmitter.EscapeCSharpIdentifier(field.Name)}")}"
                    : $"{ind}{EmittedFrameworkTypeNames.JsonSerializer}.Serialize(writer, {held}.{CommonEmitter.EscapeCSharpIdentifier(field.Name)}, {EmittedTypeNames.ParseSupportClass}.ExactOptions(options));");
            }
        }

        private void Fields(StringBuilder sb, string ind, BoundType type, IReadOnlyList<FieldDecl> fields)
        {
            sb.AppendLine($"{ind}writer.WriteStartObject();");
            foreach (var field in fields)
            {
                var member = $"value.{CommonEmitter.EscapeCSharpIdentifier(field.Name)}";
                sb.AppendLine($"{ind}writer.WritePropertyName({Quote(field.Name)});");
                sb.AppendLine(_analysis.MemberTypeOf(type, field.Name) is { } fieldType
                    ? $"{ind}{Write(fieldType, member)}"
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

        private void HostForm(StringBuilder sb, string ind, BoundType type) =>
            sb.AppendLine($"{ind}{EmittedFrameworkTypeNames.JsonSerializer}.Serialize<{Render(type)}>(writer, value, {EmittedTypeNames.ParseSupportClass}.OptionsFor(options, typeof({Render(type)})));");

        private string Local() => "__w" + (_locals++).ToString(System.Globalization.CultureInfo.InvariantCulture);

        private static string Quote(string value) => UnionEmitter.Quote(value);
    }
}
