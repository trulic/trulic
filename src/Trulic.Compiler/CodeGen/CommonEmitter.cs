using System.Text;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.CodeGen;

/// <summary>
/// Shared helpers for C# code generation: type mapping, using directives, etc.
/// </summary>
public static class CommonEmitter
{
    /// <summary>Escapes a string for safe embedding in a C# string literal.</summary>
    public static string EscapeStringLiteral(string value) =>
        value.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\n", "\\n").Replace("\r", "\\r").Replace("\t", "\\t");

    /// <summary>Maps a Trulic type name to its C# equivalent.</summary>
    public static string MapType(string trulicType) => trulicType switch
    {
        "Integer" => "int",
        "Decimal" => "decimal",
        "String" => "string",
        "Boolean" => "bool",
        "Uuid" => "Guid",
        "DateTime" => "DateTimeOffset",
        "Date" => "DateOnly",
        "Time" => "TimeOnly",
        "Void" => "void",
        "Bytes" => "byte[]",
        _ => trulicType
    };

    /// <summary>Resolves a TypeRef to its C# string representation.</summary>
    public static string ResolveType(TypeRef typeRef)
    {
        var baseName = MapType(typeRef.Name);

        if (typeRef.Name == "Option" && typeRef.TypeArgs.Count == 1)
            return $"Option<{ResolveType(typeRef.TypeArgs[0])}>";

        if (typeRef.Name == "Result" && typeRef.TypeArgs.Count == 2)
            return $"Result<{ResolveType(typeRef.TypeArgs[0])}, {ResolveType(typeRef.TypeArgs[1])}>";

        if (typeRef.Name == "List" && typeRef.TypeArgs.Count == 1)
            return $"TrulicList<{ResolveType(typeRef.TypeArgs[0])}>";

        if (typeRef.Name == "Map" && typeRef.TypeArgs.Count == 2)
            return $"TrulicMap<{ResolveType(typeRef.TypeArgs[0])}, {ResolveType(typeRef.TypeArgs[1])}>";

        if (typeRef.TypeArgs.Count > 0)
        {
            var args = string.Join(", ", typeRef.TypeArgs.Select(ResolveType));
            return $"{baseName}<{args}>";
        }

        return baseName;
    }

    /// <summary>Standard using directives for generated files.</summary>
    public static string EmitUsings() =>
        """
        using System;
        using System.Collections.Generic;
        using System.Collections.Immutable;
        using System.Linq;
        using Trulic.Runtime;
        """;

    /// <summary>
    /// Wraps source in a file-scoped namespace. <paramref name="importedNamespaces"/>
    /// adds a <c>using</c> directive per imported module so cross-module types
    /// and the imported <c><![CDATA[<Module>Functions]]></c> classes resolve.
    /// </summary>
    public static string WrapInNamespace(
        string ns, string body, IReadOnlyList<string>? importedNamespaces = null)
    {
        var imports = importedNamespaces is { Count: > 0 }
            ? string.Concat(importedNamespaces.Select(n => $"using {n};\n"))
            : "";
        return $"""
        {EmitUsings()}
        {imports}
        namespace {ns};

        {body}
        """;
    }

    /// <summary>Emits an XML doc comment if doc is present.</summary>
    public static string EmitDocComment(DocComment? doc, string indent = "")
    {
        if (doc is null) return "";
        var lines = doc.Text.Split('\n');
        var result = $"{indent}/// <summary>\n";
        foreach (var line in lines)
            result += $"{indent}/// {line.Trim()}\n";
        result += $"{indent}/// </summary>\n";
        return result;
    }

