using System.Text;
using Trulic.Compiler.Naming;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.CodeGen;

public static class CommonEmitter
{
    public const string CoverageExclusionAttribute =
        "[" + EmittedFrameworkTypeNames.ExcludeFromCodeCoverageAttribute + "]";

    public const string GeneratedTypeAttribute =
        "[" + EmittedTypeNames.TrulicGeneratedAttribute + "]";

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
        StringBuilder sb, IReadOnlyList<string> members, bool derived, Func<string, bool> hidden, string indent = "    ")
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
                + $".Append({RuntimeRender}.DescribeNested({Shown(members[i], hidden)}));");
        }
        sb.AppendLine($"{body}return true;");
        sb.AppendLine($"{indent}}}");
        sb.AppendLine();
    }

    private static string Shown(string member, Func<string, bool> hidden) =>
        hidden(member) ? $"{RuntimeRender}.{nameof(Runtime.Internal.TrulicRender.Redacted)}" : $"this.{member}";

    /// <summary>Emits <see cref="object.Equals(object?)"/>, <c>==</c>, <c>!=</c>, <see cref="object.ToString"/>,
    /// and <c>Deconstruct</c> for a value-equality <c>sealed class</c> (checked/governed records and governed union
    /// variants) where C# <c>record</c> synthesis is intentionally avoided (#1764, #1765).</summary>
    public static void EmitClassValueMembers(
        StringBuilder sb,
        string typeName,
        string fullName,
        IReadOnlyList<(string Name, string Type)> equalityMembers,
        IReadOnlyList<(string Name, string Type)> allMembers,
        Func<string, bool> hidden,
        bool emitDeconstruct = true,
        string indent = "    ")
    {
        if (sb is null) throw new ArgumentNullException(nameof(sb));
        var body = indent + "    ";

        EmitValueEquality(sb, fullName, equalityMembers, derived: false, indent: indent);

        sb.AppendLine($"{indent}public override bool Equals(object? obj) => obj is {fullName} other && Equals(other);");
        sb.AppendLine();
        sb.AppendLine($"{indent}public static bool operator ==({fullName}? left, {fullName}? right) => left is null ? right is null : left.Equals(right);");
        sb.AppendLine();
        sb.AppendLine($"{indent}public static bool operator !=({fullName}? left, {fullName}? right) => !(left == right);");
        sb.AppendLine();

        sb.AppendLine($"{indent}public override string ToString()");
        sb.AppendLine($"{indent}{{");
        if (allMembers.Count == 0)
        {
            sb.AppendLine($"{body}return \"{CSharpSpelling.EscapeStringLiteral(typeName)} {{ }}\";");
        }
        else
        {
            sb.AppendLine($"{body}{EmittedFrameworkTypeNames.StringBuilder} builder = new {EmittedFrameworkTypeNames.StringBuilder}();");
            sb.AppendLine($"{body}builder.Append(\"{CSharpSpelling.EscapeStringLiteral(typeName)} {{ \");");
            for (var i = 0; i < allMembers.Count; i++)
            {
                var separator = i == 0 ? "" : ", ";
                sb.AppendLine(
                    $"{body}builder.Append(\"{separator}{allMembers[i].Name} = \")"
                    + $".Append({RuntimeRender}.DescribeNested({Shown(allMembers[i].Name, hidden)}));");
            }
            sb.AppendLine($"{body}builder.Append(\" }}\");");
            sb.AppendLine($"{body}return builder.ToString();");
        }
        sb.AppendLine($"{indent}}}");
        sb.AppendLine();

        if (emitDeconstruct && allMembers.Count > 0)
        {
            var outParams = string.Join(", ", allMembers.Select(m => $"out {m.Type} {CSharpSpelling.EscapeCSharpIdentifier(m.Name)}"));
            sb.AppendLine($"{indent}public void Deconstruct({outParams})");
            sb.AppendLine($"{indent}{{");
            foreach (var member in allMembers)
            {
                var p = CSharpSpelling.EscapeCSharpIdentifier(member.Name);
                sb.AppendLine($"{body}{p} = this.{member.Name};");
            }
            sb.AppendLine($"{indent}}}");
            sb.AppendLine();
        }
    }

    internal static void EmitDeclaredVariantPayload(
        StringBuilder sb, IReadOnlyList<string> fields, Func<string, bool> hidden, string indent)
    {
        var pair = $"{EmittedFrameworkTypeNames.KeyValuePair}<string, object?>";
        var payload = fields.Count == 0
            ? $"{EmittedFrameworkTypeNames.Array}.Empty<{pair}>()"
            : $"new {pair}[] {{ {string.Join(", ", fields.Select(f => $"new {pair}(\"{f}\", {Shown(f, hidden)})"))} }}";
        sb.AppendLine($"{indent}{EmittedFrameworkTypeNames.IReadOnlyList}<{pair}> {EmittedTypeNames.IDeclaredVariant}.Payload => {payload};");
    }

    /// <summary>The expression that normalizes <paramref name="expr"/>, a value of <paramref name="type"/>, to UTC: an
    /// instant, or each instant an option, a list or a map's values hold; null when the type holds no instant.
    /// <paramref name="spell"/> spells a type where the expression stands.</summary>
    internal static string? NormalizeInstantExpr(
        Hir.BoundTypeRef type, string expr, Func<Hir.BoundTypeRef, string> spell, int depth = 0)
    {
        if (type is { Head: "Instant", Arity: 0 })
            return $"{expr}.ToUniversalTime()";

        var arguments = type.Arguments;
        if (type is { Head: Analysis.MapEntry.TypeName, Arity: 2 })
        {
            var key = NormalizeInstantExpr(arguments[0], expr + ".Key", spell, depth + 1);
            var value = NormalizeInstantExpr(arguments[1], expr + ".Value", spell, depth + 1);
            return key is null && value is null ? null
                : $"new {spell(type)}({key ?? expr + ".Key"}, {value ?? expr + ".Value"})";
        }
        var element = (type.Head, arguments.Length) switch
        {
            ("Option" or "List" or "Set", 1) => arguments[0],
            ("Map", 2) => arguments[1],
            _ => null,
        };
        if (element is null)
            return null;

        var item = "__u" + depth.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var inner = NormalizeInstantExpr(element, item, spell, depth + 1);
        if (inner is null)
            return null;

        var e = spell(element);
        if (type.Head == "Option")
            return $"{expr}.Map<{e}>(static ({e} {item}) => {inner})";
        if (type.Head == "Set")
            return $"{EmittedTypeNames.TrulicSet}.From<{e}>({expr}.Select<{e}, {e}>(static ({e} {item}) => {inner}))";
        if (type.Head == "List")
            return $"{EmittedTypeNames.TrulicList}.Of<{e}>("
                   + $"{expr}.Select<{e}, {e}>(static ({e} {item}) => {inner}).ToArray<{e}>())";
        var k = spell(arguments[0]);
        var entry = $"{EmittedFrameworkTypeNames.KeyValuePair}<{k}, {e}>";
        return $"{EmittedTypeNames.TrulicMap}.Of<{k}, {e}>("
               + $"{expr}.Select<{entry}, ({k}, {e})>(static ({entry} __e{depth}) => (__e{depth}.Key, "
               + $"{NormalizeInstantExpr(element, $"__e{depth}.Value", spell, depth + 1)})).ToArray<({k}, {e})>())";
    }

    /// <summary>Whether <paramref name="type"/> holds an instant that <see cref="NormalizeInstantExpr"/> normalizes.</summary>
    internal static bool HoldsInstant(Hir.BoundTypeRef type) => NormalizeInstantExpr(type, "", static _ => "") is not null;

    /// <summary>Writes, for each field of <paramref name="fields"/> that holds an instant, a backing field that keeps the
    /// value normalized to UTC and the property that reads it.</summary>
    internal static void EmitInstantNormalization(
        StringBuilder sb, IReadOnlyList<Hir.BoundField> fields, Func<Hir.BoundTypeRef, string> spell, string indent = "    ",
        Func<string, bool>? hides = null,
        Func<Hir.BoundField, string>? attributes = null)
    {
        foreach (var field in fields)
        {
            if (NormalizeInstantExpr(field.Type, field.Name, spell) is not { } fromParameter)
                continue;

            var backing = "__utc_" + field.Name;
            var csType = spell(field.Type);
            var fromValue = NormalizeInstantExpr(field.Type, "value", spell)!;
            sb.AppendLine($"{indent}private readonly {csType} {backing} = {fromParameter};");
            sb.AppendLine(
                $"{indent}{attributes?.Invoke(field)}public {(hides?.Invoke(field.Name) == true ? "new " : "")}{csType} {field.Name} {{ get => {backing}; "
                + $"init => {backing} = {fromValue}; }}");
            sb.AppendLine();
        }
    }

    internal static string PositionalPropertyAttributes(Hir.BoundField field, Func<Hir.BoundField, string> attributes) =>
        HoldsInstant(field.Type) ? "" : attributes(field);

    internal static string EmitInstantParameterNormalization(
        System.Collections.Immutable.ImmutableArray<Hir.BoundParameter> parameters, Func<Hir.BoundTypeRef, string> spell, string indent) =>
        EmitInstantParameterNormalization([.. parameters.Select(parameter => (parameter.Name, parameter.Type))], spell, indent);

    /// <summary>Normalizes each instant among <paramref name="parameters"/>, each a name and its type.</summary>
    internal static string EmitInstantParameterNormalization(
        IReadOnlyList<(string Name, Hir.BoundTypeRef Type)> parameters, Func<Hir.BoundTypeRef, string> spell, string indent)
    {
        var sb = new StringBuilder();
        foreach (var parameter in parameters)
        {
            var name = CSharpSpelling.EscapeCSharpIdentifier(parameter.Name);
            if (NormalizeInstantExpr(parameter.Type, name, spell) is { } normalized)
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

    public static string WrapInNamespace(string ns, string body) => WrapInNamespace(ns, body, null);

    internal static string WrapInNamespace(string ns, string body, string? supportNamespace)
    {
        var alias = supportNamespace is null ? "" :
            $"using {EmittedTypeNames.ParseSupportClass} = global::{supportNamespace}.{EmittedTypeNames.ParseSupportClass};{Environment.NewLine}";
        return $"""
        // <auto-generated/>
        #nullable enable
        {alias}{EmitUsings()}

        namespace {ns};

        {body}
        """;
    }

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
        DocCommentSyntax? doc,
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
        string? rationale, IReadOnlyDictionary<string, string>? crefs = null)
    {
        if (string.IsNullOrWhiteSpace(rationale)) return "";
        var sb = new StringBuilder();
        sb.AppendLine("/// <remarks>");
        sb.AppendLine("/// <para><strong>Rationale:</strong></para>");
        foreach (var line in XmlDocMarkdown.Render(rationale!, crefs, paragraphs: true))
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

    /// <summary>The subject of a generated type switch with a default arm over a union of <paramref name="cases"/> cases.
    /// The C# compiler checks that a switch over a closed record is complete in time that grows faster than the square of
    /// the cases (200 take a minute), so a wide union is read as an open type.</summary>
    public static string OpenSubject(string value, int cases) => cases > 32 ? $"(object){value}" : value;

    public static string VariantBackingType(string qualifiedVariant)
    {
        var lastDot = qualifiedVariant.LastIndexOf('.');
        return lastDot < 0
            ? $"Variants.{qualifiedVariant}"
            : $"{qualifiedVariant[..lastDot]}.Variants.{qualifiedVariant[(lastDot + 1)..]}";
    }
}
