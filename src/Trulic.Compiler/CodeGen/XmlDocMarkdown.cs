using System.Text;
using System.Text.RegularExpressions;
using Trulic.Compiler.Naming;
using ModuleDecl = Trulic.Compiler.Ast.ModuleDecl;

namespace Trulic.Compiler.CodeGen;

internal static class XmlDocMarkdown
{
    /// <summary>The cref each name <paramref name="module"/> reads a declaration by points at: its own declarations and
    /// those its imports bring, by bare name and by each qualifier of the import. A name two declarations share gets
    /// none. The imported modules are found in <paramref name="allModules"/>.</summary>
    internal static IReadOnlyDictionary<string, string> CrefsOf(
        Hir.BoundModule module, IReadOnlyList<ModuleDecl>? allModules = null, Config.TrulicProjectConfig? config = null)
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

        foreach (var (name, cref) in DeclaredCrefs(module.Name, OwnNames(module), Qualifier(module.Name, module.IsExtern, config)))
            Add(name, cref);

        if (allModules is null) return crefs;
        foreach (var import in module.Imports)
        {
            var imported = allModules.FirstOrDefault(m => string.Equals(m.Name, import.Module, StringComparison.Ordinal));
            if (imported is null) continue;
            var listed = import.Types.Length == 0 ? null : new HashSet<string>(import.Types, StringComparer.Ordinal);
            var names = Analysis.ModuleVisibility.DeclaredNamesIn(imported);
            foreach (var (name, cref) in DeclaredCrefs(imported.Name, names, "global::" + EmitNamespaceResolver.Resolve(imported, config) + "."))
            {
                if (listed is not null && !listed.Contains(name)) continue;
                Add(name, cref);
                foreach (var spelling in import.Qualifiers)
                    Add(spelling + "." + name, cref);
            }
        }

        return crefs;
    }

    private static IEnumerable<(string Name, Analysis.TypeDeclarationKind? Kind, IReadOnlyList<string> TypeParameters)> OwnNames(
        Hir.BoundModule module)
    {
        foreach (var declaration in module.Declarations)
        {
            (string, Analysis.TypeDeclarationKind?, IReadOnlyList<string>)? declared = declaration switch
            {
                Hir.BoundShapeDecl shape => (shape.Name, Analysis.TypeDeclarationKind.Shape, shape.TypeParameters),
                Hir.BoundEntityDecl entity => (entity.Name, Analysis.TypeDeclarationKind.Entity, entity.TypeParameters),
                Hir.BoundUnionDecl union => (union.Name, Analysis.TypeDeclarationKind.Union, union.TypeParameters),
                Hir.BoundErrorDecl error => (error.Name, Analysis.TypeDeclarationKind.Error, []),
                Hir.BoundEnumDecl @enum => (@enum.Name, Analysis.TypeDeclarationKind.Enum, []),
                Hir.BoundTypeAliasDecl alias => (alias.Name, Analysis.TypeDeclarationKind.Alias, []),
                Hir.BoundTraitDecl trait => (trait.Name, Analysis.TypeDeclarationKind.Trait, []),
                Hir.BoundFunctionDecl function => (function.Name, null, []),
                _ => null,
            };
            if (declared is { } found)
                yield return found;
        }
    }

    private static string Qualifier(string moduleName, bool isExtern, Config.TrulicProjectConfig? config) =>
        "global::" + EmitNamespaceResolver.Resolve(moduleName, isExtern, config) + ".";

    private static IEnumerable<(string Name, string Cref)> DeclaredCrefs(
        string moduleName,
        IEnumerable<(string Name, Analysis.TypeDeclarationKind? Kind, IReadOnlyList<string> TypeParameters)> declarations,
        string qualifier)
    {
        var functionsClass = EmittedTypeNames.FunctionsClass(moduleName);
        var declared = declarations.Select(declaration => (declaration.Name, Cref: qualifier + declaration.Kind switch
        {
            null => functionsClass + "." + declaration.Name,
            Analysis.TypeDeclarationKind.Trait => EmittedTypeNames.ForTrait(declaration.Name),
            _ => Generic(declaration.Name, declaration.TypeParameters),
        }));
        return declared.GroupBy(d => d.Name, StringComparer.Ordinal).Where(g => g.Count() == 1).Select(g => g.First());
    }

    private static string Generic(string name, IReadOnlyList<string> typeParams) =>
        typeParams.Count == 0 ? name : name + "{" + string.Join(",", typeParams) + "}";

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
