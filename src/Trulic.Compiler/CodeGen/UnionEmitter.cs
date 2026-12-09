using System.Text;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.CodeGen;

public static class UnionEmitter
{
    public static string EmitUnion(
        UnionDecl decl,
        bool isDomainEvent = false,
        ParserEmitter.Registry? parserRegistry = null,
        IReadOnlyDictionary<string, string>? docCrefs = null,
        Func<TypeRef, bool>? isTrait = null,
        bool statusColumn = false,
        string? nestedMembers = null) =>
        EmitUnion(decl, isDomainEvent, parserRegistry, docCrefs, isTrait, statusColumn, nestedMembers,
            parserRegistry?.Session ?? new CodeGenSession());

    internal static string EmitUnion(
        UnionDecl decl,
        bool isDomainEvent,
        ParserEmitter.Registry? parserRegistry,
        IReadOnlyDictionary<string, string>? docCrefs,
        Func<TypeRef, bool>? isTrait,
        bool statusColumn,
        string? nestedMembers,
        CodeGenSession session)
    {
        var parsers = parserRegistry is not null ? ParserEmitter.EmitMembers(decl, parserRegistry) : null;
        var variants = decl.Variants;
        var declared = new List<string> { "Variants" };
        if (parserRegistry is not null)
            declared.AddRange(ParserMemberNames);
        if (decl.Transitions is { } block && Analysis.TransitionOwnership.GeneratesCommands(block, decl.TypeParams))
            declared.AddRange(TransitionEmitter.ReservedCommandNames);
        // The walk an entry point re-checks a host's value with (Q1 = B).
        if (session.Expressions.EmittingModuleName is { } module)
        {
            var self = decl.TypeParams.Count > 0 ? $"{decl.Name}<{string.Join(", ", decl.TypeParams)}>" : decl.Name;
            var verify = new StringBuilder();
            session.Expressions.EmitDeclarationVerify(verify, module, decl, self, ownChecks: false);
            if (verify.Length > 0)
                parsers = (parsers is null ? "" : parsers + "\n") + verify;
        }
        if (statusColumn)
            parsers = (parsers is null ? "" : parsers + "\n") + EmitStatusColumn(decl.Name, variants);
        // A transitions block's command union (#744) nests in the union.
        if (!string.IsNullOrEmpty(nestedMembers))
            parsers = (parsers is null ? "" : parsers + "\n") + nestedMembers;
        var converters = WireFormWriter.RecordConverters(
            [decl.Name], decl.Name, decl.TypeParams, variants.Select(variant => (variant.Name, variant.Fields)), parserRegistry,
            unionCases: true);
        var hasTypeCases = decl.TypeCases.Count > 0;
        var isGeneric = decl.TypeParams.Count > 0;
        var wireForm = hasTypeCases == isGeneric ? WireFormWriter.UnionConverter(decl, parserRegistry) : null;
        if (hasTypeCases)
        {
            var write = parserRegistry is not null && !isGeneric ? WireFormWriter.EmitWrite(decl, parserRegistry) : null;
            return EmitTypeUnion(session, decl, isDomainEvent, parsers, write, docCrefs, isTrait ?? (_ => false), converters.Attributes,
                wireForm?.Attribute) + wireForm?.Class + converters.Classes;
        }
        return EmitAbstractUnion(session, decl.Name, decl.TypeParams, variants, decl.Doc, isDomainEvent, parsers, docCrefs,
            declared, rechecked: session.Expressions.DeclarationVerifies(decl), visibility: decl.Visibility, declaredVariants: true,
            fieldAttributes: converters.Attributes, converterAttribute: wireForm?.Attribute) + wireForm?.Class + converters.Classes;
    }