    /// <summary>
    /// Emits an XML doc comment for a function, combining its <c>///</c>
    /// summary (if any) with a <c>&lt;remarks&gt;</c> block that lists every
    /// verify-block assertion as a bullet item. This is the "Verified
    /// Behavior" injection the language reference describes at §2.2.3 — it
    /// surfaces the domain tests alongside the signature in IDE IntelliSense
    /// so consumers see what the function is asserted to do, not just its
    /// shape.
    /// </summary>
    public static string EmitFunctionXmlDoc(
        DocComment? doc,
        IReadOnlyList<VerifyBlock> verifyBlocks,
        string indent = "")
    {
        var sb = new StringBuilder();

        if (doc is not null)
        {
            // `<summary>` bodies are XML, so any `<`, `>`, or `&` in the
            // source doc comment (e.g. `List<T>`, `A & B`) has to be escaped
            // or the generated C# XML doc becomes invalid and breaks the
            // host compilation.
            sb.AppendLine($"{indent}/// <summary>");
            foreach (var line in doc.Text.Split('\n'))
                sb.AppendLine($"{indent}/// {EscapeXmlText(line.Trim())}");
            sb.AppendLine($"{indent}/// </summary>");
        }

        if (verifyBlocks.Count == 0)
            return sb.ToString();

        sb.AppendLine($"{indent}/// <remarks>");
        sb.AppendLine($"{indent}/// <para><strong>Verified behavior:</strong></para>");
        sb.AppendLine($"{indent}/// <list type=\"bullet\">");
        foreach (var block in verifyBlocks)
        {
            if (block.Assertions.Count == 0)
            {
                sb.AppendLine($"{indent}///   <item><description>{EscapeXmlText(block.Name)}</description></item>");
                continue;
            }
            foreach (var assertion in block.Assertions)
            {
                var body = $"{EscapeXmlText(block.Name)}: {EscapeXmlText(FormatVerifyAssertionForDoc(assertion))}";
                sb.AppendLine($"{indent}///   <item><description>{body}</description></item>");
            }
        }
        sb.AppendLine($"{indent}/// </list>");
        sb.AppendLine($"{indent}/// </remarks>");

        return sb.ToString();
    }

    private static string FormatVerifyAssertionForDoc(VerifyAssertion assertion)
    {
        var inputs = string.Join(", ", assertion.Inputs.Select(TrulicExpressionFormatter.Format));
        var inputBlock = assertion.Inputs.Count == 1 ? inputs : $"({inputs})";
        // Shared formatter keeps the XML `<remarks>` bullets and the
        // committed Markdown renderings in lockstep without creating a
        // Markdown→XML code dependency.
        return $"{inputBlock} {VerifyExpectationFormatter.Format(assertion.Expected)}";
    }

    /// <summary>
    /// Emits an XML doc block for a non-function declaration, combining its
    /// <c>///</c> summary (if any) with a <c>&lt;remarks&gt;</c> block of
    /// labelled sections. Mirrors the layout
    /// <see cref="EmitFunctionXmlDoc"/> uses for verified-behavior lists, so
    /// types, shapes, entities, unions, and errors all surface the same kind
    /// of context (constraints, examples, identity, transitions, variants) in
    /// IDE IntelliSense as functions do for their verify blocks.
    /// </summary>
    internal static string EmitXmlDocWithRemarks(
        DocComment? doc,
        IReadOnlyList<RemarksSection> sections,
        string indent = "")
    {
        var sb = new StringBuilder();

        if (doc is not null)
        {
            sb.AppendLine($"{indent}/// <summary>");
            foreach (var line in doc.Text.Split('\n'))
                sb.AppendLine($"{indent}/// {EscapeXmlText(line.Trim())}");
            sb.AppendLine($"{indent}/// </summary>");
        }

        // Filter out empty sections so callers can pass everything they
        // *might* want to emit and let the helper decide. Bullet sections
        // with no items add no value in the IDE and a stray empty
        // <list> renders awkwardly in some doc viewers.
        var nonEmpty = sections
            .Where(s => s switch
            {
                RemarksInlineSection => true,
                RemarksBulletSection b => b.Bullets.Count > 0,
                _ => false,
            })
            .ToList();
        if (nonEmpty.Count == 0) return sb.ToString();

        sb.AppendLine($"{indent}/// <remarks>");
        foreach (var section in nonEmpty)
        {
            switch (section)
            {
                case RemarksInlineSection inline:
                    var value = inline.ValueIsCode
                        ? $"<c>{EscapeXmlText(inline.Value)}</c>"
                        : EscapeXmlText(inline.Value);
                    sb.AppendLine($"{indent}/// <para><strong>{EscapeXmlText(inline.Label)}:</strong> {value}</para>");
                    break;
                case RemarksBulletSection bullets:
                    sb.AppendLine($"{indent}/// <para><strong>{EscapeXmlText(bullets.Label)}:</strong></para>");
                    sb.AppendLine($"{indent}/// <list type=\"bullet\">");
                    foreach (var bullet in bullets.Bullets)
                    {
                        var body = bullet.CodeFragment is null
                            ? EscapeXmlText(bullet.Description)
                            : bullet.Description.Length == 0
                                ? $"<c>{EscapeXmlText(bullet.CodeFragment)}</c>"
                                : $"<c>{EscapeXmlText(bullet.CodeFragment)}</c> — {EscapeXmlText(bullet.Description)}";
                        sb.AppendLine($"{indent}///   <item><description>{body}</description></item>");
                    }
                    sb.AppendLine($"{indent}/// </list>");
                    break;
            }
        }
        sb.AppendLine($"{indent}/// </remarks>");

        return sb.ToString();
    }

