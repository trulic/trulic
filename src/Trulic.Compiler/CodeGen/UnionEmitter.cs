using System.Text;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.CodeGen;

/// <summary>
/// Emits union and error declarations as abstract record hierarchies.
/// </summary>
public static class UnionEmitter
{
    public static string EmitUnion(
        UnionDecl decl,
        bool isDomainEvent = false,
        ParserEmitter.Registry? parserRegistry = null,
        IReadOnlyDictionary<string, string>? docCrefs = null,
        CSharpHost? host = null,
        Func<TypeRef, bool>? isTrait = null,
        bool statusColumn = false,
        string? nestedMembers = null)
    {
        var parsers = parserRegistry is not null ? ParserEmitter.EmitMembers(decl, parserRegistry) : null;
        var variants = decl.Variants;
        if (statusColumn)
            parsers = (parsers is null ? "" : parsers + "\n") + EmitStatusColumn(decl.Name, variants);
        // A transitions block's command union (#744) nests in the union.
        if (!string.IsNullOrEmpty(nestedMembers))
            parsers = (parsers is null ? "" : parsers + "\n") + nestedMembers;
        if (decl.TypeCases.Count > 0)
        {
            var write = parserRegistry is not null && decl.TypeParams.Count == 0
                ? WireFormWriter.EmitWrite(decl, parserRegistry)
                : null;
            var trait = isTrait ?? (_ => false);
            return EmitTypeUnion(decl, isDomainEvent, parsers, write, docCrefs, trait,
                EmitsAsUnionDeclaration(decl, host ?? CSharpHost.CSharp14));
        }
        return EmitAbstractUnion(decl.Name, decl.TypeParams, variants, decl.Doc, isDomainEvent, parsers, docCrefs,
            host ?? CSharpHost.CSharp14);
    }

    /// <summary>
    /// A status column's members (#744): <c>Name</c>, the state's name, and
    /// <c>Parse(string)</c>, the state a name reads as, for a payload-free
    /// union a graph governs (<see cref="Analysis.TransitionOwnership.IsStatusColumn"/>).
    /// </summary>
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

    /// <summary>
    /// Whether a union with type cases emits as a C# <c>union</c> declaration
    /// on this host (#1241, D7): wherever the host's C# has union types. A
    /// trait case is no exception: no case's type is a subtype of another's
    /// (TRULIC2166), so the held value's type names its case. A union of
    /// inline cases only is a record hierarchy on every host.
    /// </summary>
    internal static bool EmitsAsUnionDeclaration(UnionDecl decl, CSharpHost host) =>
        decl.TypeCases.Count > 0 && host.UnionTypes;

