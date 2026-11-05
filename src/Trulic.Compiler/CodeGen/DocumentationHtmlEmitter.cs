using System.Text;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.CodeGen;

/// <summary>One Markdown page the HTML page embeds, in sidebar order.</summary>
/// <param name="Id">The section's anchor: <c>index</c>, <c>requirements</c>, <c>governance</c>, or <c>m-</c> plus the module name.</param>
/// <param name="Title">The sidebar label.</param>
/// <param name="Markdown">The page as the Markdown emitter wrote it.</param>
/// <param name="Module">The module the page renders, or null for the index and the derived views.</param>
public sealed record HtmlDocPage(string Id, string Title, string Markdown, string? Module);

/// <summary>
/// Writes <c>docs/generated/index.html</c> (#922, #165): every Markdown page on
/// one self-contained page, with a sidebar, a filter box, and the
/// whole-system trust report, sampled mutation equivalences, extern justifications
/// and obligation map. The page works offline: its styles and its one script
/// block are inline, and the script block — the filter and the pinned Mermaid
/// that draws the state diagrams — is the same bytes for every system, so a
/// docs diff shows only the content lines that changed.
/// </summary>
public static class DocumentationHtmlEmitter
{
    /// <summary>The words the filter's <c>?</c> explains.</summary>
    internal const string FilterHelp =
        "Plain text matches declaration names and requirement ids. "
        + "@Tag matches declarations that carry the tag. "
        + "trust: matches declarations with trust entries; trust:sampled names one kind. "
        + "missing: matches functions with an unmet obligation; missing:Variant names one. "
        + "Several terms must all match.";