    private static string EmitStatusColumn(string name, IReadOnlyList<UnionVariant> variants)
    {
        var available = string.Join(", ", variants.Select(v => v.Name));
        var sb = new StringBuilder();
        sb.AppendLine("    /// <summary>The state's name, as a status column stores it.</summary>");
        sb.AppendLine("    public string Name => this switch");
        sb.AppendLine("    {");
        foreach (var variant in variants)
            sb.AppendLine($"        Variants.{variant.Name} => \"{variant.Name}\",");
        sb.AppendLine($"        _ => throw new {EmittedFrameworkTypeNames.InvalidOperationException}(),");
        sb.AppendLine("    };");
        sb.AppendLine();
        sb.AppendLine("    /// <summary>The state <paramref name=\"name\"/> names, as a status column stores it.</summary>");
        sb.AppendLine($"    public static {EmittedTypeNames.ParseResult}<{name}> Parse(string name) => name switch");
        sb.AppendLine("    {");
        foreach (var variant in variants)
            sb.AppendLine($"        \"{variant.Name}\" => {EmittedTypeNames.ParseResult}.Success<{name}>({variant.Name}),");
        sb.AppendLine($"        _ => {EmittedTypeNames.ParseResult}.Failure<{name}>(new {EmittedFrameworkTypeNames.List}<{EmittedTypeNames.ParseError}> {{ new {EmittedTypeNames.ParseError}(\"\", \"UnknownUnionTag\", null, new {EmittedFrameworkTypeNames.Dictionary}<string, string> {{ [\"availableTags\"] = \"{available}\" }}) }}),");
        sb.AppendLine("    };");
        return sb.ToString();
    }