    /// <summary>
    /// A union that lists types as its cases (#1241, D7, D8): a struct that
    /// wraps one value of a case. A shape may be a case of two unions, so it
    /// joins no record hierarchy; the wrapper holds it as it is. Each type
    /// case has a constructor and an implicit conversion (none for a trait,
    /// which C# converts no user type from), and <c>TryGet</c> reads it back;
    /// each inline case is a record under <c>Variants</c> with the factory an
    /// inline union has. <c>Value</c> is the case's value and <c>Case</c> its
    /// tag, the case as the declaration writes it, which the wire form
    /// <c>{ "case": …, "value": … }</c> carries.
    /// On a host with C# union types the struct is a <c>union</c> declaration
    /// over the same cases, <c>public union Payment(Card, Invoice,
    /// Payment.Variants.Cash)</c>: the compiler writes the constructors, the
    /// conversions and <c>Value</c>, and a C# <c>switch</c> over every case
    /// needs no <c>_</c>. A union holds no field of its own, so the case is
    /// read from the type of the value it holds, as a match over the struct
    /// reads it: no case's type is a subtype of another's (TRULIC2166, see
    /// <see cref="EmitsAsUnionDeclaration"/>). The members a host reads,
    /// <c>Case</c>, <c>TryGet</c>, the inline cases' factories, equality,
    /// order, <c>Parse</c> and the wire form, are the same in both forms.
    /// </summary>
    private static string EmitTypeUnion(
        UnionDecl decl,
        bool isDomainEvent,
        string? parsers,
        string? write,
        IReadOnlyDictionary<string, string>? docCrefs,
        Func<TypeRef, bool> isTrait,
        bool declaration)
    {
        var name = decl.Name;
        var typeParams = decl.TypeParams.Count > 0 ? $"<{string.Join(", ", decl.TypeParams)}>" : "";
        var self = name + typeParams;
        var cases = new List<(string Tag, string Type, bool Inline, UnionVariant? Variant)>();
        foreach (var typeCase in decl.TypeCases)
            cases.Add((Analysis.UnionCases.NameOf(typeCase), CommonEmitter.ResolveType(typeCase), false, null));
        foreach (var variant in decl.Variants)
            cases.Add((variant.Name, $"Variants.{variant.Name}", true, variant));

        var sb = new StringBuilder();
        sb.Append(CommonEmitter.EmitDocComment(decl.Doc, crefs: docCrefs));
        var baseTypes = new List<string>();
        if (isDomainEvent) baseTypes.Add(EmittedTypeNames.IDomainEvent);
        baseTypes.Add($"{EmittedFrameworkTypeNames.IEquatable}<{self}>");
        baseTypes.Add($"{EmittedFrameworkTypeNames.IComparable}<{self}>");
        sb.AppendLine(CommonEmitter.CoverageExclusionAttribute);
        // A generic union's wire form is read through its Parse members,
        // which take a parser for each type argument; only a closed union
        // carries a converter.
        if (decl.TypeParams.Count == 0)
            sb.AppendLine($"[{EmittedFrameworkTypeNames.JsonConverterAttribute}(typeof({name}WireForm))]");
        // The case index and the held value, as the two forms spell them: a
        // union declaration holds only its value, so `_case` reads the index
        // off the value's type there.
        var index = "_case";
        var held = declaration ? "Value" : "_value";
        if (declaration)
        {
            var listed = cases.Select(c => c.Inline ? $"{self}.{c.Type}" : c.Type);
            sb.AppendLine($"public union {self}({string.Join(", ", listed)}) : {string.Join(", ", baseTypes)}");
            sb.AppendLine("{");
            sb.AppendLine("    /// <summary>The index of the case this union holds, read off its value's type; -1 for the default value, which holds none.</summary>");
            sb.AppendLine("    private int _case => Value switch");
            sb.AppendLine("    {");
            for (var i = 0; i < cases.Count; i++)
                sb.AppendLine($"        {cases[i].Type} => {i},");
            sb.AppendLine("        _ => -1,");
            sb.AppendLine("    };");
            sb.AppendLine();
        }
        else
        {
            sb.AppendLine($"public readonly struct {self} : {string.Join(", ", baseTypes)}");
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
        }
        sb.AppendLine("    /// <summary>The case this union holds, as its declaration writes it.</summary>");
        sb.AppendLine($"    public string Case => {index} switch");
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
                        $"{CommonEmitter.ResolveType(f.Type)} {CommonEmitter.EscapeCSharpIdentifier(CommonEmitter.ToCamelCase(f.Name))}"));
                    var argList = string.Join(", ", variant.Fields.Select(f =>
                        CommonEmitter.EscapeCSharpIdentifier(CommonEmitter.ToCamelCase(f.Name))));
                    sb.AppendLine($"    public static {self} {variant.Name}({paramList}) => new {self}({(declaration ? "" : $"{i}, ")}new Variants.{variant.Name}({argList}));");
                }
                else
                {
                    sb.AppendLine($"    public static readonly {self} {variant.Name} = new {self}({(declaration ? "" : $"{i}, ")}new Variants.{variant.Name}());");
                }
                // A case a pattern narrowed fills its union (#1241, D16):
                // `Cash c => Worth(c)` passes the case's record where the
                // union is the slot, as a variant of a union of inline cases
                // is its union's subtype. A union declaration lists the
                // record as a case, so the compiler writes the conversion.
                if (!declaration)
                    sb.AppendLine($"    public static implicit operator {self}({type} value) => new {self}({i}, value);");
                sb.AppendLine($"    public bool TryGet(out {type} value)");
            }
            else if (declaration)
            {
                // The compiler writes the constructor and the conversion.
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
            sb.AppendLine($"        if ({index} == {i}) {{ value = ({type}){held}!; return true; }}");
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
                var fields = string.Join(", ", variant.Fields.Select(f => $"{CommonEmitter.ResolveType(f.Type)} {f.Name}"));
                if (variant.Fields.Count == 0)
                {
                    sb.AppendLine($"        public sealed record {variant.Name}();");
                    continue;
                }
                sb.AppendLine($"        public sealed record {variant.Name}({fields})");
                sb.AppendLine("        {");
                CommonEmitter.EmitInstantNormalization(sb, variant.Fields, indent: "            ");
                CommonEmitter.EmitValueEquality(
                    sb, variant.Name, variant.Fields.Select(f => (f.Name, CommonEmitter.ResolveType(f.Type))).ToList(),
                    derived: false, indent: "            ");
                CommonEmitter.EmitValueRendering(sb, variant.Fields.Select(f => f.Name).ToList(), derived: false, indent: "            ");
                sb.AppendLine("        }");
            }
            sb.AppendLine("    }");
        }

        sb.AppendLine();
        sb.AppendLine($"    public bool Equals({self} other) => {index} == other.{index} && {index} switch");
        sb.AppendLine("    {");
        for (var i = 0; i < cases.Count; i++)
            sb.AppendLine($"        {i} => {CommonEmitter.RuntimeEquality}.AreEqual<{cases[i].Type}>(({cases[i].Type}){held}!, ({cases[i].Type})other.{held}!),");
        sb.AppendLine("        _ => true,");
        sb.AppendLine("    };");
        sb.AppendLine();
        sb.AppendLine($"    public override bool Equals(object? obj) => obj is {self} other && Equals(other);");
        sb.AppendLine();
        sb.AppendLine($"    public override int GetHashCode() => unchecked(({index} * 31) + {CommonEmitter.RuntimeEquality}.HashOf<object>({held}));");
        sb.AppendLine();
        sb.AppendLine($"    public static bool operator ==({self} left, {self} right) => left.Equals(right);");
        sb.AppendLine();
        sb.AppendLine($"    public static bool operator !=({self} left, {self} right) => !left.Equals(right);");
        sb.AppendLine();
        sb.AppendLine($"    int {EmittedFrameworkTypeNames.IComparable}<{self}>.CompareTo({self} other)");
        sb.AppendLine("    {");
        sb.AppendLine($"        if ({index} != other.{index}) return {index} < other.{index} ? -1 : 1;");
        sb.AppendLine($"        return {index} switch");
        sb.AppendLine("        {");
        for (var i = 0; i < cases.Count; i++)
            sb.AppendLine($"            {i} => {CommonEmitter.OrderingCall(cases[i].Type, $"({cases[i].Type}){held}!", $"({cases[i].Type})other.{held}!")},");
        sb.AppendLine("            _ => 0,");
        sb.AppendLine("        };");
        sb.AppendLine("    }");
        sb.AppendLine();
        sb.AppendLine($"    public override string ToString() => {CommonEmitter.RuntimeRender}.Describe({held}) ?? \"\";");

        if (parsers is not null)
        {
            sb.AppendLine();
            sb.Append(parsers);
        }
        sb.AppendLine("}");

        // The wire form `{ "case": …, "value": … }`, both ways: the case's
        // value is written in the form the union's own parser reads
        // (WireFormWriter), and read back through that parser.
        if (decl.TypeParams.Count > 0)
            return sb.ToString();
        var converterParams = typeParams;
        sb.AppendLine();
        sb.AppendLine(CommonEmitter.CoverageExclusionAttribute);
        sb.AppendLine($"public sealed class {name}WireForm{converterParams} : {EmittedFrameworkTypeNames.JsonConverterOf}<{self}>");
        sb.AppendLine("{");
        if (parsers is not null)
        {
            sb.AppendLine($"    public override {self} Read(ref {EmittedFrameworkTypeNames.Utf8JsonReader} reader, {EmittedFrameworkTypeNames.Type} typeToConvert, {EmittedFrameworkTypeNames.JsonSerializerOptions} options)");
            sb.AppendLine("    {");
            sb.AppendLine($"        using {EmittedFrameworkTypeNames.JsonDocument} document = {EmittedFrameworkTypeNames.JsonDocument}.ParseValue(ref reader);");
            sb.AppendLine($"        {EmittedTypeNames.ParseResult}<{self}> parsed = {self}.ParseAt(document.RootElement.Clone(), \"\", false);");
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
        sb.AppendLine($"        {EmittedFrameworkTypeNames.JsonSerializer}.Serialize(writer, value.Value, value.Value?.GetType() ?? typeof(object), options);");
        sb.AppendLine("        writer.WriteEndObject();");
        sb.AppendLine("    }");
        sb.AppendLine("}");
        return sb.ToString();
    }

    /// <summary>
    /// The members of the struct a union with type cases emits as, by name,
    /// with the members every C# type inherits from <c>object</c>. An inline
    /// case emits a factory member of its own name on the struct, so a case
    /// of one of these names would sit beside the member (TRULIC2169).
    /// <c>Variants</c>, the holder of the inline cases' records, is reserved
    /// for every union (TRULIC2058) and is not repeated here.
    /// </summary>
    internal static readonly HashSet<string> WrapperMemberNames = new(StringComparer.Ordinal)
    {
        "Value", "Case", "TryGet", "Equals", "GetHashCode", "ToString", "CompareTo",
        "Parse", "ParseDraft", "ParseAt", "GetType", "MemberwiseClone", "ReferenceEquals",
    };

    /// <summary>
    /// The names a union with type cases cannot take itself (TRULIC2169):
    /// inside the struct it emits as, a member of that name hides the type,
    /// so a member the struct declares is CS0542 and one it inherits from
    /// <c>object</c> is CS0119 where the generated code names the type.
    /// <c>Variants</c> is the class its inline cases' records sit in.
    /// <c>CompareTo</c> is implemented explicitly and stays free.
    /// </summary>
    internal static readonly IReadOnlyCollection<string> ReservedTypeUnionNames = new HashSet<string>(StringComparer.Ordinal)
    {
        "Value", "Case", "TryGet", "Equals", "GetHashCode", "ToString",
        "Parse", "ParseDraft", "ParseAt", "Variants",
        "GetType", "MemberwiseClone", "ReferenceEquals", "Finalize",
    };

    /// <summary>
    /// The names a union of inline cases cannot take (TRULIC2169): the
    /// members of the abstract record it emits as, which would sit beside the
    /// type's own name (CS0542): <c>Equals</c>, <c>GetHashCode</c>,
    /// <c>ToString</c>, <c>PrintMembers</c>, <c>EqualityContract</c>, the
    /// boundary parsers and <c>Variants</c>, the class its cases' records sit
    /// in; and the members it inherits from <c>object</c>, which hide the type
    /// where the generated code names it (CS0119). <c>HostMemberNameTests</c>
    /// compiles each against the emitted record.
    /// </summary>
    internal static readonly IReadOnlyCollection<string> ReservedUnionNames = new HashSet<string>(StringComparer.Ordinal)
    {
        "Equals", "GetHashCode", "ToString", "PrintMembers", "EqualityContract",
        "Parse", "ParseDraft", "ParseAt", "Variants",
        "GetType", "MemberwiseClone", "ReferenceEquals", "Finalize",
    };

    /// <summary>
    /// The names a union cannot take while it is a status column
    /// (<see cref="Analysis.TransitionOwnership.IsStatusColumn"/>), TRULIC2169:
    /// <see cref="EmitStatusColumn"/> declares <c>Name</c> and
    /// <c>Parse(string)</c> on the record, which would share the type's name
    /// (CS0542). <c>HostMemberNameTests</c> compiles each against the emitted
    /// record.
    /// </summary>
    internal static IReadOnlyCollection<string> ReservedStatusColumnNames => Analysis.TransitionOwnership.StatusColumnMembers;

    /// <summary>
    /// The names an <c>error</c> cannot take (TRULIC2169): the members of the
    /// abstract record it emits as (<see cref="EmitError"/>), which would sit
    /// beside the type's own name (CS0542): <c>Equals</c>,
    /// <c>GetHashCode</c>, <c>ToString</c>, <c>PrintMembers</c>,
    /// <c>EqualityContract</c> and <c>Variants</c>. An error has no boundary
    /// parser. <c>HostMemberNameTests</c> compiles each against the emitted
    /// record.
    /// </summary>
    internal static readonly IReadOnlyCollection<string> ReservedErrorNames = new HashSet<string>(StringComparer.Ordinal)
    {
        "Equals", "GetHashCode", "ToString", "PrintMembers", "EqualityContract", "Variants",
    };

    /// <summary>A case tag as the C# string literal the wrapper's <c>Case</c> returns.</summary>
    internal static string Quote(string value) =>
        "\"" + value.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";

    private static string XmlEscape(string value) =>
        value.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");

    public static string EmitError(
        ErrorDecl decl, IReadOnlyDictionary<string, string>? docCrefs = null, CSharpHost? host = null)
    {
        // Errors are never IDomainEvent — they are only ever returned via Result.Error,
        // never carried in DomainOutcome.Intents.
        return EmitAbstractUnion(
            decl.Name, [], decl.Variants, decl.Doc, isDomainEvent: false, extraMembers: null, docCrefs,
            host ?? CSharpHost.CSharp14);
    }

    private static string EmitAbstractUnion(
        string name,
        IReadOnlyList<string> typeParams,
        IReadOnlyList<UnionVariant> variants,
        DocComment? doc,
        bool isDomainEvent,
        string? extraMembers,
        IReadOnlyDictionary<string, string>? docCrefs,
        CSharpHost host)
    {
        var sb = new StringBuilder();
        var typeParamStr = typeParams.Count > 0
            ? $"<{string.Join(", ", typeParams)}>"
            : "";

        sb.Append(CommonEmitter.EmitDocComment(doc, crefs: docCrefs));
        var baseTypes = new List<string>();
        if (isDomainEvent) baseTypes.Add(EmittedTypeNames.IDomainEvent);
        baseTypes.Add($"{EmittedFrameworkTypeNames.IComparable}<{name}{typeParamStr}>");
        var baseList = $" : {string.Join(", ", baseTypes)}";
        sb.AppendLine(CommonEmitter.CoverageExclusionAttribute);
        // The one word the host decides (#1241, D7): `closed` where its C#
        // has closed classes, so a host switch over every variant needs no
        // `_`; the private constructor stays in both forms.
        var modifier = TypeMappingPolicy.TypeMappingPolicyFunctions.InlineUnionModifier(host.ClosedTypes);
        sb.AppendLine($"public {modifier} record {name}{typeParamStr}{baseList}");
        sb.AppendLine("{");
        sb.AppendLine($"    private {name}() {{ }}");
        sb.AppendLine();

        // Emit the backing records inside a nested `Variants` holder (#402).
        // Decorating the bare name with a trailing `_` (the old scheme) leaked a
        // codegen detail into extern-impl pattern matches and error messages;
        // nesting keeps the declared variant name free for the public factory
        // member while giving the backing type a non-leaking, fully-qualified
        // home (`Union.Variants.Name`). The records carry no type parameters of
        // their own — `Variants` is nested in the (possibly generic) union, so
        // the enclosing type's parameters are already in scope and the backing
        // type closes over them via `Union<T>.Variants.Name`. Each record keeps
        // its per-variant <summary> so hovering the inner type in the IDE still
        // surfaces the variant doc; the XML-escaping helper guards docs
        // containing `<`, `&`, or `>`.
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
            if (variant.Fields.Count > 0)
            {
                var fields = string.Join(", ", variant.Fields.Select(f =>
                    $"{CommonEmitter.ResolveType(f.Type)} {f.Name}"));
                sb.AppendLine($"        public sealed record {variant.Name}({fields}) : {name}{typeParamStr}");
                sb.AppendLine("        {");
                CommonEmitter.EmitInstantNormalization(sb, variant.Fields, indent: "            ");
                var variantFields = variant.Fields.Select(f => f.Name).ToList();
                var members = variant.Fields.Select(f => (f.Name, CommonEmitter.ResolveType(f.Type))).ToList();
                CommonEmitter.EmitValueEquality(
                    sb, variant.Name, members, derived: true, indent: "            ");
                CommonEmitter.EmitValueRendering(
                    sb, variantFields, derived: true, indent: "            ");
                sb.AppendLine("        }");
            }
            else
            {
                sb.AppendLine($"        public sealed record {variant.Name}() : {name}{typeParamStr};");
            }
        }

        sb.AppendLine("    }");

        sb.AppendLine();

        EmitComparison(sb, name + typeParamStr, variants);
        sb.AppendLine();

        // Emit static factory members — these keep the declared variant name and
        // construct the nested backing record.
        foreach (var variant in variants)
        {
            if (variant.Fields.Count > 0)
            {
                var paramList = string.Join(", ", variant.Fields.Select(f =>
                    $"{CommonEmitter.ResolveType(f.Type)} {CommonEmitter.EscapeCSharpIdentifier(CommonEmitter.ToCamelCase(f.Name))}"));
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
        StringBuilder sb, string typeName, IReadOnlyList<UnionVariant> variants)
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
        sb.AppendLine("        return (this, other) switch");
        sb.AppendLine("        {");
        for (var i = 0; i < variants.Count; i++)
        {
            var variant = variants[i];
            sb.AppendLine($"            (Variants.{variant.Name} left, Variants.{variant.Name} right) => CompareVariant{i}(left, right),");
        }
        sb.AppendLine("            _ => 0\n        };");

        for (var variantIndex = 0; variantIndex < variants.Count; variantIndex++)
        {
            var variant = variants[variantIndex];
            sb.AppendLine();
            sb.AppendLine($"        static int CompareVariant{variantIndex}(Variants.{variant.Name} left, Variants.{variant.Name} right)");
            sb.AppendLine("        {");
            for (var i = 0; i < variant.Fields.Count; i++)
            {
                var field = variant.Fields[i];
                var local = $"comparison{i}";
                sb.AppendLine($"            int {local} = {CommonEmitter.OrderingCall(CommonEmitter.ResolveType(field.Type), $"left.{field.Name}", $"right.{field.Name}")};");
                sb.AppendLine($"            if ({local} != 0) return {local};");
            }
            sb.AppendLine("            return 0;");
            sb.AppendLine("        }");
        }
        sb.AppendLine("    }");
    }
}