    /// <summary>Renders the page. <paramref name="mermaidScript"/> is the
    /// pinned <c>mermaid.min.js</c>, inlined as it is.</summary>
    public static string Emit(
        IReadOnlyList<ModuleDecl> modules,
        IReadOnlyList<HtmlDocPage> pages,
        IReadOnlyList<ModuleTrustEntry>? buildTrust,
        string mermaidScript,
        IReadOnlyDictionary<string, DocCallerCredit>? callerCredit = null, DocEvidenceReport? evidence = null)
    {
        if (modules is null) throw new ArgumentNullException(nameof(modules));
        if (pages is null) throw new ArgumentNullException(nameof(pages));
        if (mermaidScript is null) throw new ArgumentNullException(nameof(mermaidScript));

        var externTaint = ExternTaintAnalyzer.Analyze(modules);
        var trust = modules.ToDictionary(m => m.Name, m => TrustReport.For(m, modules, externTaint, buildTrust), StringComparer.Ordinal);
        var obligations = modules.ToDictionary(
            m => m.Name,
            m => DocCallerCredit.ObligationsOf(m, modules, callerCredit),
            StringComparer.Ordinal);
        var tags = TagsByDeclaration(modules);
        var requirements = RequirementsByDeclaration(modules);
        var usedIds = new HashSet<string>(StringComparer.Ordinal);
        var pageIds = pages.Where(p => p.Module is not null).ToDictionary(p => p.Module + ".md", p => p.Id, StringComparer.Ordinal);

        string? LinkTarget(string url)
        {
            var hash = url.IndexOf('#');
            var path = hash < 0 ? url : url.Substring(0, hash);
            return path switch
            {
                "README.md" => "#index",
                "REQUIREMENTS.md" => "#requirements",
                "GOVERNANCE.md" => "#governance",
                // A check anchor's fragment starts with `/` (#210); its id on this page carries the page's id.
                _ when pageIds.TryGetValue(path, out var id) =>
                    hash >= 0 && url.Length > hash + 1 && url[hash + 1] == '/' ? "#" + id + url.Substring(hash + 1) : "#" + id,
                _ => null,
            };
        }

        var sb = new StringBuilder();
        void Line(string text) => sb.Append(text).Append('\n');

        Line("<!DOCTYPE html>");
        Line("<html lang=\"en\">");
        Line("<head>");
        Line("<meta charset=\"utf-8\">");
        Line("<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">");
        Line("<meta name=\"generator\" content=\"trulic compile\">");
        Line("<title>Documentation</title>");
        Line("<style>");
        sb.Append(Styles);
        Line("</style>");
        Line("</head>");
        Line("<body>");
        Line("<nav id=\"sidebar\">");
        Line("<div class=\"filter\">");
        Line("<input id=\"filter\" type=\"search\" placeholder=\"Filter\" aria-label=\"Filter declarations\" autocomplete=\"off\">");
        Line($"<span class=\"help\" tabindex=\"0\" title=\"{MarkdownHtml.Attribute(FilterHelp)}\">?</span>");
        Line("<label><input id=\"trust-only\" type=\"checkbox\"> has trust entries</label>");
        Line("</div>");
        Line("<ul>");
        foreach (var page in pages)
            Line($"<li><a href=\"#{MarkdownHtml.Attribute(page.Id)}\">{MarkdownHtml.Text(page.Title)}</a></li>");
        foreach (var (id, title) in AggregateSections)
            Line($"<li><a href=\"#{id}\">{title}</a></li>");
        Line("</ul>");
        Line("</nav>");
        Line("<main>");

        foreach (var page in pages)
        {
            var module = page.Module is null ? null : modules.FirstOrDefault(m => m.Name == page.Module);
            var options = new MarkdownHtml.Options(
                LinkTarget,
                module is null ? null : raw => DeclarationAttributes(module, raw, trust, obligations, tags, requirements, usedIds),
                page.Id);
            Line($"<section id=\"{MarkdownHtml.Attribute(page.Id)}\" class=\"{(module is null ? "page" : "page module")}\">");
            sb.Append(MarkdownHtml.Render(page.Markdown, options));
            Line("</section>");
        }

        WriteTrustReport(Line, modules, trust, evidence);
        WriteSampledEquivalences(Line, modules, trust);
        WriteExternJustifications(Line, modules);
        WriteObligationMap(Line, modules, obligations);

        Line("</main>");
        Line("<script>");
        // `</script` inside the script would end the element early.
        sb.Append(mermaidScript.Replace("</script", "<\\/script"));
        if (!mermaidScript.EndsWith("\n", StringComparison.Ordinal)) sb.Append('\n');
        sb.Append(Script);
        Line("</script>");
        Line("</body>");
        Line("</html>");
        return sb.ToString();
    }

    private static readonly (string Id, string Title)[] AggregateSections =
    [
        ("trust-report", "Trust report"),
        ("sampled-equivalences", "Sampled mutation equivalences"),
        ("extern-justifications", "Extern justifications"),
        ("obligation-map", "Obligation map"),
    ];

    /// <summary>
    /// The attributes of the block a level-3 heading opens: the declaration's
    /// name, its tags, the requirements it fulfils, its trust kinds and its
    /// missing obligations, all lower-cased for the filter.
    /// </summary>
    private static string? DeclarationAttributes(
        ModuleDecl module,
        string rawHeading,
        Dictionary<string, IReadOnlyList<TrustEntry>> trust,
        Dictionary<string, Dictionary<string, FunctionObligations>> obligations,
        Dictionary<(string Module, string Declaration), SortedSet<string>> tags,
        Dictionary<(string Module, string Declaration), SortedSet<string>> requirements,
        HashSet<string> usedIds)
    {
        var name = DeclarationName(rawHeading);
        if (name is null) return null;
        var key = (module.Name, name);
        // Should two headings share a name, the first keeps the plain id the
        // whole-system tables link to.
        var id = "d-" + module.Name + "." + name;
        for (var n = 2; !usedIds.Add(id); n++)
            id = "d-" + module.Name + "." + name + "-" + n.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var kinds = trust[module.Name].Where(e => e.Declaration == name).Select(e => e.Kind.ToLowerInvariant()).Distinct();
        IEnumerable<string> missing = obligations[module.Name].TryGetValue(name, out var o) && !o.IsMet
            ? [UnmetObligation, .. o.Missing.Select(v => v.ToLowerInvariant())]
            : [];
        var sb = new StringBuilder();
        sb.Append(" id=\"").Append(MarkdownHtml.Attribute(id)).Append('"');
        sb.Append(" data-name=\"").Append(MarkdownHtml.Attribute(name.ToLowerInvariant())).Append('"');
        Add("data-tags", tags.TryGetValue(key, out var t) ? t : []);
        Add("data-reqs", requirements.TryGetValue(key, out var r) ? r : []);
        Add("data-trust", kinds);
        Add("data-missing", missing);
        return sb.ToString();

        void Add(string attribute, IEnumerable<string> values)
        {
            var joined = string.Join(" ", values);
            if (joined.Length > 0)
                sb.Append(' ').Append(attribute).Append("=\"").Append(MarkdownHtml.Attribute(joined)).Append('"');
        }
    }

    /// <summary>The word <c>data-missing</c> holds for any unmet obligation, so <c>missing:</c> alone matches.</summary>
    private const string UnmetObligation = "obligations";

    private static readonly string[] DeclarationKeywords =
        ["private ", "public ", "extern ", "pure ", "contextual ", "type ", "trait ", "union ", "enum ", "error ", "shape ", "entity "];

    /// <summary>
    /// The declared name a level-3 heading of a module page names: the code
    /// span's identifier after its modifier and keyword (<c>private</c>,
    /// <c>public</c>, <c>extern</c>, <c>pure</c>, <c>contextual</c>, or the
    /// kind a private type's heading names), or null for a heading that names
    /// none.
    /// </summary>
    internal static string? DeclarationName(string rawHeading)
    {
        var text = rawHeading.Trim();
        if (!text.StartsWith("`", StringComparison.Ordinal)) return null;
        text = text.Trim('`');
        foreach (var keyword in DeclarationKeywords)
            if (text.StartsWith(keyword, StringComparison.Ordinal))
                text = text.Substring(keyword.Length);
        var end = 0;
        while (end < text.Length && (char.IsLetterOrDigit(text[end]) || text[end] == '_')) end++;
        return end == 0 ? null : text.Substring(0, end);
    }

    private static Dictionary<(string Module, string Declaration), SortedSet<string>> TagsByDeclaration(IReadOnlyList<ModuleDecl> modules)
    {
        var map = new Dictionary<(string, string), SortedSet<string>>();
        foreach (var tag in GovernanceViews.BuildTagGovernance(modules))
            foreach (var site in tag.AppliedTo)
                Set(map, (site.Module, site.Owner)).Add(tag.Name.ToLowerInvariant());
        return map;
    }

    private static Dictionary<(string Module, string Declaration), SortedSet<string>> RequirementsByDeclaration(IReadOnlyList<ModuleDecl> modules)
    {
        var map = new Dictionary<(string, string), SortedSet<string>>();
        foreach (var requirement in GovernanceViews.BuildRequirements(modules))
        {
            foreach (var anchor in requirement.FulfilledBy)
            {
                var owner = anchor.Function.Length > 0 ? anchor.Function : anchor.Shape;
                if (owner is not null)
                    Set(map, (anchor.Module, owner)).Add(requirement.Id.ToLowerInvariant());
            }
        }
        return map;
    }

    private static SortedSet<string> Set(Dictionary<(string, string), SortedSet<string>> map, (string, string) key)
    {
        if (!map.TryGetValue(key, out var set))
        {
            set = new SortedSet<string>(StringComparer.Ordinal);
            map[key] = set;
        }
        return set;
    }

    private static string DeclarationLink(string module, string declaration) =>
        $"<a href=\"#{MarkdownHtml.Attribute("d-" + module + "." + declaration)}\"><code>{MarkdownHtml.Text(declaration)}</code></a>";

    private static void WriteTrustReport(
        Action<string> line, IReadOnlyList<ModuleDecl> modules, Dictionary<string, IReadOnlyList<TrustEntry>> trust, DocEvidenceReport? evidence)
    {
        line("<section id=\"trust-report\" class=\"page\">");
        line("<h1>Trust report</h1>");
        line("<p>What the system's claims rest on, module by module: the externs reached, the claims refused or only sampled, the rows that observe a canonical capability default, and the sampled mutation equivalences.</p>");
        if (evidence is not null)
        {
            line("<table><thead><tr><th>Module</th><th>Coverage and CC</th><th>Mutation</th></tr></thead><tbody>");
            foreach (var entry in evidence.Modules)
                Totals(entry.Key, entry.Value);
            Totals("Total", evidence.Total());
            line("</tbody></table>");
        }
        void Totals(string name, DocOwnerEvidence measured) => line($"<tr><td>{MarkdownHtml.Text(name)}</td><td>{MarkdownHtml.Text(measured.CoverageSummary)}</td><td>{MarkdownHtml.Text(measured.Mutation?.Summary ?? "not measured")}</td></tr>");
        var rows = modules.SelectMany(m => trust[m.Name].Select(e => (Module: m.Name, Entry: e))).ToList();
        if (rows.Count == 0)
        {
            line("<p>No trust entries.</p>");
        }
        else
        {
            line("<table>");
            line("<thead>");
            line("<tr><th>Module</th><th>Kind</th><th>Declaration</th><th>Rests on</th><th>Reason</th></tr>");
            line("</thead>");
            line("<tbody>");
            foreach (var (module, entry) in rows)
                line($"<tr><td>{MarkdownHtml.Text(module)}</td><td>{TrustKind.Label(entry.Kind)}</td><td>{DeclarationLink(module, entry.Declaration)}</td>"
                    + $"<td><code>{MarkdownHtml.Text(entry.Subject)}</code></td><td>{Reason(entry.Reason)}</td></tr>");
            line("</tbody>");
            line("</table>");
        }
        line("</section>");
    }

    private static void WriteSampledEquivalences(
        Action<string> line, IReadOnlyList<ModuleDecl> modules, Dictionary<string, IReadOnlyList<TrustEntry>> trust)
    {
        line("<section id=\"sampled-equivalences\" class=\"page\">");
        line("<h1>Sampled mutation equivalences</h1>");
        line("<p>Deterministic comparisons retained in <code>mutation-baseline.json</code>. Sampling is evidence, not proof.</p>");
        var rows = modules.SelectMany(m => trust[m.Name].Where(e => e.Kind == TrustKind.SampledEquivalence).Select(e => (Module: m.Name, Entry: e))).ToList();
        if (rows.Count == 0)
        {
            line("<p>No sampled equivalences.</p>");
        }
        else
        {
            line("<table>");
            line("<thead>");
            line("<tr><th>Module</th><th>Declaration</th><th>Edit</th><th>Reason</th></tr>");
            line("</thead>");
            line("<tbody>");
            foreach (var (module, entry) in rows)
                line($"<tr><td>{MarkdownHtml.Text(module)}</td><td>{DeclarationLink(module, entry.Declaration)}</td>"
                    + $"<td><code>{MarkdownHtml.Text(entry.Subject)}</code></td><td>{Reason(entry.Reason)}</td></tr>");
            line("</tbody>");
            line("</table>");
        }
        line("</section>");
    }

    private static void WriteExternJustifications(Action<string> line, IReadOnlyList<ModuleDecl> modules)
    {
        line("<section id=\"extern-justifications\" class=\"page\">");
        line("<h1>Extern justifications</h1>");
        line("<p>Every <code>extern</code>, where trust enters the system, and the <code>because</code> that states what the domain relies on in its host implementation.</p>");
        var externs = modules.SelectMany(m => m.Declarations.OfType<FunctionDecl>()
            .Where(f => f.Kind == FunctionKind.Extern).Select(f => (Module: m.Name, Function: f))).ToList();
        if (externs.Count == 0)
        {
            line("<p>No externs.</p>");
        }
        else
        {
            line("<table>");
            line("<thead>");
            line("<tr><th>Module</th><th>Extern</th><th>Visibility</th><th>Because</th></tr>");
            line("</thead>");
            line("<tbody>");
            foreach (var (module, function) in externs)
                line($"<tr><td>{MarkdownHtml.Text(module)}</td><td>{DeclarationLink(module, function.Name)}</td>"
                    + $"<td>{function.Visibility.DocName()}</td><td>{Reason(function.Because)}</td></tr>");
            line("</tbody>");
            line("</table>");
        }
        line("</section>");
    }

    private static void WriteObligationMap(
        Action<string> line, IReadOnlyList<ModuleDecl> modules, Dictionary<string, Dictionary<string, FunctionObligations>> obligations)
    {
        line("<section id=\"obligation-map\" class=\"page\">");
        line("<h1>Obligation map</h1>");
        line("<p>Missing happy-path rows of a function's own, and the rejection kinds it can produce against those a row demonstrates.</p>");
        var rows = modules.SelectMany(m => m.Declarations.OfType<FunctionDecl>()
            .Where(f => obligations[m.Name].ContainsKey(f.Name))
            .Select(f => (Module: m.Name, Obligations: obligations[m.Name][f.Name])))
            .Where(row => row.Obligations.DocumentationSummary.Length > 0).ToList();
        if (rows.Count == 0)
        {
            line("<p>No missing happy paths or rejection obligations.</p>");
        }
        else
        {
            line("<table>");
            line("<thead>");
            line("<tr><th>Module</th><th>Function</th><th>Obligations</th></tr>");
            line("</thead>");
            line("<tbody>");
            foreach (var (module, o) in rows)
                line($"<tr{(o.IsMet ? "" : " class=\"unmet\"")}><td>{MarkdownHtml.Text(module)}</td><td>{DeclarationLink(module, o.Function)}</td>"
                    + $"<td>{MarkdownHtml.Text(o.DocumentationSummary)}</td></tr>");
            line("</tbody>");
            line("</table>");
        }
        line("</section>");
    }

    private static string Reason(string? reason) =>
        reason is null || string.IsNullOrWhiteSpace(reason) ? "<em>none stated</em>" : MarkdownHtml.Text(reason.Replace("\r", "").Replace("\n", " "));

    private static readonly string Styles =
        """
        :root { --fg: #1d1d1f; --muted: #5f6368; --bg: #ffffff; --panel: #f6f7f9; --line: #d9dce1; --link: #0b57d0; --code: #eef0f3; --unmet: #fff3e0; }
        @media (prefers-color-scheme: dark) { :root { --fg: #e6e6e6; --muted: #a0a4a8; --bg: #16181c; --panel: #1e2126; --line: #33373d; --link: #8ab4f8; --code: #262a30; --unmet: #3a2e1c; } }
        * { box-sizing: border-box; }
        body { margin: 0; font: 15px/1.55 system-ui, -apple-system, "Segoe UI", sans-serif; color: var(--fg); background: var(--bg); display: flex; }
        #sidebar { position: sticky; top: 0; height: 100vh; overflow-y: auto; width: 280px; flex: none; padding: 16px; background: var(--panel); border-right: 1px solid var(--line); }
        #sidebar ul { list-style: none; margin: 12px 0 0; padding: 0; }
        #sidebar li { margin: 2px 0; overflow-wrap: anywhere; }
        .filter { display: flex; flex-wrap: wrap; gap: 6px; align-items: center; }
        .filter input[type=search] { flex: 1; min-width: 0; padding: 6px 8px; border: 1px solid var(--line); border-radius: 6px; background: var(--bg); color: var(--fg); font: inherit; }
        .filter label { font-size: 13px; color: var(--muted); }
        .help { display: inline-flex; width: 22px; height: 22px; align-items: center; justify-content: center; border-radius: 50%; border: 1px solid var(--line); cursor: help; color: var(--muted); }
        main { flex: 1; min-width: 0; padding: 24px 32px; max-width: 1100px; }
        section.page { border-bottom: 1px solid var(--line); padding-bottom: 24px; margin-bottom: 24px; }
        a { color: var(--link); }
        code { background: var(--code); padding: 1px 4px; border-radius: 4px; font-size: 90%; }
        pre { background: var(--code); padding: 12px; border-radius: 6px; overflow-x: auto; }
        pre.mermaid { background: transparent; }
        table { border-collapse: collapse; margin: 8px 0 16px; display: block; overflow-x: auto; }
        th, td { border: 1px solid var(--line); padding: 4px 8px; text-align: left; vertical-align: top; }
        tr.unmet td { background: var(--unmet); }
        blockquote { margin: 0; padding: 0 16px; border-left: 3px solid var(--line); color: var(--muted); }
        .hidden { display: none !important; }
        @media (max-width: 760px) { body { display: block; } #sidebar { position: static; width: auto; height: auto; } main { padding: 16px; } }

        """.Replace("\r\n", "\n");

    private static readonly string Script =
        """
        mermaid.initialize({ startOnLoad: true, securityLevel: "strict" });
        (function () {
          var input = document.getElementById("filter");
          var trustOnly = document.getElementById("trust-only");
          function words(value) {
            return (" " + (value || "") + " ");
          }
          function matches(decl, term) {
            if (term.charAt(0) === "@") {
              return words(decl.getAttribute("data-tags")).indexOf(" " + term.slice(1) + " ") >= 0;
            }
            if (term.indexOf("trust:") === 0) {
              var kinds = decl.getAttribute("data-trust");
              return !!kinds && (term.length === 6 || words(kinds).indexOf(" " + term.slice(6) + " ") >= 0);
            }
            if (term.indexOf("missing:") === 0) {
              var missing = decl.getAttribute("data-missing");
              return !!missing && (term.length === 8 || words(missing).indexOf(" " + term.slice(8) + " ") >= 0);
            }
            return (decl.getAttribute("data-name") || "").indexOf(term) >= 0
              || words(decl.getAttribute("data-reqs")).indexOf(" " + term + " ") >= 0;
          }
          function apply() {
            var terms = input.value.toLowerCase().split(/\s+/).filter(function (t) { return t.length > 0; });
            if (trustOnly.checked) terms.push("trust:");
            var active = terms.length > 0;
            document.body.classList.toggle("filtering", active);
            document.querySelectorAll("section.page").forEach(function (page) {
              var shown = 0;
              page.querySelectorAll(".decl").forEach(function (decl) {
                var hit = !active || terms.every(function (t) { return matches(decl, t); });
                decl.classList.toggle("hidden", !hit);
                if (hit) shown++;
              });
              Array.prototype.forEach.call(page.children, function (child) {
                if (!child.classList.contains("decl") && child.tagName !== "H1") child.classList.toggle("hidden", active);
              });
              page.classList.toggle("hidden", active && shown === 0);
            });
          }
          input.addEventListener("input", apply);
          trustOnly.addEventListener("change", apply);
        })();

        """.Replace("\r\n", "\n");
}