    private static string EmitTypeUnion(
        CodeGenSession session,
        UnionDecl decl,
        bool isDomainEvent,
        string? parsers,
        string? write,
        IReadOnlyDictionary<string, string>? docCrefs,
        Func<TypeRef, bool> isTrait,
        Func<string, string, string> fieldAttributes,
        string? converterAttribute)
    {
        var name = decl.Name;
        var typeParams = decl.TypeParams.Count > 0 ? $"<{string.Join(", ", decl.TypeParams)}>" : "";
        var self = name + typeParams;
        var cases = new List<(string Tag, string Type, bool Inline, UnionVariant? Variant)>();
        foreach (var typeCase in decl.TypeCases)
            cases.Add((Analysis.UnionCases.NameOf(typeCase), session.Common.ResolveType(typeCase), false, null));
        foreach (var variant in decl.Variants)
            cases.Add((variant.Name, $"Variants.{variant.Name}", true, variant));

        var sb = new StringBuilder();
        sb.Append(CommonEmitter.EmitDocComment(decl.Doc, crefs: docCrefs));
        var baseTypes = new List<string>();
        if (isDomainEvent) baseTypes.Add(EmittedTypeNames.IDomainEvent);
        baseTypes.Add($"{EmittedFrameworkTypeNames.IEquatable}<{self}>");
        baseTypes.Add($"{EmittedFrameworkTypeNames.IComparable}<{self}>");
        if (session.Expressions.DeclarationVerifies(decl))
            baseTypes.Add(ExpressionEmitSession.RecheckedInterface);
        sb.AppendLine(CommonEmitter.CoverageExclusionAttribute);
        if (converterAttribute is not null)
            sb.AppendLine(converterAttribute);
        else if (decl.TypeParams.Count == 0)
            sb.AppendLine($"[{EmittedFrameworkTypeNames.JsonConverterAttribute}(typeof({name}WireForm))]");
        sb.AppendLine($"{decl.Visibility.CSharpAccessibility()} readonly struct {self} : {string.Join(", ", baseTypes)}");
        sb.AppendLine("{");
        sb.AppendLine("    private readonly object? _value;");
        sb.AppendLine("    private readonly int _case;");
        sb.AppendLine();
        sb.AppendLine($"    private {name}(int @case, object? value)");
        sb.AppendLine("    {");
        sb.AppendLine("        _case = @case;");
        sb.AppendLine("        _value = value;");
        sb.AppendLine("    }");
        sb.AppendLine();
        sb.AppendLine("    /// <summary>The value of the case this union holds.</summary>");
        sb.AppendLine("    public object? Value => _value;");
        sb.AppendLine();
        sb.AppendLine("    /// <summary>The case this union holds, as its declaration writes it.</summary>");
        sb.AppendLine("    public string Case => _case switch");
        sb.AppendLine("    {");
        for (var i = 0; i < cases.Count; i++)
            sb.AppendLine($"        {i} => {Quote(cases[i].Tag)},");
        sb.AppendLine("        _ => \"\",");
        sb.AppendLine("    };");

        for (var i = 0; i < cases.Count; i++)
        {
            var (tag, type, inline, variant) = cases[i];
            sb.AppendLine();
            if (inline)
            {
                if (variant!.Fields.Count > 0)
                {
                    var paramList = string.Join(", ", variant.Fields.Select(f =>
                        $"{session.Common.ResolveType(f.Type)} {CommonEmitter.EscapeCSharpIdentifier(CommonEmitter.ToCamelCase(f.Name))}"));
                    var argList = string.Join(", ", variant.Fields.Select(f =>
                        CommonEmitter.EscapeCSharpIdentifier(CommonEmitter.ToCamelCase(f.Name))));
                    sb.AppendLine($"    public static {self} {variant.Name}({paramList}) => new {self}({i}, new Variants.{variant.Name}({argList}));");
                }
                else
                {
                    sb.AppendLine($"    public static readonly {self} {variant.Name} = new {self}({i}, new Variants.{variant.Name}());");
                }
                sb.AppendLine($"    public static implicit operator {self}({type} value) => new {self}({i}, value);");
                sb.AppendLine($"    public bool TryGet(out {type} value)");
            }
            else
            {
                sb.AppendLine($"    /// <summary>The union holding the case <c>{XmlEscape(tag)}</c>.</summary>");
                sb.AppendLine($"    public {name}({type} value)");
                sb.AppendLine("    {");
                sb.AppendLine($"        _case = {i};");
                sb.AppendLine("        _value = value;");
                sb.AppendLine("    }");
                sb.AppendLine();
                if (!isTrait(decl.TypeCases[i]))
                    sb.AppendLine($"    public static implicit operator {self}({type} value) => new {self}(value);");
                sb.AppendLine();
                sb.AppendLine($"    public bool TryGet(out {type} value)");
            }
            sb.AppendLine("    {");
            sb.AppendLine($"        if (_case == {i}) {{ value = ({type})_value!; return true; }}");
            sb.AppendLine("        value = default!;");
            sb.AppendLine("        return false;");
            sb.AppendLine("    }");
        }

        if (decl.Variants.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("    /// <summary>The records of the inline cases.</summary>");
            sb.AppendLine("    public static class Variants");
            sb.AppendLine("    {");
            foreach (var variant in decl.Variants)
            {
                sb.Append(CommonEmitter.EmitDocComment(variant.Doc, "        ", docCrefs));
                string Attributes(FieldDecl field) => fieldAttributes(variant.Name, field.Name);
                var fields = string.Join(", ", variant.Fields.Select(f =>
                    $"{CommonEmitter.PositionalPropertyAttributes(f, Attributes)}{session.Common.ResolveType(f.Type)} {f.Name}"));
                if (variant.Fields.Count == 0)
                {
                    sb.AppendLine($"        public sealed record {variant.Name}() : {EmittedTypeNames.IDeclaredVariant}");
                    sb.AppendLine("        {");
                    CommonEmitter.EmitDeclaredVariantPayload(sb, [], "            ");
                    sb.AppendLine("        }");
                    continue;
                }
                sb.AppendLine($"        public sealed record {variant.Name}({fields}) : {EmittedTypeNames.IDeclaredVariant}");
                sb.AppendLine("        {");
                CommonEmitter.EmitInstantNormalization(sb, variant.Fields, indent: "            ", attributes: Attributes);
                CommonEmitter.EmitValueEquality(
                    sb, variant.Name, variant.Fields.Select(f => (f.Name, session.Common.ResolveType(f.Type))).ToList(),
                    derived: false, indent: "            ");
                CommonEmitter.EmitValueRendering(sb, variant.Fields.Select(f => f.Name).ToList(), derived: false, indent: "            ");
                CommonEmitter.EmitDeclaredVariantPayload(sb, variant.Fields, "            ");
                sb.AppendLine("        }");
            }
            sb.AppendLine("    }");
        }

        sb.AppendLine();
        sb.AppendLine($"    public bool Equals({self} other) => _case == other._case && _case switch");
        sb.AppendLine("    {");
        for (var i = 0; i < cases.Count; i++)
            sb.AppendLine($"        {i} => {CommonEmitter.RuntimeEquality}.AreEqual<{cases[i].Type}>(({cases[i].Type})_value!, ({cases[i].Type})other._value!),");
        sb.AppendLine("        _ => true,");
        sb.AppendLine("    };");
        sb.AppendLine();
        sb.AppendLine($"    public override bool Equals(object? obj) => obj is {self} other && Equals(other);");
        sb.AppendLine();
        sb.AppendLine($"    public override int GetHashCode() => unchecked((_case * 31) + {CommonEmitter.RuntimeEquality}.HashOf<object>(_value));");
        sb.AppendLine();
        sb.AppendLine($"    public static bool operator ==({self} left, {self} right) => left.Equals(right);");
        sb.AppendLine();
        sb.AppendLine($"    public static bool operator !=({self} left, {self} right) => !left.Equals(right);");
        sb.AppendLine();
        sb.AppendLine($"    int {EmittedFrameworkTypeNames.IComparable}<{self}>.CompareTo({self} other)");
        sb.AppendLine("    {");
        sb.AppendLine("        if (_case != other._case) return _case < other._case ? -1 : 1;");
        sb.AppendLine("        return _case switch");
        sb.AppendLine("        {");
        for (var i = 0; i < cases.Count; i++)
            sb.AppendLine($"            {i} => {CommonEmitter.OrderingCall(cases[i].Type, $"({cases[i].Type})_value!", $"({cases[i].Type})other._value!")},");
        sb.AppendLine("            _ => 0,");
        sb.AppendLine("        };");
        sb.AppendLine("    }");
        sb.AppendLine();
        sb.AppendLine($"    public override string ToString() => {CommonEmitter.RuntimeRender}.DescribeCase(_value) ?? \"\";");

        if (parsers is not null)
        {
            sb.AppendLine();
            sb.Append(parsers);
        }
        sb.AppendLine("}");

        if (decl.TypeParams.Count > 0)
            return sb.ToString();
        var converterParams = typeParams;
        sb.AppendLine();
        sb.AppendLine(CommonEmitter.CoverageExclusionAttribute);
        sb.AppendLine($"{decl.Visibility.CSharpAccessibility()} sealed class {name}WireForm{converterParams} : {EmittedFrameworkTypeNames.JsonConverterOf}<{self}>");
        sb.AppendLine("{");
        if (parsers is not null)
        {
            sb.AppendLine($"    public override {self} Read(ref {EmittedFrameworkTypeNames.Utf8JsonReader} reader, {EmittedFrameworkTypeNames.Type} typeToConvert, {EmittedFrameworkTypeNames.JsonSerializerOptions} options)");
            sb.AppendLine("    {");
            sb.AppendLine($"        using {EmittedFrameworkTypeNames.JsonDocument} document = {EmittedFrameworkTypeNames.JsonDocument}.ParseValue(ref reader);");
            // The converter's members (`Read`, `Type`, …) hide a union of that name.
            sb.AppendLine($"        {EmittedTypeNames.ParseResult}<{self}> parsed = {session.Common.ResolveTypeName(name)}.ParseAt(document.RootElement.Clone(), \"\", false);");
            sb.AppendLine("        if (parsed.IsSuccess) return parsed.Value;");
            sb.AppendLine($"        throw new {EmittedFrameworkTypeNames.JsonException}(\"not a {name}\");");
            sb.AppendLine("    }");
        }
        else
        {
            sb.AppendLine($"    public override {self} Read(ref {EmittedFrameworkTypeNames.Utf8JsonReader} reader, {EmittedFrameworkTypeNames.Type} typeToConvert, {EmittedFrameworkTypeNames.JsonSerializerOptions} options) =>");
            sb.AppendLine($"        throw new {EmittedFrameworkTypeNames.JsonException}(\"{name} reads through its Parse members\");");
        }
        sb.AppendLine();
        if (write is not null)
        {
            sb.Append(write);
            sb.AppendLine("}");
            return sb.ToString();
        }
        sb.AppendLine($"    public override void Write({EmittedFrameworkTypeNames.Utf8JsonWriter} writer, {self} value, {EmittedFrameworkTypeNames.JsonSerializerOptions} options)");
        sb.AppendLine("    {");
        sb.AppendLine("        writer.WriteStartObject();");
        sb.AppendLine("        writer.WriteString(\"case\", value.Case);");
        sb.AppendLine("        writer.WritePropertyName(\"value\");");
        sb.AppendLine($"        using {EmittedTypeNames.TrulicJson}.CivilTimeOperation __civilTime = {EmittedTypeNames.ParseSupportClass}.BeginJsonOperation();");
        sb.AppendLine($"        {EmittedFrameworkTypeNames.JsonSerializer}.Serialize(writer, value.Value, value.Value?.GetType() ?? typeof(object), {EmittedTypeNames.ParseSupportClass}.OptionsFor(options, value.Value?.GetType() ?? typeof(object)));");
        sb.AppendLine("        writer.WriteEndObject();");
        sb.AppendLine("    }");
        sb.AppendLine("}");
        return sb.ToString();
    }

