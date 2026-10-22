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
    /// The crefs a module's doc comments may name: each type-like declaration
    /// under its C# type name — a generic one with its type parameters in
    /// cref braces, <c>Box{T}</c> — and each function under its functions
    /// class. A name an import brings in binds through the imported module's
    /// generated namespace, under every spelling the import gives it: bare,
    /// and qualified by the alias, the path's last segment or the full path.
    /// A name with two meanings is left out, so a cref never binds to the
    /// wrong one. Every cref is fully qualified from <c>global::</c>: a comment
    /// on a type has that type's members in cref scope, so a bare <c>Sku</c>
    /// on a shape with a field <c>Sku</c> would bind to the field.
    /// </summary>
    public static IReadOnlyDictionary<string, string> CrefsOf(
        ModuleDecl module, IReadOnlyList<ModuleDecl>? allModules = null, Config.TrulicProjectConfig? config = null)
    {
        var crefs = new Dictionary<string, string>(StringComparer.Ordinal);
        var ambiguous = new HashSet<string>(StringComparer.Ordinal);

        void Add(string name, string cref)
        {
            if (ambiguous.Contains(name)) return;
            if (crefs.TryGetValue(name, out var existing) && !string.Equals(existing, cref, StringComparison.Ordinal))
            {
                crefs.Remove(name);
                ambiguous.Add(name);
                return;
            }
            crefs[name] = cref;
        }

        foreach (var (name, cref) in DeclaredCrefs(module, Qualifier(module, config)))
            Add(name, cref);

        if (allModules is null) return crefs;
        foreach (var import in module.Imports)
        {
            var imported = allModules.FirstOrDefault(m => string.Equals(m.Name, import.ModulePath, StringComparison.Ordinal));
            if (imported is null) continue;
            var listed = import.TypeList.Count == 0 ? null : new HashSet<string>(import.TypeList, StringComparer.Ordinal);
            foreach (var (name, cref) in DeclaredCrefs(imported, Qualifier(imported, config)))
            {
                if (listed is not null && !listed.Contains(name)) continue;
                Add(name, cref);
                foreach (var spelling in Analysis.ImportBindings.QualifiersOf(import))
                    Add(spelling + "." + name, cref);
            }
        }

        return crefs;
    }

    private static string Qualifier(ModuleDecl module, Config.TrulicProjectConfig? config) =>
        "global::" + EmitNamespaceResolver.Resolve(module, config) + ".";

    /// <summary>Each declaration of <paramref name="module"/> a cref can name,
    /// with its cref, prefixed by <paramref name="qualifier"/>.</summary>
    private static IEnumerable<(string Name, string Cref)> DeclaredCrefs(ModuleDecl module, string qualifier)
    {
        var functionsClass = EmittedTypeNames.FunctionsClass(module.Name);
        var declared = new List<(string Name, string Cref)>();
        foreach (var declaration in module.Declarations)
        {
            var (name, cref) = declaration switch
            {
                ShapeDecl shape => (shape.Name, Generic(shape.Name, shape.TypeParams)),
                EntityDecl entity => (entity.Name, Generic(entity.Name, entity.TypeParams)),
                UnionDecl union => (union.Name, Generic(union.Name, union.TypeParams)),
                ErrorDecl error => (error.Name, error.Name),
                EnumDecl @enum => (@enum.Name, @enum.Name),
                TypeAliasDecl alias => (alias.Name, alias.Name),
                TraitDecl trait => (trait.Name, EmittedTypeNames.ForTrait(trait.Name)),
                FunctionDecl function => (function.Name, functionsClass + "." + function.Name),
                _ => ((string?)null, (string?)null),
            };
            if (name is not null && cref is not null)
                declared.Add((name, qualifier + cref));
        }
        return declared.GroupBy(d => d.Name, StringComparer.Ordinal).Where(g => g.Count() == 1).Select(g => g.First());
    }

    private static string Generic(string name, IReadOnlyList<string> typeParams) =>
        typeParams.Count == 0 ? name : name + "{" + string.Join(",", typeParams) + "}";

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
