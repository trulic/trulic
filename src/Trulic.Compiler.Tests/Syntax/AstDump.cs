using System.Collections;
using System.Globalization;
using System.Reflection;
using System.Text;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Tests.Syntax;

/// <summary>
/// Renders an <see cref="AstNode"/> tree to a deterministic, indented text dump
/// — node type, every field value, and the source span of each node. The dump
/// is the golden artifact for <see cref="AstDumpGoldenTests"/>: because it pins
/// every field and span, a parser mutation that changes any node kind, field
/// value, or position fails the golden instead of surviving.
/// </summary>
internal static class AstDump
{
    /// <summary>
    /// Renders the tree. Pass <paramref name="includeSpans"/> false to compare
    /// two trees that say the same thing at different positions. The formatter
    /// round-trip (<c>FormatterCorpusRoundTripTests</c>) reads one module
    /// before and after a reflow, where every span moves.
    /// </summary>
    public static string Render(AstNode root, bool includeSpans = true)
    {
        var sb = new StringBuilder();
        RenderNode(root, sb, 0, includeSpans);
        return sb.ToString();
    }

    private static void RenderNode(AstNode node, StringBuilder sb, int indent, bool includeSpans)
    {
        sb.Append(node.GetType().Name);
        if (includeSpans)
            sb.Append(' ').Append(Span(node));
        sb.Append('\n');
        foreach (var prop in Properties(node.GetType()))
        {
            var value = prop.GetValue(node);
            // Type arguments on a variant's union are rendered only where
            // written (`Box<Integer>.Empty`), so a plain dotted name dumps as
            // it did before the spelling existed.
            if (node is QualifiedIdentifierExpr && prop.Name == nameof(QualifiedIdentifierExpr.HeadTypeArguments)
                && value is ICollection { Count: 0 })
                continue;
            // A `rejects` clause of one channel dumps as it did before `|`
            // existed (#751).
            if (node is FunctionDecl && prop.Name == nameof(FunctionDecl.MoreRejects)
                && value is ICollection { Count: 0 })
                continue;
            RenderProperty(prop.Name, value, sb, indent + 1, includeSpans);
        }
    }

    private static void RenderProperty(string name, object? value, StringBuilder sb, int indent, bool includeSpans)
    {
        var pad = new string(' ', indent * 2);

        switch (value)
        {
            case null:
                sb.Append(pad).Append(name).Append(": <null>\n");
                break;

            case AstNode child:
                sb.Append(pad).Append(name).Append(": ");
                RenderNode(child, sb, indent, includeSpans);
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

            // A collection of AST nodes — one indented child per element so a
            // dropped, reordered, or extra element shows up in the diff.
            case IEnumerable nodes when IsNodeSequence(nodes):
            {
                var items = nodes.Cast<AstNode>().ToList();
                sb.Append(pad).Append(name).Append(": [").Append(items.Count).Append("]\n");
                for (var i = 0; i < items.Count; i++)
                {
                    sb.Append(new string(' ', (indent + 1) * 2)).Append('[').Append(i).Append("] ");
                    RenderNode(items[i], sb, indent + 1, includeSpans);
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

    // Public instance properties in declaration order, excluding the node's own
    // span (rendered on the header) and the compiler-generated record member.
    private static IEnumerable<PropertyInfo> Properties(Type type) =>
        type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => p.Name is not ("Location" or "End" or "EqualityContract"))
            // `EnumDecl.Variants` is a derived view over `Members` for the
            // variant-domain machinery, not syntax; the dump pins `Members`.
            .Where(p => !(type == typeof(EnumDecl) && p.Name == "Variants"))
            // `EnumMember.WireString` is `Alias ?? Name`, both of which are
            // dumped already.
            .Where(p => !(type == typeof(EnumMember) && p.Name == "WireString"))
            .OrderBy(p => p.MetadataToken);

    private static bool IsNodeSequence(IEnumerable seq)
    {
        foreach (var item in seq)
            return item is AstNode; // decide on the first element; empty → scalar branch (renders [])
        return false;
    }

    private static string Span(AstNode node)
    {
        var start = $"{node.Location.Line}:{node.Location.Column}";
        return node.End is { } end ? $"@{start}-{end.Line}:{end.Column}" : $"@{start}";
    }
}