    internal static readonly IReadOnlyCollection<string> ParserMemberNames = ["Parse", "ParseDraft", "ParseAt"];

    internal static readonly HashSet<string> WrapperMemberNames = new(StringComparer.Ordinal)
    {
        "Value", "Case", "TryGet", "Equals", "GetHashCode", "ToString",
        "Parse", "ParseDraft", "ParseAt",
    };

    internal static readonly IReadOnlyCollection<string> WrapperMethodNames = ["TryGet", .. ParserMemberNames];

    internal static readonly IReadOnlyCollection<string> ReservedTypeUnionNames = new HashSet<string>(StringComparer.Ordinal)
    {
        "Value", "Case", "TryGet", "Equals", "GetHashCode", "ToString",
        "Parse", "ParseDraft", "ParseAt", "Variants",
    };

    internal static readonly IReadOnlyCollection<string> ReservedUnionNames = new HashSet<string>(StringComparer.Ordinal)
    {
        "Equals", "GetHashCode", "ToString", "PrintMembers", "EqualityContract",
        "Parse", "ParseDraft", "ParseAt", "Variants",
    };

    internal static IReadOnlyCollection<string> ReservedStatusColumnNames => Analysis.TransitionOwnership.StatusColumnMembers;

    internal static readonly IReadOnlyCollection<string> ReservedErrorNames = new HashSet<string>(StringComparer.Ordinal)
    {
        "Equals", "GetHashCode", "ToString", "PrintMembers", "EqualityContract", "Variants",
    };