    /// <summary>Renders a single <c>condition rejects target — because</c>
    /// bullet for the "Constraints" section of a type / shape / entity.</summary>
    public static string FormatCheckClauseForDoc(CheckClause check)
    {
        var condition = TrulicExpressionFormatter.Format(check.Condition);
        var rejection = TrulicExpressionFormatter.Format(check.RejectsExpr);
        var head = $"{condition} rejects {rejection}";
        return check.Because is null ? head : $"{head} — {check.Because}";
    }

    /// <summary>
    /// Escapes a string for safe inclusion inside an XML text node (e.g. a
    /// <c>&lt;description&gt;</c> body). Delegates to
    /// <see cref="System.Security.SecurityElement.Escape"/>: it covers
    /// <c>&amp;</c>, <c>&lt;</c>, <c>&gt;</c>, <c>"</c>, and <c>'</c>
    /// identically to a hand-written escape, and is the canonical helper
    /// for this job in the BCL.
    /// <para>
    /// XML escape is intentionally non-idempotent: a source <c>&amp;amp;</c>
    /// re-escapes to <c>&amp;amp;amp;</c> because the runtime representation
    /// is the five-character string <c>&amp; a m p ;</c>. That's correct
    /// round-trip behavior — the escape collapses when the XML doc is
    /// parsed by a consumer.
    /// </para>
    /// </summary>
    private static string EscapeXmlText(string text) =>
        System.Security.SecurityElement.Escape(text);

    /// <summary>
    /// Resolves a transition target expression to its variant name.
    /// Handles bare identifiers (<c>Active</c>), qualified identifiers
    /// (<c>OrderStatus.Active</c>), and constructor calls
    /// (<c>Cancelled(reason)</c> or <c>OrderStatus.Cancelled(reason)</c>)
    /// by unwrapping the <see cref="CallExpr"/> and recursing on its target.
    /// Returns <c>"Unknown"</c> for shapes the emitters cannot render.
    /// Used by both <see cref="MermaidEmitter"/> and
    /// <see cref="DocumentationJsonEmitter"/> so their target resolution stays
    /// consistent.
    /// </summary>
    public static string ResolveVariantName(AstNode? target) => target switch
    {
        IdentifierExpr id => id.Name,
        QualifiedIdentifierExpr qid when qid.Parts.Count > 0 => qid.Parts[qid.Parts.Count - 1],
        CallExpr call => ResolveVariantName(call.Target),
        _ => "Unknown",
    };

