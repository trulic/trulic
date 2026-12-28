using System.Collections;
using System.Globalization;
using System.Reflection;
using System.Text;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Tests.Syntax;

/// <summary>
/// Renders a <see cref="SyntaxView"/> tree to a deterministic, indented text dump
/// — view type, every semantic property value, and optionally the source span of
/// each view. Because it pins every view kind and property value while ignoring
/// trivia, a formatter reflow that changes any construct fails round-trip comparison.
/// </summary>
internal static class AstDump
{
    /// <summary>
    /// Renders the module's syntax tree. Pass <paramref name="includeSpans"/> false to compare
    /// two trees that say the same thing at different positions.
    /// </summary>
    public static string Render(ParsedModule module, bool includeSpans = true, bool canonical = false) =>
        Render(module.Syntax, includeSpans, canonical);

    /// <summary>
    /// Renders the syntax view tree. Pass <paramref name="includeSpans"/> false to compare
    /// two trees that say the same thing at different positions, and <paramref name="canonical"/> true to compare
    /// two spellings that the formatter treats as one.
    /// </summary>
    public static string Render(SyntaxView root, bool includeSpans = true, bool canonical = false)
    {
        var sb = new StringBuilder();
        RenderNode(root, sb, 0, includeSpans, canonical);
        return sb.ToString();
    }

    private static void RenderNode(SyntaxView node, StringBuilder sb, int indent, bool includeSpans, bool canonical)
    {
        // The formatter orders imports, writes the pattern `-(1)` as `-1`, and groups expected fields by a shared path.
        string? signed = null;
        if (canonical && node is UnaryPatternSyntax { FoldedSignedLiteral: { } folded, Operand: { } literal })
            (node, signed) = (literal, folded.RawValue);

        sb.Append(node.GetType().Name);
        if (includeSpans)
            sb.Append(' ').Append(Span(node));
        sb.Append('\n');
        foreach (var prop in Properties(node.GetType()))
        {
            var value = prop.GetValue(node);
            if (canonical)
            {
                if (node is FieldExpectationSyntax && prop.Name == nameof(FieldExpectationSyntax.OwnPath))
                    continue;
                if (node is ModuleSyntax && prop.Name == nameof(ModuleSyntax.Imports) && value is IReadOnlyList<ImportSyntax> imports)
                    value = imports.OrderBy(i => i.ModulePath, StringComparer.Ordinal).ToList();
                else if (node is ImportSyntax && prop.Name == nameof(ImportSyntax.TypeList) && value is IReadOnlyList<string> types)
                    value = types.OrderBy(t => t, StringComparer.Ordinal).ToList();
                else if (signed is not null && prop.Name == nameof(LiteralPatternSyntax.RawValue))
                    value = signed;
            }
            RenderProperty(prop.Name, value, sb, indent + 1, includeSpans, canonical);
        }
    }

    private static void RenderProperty(string name, object? value, StringBuilder sb, int indent, bool includeSpans, bool canonical)
    {
        var pad = new string(' ', indent * 2);

        switch (value)
        {
            case null:
                sb.Append(pad).Append(name).Append(": <null>\n");
                break;

            case SyntaxView child:
                sb.Append(pad).Append(name).Append(": ");
                RenderNode(child, sb, indent, includeSpans, canonical);
                break;

            case string s:
                sb.Append(pad).Append(name).Append(": ").Append(DumpText.Quote(s)).Append('\n');
                break;

            case bool b:
                sb.Append(pad).Append(name).Append(": ").Append(b ? "true" : "false").Append('\n');
                break;

            case Enum e:
                sb.Append(pad).Append(name).Append(": ").Append(e.ToString()).Append('\n');
                break;

            // A collection of syntax views — one indented child per element so a
            // dropped, reordered, or extra element shows up in the diff.
            case IEnumerable nodes when IsViewSequence(nodes):
            {
                var items = nodes.Cast<SyntaxView>().ToList();
                sb.Append(pad).Append(name).Append(": [").Append(items.Count).Append("]\n");
                for (var i = 0; i < items.Count; i++)
                {
                    sb.Append(' ', (indent + 1) * 2).Append('[').Append(i).Append("] ");
                    RenderNode(items[i], sb, indent + 1, includeSpans, canonical);
                }
                break;
            }

            // A collection of scalars (e.g. import type lists, qualified-name
            // parts) — rendered inline.
            case IEnumerable scalars:
            {
                var items = scalars.Cast<object?>()
                    .Select(x => x is string str ? DumpText.Quote(str) : Convert.ToString(x, CultureInfo.InvariantCulture) ?? "<null>");
                sb.Append(pad).Append(name).Append(": [").Append(string.Join(", ", items)).Append("]\n");
                break;
            }

            default:
                sb.Append(pad).Append(name).Append(": ")
                    .Append(Convert.ToString(value, CultureInfo.InvariantCulture)).Append('\n');
                break;
        }
    }

    // Public instance properties in declaration order, excluding raw CST/span
    // metadata and redundant derived views.
    private static IEnumerable<PropertyInfo> Properties(Type type) =>
        type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => p.GetIndexParameters().Length == 0)
            .Where(p => p.Name is not ("Node" or "Kind" or "Location" or "End" or "WrittenLocation"))
            .Where(p => !IsSpanOrTokenType(p.PropertyType))
            .Where(p => !(type == typeof(EnumMemberSyntax) && p.Name == nameof(EnumMemberSyntax.WireString)))
            .OrderBy(p => p.MetadataToken);

    private static bool IsSpanOrTokenType(Type type)
    {
        var unwrapped = Nullable.GetUnderlyingType(type) ?? type;
        return unwrapped == typeof(SyntaxToken)
            || unwrapped == typeof(IReadOnlyList<SyntaxToken>)
            || unwrapped == typeof(IReadOnlyList<SyntaxNode>)
            || unwrapped == typeof(SourceLocation)
            || unwrapped == typeof(SourceSpan)
            || unwrapped == typeof(NameSpan)
            || unwrapped == typeof(IReadOnlyList<NameSpan>);
    }

    private static bool IsViewSequence(IEnumerable seq)
    {
        foreach (var item in seq)
            return item is SyntaxView; // decide on the first element; empty → scalar branch (renders [])
        return false;
    }

    private static string Span(SyntaxView node) =>
        $"@{node.Location.Line}:{node.Location.Column}-{node.End.Line}:{node.End.Column}";
}