    internal static IEnumerable<string> EmittedMemberNames(UnionDecl decl, bool statusColumn) =>
        (decl.TypeCases.Count > 0 ? ReservedTypeUnionNames.Concat(WireFormMemberNames) : ReservedUnionNames)
            .Concat(statusColumn ? ReservedStatusColumnNames : [])
            .Concat(decl.Variants.Select(variant => variant.Name));

    internal static IEnumerable<string> EmittedMemberNames(ErrorDecl decl) =>
        ReservedErrorNames.Concat(decl.Variants.Select(variant => variant.Name));

    private static readonly string[] WireFormMemberNames =
        ["Read", "Write", "CanConvert", "HandleNull", "Type", "ReadAsPropertyName", "WriteAsPropertyName"];

    internal static string Quote(string value) =>
        "\"" + value.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";

    private static string XmlEscape(string value) =>
        value.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");

    public static string EmitError(
        ErrorDecl decl, IReadOnlyDictionary<string, string>? docCrefs = null, ParserEmitter.Registry? parserRegistry = null) =>
        EmitError(decl, docCrefs, parserRegistry, parserRegistry?.Session ?? new CodeGenSession());

    internal static string EmitError(
        ErrorDecl decl, IReadOnlyDictionary<string, string>? docCrefs, ParserEmitter.Registry? parserRegistry, CodeGenSession session)
    {
        var converters = WireFormWriter.RecordConverters(
            [decl.Name], decl.Name, [], decl.Variants.Select(variant => (variant.Name, variant.Fields)), parserRegistry);
        return EmitAbstractUnion(
            session, decl.Name, [], decl.Variants, decl.Doc, isDomainEvent: false, extraMembers: null, docCrefs,
            ["Variants"], visibility: decl.Visibility, declaredVariants: true, fieldAttributes: converters.Attributes)
            + converters.Classes;
    }

