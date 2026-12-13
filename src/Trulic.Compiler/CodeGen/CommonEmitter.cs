using System.Text;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Naming;

namespace Trulic.Compiler.CodeGen;

public static class CommonEmitter
{
    public const string CoverageExclusionAttribute =
        "[" + EmittedFrameworkTypeNames.ExcludeFromCodeCoverageAttribute + "]";

    public static string CapabilityParameter(string capability) =>
        $"{HostTypeMapping.MapCapabilityType(capability)} {CSharpSpelling.EscapeCSharpIdentifier(CSharpSpelling.ToCamelCase(capability))}";

    public static string CapabilityDoc(string capability) => capability switch
    {
        "Moment" => "<c>Moment</c> capability: the frozen UTC instant for this operation. A required host-supplied value — the domain never reads the clock itself (ADR-0011).",
        "CauseId" => "<c>CauseId</c> capability: the correlation id linking any emitted events back to their cause. A required host-supplied value — the domain never generates identity itself (ADR-0011).",
        _ => $"<c>{capability}</c> capability: a required host-supplied value (ADR-0011).",
    };

    internal const string RuntimeEquality = EmittedTypeNames.TrulicEquality;

    internal const string RuntimeRender = EmittedTypeNames.TrulicRender;

    public static void EmitValueEquality(
        StringBuilder sb, string fullName, IReadOnlyList<(string Name, string Type)> members, bool derived,
        string indent = "    ")
    {
        if (sb is null) throw new ArgumentNullException(nameof(sb));
        if (members is null) throw new ArgumentNullException(nameof(members));

        var body = indent + "    ";
        sb.AppendLine($"{indent}public bool Equals({fullName}? other)");
        sb.AppendLine($"{indent}{{");
        sb.AppendLine($"{body}if (other is null) return false;");
        sb.AppendLine($"{body}if (object.ReferenceEquals(this, other)) return true;");
        var conditions = members.Select(m => $"{RuntimeEquality}.AreEqual<{m.Type}>(this.{m.Name}, other.{m.Name})").ToList();
        if (derived) conditions.Insert(0, "base.Equals(other)");
        sb.AppendLine(conditions.Count > 0
            ? $"{body}return {string.Join($"\n{body}    && ", conditions)};"
            : $"{body}return true;");
        sb.AppendLine($"{indent}}}");
        sb.AppendLine();

        sb.AppendLine($"{indent}public override int GetHashCode()");
        sb.AppendLine($"{indent}{{");
        sb.AppendLine(derived ? $"{body}int hash = base.GetHashCode();" : $"{body}int hash = 17;");
        foreach (var member in members)
            sb.AppendLine($"{body}hash = unchecked((hash * 31) + {RuntimeEquality}.HashOf<{member.Type}>(this.{member.Name}));");
        sb.AppendLine($"{body}return hash;");
        sb.AppendLine($"{indent}}}");
        sb.AppendLine();
    }

    public static void EmitValueRendering(
        StringBuilder sb, IReadOnlyList<string> members, bool derived, string indent = "    ")
    {
        if (sb is null) throw new ArgumentNullException(nameof(sb));
        if (members is null) throw new ArgumentNullException(nameof(members));
        if (members.Count == 0) return;

        var body = indent + "    ";
        var modifier = derived ? "protected override" : "private";
        sb.AppendLine($"{indent}{modifier} bool PrintMembers({EmittedFrameworkTypeNames.StringBuilder} builder)");
        sb.AppendLine($"{indent}{{");
        for (var i = 0; i < members.Count; i++)
        {
            var separator = i == 0 ? "" : ", ";
            sb.AppendLine(
                $"{body}builder.Append(\"{separator}{members[i]} = \")"
                + $".Append({RuntimeRender}.Describe(this.{members[i]}));");
        }
        sb.AppendLine($"{body}return true;");
        sb.AppendLine($"{indent}}}");
        sb.AppendLine();
    }

