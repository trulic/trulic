using System.Text;
using System.Text.RegularExpressions;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.CodeGen;

/// <summary>
/// Renders the Markdown of a <c>///</c> comment or a <c>rationale</c> block
/// into XML doc content (#922): a code span becomes <c>&lt;c&gt;</c>, or
/// <c>&lt;see cref&gt;</c> when it names a declaration the generated C#
/// holds; paragraphs become <c>&lt;para&gt;</c> and lists <c>&lt;list&gt;</c>.
/// Everything else is XML-escaped text.
/// </summary>
internal static class XmlDocMarkdown
{
    /// <summary>
    /// The crefs a module's doc comments may name: each non-generic type-like
    /// declaration under its C# type name, and each function under its
    /// functions class. A name declared twice is left out, so a cref never
    /// binds to the wrong one. Every cref is fully qualified from
    /// <c>global::</c>: a comment on a type has that type's members in cref
    /// scope, so a bare <c>Sku</c> on a shape with a field <c>Sku</c> would
    /// bind to the field.
    /// </summary>
    public static IReadOnlyDictionary<string, string> CrefsOf(
        ModuleDecl module, Config.TrulicProjectConfig? config = null)
    {
        var crefs = new Dictionary<string, string>(StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var qualifier = "global::" + EmitNamespaceResolver.Resolve(module, config) + ".";
        var functionsClass = EmittedTypeNames.FunctionsClass(module.Name);

        void Add(string name, string cref)
        {
            if (seen.Add(name))
                crefs[name] = qualifier + cref;
            else
                crefs.Remove(name);
        }

        foreach (var declaration in module.Declarations)
        {
            switch (declaration)
            {
                case ShapeDecl { TypeParams.Count: 0 } shape:
                    Add(shape.Name, shape.Name);
                    break;
                case EntityDecl { TypeParams.Count: 0 } entity:
                    Add(entity.Name, entity.Name);
                    break;
                case UnionDecl { TypeParams.Count: 0 } union:
                    Add(union.Name, union.Name);
                    break;
                case ErrorDecl error:
                    Add(error.Name, error.Name);
                    break;
                case EnumDecl @enum:
                    Add(@enum.Name, @enum.Name);
                    break;
                case TypeAliasDecl alias:
                    Add(alias.Name, alias.Name);
                    break;
                case TraitDecl trait:
                    Add(trait.Name, EmittedTypeNames.ForTrait(trait.Name));
                    break;
                case FunctionDecl function:
                    Add(function.Name, functionsClass + "." + function.Name);
                    break;
            }
        }

        return crefs;
    }

    /// <summary>
    /// Renders <paramref name="markdown"/> into the lines of an XML doc
    /// element body, without the <c>///</c> prefix. One paragraph renders
    /// bare unless <paramref name="paragraphs"/> is set; anything more
    /// renders each paragraph as a <c>&lt;para&gt;</c>.
    /// </summary>
    public static IReadOnlyList<string> Render(
        string markdown, IReadOnlyDictionary<string, string>? crefs, bool paragraphs = false)
    {
        var blocks = Parse(markdown);
        var lines = new List<string>();
        var bare = !paragraphs && blocks is [Paragraph];
        foreach (var block in blocks)
        {
            switch (block)
            {
                case Paragraph paragraph when bare:
                    lines.AddRange(paragraph.Lines.Select(l => RenderInline(l, crefs)));
                    break;
                case Paragraph paragraph:
                    Wrap(lines, "<para>", paragraph.Lines.Select(l => RenderInline(l, crefs)).ToList(), "</para>");
                    break;
                case ListBlock list:
                    lines.Add(list.Ordered ? "<list type=\"number\">" : "<list type=\"bullet\">");
                    foreach (var item in list.Items)
                    {
                        Wrap(
                            lines,
                            "  <item><description>",
                            item.Select(l => RenderInline(l, crefs)).ToList(),
                            "</description></item>");
                    }
                    lines.Add("</list>");
                    break;
            }
        }

        return lines;
    }

    /// <summary>
    /// Renders one line of Markdown: code spans become <c>&lt;c&gt;</c> or a
    /// <c>&lt;see cref&gt;</c>, and the rest is XML-escaped.
    /// </summary>
    public static string RenderInline(string text, IReadOnlyDictionary<string, string>? crefs)
    {
        var sb = new StringBuilder();
        var plain = new StringBuilder();
        var i = 0;
        while (i < text.Length)
        {
            if (text[i] == '\\' && i + 1 < text.Length && text[i + 1] == '`')
            {
                plain.Append('`');
                i += 2;
                continue;
            }

            if (text[i] != '`')
            {
                plain.Append(text[i]);
                i++;
                continue;
            }

            var run = 0;
            while (i + run < text.Length && text[i + run] == '`') run++;
            var close = FindClosingRun(text, i + run, run);
            if (close < 0)
            {
                // An unmatched run is literal text, as in CommonMark.
                plain.Append('`', run);
                i += run;
                continue;
            }

            sb.Append(CommonEmitter.EscapeXmlText(plain.ToString()));
            plain.Clear();
            var code = text[(i + run)..close];
            if (code.Length >= 2 && code[0] == ' ' && code[^1] == ' ' && code.Trim().Length > 0)
                code = code[1..^1];
            sb.Append(crefs is not null && crefs.TryGetValue(code, out var cref)
                ? $"<see cref=\"{CommonEmitter.EscapeXmlText(cref)}\"/>"
                : $"<c>{CommonEmitter.EscapeXmlText(code)}</c>");
            i = close + run;
        }

        sb.Append(CommonEmitter.EscapeXmlText(plain.ToString()));
        return sb.ToString();
    }

    private static int FindClosingRun(string text, int from, int length)
    {
        var i = from;
        while (i < text.Length)
        {
            if (text[i] != '`')
            {
                i++;
                continue;
            }

            var run = 0;
            while (i + run < text.Length && text[i + run] == '`') run++;
            if (run == length) return i;
            i += run;
        }

        return -1;
    }

    private static void Wrap(List<string> lines, string open, List<string> body, string close)
    {
        for (var i = 0; i < body.Count; i++)
        {
            var before = i == 0 ? open : "";
            var after = i == body.Count - 1 ? close : "";
            lines.Add(before + body[i] + after);
        }
    }

    private abstract record Block;

    private sealed record Paragraph(List<string> Lines) : Block;

    private sealed record ListBlock(bool Ordered, List<List<string>> Items) : Block;

    private static readonly Regex ListItem = new(
        @"^\s*(?:(?<bullet>[-*+])|(?<number>\d{1,9})[.)])\s+(?<text>\S.*)$", RegexOptions.CultureInvariant);

    private static List<Block> Parse(string markdown)
    {
        var blocks = new List<Block>();
        Block? current = null;
        var afterBlank = false;
        foreach (var raw in markdown.Replace("\r\n", "\n").Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0)
            {
                current = null;
                afterBlank = true;
                continue;
            }

            var item = ListItem.Match(raw);
            if (item.Success)
            {
                var ordered = item.Groups["number"].Success;
                if (current is not ListBlock list || list.Ordered != ordered)
                {
                    list = new ListBlock(ordered, []);
                    blocks.Add(list);
                    current = list;
                }

                list.Items.Add([item.Groups["text"].Value.Trim()]);
            }
            else if (current is ListBlock list && !afterBlank)
            {
                list.Items[^1].Add(line);
            }
            else if (current is Paragraph paragraph)
            {
                paragraph.Lines.Add(line);
            }
            else
            {
                current = new Paragraph([line]);
                blocks.Add(current);
            }

            afterBlank = false;
        }

        return blocks;
    }
}