    private static string EmitAbstractUnion(
        CodeGenSession session,
        string name,
        IReadOnlyList<string> typeParams,
        IReadOnlyList<UnionVariant> variants,
        DocComment? doc,
        bool isDomainEvent,
        string? extraMembers,
        IReadOnlyDictionary<string, string>? docCrefs,
        IReadOnlyCollection<string> declared,
        bool rechecked = false,
        Visibility visibility = Visibility.Public,
        bool declaredVariants = false,
        Func<string, string, string>? fieldAttributes = null,
        string? converterAttribute = null)
    {
        var sb = new StringBuilder();
        var typeParamStr = typeParams.Count > 0
            ? $"<{string.Join(", ", typeParams)}>"
            : "";

        sb.Append(CommonEmitter.EmitDocComment(doc, crefs: docCrefs));
        var baseTypes = new List<string>();
        if (isDomainEvent) baseTypes.Add(EmittedTypeNames.IDomainEvent);
        baseTypes.Add($"{EmittedFrameworkTypeNames.IComparable}<{name}{typeParamStr}>");
        if (rechecked)
            baseTypes.Add(ExpressionEmitSession.RecheckedInterface);
        var baseList = $" : {string.Join(", ", baseTypes)}";
        sb.AppendLine(CommonEmitter.CoverageExclusionAttribute);
        if (converterAttribute is not null)
            sb.AppendLine(converterAttribute);
        sb.AppendLine($"{visibility.CSharpAccessibility()} abstract record {name}{typeParamStr}{baseList}");
        sb.AppendLine("{");
        sb.AppendLine($"    private {name}() {{ }}");
        sb.AppendLine();

        sb.AppendLine("    /// <summary>");
        sb.AppendLine("    /// Backing records for each variant. Nested so the public surface —");
        sb.AppendLine("    /// factory members and <c>match</c> patterns — uses the declared");
        sb.AppendLine("    /// variant name (<c>Name</c>), never a decorated codegen detail.");
        sb.AppendLine("    /// </summary>");
        sb.AppendLine("    public static class Variants");
        sb.AppendLine("    {");
        foreach (var variant in variants)
        {
            sb.Append(CommonEmitter.EmitDocComment(variant.Doc, "        ", docCrefs));
            var marker = declaredVariants ? $", {EmittedTypeNames.IDeclaredVariant}" : "";
            if (variant.Fields.Count > 0)
            {
                bool Hides(string field) =>
                    declared.Contains(field) || variants.Any(other => !ReferenceEquals(other, variant) && other.Name == field);
                string Attributes(FieldDecl field) => fieldAttributes?.Invoke(variant.Name, field.Name) ?? "";
                var fields = string.Join(", ", variant.Fields.Select(f =>
                    $"{(Hides(f.Name) ? "" : CommonEmitter.PositionalPropertyAttributes(f, Attributes))}{session.Common.ResolveType(f.Type)} {f.Name}"));
                sb.AppendLine($"        public sealed record {variant.Name}({fields}) : {name}{typeParamStr}{marker}");
                sb.AppendLine("        {");
                CommonEmitter.EmitInstantNormalization(sb, variant.Fields, indent: "            ", hides: Hides, attributes: Attributes);
                foreach (var field in variant.Fields.Where(f => Hides(f.Name)
                             && CommonEmitter.NormalizeInstantExpr(f.Type, f.Name) is null))
                    sb.AppendLine($"            {Attributes(field)}public new {session.Common.ResolveType(field.Type)} {field.Name} {{ get; init; }} = {field.Name};");
                var variantFields = variant.Fields.Select(f => f.Name).ToList();
                var members = variant.Fields.Select(f => (f.Name, session.Common.ResolveType(f.Type))).ToList();
                CommonEmitter.EmitValueEquality(
                    sb, variant.Name, members, derived: true, indent: "            ");
                CommonEmitter.EmitValueRendering(
                    sb, variantFields, derived: true, indent: "            ");
                if (declaredVariants)
                    CommonEmitter.EmitDeclaredVariantPayload(sb, variant.Fields, "            ");
                sb.AppendLine("        }");
            }
            else if (declaredVariants)
            {
                sb.AppendLine($"        public sealed record {variant.Name}() : {name}{typeParamStr}{marker}");
                sb.AppendLine("        {");
                CommonEmitter.EmitDeclaredVariantPayload(sb, [], "            ");
                sb.AppendLine("        }");
            }
            else
            {
                sb.AppendLine($"        public sealed record {variant.Name}() : {name}{typeParamStr};");
            }
        }

        sb.AppendLine("    }");

        sb.AppendLine();

        EmitComparison(session, sb, name + typeParamStr, variants);
        sb.AppendLine();

        foreach (var variant in variants)
        {
            if (variant.Fields.Count > 0)
            {
                var paramList = string.Join(", ", variant.Fields.Select(f =>
                    $"{session.Common.ResolveType(f.Type)} {CommonEmitter.EscapeCSharpIdentifier(CommonEmitter.ToCamelCase(f.Name))}"));
                var argList = string.Join(", ", variant.Fields.Select(f =>
                    CommonEmitter.EscapeCSharpIdentifier(CommonEmitter.ToCamelCase(f.Name))));
                sb.AppendLine($"    public static {name}{typeParamStr} {variant.Name}({paramList}) => new Variants.{variant.Name}({argList});");
            }
            else
            {
                sb.AppendLine($"    public static readonly {name}{typeParamStr} {variant.Name} = new Variants.{variant.Name}();");
            }
        }

        // Accumulating boundary parsers (#269/#270)
        if (extraMembers is not null)
        {
            sb.AppendLine();
            sb.Append(extraMembers);
        }

        sb.AppendLine("}");
        return sb.ToString();
    }