    /// <summary>Converts a Trulic operator to C#.</summary>
    public static string MapOperator(string op) => op switch
    {
        "and" or "&&" => "&&",
        "or" or "||" => "||",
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

    /// <summary>
    /// C# reserved and contextual keywords that must be prefixed with <c>@</c> when
    /// used as identifiers (e.g. lambda parameters). Includes contextual keywords
    /// like <c>async</c>, <c>await</c>, <c>var</c>, and <c>yield</c> that are
    /// significant in certain C# syntax positions.
    /// </summary>
    private static readonly HashSet<string> CSharpKeywords = new()
    {
        // Reserved keywords
        "abstract", "as", "base", "bool", "break", "byte", "case", "catch", "char",
        "checked", "class", "const", "continue", "decimal", "default", "delegate",
        "do", "double", "else", "enum", "event", "explicit", "extern", "false",
        "finally", "fixed", "float", "for", "foreach", "goto", "if", "implicit",
        "in", "int", "interface", "internal", "is", "lock", "long", "namespace",
        "new", "null", "object", "operator", "out", "override", "params", "private",
        "protected", "public", "readonly", "ref", "return", "sbyte", "sealed",
        "short", "sizeof", "stackalloc", "static", "string", "struct", "switch",
        "this", "throw", "true", "try", "typeof", "uint", "ulong", "unchecked",
        "unsafe", "ushort", "using", "virtual", "void", "volatile", "while",
        // Contextual keywords significant in lambda/expression contexts
        "async", "await", "dynamic", "nameof", "var", "yield",
    };

    /// <summary>Escapes an identifier with <c>@</c> if it conflicts with a C# keyword.</summary>
    public static string EscapeCSharpIdentifier(string name) =>
        CSharpKeywords.Contains(name) ? $"@{name}" : name;

    /// <summary>Converts first character to lowercase for parameter names.</summary>
    public static string ToCamelCase(string name) =>
        string.IsNullOrEmpty(name) ? name : char.ToLowerInvariant(name[0]) + name[1..];

    /// <summary>Converts first character to uppercase for type/property names.</summary>
    public static string ToPascalCase(string name) =>
        string.IsNullOrEmpty(name) ? name : char.ToUpperInvariant(name[0]) + name[1..];

    /// <summary>
    /// Emits C# attribute syntax for a list of Trulic tags applied to a field.
    /// Produces a unified <c>[property: TrulicTag("Name", Propagates=..., Blocks=...)]</c>
    /// attribute (for runtime governance inspection) plus a per-tag attribute instance
    /// for typed construction. Used by both shape and entity emitters so tagged fields
    /// carry identical metadata regardless of whether the host type is a shape or entity.
    /// </summary>
    public static string EmitFieldTagAttributes(
        IReadOnlyList<TagApplication> tags,
        IReadOnlyDictionary<string, TagDecl>? tagDecls = null)
    {
        if (tags.Count == 0) return "";
        var parts = new List<string>();
        foreach (var t in tags)
        {
            var trulicArgs = new List<string> { $"\"{t.Name}\"" };
            if (tagDecls != null && tagDecls.TryGetValue(t.Name, out var decl))
            {
                if (decl.Propagates)
                    trulicArgs.Add("Propagates = true");
                if (decl.Blocks.Count > 0)
                {
                    var blocksLiteral = string.Join(", ", decl.Blocks.Select(b => $"\"{b}\""));
                    trulicArgs.Add($"Blocks = new[] {{ {blocksLiteral} }}");
                }
            }
            parts.Add($"[property: TrulicTag({string.Join(", ", trulicArgs)})]");

            if (t.Args.Count == 0)
                parts.Add($"[{t.Name}]");
            else
            {
                var args = string.Join(", ", t.Args.Select(a =>
                    $"{string.Join(".", a.Path)} = {ExpressionEmitter.Emit(a.Value)}"));
                parts.Add($"[{t.Name}({args})]");
            }
        }
        return string.Join(" ", parts) + " ";
    }
}

/// <summary>One labelled section inside an XML <c>&lt;remarks&gt;</c> block.
/// Implementations cover the two visual shapes the emitters need: a single
/// inline value (e.g. <c>Identity: Id</c>) and a labelled bullet list (e.g.
/// <c>Constraints:</c> followed by per-check bullets).</summary>
internal abstract record RemarksSection(string Label);

/// <summary>A one-line section like <c>&lt;para&gt;&lt;strong&gt;Identity:&lt;/strong&gt;
/// &lt;c&gt;Id&lt;/c&gt;&lt;/para&gt;</c>. When <see cref="ValueIsCode"/> is
/// true the value is wrapped in <c>&lt;c&gt;…&lt;/c&gt;</c> so it renders as
/// inline code in IDE tooltips.</summary>
internal sealed record RemarksInlineSection(
    string Label,
    string Value,
    bool ValueIsCode = true) : RemarksSection(Label);

/// <summary>A section rendered as a labelled bullet list. Each bullet's
/// optional <see cref="RemarkBullet.CodeFragment"/> is wrapped in
/// <c>&lt;c&gt;…&lt;/c&gt;</c> and joined with the description by an em-dash,
/// matching the format the verified-behavior list already uses for
/// functions.</summary>
internal sealed record RemarksBulletSection(
    string Label,
    IReadOnlyList<RemarkBullet> Bullets) : RemarksSection(Label);

/// <summary>A single bullet inside a <see cref="RemarksBulletSection"/>.
/// Either the code fragment or the description may be empty; both are XML-
/// escaped before emission.</summary>
internal sealed record RemarkBullet(string? CodeFragment, string Description);
