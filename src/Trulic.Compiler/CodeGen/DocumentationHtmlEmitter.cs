using System.Text;
using Trulic.Compiler.Docs;
using Trulic.Compiler.Docs.ClaimScopePolicy;

namespace Trulic.Compiler.CodeGen;

public sealed record HtmlDocPage(string Id, string Title, string Markdown, string? Module)
{
    internal ReaderPage? Reader { get; init; }
}

public static class DocumentationHtmlEmitter
{
    internal const string FilterHelp =
        "Search by module, declaration, command, example input, result or requirement id. "
        + "@Tag matches declarations that carry the tag. "
        + "trust: matches declarations with trust entries; trust:sampled names one kind. "
        + "missing: matches functions with an unmet obligation; missing:Variant names one. "
        + "Several terms must all match.";

    /// <summary>A mark for <see cref="DocumentationMarkdownEmitter.Emit"/> that no author can write ahead of the build.</summary>
    public static string NewBadgeMark() => Guid.NewGuid().ToString("N");

    /// <param name="badgeMark">The mark the pages carry in each recorded result. Only a marked
    /// <c>_[result]_</c> becomes a badge; the same text in an author's prose stays emphasis.</param>
    public static string Emit(DocSystem docs, IReadOnlyList<HtmlDocPage> pages, string mermaidScript, string badgeMark = "", bool hasJson = false)
    {
        if (docs is null) throw new ArgumentNullException(nameof(docs));
        if (pages is null) throw new ArgumentNullException(nameof(pages));
        if (mermaidScript is null) throw new ArgumentNullException(nameof(mermaidScript));

        var modules = docs.Modules;
        var failed = docs.Build is { Outcome: DocBuildOutcome.Failed } buildStatus ? buildStatus : null;
        var noModel = failed is not null && modules.Count == 0;
        var tags = TagsByDeclaration(docs);
        var requirements = RequirementsByDeclaration(docs);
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
        Line(failed is not null ? "<title>Build failed — Documentation</title>" : "<title>Documentation</title>");
        Line("<style>");
        sb.Append(Styles);
        Line("</style>");
        Line("</head>");
        Line("<body>");
        Line("<nav id=\"sidebar\">");
        Line("<div class=\"brand\">" + Mark + "<span>Documentation</span></div>");
        if (failed is not null)
            Line("<div class=\"build-banner\" role=\"alert\"><strong>Build failed</strong> — does not authorize release</div>");
        if (docs.Revision is { } rev)
        {
            var shortSource = rev.SourceDigest.Length > 12 ? rev.SourceDigest.Substring(0, 12) : rev.SourceDigest;
            Line($"<div class=\"revision-meta\" data-source-digest=\"{MarkdownHtml.Attribute(rev.SourceDigest)}\" data-logic-digest=\"{MarkdownHtml.Attribute(rev.LogicDigest)}\">Revision <code>{MarkdownHtml.Text(shortSource)}</code></div>");
            if (rev.StaleEvidence)
                Line("<div class=\"build-banner\" role=\"alert\"><strong>Stale evidence</strong> — revision mismatch</div>");
        }
        Line("<div class=\"filter\">");
        Line("<input id=\"filter\" type=\"search\" placeholder=\"Find a rule or example\" aria-label=\"Filter declarations\" autocomplete=\"off\">");
        Line($"<span class=\"help\" tabindex=\"0\" title=\"{MarkdownHtml.Attribute(FilterHelp)}\">?</span>");
        Line("<label><input id=\"trust-only\" type=\"checkbox\"> has trust entries</label>");
        Line("</div>");
        Line("<span id=\"count\" role=\"status\"></span><ul id=\"matches\"></ul>");
        Line("<ul>");
        foreach (var page in pages)
            Line($"<li><a href=\"#{MarkdownHtml.Attribute(page.Id)}\">{Dot(docs, modules, page)}{MarkdownHtml.Text(page.Title)}</a></li>");
        if (failed is not null)
        {
            foreach (var unavailable in failed.UnavailableModules)
            {
                var statusLabel = unavailable.Kind == DocUnavailableKind.Blocked ? "blocked" : "invalid";
                Line($"<li><a href=\"#index\"><span class=\"status failed\" role=\"img\" aria-label=\"{statusLabel}\" title=\"{statusLabel}\"></span>{MarkdownHtml.Text(unavailable.Name)} ({statusLabel})</a></li>");
            }
        }
        if (!noModel)
        {
            foreach (var (id, title) in AggregateSections)
                Line($"<li><a href=\"#{id}\">{title}</a></li>");
        }
        Line("</ul>");
        Line("</nav>");
        Line("<main>");
        Line("<header id=\"reader\" hidden>");
        Line("<div id=\"views\" role=\"group\" aria-label=\"Reader view\">");
        foreach (var view in new[] { "Business", "Developer", "Assurance" })
            Line($"<button type=\"button\" value=\"{view.ToLowerInvariant()}\">{view}</button>");
        Line("</div>");
        if (failed is not null) Line("<strong>Build failed</strong>");
        if (docs.Revision is { StaleEvidence: true }) Line("<strong>Stale evidence</strong>");
        Line("<a id=\"failures\" hidden></a><a class=\"find\" href=\"#filter\">Find</a>");
        Line("</header>");
        if (failed is not null)
        {
            Line("<div class=\"build-alert\" role=\"alert\">");
            Line("<p><strong>Build failed</strong> — this documentation reflects a failed <code>trulic compile</code> attempt and does not authorize release.</p>");
            if (failed.Reasons.Count > 0)
            {
                Line("<ul>");
                foreach (var reason in failed.Reasons)
                    Line($"<li>{MarkdownHtml.Text(reason)}</li>");
                Line("</ul>");
            }
            Line("</div>");
        }
        if (docs.Revision is { StaleEvidence: true } staleRev)
        {
            Line("<div class=\"build-alert\" role=\"alert\">");
            Line($"<p><strong>Stale evidence</strong> — evidence revision <code>{MarkdownHtml.Text(staleRev.EvidenceRevision ?? "unknown")}</code> does not match domain revision <code>{MarkdownHtml.Text(staleRev.SourceDigest)}</code>. Stale results are withheld.</p>");
            Line("</div>");
        }

        foreach (var page in pages)
        {
            var module = page.Module is null ? null : modules.FirstOrDefault(m => m.Name == page.Module);
            var source = module is null ? null : DocumentationMarkdownEmitter.SourceUrl(module);
            var options = new MarkdownHtml.Options(
                url => url == source || (hasJson && url == "docs.json") ? url : LinkTarget(url),
                module is null ? null : raw => DeclarationAttributes(module, raw, tags, requirements, usedIds),
                page.Id,
                badgeMark.Length == 0 ? null : text => Badge(text, badgeMark), page.Reader);
            Line($"<section id=\"{MarkdownHtml.Attribute(page.Id)}\" class=\"{(module is null ? "page" : "page module")}\">");
            var rendered = MarkdownHtml.Render(page.Markdown, options);
            // A mark in a place the renderer reads no emphasis must not reach the page: it differs in each build.
            sb.Append(badgeMark.Length == 0 ? rendered : rendered.Replace(badgeMark, ""));
            Line("</section>");
        }

        if (!noModel)
        {
            WriteTrustReport(Line, docs);
            WriteUnresolvedComparisons(Line, modules);
            WriteExternJustifications(Line, modules);
            WriteObligationMap(Line, modules);
        }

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

    // The gate mark of logo.svg; the page's colour scheme sets its two fills.
    private const string Mark =
        "<svg class=\"mark\" viewBox=\"0 0 100 100\" aria-hidden=\"true\">"
        + "<path class=\"lintel\" d=\"M4 15h92L85 29H15zM19 41h62v10H19z\"/>"
        + "<path class=\"pillar\" d=\"M33 29h13v56H33zM54 29h13v56H54z\"/></svg>";

    private static readonly System.Text.RegularExpressions.Regex SampledLabel =
        new(@"^sampled\(\d+\)$", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// <summary>The badge class of a claim result or module badge as the Markdown page writes it, or null for other text.</summary>
    internal static string? BadgeClass(string label)
    {
        var badge = ClaimScopePolicyFunctions.BadgeClass(SampledLabel.IsMatch(label) ? "sampled" : label);
        return badge.Length == 0 ? null : badge;
    }

    private static string? Badge(string text, string mark)
    {
        if (!text.StartsWith(mark, StringComparison.Ordinal))
            return null;
        var label = text.Substring(mark.Length);
        return BadgeClass(label) is { } css
            ? $"<span class=\"badge {css}\">{MarkdownHtml.Text(label)}</span>"
            : $"<em>[{MarkdownHtml.Text(label)}]</em>";
    }

    private static string Dot(DocSystem docs, IReadOnlyList<DocModule> modules, HtmlDocPage page)
    {
        if (docs.Build is { Outcome: DocBuildOutcome.Failed } failed)
        {
            if (page.Id == "index")
                return "<span class=\"status failed\" role=\"img\" aria-label=\"build failed\" title=\"build failed\"></span>";
            if (page.Module is not null
                && failed.Diagnostics.Any(d => string.Equals(d.Module, page.Module, StringComparison.Ordinal)))
                return "<span class=\"status failed\" role=\"img\" aria-label=\"build failed\" title=\"build failed\"></span>";
        }
        if (page.Module is null || modules.FirstOrDefault(m => m.Name == page.Module)?.Badge is not { } badge)
            return "";
        var label = DocumentationMarkdownEmitter.BadgeText(badge);
        return BadgeClass(label) is { } css
            ? $"<span class=\"status {css}\" role=\"img\" aria-label=\"{MarkdownHtml.Attribute(label)}\" title=\"{MarkdownHtml.Attribute(label)}\"></span>"
            : "";
    }

    private static string TrustChip(TrustKind kind) =>
        $"<span class=\"chip {DocJson.NameOf(kind).ToLowerInvariant()}\">{kind.Label()}</span>";

    private static readonly (string Id, string Title)[] AggregateSections =
    [
        ("trust-report", "Trust report"),
        ("unresolved-comparisons", "Unresolved mutation comparisons"),
        ("extern-justifications", "Extern justifications"),
        ("obligation-map", "Obligation map"),
    ];

    private static string? DeclarationAttributes(
        DocModule module,
        string identity,
        Dictionary<(string Module, DeclarationSide Side, string Declaration), SortedSet<string>> tags,
        Dictionary<(string Module, DeclarationSide Side, string Declaration), SortedSet<string>> requirements,
        HashSet<string> usedIds)
    {
        var target = module.DeclarationLinks.Select(d => d.Target).SingleOrDefault(t => t.Anchor == identity);
        var name = target?.Name ?? DeclarationName(identity);
        if (name is null) return null;
        var side = target is null ? SideOf(identity)
            : target.Kind == "function" ? DeclarationSide.Function : DeclarationSide.Type;
        var key = (Module: module.Name, Side: side, Declaration: name);
        var heading = HeadingId(module, key.Side, name);
        var id = heading;
        for (var n = 2; !usedIds.Add(id); n++)
            id = heading + "-" + n.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var kinds = module.Trust.Where(e => e.Declaration == name && SideOf(module, e) == key.Side)
            .Select(e => DocJson.NameOf(e.Kind).ToLowerInvariant()).Distinct();
        IEnumerable<string> missing = key.Side == DeclarationSide.Function
            && module.Functions.FirstOrDefault(f => f.Name == name)?.Obligations is { IsMet: false } o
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

    private const string UnmetObligation = "obligations";

    private static readonly string[] DeclarationKeywords =
        ["private ", "public ", "extern ", "pure ", "contextual ", "type ", "trait ", "union ", "enum ", "error ", "shape ", "entity "];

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

    private static Dictionary<(string Module, DeclarationSide Side, string Declaration), SortedSet<string>> TagsByDeclaration(DocSystem docs)
    {
        var map = new Dictionary<(string, DeclarationSide, string), SortedSet<string>>();
        foreach (var tag in docs.TagGovernance)
        {
            foreach (var site in tag.AppliedTo)
            {
                var side = site.Target is DocTagTarget.Param or DocTagTarget.Return or DocTagTarget.Assertion
                    ? DeclarationSide.Function
                    : DeclarationSide.Type;
                Set(map, (site.Module, side, site.Owner)).Add(tag.Name.ToLowerInvariant());
            }
        }
        return map;
    }

    private enum DeclarationSide { Function, Type }

    private static readonly string[] FunctionKeywords =
        [.. ((DocFunctionKind[])Enum.GetValues(typeof(DocFunctionKind))).Select(kind => DocJson.NameOf(kind) + " ")];

    private static DeclarationSide SideOf(string rawHeading)
    {
        var text = rawHeading.Trim().Trim('`');
        foreach (var visibility in new[] { "private ", "public " })
            if (text.StartsWith(visibility, StringComparison.Ordinal))
                text = text.Substring(visibility.Length);
        return FunctionKeywords.Any(keyword => text.StartsWith(keyword, StringComparison.Ordinal))
            ? DeclarationSide.Function
            : DeclarationSide.Type;
    }

    private static DeclarationSide SideOf(DocModule module, TrustEntry entry) =>
        (entry.IsTypeCheck(module.Name)
            || entry.Kind is TrustKind.Refused or TrustKind.Sampled
            && !module.Functions.Any(f => f.Name == entry.Declaration && f.ForallClaims.Any(c => c.Name == entry.Subject)))
            ? DeclarationSide.Type
            : DeclarationSide.Function;

    private static Dictionary<(string Module, DeclarationSide Side, string Declaration), SortedSet<string>> RequirementsByDeclaration(DocSystem docs)
    {
        var map = new Dictionary<(string, DeclarationSide, string), SortedSet<string>>();
        foreach (var requirement in docs.Requirements)
        {
            foreach (var anchor in requirement.FulfilledBy)
            {
                var side = anchor.Function is null ? DeclarationSide.Type : DeclarationSide.Function;
                Set(map, (anchor.Module, side, anchor.Function ?? anchor.Shape ?? anchor.TypeAlias!)).Add(requirement.Id.ToLowerInvariant());
            }
        }
        return map;
    }

    private static SortedSet<string> Set<TKey>(Dictionary<TKey, SortedSet<string>> map, TKey key) where TKey : notnull
    {
        if (!map.TryGetValue(key, out var set))
        {
            set = new SortedSet<string>(StringComparer.Ordinal);
            map[key] = set;
        }
        return set;
    }

    private static string HeadingId(DocModule module, DeclarationSide side, string name) =>
        "d-" + module.Name + "." + name + (side == DeclarationSide.Function && HasType(module, name) ? "-function" : "");

    private static bool HasType(DocModule module, string name) =>
        module.Types.Any(d => d.Name == name)
        || module.Traits.Any(d => d.Name == name)
        || module.Unions.Any(d => d.Name == name)
        || module.Enums.Any(d => d.Name == name)
        || module.Errors.Any(d => d.Name == name)
        || module.Shapes.Any(d => d.Name == name)
        || module.Entities.Any(d => d.Name == name);

    private static string DeclarationLink(DocModule module, DeclarationSide side, string declaration) =>
        $"<a href=\"#{MarkdownHtml.Attribute(HeadingId(module, side, declaration))}\"><code>{MarkdownHtml.Text(declaration)}</code></a>";

    private static void WriteTrustReport(Action<string> line, DocSystem docs)
    {
        line("<section id=\"trust-report\" class=\"page\">");
        line("<h1>Trust report</h1>");
        line("<p>What the system's claims rest on, module by module: the externs reached, the claims refused or only sampled, the rows that observe a canonical capability default, and the unresolved mutation comparisons.</p>");
        var rows = docs.Modules.SelectMany(m => m.Trust.Select(e => (Module: m, Entry: e))).ToList();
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
                line($"<tr><td>{MarkdownHtml.Text(module.Name)}</td><td>{TrustChip(entry.Kind)}</td><td>{DeclarationLink(module, SideOf(module, entry), entry.Declaration)}</td>"
                    + $"<td><code>{MarkdownHtml.Text(entry.Subject)}</code></td><td>{Reason(entry.Reason)}</td></tr>");
            line("</tbody>");
            line("</table>");
        }
        line("</section>");
    }

    private static void WriteUnresolvedComparisons(Action<string> line, IReadOnlyList<DocModule> modules)
    {
        line("<section id=\"unresolved-comparisons\" class=\"page\">");
        line("<h1>Unresolved mutation comparisons</h1>");
        line("<p>Each comparison leaves a survivor. The report shows how many inputs the sampler could check.</p>");
        var rows = modules.SelectMany(m => m.Trust.Where(e => e.Kind == TrustKind.UnresolvedComparison).Select(e => (Module: m, Entry: e))).ToList();
        if (rows.Count == 0)
        {
            line("<p>No unresolved comparisons.</p>");
        }
        else
        {
            line("<table>");
            line("<thead>");
            line("<tr><th>Module</th><th>Declaration</th><th>Edit</th><th>Reason</th></tr>");
            line("</thead>");
            line("<tbody>");
            foreach (var (module, entry) in rows)
                line($"<tr><td>{MarkdownHtml.Text(module.Name)}</td><td>{DeclarationLink(module, SideOf(module, entry), entry.Declaration)}</td>"
                    + $"<td><code>{MarkdownHtml.Text(entry.Subject)}</code></td><td>{Reason(entry.Reason)}</td></tr>");
            line("</tbody>");
            line("</table>");
        }
        line("</section>");
    }

    private static void WriteExternJustifications(Action<string> line, IReadOnlyList<DocModule> modules)
    {
        line("<section id=\"extern-justifications\" class=\"page\">");
        line("<h1>Extern justifications</h1>");
        line("<p>Every <code>extern</code>, where trust enters the system, and the <code>because</code> that states what the domain relies on in its host implementation.</p>");
        var externs = modules.SelectMany(m => m.Functions
            .Where(f => f.Kind == DocFunctionKind.Extern).Select(f => (Module: m, Function: f))).ToList();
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
                line($"<tr><td>{MarkdownHtml.Text(module.Name)}</td><td>{DeclarationLink(module, DeclarationSide.Function, function.Name)}</td>"
                    + $"<td>{DocJson.NameOf(function.Visibility)}</td><td>{Reason(function.Because)}</td></tr>");
            line("</tbody>");
            line("</table>");
        }
        line("</section>");
    }

    private static void WriteObligationMap(Action<string> line, IReadOnlyList<DocModule> modules)
    {
        line("<section id=\"obligation-map\" class=\"page\">");
        line("<h1>Obligation map</h1>");
        line("<p>Missing happy-path rows of a function's own, and the rejection kinds it can produce against those a row demonstrates.</p>");
        var rows = modules.SelectMany(m => m.Functions
            .Where(f => f.Obligations is { Summary.Length: > 0 })
            .Select(f => (Module: m, Function: f.Name, Obligations: f.Obligations!))).ToList();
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
            foreach (var (module, function, o) in rows)
                line($"<tr{(o.IsMet ? "" : " class=\"unmet\"")}><td>{MarkdownHtml.Text(module.Name)}</td><td>{DeclarationLink(module, DeclarationSide.Function, function)}</td>"
                    + $"<td>{MarkdownHtml.Text(o.Summary)}</td></tr>");
            line("</tbody>");
            line("</table>");
        }
        line("</section>");
    }

    private static string Reason(string? reason) =>
        reason is null || string.IsNullOrWhiteSpace(reason) ? "<em>none stated</em>" : MarkdownHtml.Text(reason.Replace("\r", "").Replace("\n", " "));

    private static readonly string Styles =
        """
        :root {
          color-scheme: dark light;
          --bg: #100d1b; --panel: #1b1627; --wash: #221630; --line: #2a2539; --fg: #f4f2f8; --muted: #a5a2b1; --link: #d3b5fe; --code: #2a2539;
          --lintel: #c08ffe; --pillar: #4dc58d; --on-solid: #100d1b;
          --ok: #8adab0; --ok-bg: #002716; --ok-line: #015636;
          --info: #91cdfb; --info-bg: #002238; --info-line: #024c75;
          --trust: #e3c17c; --trust-bg: #2a1d00; --trust-line: #5c4300; --trust-mid: #d2a339;
          --risk: #ffb185; --risk-bg: #371300; --risk-line: #733200;
          --bad: #feabb5; --bad-bg: #420012; --bad-mid: #fe7b90;
          --cap: #8cd4d8; --cap-bg: #002527; --cap-line: #005256;
        }
        @media (prefers-color-scheme: light) {
          :root {
            --bg: #ffffff; --panel: #fafafd; --wash: #f8f5fe; --line: #e6e5ee; --fg: #1b1627; --muted: #5c586a; --link: #7223b5; --code: #f4f2f8;
            --lintel: #7223b5; --pillar: #07a76e; --on-solid: #ffffff;
            --ok: #006e47; --ok-bg: #eefaf3; --ok-line: #b9eace;
            --info: #026295; --info-bg: #f0f8ff; --info-line: #bde2fe;
            --trust: #765601; --trust-bg: #fcf6eb; --trust-line: #f0daaf; --trust-mid: #b58700;
            --risk: #924200; --risk-bg: #fef5f0; --risk-line: #fed2b9;
            --bad: #ac003f; --bad-bg: #fff4f5; --bad-mid: #f3436c;
            --cap: #01696e; --cap-bg: #eef9fa; --cap-line: #bae6e8;
          }
        }
        * { box-sizing: border-box; }
        body { margin: 0; font: 15px/1.55 system-ui, -apple-system, "Segoe UI", sans-serif; color: var(--fg); background: var(--bg); display: flex; }
        :focus-visible { outline: 2px solid var(--link); outline-offset: 2px; }
        #sidebar { position: sticky; top: 0; height: 100vh; overflow-y: auto; width: 280px; flex: none; padding: 16px; background: var(--panel); border-right: 1px solid var(--line); }
        .brand { display: flex; align-items: center; gap: 8px; margin-bottom: 14px; font-weight: 700; letter-spacing: -0.02em; }
        .mark { width: 26px; height: 26px; flex: none; }
        .mark .lintel { fill: var(--lintel); }
        .mark .pillar { fill: var(--pillar); }
        #sidebar ul { list-style: none; margin: 12px 0 0; padding: 0; }
        #sidebar li { margin: 1px 0; overflow-wrap: anywhere; }
        #sidebar li a { display: flex; align-items: baseline; gap: 8px; padding: 3px 8px; border-radius: 6px; color: var(--muted); text-decoration: none; font-size: 14px; }
        #sidebar li a:hover { background: var(--wash); color: var(--link); }
        .filter { display: flex; flex-wrap: wrap; gap: 6px; align-items: center; }
        .filter input[type=search] { flex: 1; min-width: 0; padding: 6px 8px; border: 1px solid var(--line); border-radius: 6px; background: var(--bg); color: var(--fg); font: inherit; }
        .filter input[type=checkbox] { accent-color: var(--link); }
        .filter label { font-size: 13px; color: var(--muted); }
        .help { display: inline-flex; width: 22px; height: 22px; align-items: center; justify-content: center; border-radius: 50%; border: 1px solid var(--line); cursor: help; color: var(--muted); }
        main { flex: 1; min-width: 0; padding: 24px 32px; max-width: 1100px; }
        section.page { border-bottom: 1px solid var(--line); padding-bottom: 24px; margin-bottom: 24px; }
        h1 { font-size: 28px; line-height: 1.2; letter-spacing: -0.02em; margin: 8px 0 16px; }
        h2 { font-size: 18px; margin: 28px 0 10px; padding-bottom: 4px; border-bottom: 1px solid var(--line); }
        h3 { font-size: 16px; margin: 12px 0 8px; overflow-wrap: anywhere; }
        a { color: var(--link); text-underline-offset: 2px; }
        code { background: var(--code); padding: 1px 4px; border-radius: 4px; font-size: 90%; }
        pre { background: var(--code); padding: 12px; border-radius: 6px; overflow-x: auto; }
        pre.mermaid { background: transparent; }
        table { border-collapse: collapse; margin: 8px 0 16px; display: block; overflow-x: auto; }
        th, td { border: 1px solid var(--line); padding: 4px 8px; text-align: left; vertical-align: top; }
        th { background: var(--panel); font-size: 13px; }
        tr.unmet td { background: var(--bad-bg); }
        tr.unmet td:first-child { box-shadow: inset 3px 0 0 var(--bad-mid); }
        blockquote { margin: 0 0 16px; padding: 2px 16px; background: var(--wash); border-left: 3px solid var(--link); border-radius: 0 6px 6px 0; }
        .decl { border: 1px solid var(--line); border-radius: 10px; padding: 2px 16px 4px; margin: 12px 0; }
        .decl[data-trust] { border-left: 3px solid var(--trust-mid); }
        .decl[data-missing] { border-left: 3px solid var(--bad-mid); }
        .badge { display: inline-block; padding: 0 8px; border: 1px solid var(--line); border-radius: 999px; background: var(--panel); color: var(--muted); font-size: 12px; font-weight: 600; line-height: 20px; white-space: nowrap; }
        .badge::before { display: inline-block; min-width: 10px; margin-right: 5px; text-align: center; font-weight: 700; }
        .badge.proven { background: var(--ok); border-color: var(--ok); color: var(--on-solid); }
        .badge.verified { background: var(--ok-bg); border-color: var(--ok-line); color: var(--ok); }
        .badge.sampled { background: var(--info-bg); border-color: var(--info-line); color: var(--info); }
        .badge.refused { background: var(--trust-bg); border-color: var(--trust-line); color: var(--trust); }
        .badge.unverified { background: var(--risk-bg); border-color: var(--risk-line); color: var(--risk); }
        .badge.failed { background: var(--bad); border-color: var(--bad); color: var(--on-solid); }
        .badge.not-run { background: transparent; border-style: dashed; }
        .badge.skipped { background: transparent; border-color: transparent; }
        .status { flex: none; width: 12px; text-align: center; font-size: 12px; font-weight: 700; color: var(--muted); }
        .status.verified { color: var(--ok); }
        .status.refused { color: var(--trust); }
        .status.unverified { color: var(--risk); }
        .status.failed { color: var(--bad); }
        :is(.badge, .status).proven::before { content: "\2200"; content: "\2200" / ""; }
        :is(.badge, .status).verified::before { content: "\2713"; content: "\2713" / ""; }
        :is(.badge, .status).sampled::before { content: "\2248"; content: "\2248" / ""; }
        :is(.badge, .status).refused::before { content: "\2298"; content: "\2298" / ""; }
        :is(.badge, .status).unverified::before { content: "?"; content: "?" / ""; }
        :is(.badge, .status).failed::before { content: "\2715"; content: "\2715" / ""; }
        :is(.badge, .status).not-run::before { content: "\25CB"; content: "\25CB" / ""; }
        :is(.badge, .status).no-result::before { content: "\2026"; content: "\2026" / ""; }
        :is(.badge, .status).no-claims::before { content: "\2013"; content: "\2013" / ""; }
        :is(.badge, .status).skipped::before { content: "\00BB"; content: "\00BB" / ""; }
        .chip { display: inline-block; padding: 0 8px; border: 1px solid var(--trust-line); border-radius: 999px; background: var(--trust-bg); color: var(--trust); font-size: 12px; font-weight: 600; line-height: 20px; white-space: nowrap; }
        .chip.sampled { background: var(--info-bg); border-color: var(--info-line); color: var(--info); }
        .chip.contextualdefault { background: var(--cap-bg); border-color: var(--cap-line); color: var(--cap); }
        .build-banner { margin: 0 0 12px; padding: 8px 10px; border-radius: 6px; border: 1px solid var(--bad-mid); background: var(--bad-bg); color: var(--bad); font-size: 13px; }
        .build-alert { margin: 0 0 20px; padding: 12px 16px; border-radius: 8px; border: 1px solid var(--bad-mid); border-left: 4px solid var(--bad); background: var(--bad-bg); color: var(--bad); }
        .build-alert p { margin: 0; }
        .build-alert ul { margin: 8px 0 0; padding-left: 20px; }
        .hidden { display: none !important; }
        [hidden], .rule-name { display: none; }
        main { overflow-wrap: anywhere; }
        main [id], main .case { scroll-margin-top: 8rem; }
        #reader { position: sticky; top: 0; z-index: 3; background: var(--bg); padding: 10px 0; border-bottom: 1px solid var(--line); margin-bottom: 18px; }
        #reader:not([hidden]), #views { display: flex; align-items: center; flex-wrap: wrap; gap: 6px; }
        #views { padding: 3px; border-radius: 9px; background: var(--code); gap: 0; }
        #views button { font: 600 14px/1.5 system-ui; padding: 7px 12px; color: var(--muted); background: transparent; border: 0; border-radius: 7px; cursor: pointer; }
        #views button[aria-pressed=true] { color: var(--on-solid); background: var(--link); }
        #reader strong, #failures { color: var(--bad); padding: 0 6px; font-size: 14px; }
        #reader .find { margin-left: auto; font-size: 14px; }
        #sidebar #matches a { display: block; padding: 8px; color: var(--link); }
        #matches small { display: block; font-size: 13px; color: var(--muted); }
        #matches li { border-bottom: 1px solid var(--line); }
        #count { color: var(--muted); font-size: 13px; }
        .rule-name { font-size: 1.2rem; font-weight: 650; margin: 4px 0 12px; }
        [data-view=business] .rule-name { display: block; }
        .rule-name small { display: block; font-size: 13px; font-weight: 500; color: var(--muted); }
        .summary { color: var(--muted); font-size: 14px; }
        .decl th { overflow-wrap: normal; }
        .decl td a { text-decoration-thickness: 1px; }
        .decl li:has(> .badge) > strong { color: var(--muted); font-weight: 500; }
        [data-view=business] h3:has(+ .rule-name), [data-view=business] :is(.contract, .integration, .matrix),
        [data-view=business] .assurance, [data-view=developer] .assurance { display: none; }
        .author { padding: 8px 12px; border-left: 2px solid var(--line); color: var(--muted); font-size: 14px; margin: 12px 0; }
        aside.author strong { display: block; font-size: 12px; }
        .assurance { padding: 1px 14px; background: var(--panel); border-left: 3px solid var(--link); margin-bottom: 14px; }
        .gap { color: var(--risk); }
        .route { border-top: 1px solid var(--line); margin: 12px 0; }
        .route h4 { margin: 12px 0 6px; font-size: 17px; }
        .route p { margin: 6px 0 12px; }
        .decl ul { padding-inline-start: 20px; }
        .decl li.case { list-style-type: none; margin: 6px 0; padding: 8px 10px; border-left: 3px solid var(--line); background: var(--panel); border-radius: 4px; }
        .case > a:first-child { font-size: 13px; margin-right: 8px; }
        .decl li.case:has(> .failed) { border-color: var(--bad); background: var(--bad-bg); }
        a.row-failed { color: var(--bad); font-weight: bold; }
        .decl:target, .decl:has(> p > :target), h4:target, .case:has(> :target) { outline: 2px solid var(--link); outline-offset: 2px; }
        @media (max-width: 760px) {
          body { display: block; }
          #sidebar { position: static; width: auto; height: auto; }
          #sidebar ul { max-height: 28vh; overflow-y: auto; }
          main { padding: 0 12px; }
          #views button { padding: 7px 8px; font-size: 13px; }
          .decl { padding-inline: 10px; }
          .decl li ul { padding: 0; }
          .decl table { font-size: 14px; }
          .decl td, .decl th { padding: 6px; }
        }

        """.Replace("\r\n", "\n");

    private static readonly string Script =
        """
        mermaid.initialize({
          startOnLoad: true,
          securityLevel: "strict",
          theme: "base",
          themeVariables: !window.matchMedia("(prefers-color-scheme: light)").matches
            ? { darkMode: true, background: "#100d1b", primaryColor: "#221630", primaryBorderColor: "#ab63f9", primaryTextColor: "#f4f2f8", lineColor: "#a5a2b1", edgeLabelBackground: "#100d1b" }
            : { background: "#ffffff", primaryColor: "#f8f5fe", primaryBorderColor: "#9040dc", primaryTextColor: "#1b1627", lineColor: "#7b7889", edgeLabelBackground: "#ffffff" }
        });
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
          var reader = document.getElementById("reader");
          var buttons = reader.querySelectorAll("button");
          var results = document.getElementById("matches");
          var count = document.getElementById("count");
          var directory = document.querySelectorAll(".decl");
          var choices = [];
          var failed = [];
          history.scrollRestoration = "manual";
          var view = history.state && history.state.view;
          function target() {
            try { return document.getElementById(decodeURIComponent(location.hash.slice(1))); }
            catch (_) { return null; }
          }
          function remember() {
            history.replaceState({view: view}, "");
          }
          function show(next) {
            view = next === "developer" || next === "assurance" ? next : "business";
            document.body.dataset.view = view;
            buttons.forEach(function (b) { b.setAttribute("aria-pressed", b.value === view); });
            remember();
          }
          function follow(item, focus) {
            item = item || target();
            if (!item) return;
            if (item.closest(".hidden")) {
              input.value = "";
              trustOnly.checked = false;
              apply();
            }
            var destination = item.closest(".case") || item;
            if (focus && destination.closest("main")) {
              destination.tabIndex = -1;
              destination.focus({preventScroll: true});
            }
            destination.scrollIntoView({block: "start"});
          }
          buttons.forEach(function (b) {
            b.addEventListener("click", function () {
              var item = target();
              var rect = item && item.getBoundingClientRect();
              if (!rect || rect.bottom < reader.offsetHeight || rect.top >= innerHeight) {
                var main = reader.parentElement.getBoundingClientRect();
                var readingLine = Math.max(reader.offsetHeight, parseFloat(getComputedStyle(reader).scrollMarginTop));
                var here = document.elementFromPoint(main.left + main.width / 2, readingLine + 8);
                var local = here && here.closest(".case, .route, .decl li:has(> a[id]), .decl tr:has([data-command]), .decl");
                if (local) item = local.id ? local : local.querySelector("[id]");
              }
              show(b.value);
              if (item && item.id !== "filter") follow(item);
            });
          });
          function add(decl, item, name, detail) {
            choices.push({decl: decl, item: item, name: name, detail: detail, key: (name + " " + detail).toLowerCase()});
          }
          directory.forEach(function (decl) {
            var qualified = decl.id.slice(2);
            add(decl, decl, qualified, "");
            decl.querySelectorAll("[data-command]").forEach(function (command) {
              add(decl, command, qualified + "." + command.dataset.command, "Command");
            });
            decl.querySelectorAll("a[data-result]").forEach(function (anchor) {
              var row = anchor.parentElement;
              var parts = anchor.id.split("/");
              var position = parts[parts.length - 3] + "." + parts[parts.length - 1];
              var detail = "Example " + position + " · " + anchor.dataset.result + " · " + anchor.dataset.input;
              add(decl, anchor, qualified, detail);
              if (anchor.dataset.result === "failed") failed.push(anchor);
              anchor.href = "#" + anchor.id;
              anchor.textContent = position;
              anchor.setAttribute("aria-label", qualified + " · " + detail);
              row.classList.add("case");
            });
          });
          document.querySelectorAll('.decl a[href*="/row/"]:not([id])').forEach(function (link) {
            var anchor = document.getElementById(link.getAttribute("href").slice(1));
            if (!anchor || link.closest(".route")) return;
            var status = anchor.dataset.result;
            if (!status || status === "verified") return;
            if (link.closest(".matrix")) link.append(" · " + status);
            if (status === "failed") link.classList.add("row-failed");
          });
          if (failed.length) {
            var shortcut = document.getElementById("failures");
            shortcut.hidden = false;
            shortcut.textContent = failed.length + (failed.length === 1 ? " failed example" : " failed examples") + " ↓";
            function nextFailure() {
              shortcut.href = "#" + failed[(failed.indexOf(target()) + 1) % failed.length].id;
            }
            nextFailure();
            window.addEventListener("hashchange", nextFailure);
          }
          function apply() {
            var terms = input.value.toLowerCase().split(/\s+/).filter(Boolean);
            if (trustOnly.checked) terms.push("trust:");
            var active = terms.length > 0;
            results.replaceChildren();
            var hits = new Set();
            var total = 0;
            if (active) choices.forEach(function (choice) {
              if (!terms.every(function (t) {
                return matches(choice.decl, t) || (!/^(@|trust:|missing:)/.test(t) && choice.key.includes(t));
              })) return;
              hits.add(choice.decl);
              var li = document.createElement("li");
              var link = document.createElement("a");
              link.href = "#" + choice.item.id;
              link.textContent = choice.name;
              if (choice.detail) {
                var detail = document.createElement("small");
                detail.textContent = choice.detail;
                link.append(detail);
              }
              li.append(link);
              results.append(li);
              total++;
            });
            count.textContent = active ? total + (total === 1 ? " result" : " results") : "";
            document.querySelectorAll("section.page").forEach(function (page) {
              var shown = 0;
              page.querySelectorAll(".decl").forEach(function (decl) {
                var hit = !active || hits.has(decl);
                decl.classList.toggle("hidden", !hit);
                if (hit) shown++;
              });
              Array.prototype.forEach.call(page.children, function (child) {
                if (!child.classList.contains("decl") && child.tagName !== "H1") child.classList.toggle("hidden", active);
              });
              page.classList.toggle("hidden", active && shown === 0);
            });
          }
          results.addEventListener("click", function (event) {
            var link = event.target.closest("a");
            if (!link || event.ctrlKey || event.metaKey || event.shiftKey) return;
            event.preventDefault();
            var hash = link.hash;
            input.value = "";
            trustOnly.checked = false;
            apply();
            if (location.hash === hash) follow(null, true);
            else location.hash = hash;
          });
          input.addEventListener("input", apply);
          input.addEventListener("keydown", function (event) {
            if (event.key === "Enter" && results.firstChild) results.firstChild.firstChild.click();
          });
          trustOnly.addEventListener("change", apply);
          window.addEventListener("hashchange", function () { remember(); follow(null, true); });
          window.addEventListener("pageshow", function () { follow(); });
          reader.hidden = false;
          show(view);
          apply();
          follow();
        })();

        """.Replace("\r\n", "\n");
}