    private static void EmitComparison(
        CodeGenSession session, StringBuilder sb, string typeName, IReadOnlyList<UnionVariant> variants)
    {
        sb.AppendLine();
        sb.AppendLine($"    int {EmittedFrameworkTypeNames.IComparable}<{typeName}>.CompareTo({typeName}? other)");
        sb.AppendLine("    {");
        sb.AppendLine("        if (other is null) return 1;");
        sb.AppendLine("        int leftRank = this switch");
        sb.AppendLine("        {");
        for (var i = 0; i < variants.Count; i++)
            sb.AppendLine($"            Variants.{variants[i].Name} _ => {i},");
        sb.AppendLine($"            _ => throw new {EmittedFrameworkTypeNames.InvalidOperationException}()\n        }};");
        sb.AppendLine("        int rightRank = other switch");
        sb.AppendLine("        {");
        for (var i = 0; i < variants.Count; i++)
            sb.AppendLine($"            Variants.{variants[i].Name} _ => {i},");
        sb.AppendLine($"            _ => throw new {EmittedFrameworkTypeNames.InvalidOperationException}()\n        }};");
        sb.AppendLine("        if (leftRank != rightRank) return leftRank < rightRank ? -1 : 1;");
        var withFields = variants.Select((v, i) => (Variant: v, Index: i)).Where(x => x.Variant.Fields.Count > 0).ToList();
        if (withFields.Count == 0)
        {
            sb.AppendLine("        return 0;");
            sb.AppendLine("    }");
            return;
        }
        sb.AppendLine("        return (this, other) switch");
        sb.AppendLine("        {");
        foreach (var (variant, i) in withFields)
            sb.AppendLine($"            (Variants.{variant.Name} left, Variants.{variant.Name} right) => CompareVariant{i}(left, right),");
        sb.AppendLine("            _ => 0\n        };");

        foreach (var (variant, variantIndex) in withFields)
        {
            sb.AppendLine();
            sb.AppendLine($"        static int CompareVariant{variantIndex}(Variants.{variant.Name} left, Variants.{variant.Name} right)");
            sb.AppendLine("        {");
            for (var i = 0; i < variant.Fields.Count; i++)
            {
                var field = variant.Fields[i];
                var local = $"comparison{i}";
                sb.AppendLine($"            int {local} = {CommonEmitter.OrderingCall(session.Common.ResolveType(field.Type), $"left.{field.Name}", $"right.{field.Name}")};");
                sb.AppendLine($"            if ({local} != 0) return {local};");
            }
            sb.AppendLine("            return 0;");
            sb.AppendLine("        }");
        }
        sb.AppendLine("    }");
    }
}