    internal static void EmitDeclaredVariantPayload(StringBuilder sb, IReadOnlyList<string> fields, string indent)
    {
        var pair = $"{EmittedFrameworkTypeNames.KeyValuePair}<string, object?>";
        var payload = fields.Count == 0
            ? $"{EmittedFrameworkTypeNames.Array}.Empty<{pair}>()"
            : $"new {pair}[] {{ {string.Join(", ", fields.Select(f => $"new {pair}(\"{f}\", this.{f})"))} }}";
        sb.AppendLine($"{indent}{EmittedFrameworkTypeNames.IReadOnlyList}<{pair}> {EmittedTypeNames.IDeclaredVariant}.Payload => {payload};");
    }

    public static string? NormalizeInstantExpr(TypeRef type, string expr, int depth = 0)
    {
        if (type is null) throw new ArgumentNullException(nameof(type));

        if (type is { Name: "Instant", TypeArgs.Count: 0 })
            return $"{expr}.ToUniversalTime()";

        var element = type switch
        {
            { Name: "Option" or "List", TypeArgs.Count: 1 } => type.TypeArgs[0],
            { Name: "Map", TypeArgs.Count: 2 } => type.TypeArgs[1],
            _ => null,
        };
        if (element is null)
            return null;

        var item = "__u" + depth.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var inner = NormalizeInstantExpr(element, item, depth + 1);
        if (inner is null)
            return null;

        var e = HostTypeMapping.SpellType(element);
        if (type.Name == "Option")
            return $"{expr}.Map<{e}>(static ({e} {item}) => {inner})";
        if (type.Name == "List")
            return $"{EmittedTypeNames.TrulicList}.Of<{e}>("
                   + $"{expr}.Select<{e}, {e}>(static ({e} {item}) => {inner}).ToArray<{e}>())";
        var k = HostTypeMapping.SpellType(type.TypeArgs[0]);
        var entry = $"{EmittedFrameworkTypeNames.KeyValuePair}<{k}, {e}>";
        return $"{EmittedTypeNames.TrulicMap}.Of<{k}, {e}>("
               + $"{expr}.Select<{entry}, ({k}, {e})>(static ({entry} __e{depth}) => (__e{depth}.Key, "
               + $"{NormalizeInstantExpr(element, $"__e{depth}.Value", depth + 1)})).ToArray<({k}, {e})>())";
    }

    public static void EmitInstantNormalization(
        StringBuilder sb, IReadOnlyList<FieldDecl> fields, string indent = "    ", Func<string, bool>? hides = null,
        Func<FieldDecl, string>? attributes = null)
    {
        if (sb is null) throw new ArgumentNullException(nameof(sb));
        if (fields is null) throw new ArgumentNullException(nameof(fields));

        foreach (var field in fields)
        {
            if (NormalizeInstantExpr(field.Type, field.Name) is not { } fromParameter)
                continue;

            var backing = "__utc_" + field.Name;
            var csType = HostTypeMapping.SpellType(field.Type);
            var fromValue = NormalizeInstantExpr(field.Type, "value")!;
            sb.AppendLine($"{indent}private readonly {csType} {backing} = {fromParameter};");
            sb.AppendLine(
                $"{indent}{attributes?.Invoke(field)}public {(hides?.Invoke(field.Name) == true ? "new " : "")}{csType} {field.Name} {{ get => {backing}; "
                + $"init => {backing} = {fromValue}; }}");
            sb.AppendLine();
        }
    }

    /// <summary>Writes the instant normalization of each typed field, as <see cref="EmitInstantNormalization(StringBuilder,
    /// IReadOnlyList{FieldDecl}, string, Func{string, bool}?, Func{FieldDecl, string}?)"/> writes a written one.</summary>
    internal static void EmitInstantNormalization(
        StringBuilder sb, IReadOnlyList<Hir.BoundField> fields, string indent = "    ", Func<string, bool>? hides = null,
        Func<Hir.BoundField, string>? attributes = null)
    {
        var written = fields.Select(field => field.Written).ToList();
        EmitInstantNormalization(sb, written, indent, hides,
            attributes is null ? null : field => attributes(fields[written.FindIndex(each => ReferenceEquals(each, field))]));
    }

    internal static string PositionalPropertyAttributes(Hir.BoundField field, Func<Hir.BoundField, string> attributes) =>
        NormalizeInstantExpr(field.Type.Written, field.Name) is null ? attributes(field) : "";

    public static string PositionalPropertyAttributes(FieldDecl field, Func<FieldDecl, string> attributes)
    {
        if (field is null) throw new ArgumentNullException(nameof(field));
        if (attributes is null) throw new ArgumentNullException(nameof(attributes));
        return NormalizeInstantExpr(field.Type, field.Name) is null ? attributes(field) : "";
    }

    public static string EmitInstantParameterNormalization(
        IReadOnlyList<ParamDecl> parameters, string indent)
    {
        if (parameters is null) throw new ArgumentNullException(nameof(parameters));
        return EmitInstantParameterNormalization([.. parameters.Select(parameter => (parameter.Name, parameter.Type))], indent);
    }

    internal static string EmitInstantParameterNormalization(
        System.Collections.Immutable.ImmutableArray<Hir.BoundParameter> parameters, string indent) =>
        EmitInstantParameterNormalization([.. parameters.Select(parameter => (parameter.Name, parameter.Type.Written))], indent);

    /// <summary>Normalizes each instant among <paramref name="parameters"/>, each a name and the type it is written
    /// with.</summary>
    internal static string EmitInstantParameterNormalization(
        IReadOnlyList<(string Name, TypeRef Type)> parameters, string indent)
    {
        var sb = new StringBuilder();
        foreach (var parameter in parameters)
        {
            var name = CSharpSpelling.EscapeCSharpIdentifier(parameter.Name);
            if (NormalizeInstantExpr(parameter.Type, name) is { } normalized)
                sb.AppendLine($"{indent}{name} = {normalized};");
        }
        return sb.ToString();
    }

    public static string EmitCapabilityInstantNormalization(
        IReadOnlyList<string> capabilities, string indent)
    {
        if (capabilities is null) throw new ArgumentNullException(nameof(capabilities));

        var sb = new StringBuilder();
        foreach (var capability in capabilities)
        {
            if (!string.Equals(HostTypeMapping.MapCapabilityType(capability), EmittedFrameworkTypeNames.DateTimeOffset, StringComparison.Ordinal))
                continue;
            var name = CSharpSpelling.CapabilityReference(capability);
            sb.AppendLine($"{indent}{name} = {name}.ToUniversalTime();");
        }
        return sb.ToString();
    }

    public static string EmitUsings() =>
        """
        using System.Linq;
        using Trulic.Runtime;
        using Trulic.Runtime.Internal;
        """;

    public static string WrapInNamespace(string ns, string body)
    {
        return $"""
        // <auto-generated/>
        #nullable enable
        {EmitUsings()}

        namespace {ns};

        {body}
        """;
    }

    public static string EmitDocComment(
        DocComment? doc, string indent = "", IReadOnlyDictionary<string, string>? crefs = null) =>
        EmitDocText(doc?.Text, indent, crefs);

    /// <summary>The XML doc comment of the doc text <paramref name="doc"/>; empty when there is none.</summary>
    internal static string EmitDocText(
        string? doc, string indent = "", IReadOnlyDictionary<string, string>? crefs = null)
    {
        if (doc is null) return "";
        var sb = new StringBuilder();
        sb.AppendLine($"{indent}/// <summary>");
        foreach (var line in XmlDocMarkdown.Render(doc, crefs))
            sb.AppendLine($"{indent}/// {line}");
        sb.AppendLine($"{indent}/// </summary>");
        return sb.ToString();
    }

    public static string EmitFunctionXmlDoc(
        DocComment? doc,
        string indent = "",
        IReadOnlyList<string>? capabilities = null,
        IReadOnlyDictionary<string, string>? crefs = null) =>
        EmitFunctionXmlDocText(doc?.Text, indent, capabilities, crefs);

    /// <summary>The XML doc of a function with the doc text <paramref name="doc"/>, a parameter entry for each of its
    /// <paramref name="capabilities"/>.</summary>
    internal static string EmitFunctionXmlDocText(
        string? doc,
        string indent = "",
        IReadOnlyList<string>? capabilities = null,
        IReadOnlyDictionary<string, string>? crefs = null)
    {
        var sb = new StringBuilder(EmitDocText(doc, indent, crefs));

        if (capabilities is { Count: > 0 })
        {
            foreach (var cap in capabilities)
                sb.AppendLine(
                    $"{indent}/// <param name=\"{CSharpSpelling.ToCamelCase(cap)}\">{CapabilityDoc(cap)}</param>");
        }

        return sb.ToString();
    }

    public static string EmitRationaleXmlDoc(
        RationaleBlock? rationale, IReadOnlyDictionary<string, string>? crefs = null)
    {
        if (rationale is null || string.IsNullOrWhiteSpace(rationale.Text)) return "";
        var sb = new StringBuilder();
        sb.AppendLine("/// <remarks>");
        sb.AppendLine("/// <para><strong>Rationale:</strong></para>");
        foreach (var line in XmlDocMarkdown.Render(rationale.Text, crefs, paragraphs: true))
            sb.AppendLine($"/// {line}");
        sb.AppendLine("/// </remarks>");
        return sb.ToString();
    }

    internal static string EscapeXmlText(string text) =>
        System.Security.SecurityElement.Escape(text)
            .Replace("\u2028", "&#x2028;")
            .Replace("\u2029", "&#x2029;")
            .Replace("\u0085", "&#x85;");

    public static string MapOperator(string op) => op switch
    {
        "&&" => "&&",
        "||" => "||",
        "not" or "!" => "!",
        "==" => "==",
        "!=" => "!=",
        ">=" => ">=",
        "<=" => "<=",
        ">" => ">",
        "<" => "<",
        "+" => "+",
        "-" => "-",
        "*" => "*",
        "/" => "/",
        "%" => "%",
        _ => op
    };

    public static string VariantBackingType(string qualifiedVariant)
    {
        var lastDot = qualifiedVariant.LastIndexOf('.');
        return lastDot < 0
            ? $"Variants.{qualifiedVariant}"
            : $"{qualifiedVariant[..lastDot]}.Variants.{qualifiedVariant[(lastDot + 1)..]}";
    }

    public static string EmitFieldTagAttributes(
        IReadOnlyList<TagApplication> tags,
        IReadOnlyDictionary<string, TagDecl>? tagDecls = null) =>
        CommonEmitContext.Empty.EmitFieldTagAttributes(tags, tagDecls);

    public static string EmitParameterTagAttributes(
        IReadOnlyList<TagApplication> tags,
        IReadOnlyDictionary<string, TagDecl>? tagDecls = null) =>
        CommonEmitContext.Empty.EmitParameterTagAttributes(tags, tagDecls);
}
