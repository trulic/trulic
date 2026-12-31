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
        "Search by module, declaration, command, example input, result or requirement id, "
        + "or by the words of a description, rationale, reason, rule, check, arrow or verification title. "
        + "@Tag matches declarations that carry the tag. "
        + "trust: matches declarations with trust entries; trust:sampled names one kind. "
        + "cap: matches declarations that require host inputs; cap:Moment names one. "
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
        var modulesByName = new Dictionary<string, DocModule>(modules.Count, StringComparer.Ordinal);
        foreach (var m in modules)
            if (!modulesByName.ContainsKey(m.Name))
                modulesByName[m.Name] = m;
        var failed = docs.Build is { Outcome: DocBuildOutcome.Failed } buildStatus ? buildStatus : null;
        var failedModules = failed is null ? null : new HashSet<string>(failed.Diagnostics.Select(d => d.Module).OfType<string>(), StringComparer.Ordinal);
        var noModel = failed is not null && modules.Count == 0;
        var tags = TagsByDeclaration(docs);
        var requirements = RequirementsByDeclaration(docs);
        var usedIds = new HashSet<string>(StringComparer.Ordinal);
        var pageIds = new Dictionary<string, string>(pages.Count, StringComparer.Ordinal);
        var presentPageIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var p in pages)
        {
            presentPageIds.Add(p.Id);
            if (p.Module is not null)
                pageIds[p.Module + ".md"] = p.Id;
        }

        var decisionUrls = DocumentationMarkdownEmitter.DecisionUrls(docs);
        var views = new[]
        {
            DocumentationMarkdownEmitter.Glossary, DocumentationMarkdownEmitter.Requirements,
            DocumentationMarkdownEmitter.Flows, DocumentationMarkdownEmitter.Governance, DocumentationMarkdownEmitter.DecisionLog,
        }.ToDictionary(name => DocumentationMarkdownEmitter.ViewFile(docs, name), name => name.ToLowerInvariant(), StringComparer.Ordinal);

        string? LinkTarget(string url)
        {
            if (decisionUrls.Contains(url)) return url;
            var hash = url.IndexOf('#');
            var path = hash < 0 ? url : url.Substring(0, hash);
            if (views.TryGetValue(path, out var viewId))
                return presentPageIds.Contains(viewId) ? "#" + viewId +
                    (hash >= 0 && viewId == "decisions" ? url.Substring(hash + 1) : "") : null;
            return path switch
            {
                "README.md" => "#index",
                "EVENT-FLOW.md" => presentPageIds.Contains("event-flow") ? "#event-flow" : null,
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
        var histories = pages.Any(page => page.Reader?.HasHistories == true);
        if (histories) sb.Append(ReaderPage.HistoryStyles);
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
            Line($"<li><a href=\"#{MarkdownHtml.Attribute(page.Id)}\">{Dot(failed, failedModules, modulesByName, page)}{MarkdownHtml.Text(page.Title)}</a></li>");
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
        Line("<a class=\"home\" href=\"#index\">Rules</a>");
        Line("<select id=\"review\" aria-label=\"Filter by evidence\">");
        Line("<option value=\"\">All</option><option value=\"failed\">Failed checks</option>");
        Line("<option value=\"gap\">Coverage gaps</option><option value=\"unproven\">Unproven claims</option>");
        Line("<option value=\"change\">Missed changes</option><option value=\"trust\">Trust entries</option></select>");
        Line("<button type=\"button\" id=\"expand\">Expand all evidence</button>");
        if (failed is not null) Line("<strong>Build failed</strong>");
        if (docs.Revision is { StaleEvidence: true }) Line("<strong>Stale evidence</strong>");
        Line("<a id=\"failures\" hidden></a><a class=\"find\" href=\"#filter\">Find</a>");
        Line("</header>");
        Line("<p id=\"review-empty\" role=\"status\" hidden>No declarations match these filters.</p>");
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
            var module = page.Module is not null && modulesByName.TryGetValue(page.Module, out var foundMod) ? foundMod : null;
            var moduleIndex = module is null ? null : ModuleAttrIndex.Build(module);
            var source = module is null ? null : DocumentationMarkdownEmitter.SourceUrl(module);
            var options = new MarkdownHtml.Options(
                url => url == source || (hasJson && url == "docs.json") ? url : LinkTarget(url),
                moduleIndex is null ? null : raw => DeclarationAttributes(moduleIndex, raw, tags, requirements, usedIds),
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
        if (histories) sb.Append(ReaderPage.HistoryScript);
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

    private static string Dot(DocBuildStatus? failed, HashSet<string>? failedModules, Dictionary<string, DocModule> modulesByName, HtmlDocPage page)
    {
        if (failed is not null)
        {
            if (page.Id == "index")
                return "<span class=\"status failed\" role=\"img\" aria-label=\"build failed\" title=\"build failed\"></span>";
            if (page.Module is not null && failedModules!.Contains(page.Module))
                return "<span class=\"status failed\" role=\"img\" aria-label=\"build failed\" title=\"build failed\"></span>";
        }
        if (page.Module is null || !modulesByName.TryGetValue(page.Module, out var mod) || mod.Badge is not { } badge)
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

    private sealed class ModuleAttrIndex
    {
        public DocModule Module { get; }
        public Dictionary<string, DocDeclarationTarget?> ByAnchor { get; }
        public Dictionary<(string Declaration, DeclarationSide Side), List<string>> TrustKinds { get; }
        public Dictionary<string, DocFunction> Functions { get; }
        public HashSet<string> TypeNames { get; }

        private ModuleAttrIndex(
            DocModule module,
            Dictionary<string, DocDeclarationTarget?> byAnchor,
            Dictionary<(string Declaration, DeclarationSide Side), List<string>> trustKinds,
            Dictionary<string, DocFunction> functions,
            HashSet<string> typeNames)
        {
            Module = module;
            ByAnchor = byAnchor;
            TrustKinds = trustKinds;
            Functions = functions;
            TypeNames = typeNames;
        }

        public static ModuleAttrIndex Build(DocModule module)
        {
            var byAnchor = new Dictionary<string, DocDeclarationTarget?>(module.DeclarationLinks.Count, StringComparer.Ordinal);
            foreach (var link in module.DeclarationLinks)
            {
                var anchor = link.Target.Anchor;
                if (byAnchor.ContainsKey(anchor))
                    byAnchor[anchor] = null; // match SingleOrDefault ambiguity semantics
                else
                    byAnchor[anchor] = link.Target;
            }
            var functions = new Dictionary<string, DocFunction>(module.Functions.Count, StringComparer.Ordinal);
            foreach (var f in module.Functions)
                if (!functions.ContainsKey(f.Name))
                    functions[f.Name] = f;
            var trustKinds = new Dictionary<(string, DeclarationSide), List<string>>();
            foreach (var entry in module.Trust)
            {
                var side = SideOf(module, entry);
                var k = (entry.Declaration, side);
                if (!trustKinds.TryGetValue(k, out var list))
                    trustKinds[k] = list = [];
                var kindName = DocJson.NameOf(entry.Kind).ToLowerInvariant();
                if (!list.Contains(kindName))
                    list.Add(kindName);
            }
            var typeNames = new HashSet<string>(StringComparer.Ordinal);
            foreach (var d in module.Types) typeNames.Add(d.Name);
            foreach (var d in module.Traits) typeNames.Add(d.Name);
            foreach (var d in module.Unions) typeNames.Add(d.Name);
            foreach (var d in module.Enums) typeNames.Add(d.Name);
            foreach (var d in module.Errors) typeNames.Add(d.Name);
            foreach (var d in module.Shapes) typeNames.Add(d.Name);
            foreach (var d in module.Entities) typeNames.Add(d.Name);
            return new ModuleAttrIndex(module, byAnchor, trustKinds, functions, typeNames);
        }
    }

    private static string? DeclarationAttributes(
        ModuleAttrIndex index,
        string identity,
        Dictionary<(string Module, DeclarationSide Side, string Declaration), SortedSet<string>> tags,
        Dictionary<(string Module, DeclarationSide Side, string Declaration), SortedSet<string>> requirements,
        HashSet<string> usedIds)
    {
        var module = index.Module;
        index.ByAnchor.TryGetValue(identity, out var target);
        var name = target?.Name ?? DeclarationName(identity);
        if (name is null) return null;
        var side = target is null ? SideOf(identity)
            : target.Kind == "function" ? DeclarationSide.Function : DeclarationSide.Type;
        var key = (Module: module.Name, Side: side, Declaration: name);
        var heading = "d-" + module.Name + "." + name + (key.Side == DeclarationSide.Function && index.TypeNames.Contains(name) ? "-function" : "");
        var id = heading;
        for (var n = 2; !usedIds.Add(id); n++)
            id = heading + "-" + n.ToString(System.Globalization.CultureInfo.InvariantCulture);
        IEnumerable<string> kinds = index.TrustKinds.TryGetValue((name, key.Side), out var tk) ? tk : [];
        IEnumerable<string> missing = key.Side == DeclarationSide.Function
            && index.Functions.TryGetValue(name, out var fn) && fn.Obligations is { IsMet: false } o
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
                var side = site.Target is DocTagTarget.Function or DocTagTarget.Param or DocTagTarget.Return or DocTagTarget.Assertion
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
            && !module.Functions.Any(f => f.Name == entry.Declaration && (f.Protected is not null || f.ForallClaims.Any(c => c.Name == entry.Subject))))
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
        [hidden] { display: none !important; }
        main { overflow-wrap: anywhere; }
        main [id], main .case, main :is(li,p,tr):has(> [data-passage]), main tr:has(> td > [data-passage]) { scroll-margin-top: 8rem; }
        #reader { position: sticky; top: 0; z-index: 3; background: var(--bg); padding: 10px 0; border-bottom: 1px solid var(--line); margin-bottom: 18px; }
        #reader:not([hidden]) { display: flex; align-items: center; flex-wrap: wrap; gap: 8px; }
        #reader :is(button,select,.home) { font: 550 14px/1.5 system-ui; color: var(--link); cursor: pointer; }
        #reader :is(button,select) { background: var(--panel); border: 1px solid var(--line); padding: 6px 9px; border-radius: 7px; }
        #reader :is(button,select):hover { border-color: var(--link); }
        #reader .home { margin-right: 4px; }
        .decl > details.fold:is(.listing,.evidence,.note,.discovered) { border-top: 1px solid var(--line); margin: 0; }
        .decl > details.fold:is(.listing,.evidence,.note,.discovered) > summary { padding: 10px 0; font-weight: 550; }
        .decl .fold summary small { margin-left: 8px; color: var(--muted); font-size: 13px; font-weight: 400; }
        .listing pre.trulic { background: var(--panel); padding: 14px; border-radius: 8px; line-height: 1.65; }
        .listing .trulic code { font-size: 14px; }
        .trulic b { color: var(--link); }
        .trulic span:not(.verify-block) { color: var(--trust); }
        .listing > a, .listing .show-verify { font-size: 14px; }
        .listing > a { margin-right: 14px; }
        .show-verify { display: inline-flex; cursor: pointer; gap: 5px; align-items: center; }
        .show-verify input { accent-color: var(--link); margin: 0; }
        .show-verify:has(input:not(:checked)) + pre .verify-block { display: none; }
        .trulic em { color: var(--info); font-style: normal; }
        .trulic i { color: var(--ok); font-style: normal; }
        .listing h3 { font: 14px/1.5 system-ui; }
        .listing .contract, .listing .integration, .coverage, .catches { font-size: 14px; }
        .decl .kinds { margin: -6px 0 14px; }
        .decl .kinds summary { color: var(--muted); }
        .decl .kinds table { display: table; width: 100%; font-size: 14px; }
        .kinds td:first-child { width: 32%; font-weight: 550; }
        .catches h4 { margin: 18px 0 4px; font-size: 17px; }
        .catches .summary { margin: 0 0 10px; }
        .change { border-left: 2px solid var(--info); padding: 4px 12px; margin: 12px 0; }
        .change p { margin: 4px 0; }
        .change strong code, .missed code { font-weight: 400; color: var(--muted); }
        .change ul { margin: 6px 0; padding-left: 17px; }
        .suggestion { border-left: 2px solid var(--risk); padding: 0 12px; font-size: 14px; }
        .change .caught-examples li { padding: 2px 0; }
        .evidence > h3 { font-size: 17px; }
        .report { padding: 14px; background: var(--panel); margin-bottom: 16px; border-radius: 8px; }
        .report summary { cursor: pointer; color: var(--link); }
        .report button { border: 0; background: none; font: inherit; margin-right: 14px; padding: 4px 0; color: var(--link); cursor: pointer; }
        .report button:hover { text-decoration: underline; }
        .report button:disabled { color: var(--muted); cursor: default; text-decoration: none; }
        .report a { display: inline-block; margin-right: 16px; }
        #review-empty { padding-block: 20px; }
        #reader strong, #failures { color: var(--bad); padding: 0 6px; font-size: 14px; }
        #reader .find { margin-left: auto; font-size: 14px; }
        #sidebar #matches a { display: block; padding: 8px; color: var(--link); }
        #matches small { display: block; font-size: 13px; color: var(--muted); }
        #matches a { overflow-wrap: anywhere; }
        #matches .owner strong { font-weight: 600; color: var(--fg); }
        #matches .snippet { display: block; margin-top: 2px; font-size: 13px; color: var(--fg); }
        #matches mark { background: transparent; color: var(--link); font-weight: 600; }
        #matches li { border-bottom: 1px solid var(--line); }
        #count { color: var(--muted); font-size: 13px; }
        .filter input[type=search] { flex-basis: 100%; }
        #sidebar li a { padding-block: 5px; }
        #sidebar .revision-meta { margin-bottom: 12px; color: var(--muted); font-size: 13px; }
        #index.browse > :not(.directory, .artifact) { display: none; }
        #index.browse .artifact { font-size: 13px; margin-top: 20px; }
        .directory h1 { font-family: Georgia, serif; font-size: 32px; }
        .directory p { color: var(--muted); }
        .directory details:not(.report) { border-top: 1px solid var(--line); padding-block: 10px; }
        .directory details:not(.report)[open] { background: var(--panel); padding-inline: 12px; border-radius: 8px; }
        .directory summary { cursor: pointer; color: var(--link); font-weight: 550; overflow-wrap: anywhere; }
        .directory small { color: var(--muted); font-weight: 400; margin-left: 8px; }
        .directory ul { list-style: none; padding: 0; display: grid; grid-template-columns: repeat(auto-fit,minmax(min(240px,100%),1fr)); gap: 8px; }
        .directory a { overflow-wrap: anywhere; }
        .directory li a { display: block; font-size: 14px; padding: 4px; }
        .directory a small { display: block; margin: 0; }
        @media (max-width: 760px) {
          .directory summary small { display: block; margin-left: 1.15em; }
        }
        .directory details > a { font-size: 14px; }
        .decision .tail { display: none; }
        .decision.expanded .tail { display: table-row; }
        .more { display: none; cursor: pointer; background: transparent; color: var(--link); border: 0; font: inherit; padding: 6px 0; }
        button.more { display: block; }
        .checked td span { color: var(--muted); margin-right: 4px; }
        .decl table { width: 100%; font-variant-numeric: tabular-nums; }
        .decl table:not(.checked) td code { font-size: 13px; }
        .shown-by, .shown-by .via, .via-links { display: flex; flex-wrap: wrap; gap: 6px; align-items: center; min-width: 0; font-size: 13px; }
        .shown-by details, .shown-by .via { width: 100%; }
        .shown-by summary { cursor: pointer; color: var(--link); padding: 3px 0; list-style-position: outside; margin-left: 1.1em; text-wrap: balance; }
        .shown-by summary:hover { text-decoration: underline; }
        .shown-by .via { padding: 3px 0 3px 9px; border-left: 2px solid var(--line); align-items: baseline; }
        .shown-by .via > strong { font-weight: 550; min-width: min(6em, 100%); }
        .via-links { flex: 1 1 14em; }
        .via .example-link { text-wrap: pretty; }
        .shown-by details > .example-link { margin: 3px 4px 0 0; }
        .example-link { display: inline-block; max-width: 100%; padding: 3px 8px; border-radius: 6px; color: var(--risk); background: var(--risk-bg); text-decoration: none; }
        .example-link.verified { color: var(--link); background: var(--wash); }
        .example-link.verified span { color: var(--muted); }
        .example-link.verified strong { color: var(--fg); }
        .business.gap .example-link { margin: 3px 0; }
        .example-link.verified::before { content: "\2713"; color: var(--ok); margin-right: 5px; font-weight: bold; }
        .example-link.failed { color: var(--bad); background: var(--bad-bg); font-weight: 600; }
        .example-link:hover { text-decoration: underline; }
        .decl .decision table { display: table; }
        .decision td { max-width: 24em; }
        .decl .decision td:last-child { min-width: 6em; }
        .decision table code { white-space: pre-wrap; }
        @media (max-width: 760px) {
          #sidebar > ul:last-child { display: none; }
          #sidebar:focus-within > ul:last-child { display: block; }
          #sidebar .revision-meta { display: none; }
          .filter input[type=search] { flex-basis: 11em; }
          .decl .decision.ready table, .decision.ready tbody,
          .decision.ready tr:not(.tail),
          .decision.ready.expanded tr.tail { display: block; }
          .decision.ready thead { position: absolute; clip-path: inset(50%); height: 1px; overflow: hidden; }
          .decision.ready tr { padding: 8px 0; border-top: 1px solid var(--line); }
          .decl .decision.ready td { display: grid; grid-template-columns: 29% minmax(0,1fr); align-items: baseline; gap: 8px; max-width: none; padding: 3px 0; border: 0; }
          .decision.ready td::before { content: attr(data-column); font-size: 13px; color: var(--muted); }
          .shown-by summary { padding-block: 5px; }
          .example-link { padding-block: 5px; }
        }
        .fold { margin: 12px 0; }
        .fold summary { cursor: pointer; color: var(--link); font-size: 14px; }
        .fold.note summary { color: var(--muted); }
        .fold summary:hover { text-decoration: underline; }
        .decl { padding: 14px 22px; margin: 18px 0; overflow-wrap: anywhere; }
        .decl > p:first-child:has(> a:only-child[id]) { margin: 0; }
        .rule-name { display: block; margin: 0 0 16px; font: 600 28px/1.2 Georgia, serif; letter-spacing: -.025em; }
        .rule-name small { margin-bottom: 6px; font: 13px/1.5 system-ui, sans-serif; letter-spacing: 0; }
        .decl :is(th,td) { background: transparent; padding: 10px 12px 10px 0; border: 0; border-bottom: 1px solid var(--line); }
        .decl th { color: var(--muted); font-weight: 500; }
        .policy table, .checked { display: table; width: 100%; }
        .policy td:nth-child(2) { font-weight: 650; }
        .policy td:last-child, .checked td:first-child { width: 38%; }
        .policy p { margin: 10px 0; }
        .policy p:first-of-type::before { content: "✓ "; color: var(--ok); }
        .policy .boundary { font-size: 14px; color: var(--muted); }
        .policy .boundary { border-left: 2px solid var(--ok); padding-left: 10px; }
        .policy a, .checked a { font-weight: 550; }
        .checked td:first-child { width: 43%; }
        .checked a { display: block; text-decoration: none; }
        .checked a:hover { text-decoration: underline; }
        .checked td { vertical-align: top; }
        .context { border-left: 2px solid var(--cap); padding-left: 10px; }
        .context strong { color: var(--cap); }
        .checked.contextual td:first-child { width: auto; }
        .checked.contextual td:nth-child(2) { width: 40%; font-variant-numeric: tabular-nums; }
        .checked.contextual td:last-child { width: 24%; }
        .checked td span { font-size: 13px; font-weight: 400; }
        .states { display: none; }
        .states:not([hidden]) { display: flex; align-items: center; flex-wrap: wrap; gap: 8px; }
        .states select { font: inherit; padding: 5px 10px; max-width: 100%; color: var(--link); background: var(--wash); border: 1px solid var(--line); border-radius: 6px; }
        .route.excluded, .route p.excluded { display: none; }
        .route p { margin: 10px 0; }
        .route br + a { font-size: 14px; }
        .decl pre { white-space: pre-wrap; overflow-wrap: anywhere; }
        .decl pre.mermaid { white-space: pre; }
        .decl .listing pre.trulic { white-space: pre-wrap; tab-size: 4; }
        .decl code { background: transparent; padding: 0; }
        .decl :is(p,td,li) { line-height: 1.55; }
        .decl .fold[open] > summary { margin-bottom: 10px; }
        @media (max-width: 520px) {
          .decl { padding: 10px 12px; }
          .decision.ready td > .shown-by:has(details) { display: contents; }
          .decision.ready td .shown-by > :is(details,.via) { grid-column: 1 / -1; }
          .decision.ready td .shown-by > a { grid-column: 2; justify-self: start; }
          .shown-by .via { padding: 4px 0 4px 10px; }
          .shown-by .via > strong { min-width: 100%; }
          .via-links { flex-basis: auto; }
          .decl :is(th,td) { padding: 8px 6px 8px 0; }
          .decl th { overflow-wrap: anywhere; }
          .rule-name { font-size: 24px; }
          .decl .checked.contextual.ready, .contextual.ready :is(tbody,tr) { display: block; }
          .contextual.ready thead { position: absolute; clip-path: inset(50%); height: 1px; overflow: hidden; }
          .contextual.ready tr { padding: 8px 0; border-top: 1px solid var(--line); }
          .decl .contextual.ready td:nth-child(n) { display: grid; grid-template-columns: 35% minmax(0,1fr); width: auto; gap: 5px; padding: 3px 0; border: 0; }
          .contextual.ready td::before { content: attr(data-column); font-size: 13px; font-weight: normal; color: var(--muted); }
        }
        .rule-name small { display: block; color: var(--muted); }
        .summary { color: var(--muted); font-size: 14px; }
        .decl td a { text-decoration-thickness: 1px; }
        .decl li:has(> .badge) > strong { color: var(--muted); font-weight: 500; }
        .author { padding: 8px 12px; border-left: 2px solid var(--line); color: var(--muted); font-size: 14px; margin: 12px 0; }
        aside.author strong { display: block; font-size: 12px; }
        .gap { color: var(--risk); }
        @media print {
          #sidebar, #reader, button.more { display: none !important; }
          body { display: block; }
          main { padding: 0; }
          .decision .tail { display: table-row; }
          .decl { break-inside: auto; }
          .case, tr { break-inside: avoid; }
        }
        .route { border-top: 1px solid var(--line); margin: 12px 0; }
        .route h4 { margin: 12px 0 6px; font-size: 17px; }
        .route p { margin: 6px 0 12px; }
        .decl ul { padding-inline-start: 20px; }
        .decl li.case { list-style-type: none; margin: 6px 0; padding: 8px 10px; border-left: 3px solid var(--line); background: var(--panel); border-radius: 4px; }
        .case > a:first-child { font-size: 13px; margin-right: 8px; }
        .decl li.case:has(> .failed) { border-color: var(--bad); background: var(--bad-bg); }
        a.row-failed { color: var(--bad); font-weight: bold; }
        .decl:target, .decl:has(> p > :target), h4:target, .case:has(> :target), [data-passage]:target,
        :is(li,p,tr):has(> [data-passage]:target), tr:has(> td > [data-passage]:target) { outline: 2px solid var(--link); outline-offset: 2px; }
        @media (max-width: 760px) {
          body { display: block; }
          #sidebar { position: static; width: auto; height: auto; }
          #sidebar ul { max-height: 28vh; overflow-y: auto; }
          main { padding: 0 12px; }
          #reader :is(button,select,.home) { font-size: 13px; }
          #reader :is(button,select) { padding: 6px 5px; max-width: 100%; }
          #reader:not([hidden]) { gap: 6px; }
          #reader #review { field-sizing: content; }
          .listing .trulic code { font-size: 12px; }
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
        (function ruleDetails() {
          document.querySelectorAll(".decl").forEach(function (decl) {
            var exampleTable = decl.querySelector(".checked.contextual");
            if (exampleTable) {
              var columns = exampleTable.querySelectorAll("th");
              exampleTable.querySelectorAll("td").forEach(function (cell) {
                cell.dataset.column = columns[cell.cellIndex].textContent;
                var value = document.createElement("div");
                value.append(...cell.childNodes);
                cell.append(value);
              });
              exampleTable.classList.add("ready");
            }
            var listing = decl.querySelector(".listing");
            if (listing) {
              var signature = decl.querySelector("h3");
              if (signature) {
                signature.hidden = !!listing.querySelector("pre.trulic") && !signature.querySelector("a");
                listing.append(signature);
              }
              decl.querySelectorAll(".contract, .integration").forEach(function (part) { listing.append(part); });
              var page = decl.closest(".module");
              var source = page && page.querySelector(":scope > h1 + p > a");
              if (source) listing.querySelector("summary").after(source.cloneNode(true));
            }
            var parts = decl.querySelectorAll(":scope > :is(.examples,.proofs,.coverage,.catches,.matrix,.callers)");
            if (!parts.length) return;
            var evidence = document.createElement("details");
            evidence.className = "fold evidence";
            var summary = document.createElement("summary");
            summary.textContent = "How this is verified";
            var count = decl.querySelectorAll("a[data-result]").length;
            var proofs = decl.querySelectorAll(".proofs .badge.proven").length;
            decl.querySelectorAll("[data-examples]").forEach(function (item) { count += Number(item.dataset.examples); });
            decl.querySelectorAll("[data-proofs]").forEach(function (item) { proofs += Number(item.dataset.proofs); });
            var counts = [];
            if (count) counts.push(count + (count === 1 ? " example" : " examples"));
            if (proofs) counts.push(proofs + (proofs === 1 ? " proof" : " proofs"));
            if (counts.length && !decl.querySelector(".policy")) {
              var totals = document.createElement("small");
              totals.textContent = counts.join(" · ");
              summary.append(totals);
            }
            evidence.append(summary);
            var rule = listing && listing.compareDocumentPosition(parts[0]) & Node.DOCUMENT_POSITION_FOLLOWING;
            decl.insertBefore(evidence, rule ? parts[parts.length - 1].nextSibling : listing);
            parts.forEach(function (part) {
              if (part.matches(".examples") && count <= 8) {
                part.querySelector("summary").remove();
                evidence.append(...part.childNodes);
                part.remove();
              } else evidence.append(part);
            });
            var figures = evidence.querySelector(".coverage");
            if (figures) evidence.append(figures);
          });
          document.querySelectorAll(".decision table").forEach(function (table) {
            var headers = Array.from(table.querySelectorAll("th"), function (cell) { return cell.textContent; });
            var rows = table.querySelectorAll("tbody tr");
            var section = table.closest(".decision");
            section.classList.add("ready");
            var visible = 5;
            rows.forEach(function (row, index) {
              row.querySelectorAll("td").forEach(function (cell, column) {
                cell.dataset.column = headers[column];
                if (cell.childNodes.length > 1) {
                  var value = document.createElement("div");
                  value.append(...cell.childNodes);
                  cell.append(value);
                }
              });
              if (index < 5 || rows.length <= 8) return;
              var examples = row.lastElementChild.querySelectorAll("a");
              if (!examples.length || row.querySelector(".shown-by .gap") || !Array.from(examples).every(function (link) {
                var anchor = document.getElementById(link.getAttribute("href").slice(1));
                return anchor && anchor.dataset.result === "verified";
              })) visible = index + 1;
            });
            if (rows.length <= 8 || visible >= rows.length) return;
            for (var i = visible; i < rows.length; i++) rows[i].classList.add("tail");
            var button = document.createElement("button");
            button.type = "button";
            button.className = "more";
            function expand(open) {
              section.classList.toggle("expanded", open);
              button.setAttribute("aria-expanded", open);
              button.textContent = open ? "Show first " + visible + " rows" : "Show all " + rows.length + " rows";
            }
            expand(false);
            button.addEventListener("click", function () { expand(!section.classList.contains("expanded")); });
            section.append(button);
          });
          document.querySelectorAll(".states").forEach(function (label) {
            var select = label.querySelector("select");
            var routes = label.closest(".decl").querySelectorAll(".route");
            label.hidden = false;
            select.addEventListener("change", function () {
              var visible = 0;
              routes.forEach(function (route) {
                var any = false;
                route.querySelectorAll("[data-from]").forEach(function (row) {
                  var show = !select.value || row.dataset.from === select.value;
                  row.classList.toggle("excluded", !show);
                  if (show) any = true;
                });
                route.classList.toggle("excluded", !any);
                if (any) visible++;
              });
              label.querySelector("span").textContent = visible ? "" : "No command starts in this state.";
            });
          });
        })();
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
            if (term.indexOf("cap:") === 0) {
              var capabilities = decl.dataset.capabilities;
              return !!capabilities && (term.length === 4 || words(capabilities).includes(" " + term.slice(4) + " "));
            }
            if (term.indexOf("missing:") === 0) {
              var missing = decl.getAttribute("data-missing");
              return !!missing && (term.length === 8 || words(missing).indexOf(" " + term.slice(8) + " ") >= 0);
            }
            return (decl.getAttribute("data-name") || "").indexOf(term) >= 0
              || (decl.dataset.caption || "").includes(term)
              || words(decl.getAttribute("data-reqs")).indexOf(" " + term + " ") >= 0;
          }
          var reader = document.getElementById("reader");
          var review = document.getElementById("review");
          var expand = document.getElementById("expand");
          var empty = document.getElementById("review-empty");
          var results = document.getElementById("matches");
          var count = document.getElementById("count");
          var directory = document.querySelectorAll(".decl");
          var choices = [];
          var failed = [];
          function addText(parent, tag, text) {
            var node = document.createElement(tag);
            node.textContent = text;
            parent.append(node);
            return node;
          }
          var indexPage = document.getElementById("index");
          if (indexPage && directory.length && !document.querySelector(".build-alert")) {
            var browse = document.createElement("section");
            browse.className = "directory";
            var modules = document.querySelectorAll(".page.module");
            addText(browse, "h1", "Rules by module");
            addText(browse, "p", modules.length + (modules.length === 1 ? " module" : " modules") +
              " · " + directory.length + (directory.length === 1 ? " declaration" : " declarations"));

            modules.forEach(function (page) {
              var entries = page.querySelectorAll(".decl");
              var group = document.createElement("details");
              var name = page.id.slice(2);
              var split = name.lastIndexOf(".");
              var heading = addText(group, "summary", name.slice(split + 1));
              var scope = split === -1 ? "" : name.slice(0, split) + " · ";
              addText(heading, "small", scope + entries.length + (entries.length === 1 ? " declaration" : " declarations"));
              group.addEventListener("toggle", function () {
                if (!group.open || group.querySelector("ul")) return;
                var list = document.createElement("ul");
                entries.forEach(function (decl) {
                  var title = decl.querySelector(".rule-name");
                  var item = document.createElement("li");
                  var link = addText(item, "a", title ? title.lastChild.textContent : decl.id.slice(page.id.length + 1));
                  link.href = "#" + decl.id;
                  var identity = decl.querySelector("h3 code");
                  if (identity && identity.textContent !== link.textContent) addText(link, "small", identity.textContent);
                  list.append(item);
                });
                group.append(list);
                addText(group, "a", "Open module").href = "#" + page.id;
              });
              browse.append(group);
            });
            var artifact = indexPage.querySelector('a[href$=".json"]');
            if (artifact) artifact.parentElement.classList.add("artifact");
            indexPage.prepend(browse);
            indexPage.classList.add("browse");
          }
          history.scrollRestoration = "manual";
          function target() {
            try { return document.getElementById(decodeURIComponent(location.hash.slice(1))); }
            catch (_) { return null; }
          }
          var evidence = document.querySelectorAll("details.evidence, details.examples, details.proofs, details.more-changes, details.more-catches, details.coverage, .shown-by details");
          var expanded = false;
          expand.hidden = !evidence.length;
          expand.addEventListener("click", function () {
            var current = target();
            var line = reader.getBoundingClientRect().bottom + 12;
            if (!current || current.getBoundingClientRect().top < line || current.getBoundingClientRect().top >= innerHeight) {
              var here = document.elementFromPoint(reader.getBoundingClientRect().left + 24, line);
              current = here && here.closest(".case, .route, .decl");
            }
            var reading = current && current.getBoundingClientRect();
            expanded = !expanded;
            evidence.forEach(function (panel) { panel.open = expanded; });
            expand.textContent = expanded ? "Collapse evidence" : "Expand all evidence";
            if (reading) {
              var anchor = expanded ? current : current.closest("details.evidence") || current;
              window.scrollBy(0, anchor.getBoundingClientRect().top - reading.top);
            }
          });
          function follow(item, focus) {
            item = item || target();
            if (!item) return;
            if (item.closest(".hidden")) {
              review.value = "";
              input.value = "";
              trustOnly.checked = false;
              apply();
            }
            for (var fold = item.closest("details"); fold; fold = fold.parentElement.closest("details")) fold.open = true;
            if (item.closest(".route") && item.closest(".route").querySelector(".excluded")) {
              var states = item.closest(".decl").querySelector(".states select");
              states.value = "";
              states.dispatchEvent(new Event("change"));
            }
            var destination = item.closest(".case") || (item.matches("[data-passage]") ? passageBox(item) : item);
            if (focus && destination.closest("main")) {
              destination.tabIndex = -1;
              destination.focus({preventScroll: true});
            }
            destination.scrollIntoView({block: "start"});
          }
          var special = /^(@|trust:|missing:|cap:)/;
          function passageBox(item) {
            if (item.firstChild) return item;
            var box = item.parentElement;
            return box.tagName === "TD" ? box.parentElement : box;
          }
          // The text a reader sees in the passage, without its nested examples, controls or result badges.
          function passageText(box) {
            var copy = box.cloneNode(true);
            // An arrow's own text ends where the links to its examples begin.
            var evidence = copy.matches("[data-from]") && copy.querySelector(":scope > a[href]");
            while (evidence && evidence.previousSibling && evidence.previousSibling.nodeName === "BR") evidence.previousSibling.remove();
            while (evidence) { var next = evidence.nextSibling; evidence.remove(); evidence = next; }
            copy.querySelectorAll((box.tagName === "LI" ? "ul, ol, " : "") +
              "summary, h2, h3, .badge, .verify-block, .contract, .integration, .show-verify, [hidden], .listing > a[href], .shown-by details, button")
              .forEach(function (part) { part.remove(); });
            copy.querySelectorAll("br").forEach(function (line) { line.replaceWith(" "); });
            copy.querySelectorAll("td").forEach(function (cell) { cell.append(" "); });
            return copy.textContent.replace(/\s+/g, " ").trim();
          }
          function owner(item) {
            var decl = item.closest(".decl");
            var page = item.closest(".page.module");
            var module = page ? page.id.slice(2) : "";
            var name = decl ? decl.id.slice(page ? page.id.length + 1 : 2).replace(/-function$/, "") : "";
            return {decl: decl, title: name || module.slice(module.lastIndexOf(".") + 1), scope: name ? module : module.slice(0, Math.max(module.lastIndexOf("."), 0))};
          }
          function add(item, name, detail, text) {
            var who = owner(item);
            var qualified = (who.scope ? who.scope + "." : "") + who.title + (name ? "." + name : "");
            choices.push({decl: who.decl, item: item, title: who.title + (name ? "." + name : ""), scope: who.scope, detail: detail,
              own: name.toLowerCase(), text: text, lower: text === undefined ? undefined : text.toLowerCase(), name: qualified.toLowerCase(),
              key: (qualified + " " + detail + " " + (text || "")).toLowerCase()});
          }
          var byCapability = new Map();
          directory.forEach(function (decl) {
            var flags = [];
            var host = decl.querySelector("[data-capabilities]");
            if (host) {
              decl.dataset.capabilities = host.dataset.capabilities.toLowerCase();
              host.dataset.capabilities.split(" ").forEach(function (name) {
                byCapability.set(name, (byCapability.get(name) || 0) + 1);
              });
            }
            if (decl.querySelector(".badge.failed, [data-result=failed]")) flags.push("failed");
            if (decl.matches("[data-missing]") || decl.querySelector(".uncovered, .route [data-from] .gap")) flags.push("gap");
            if (decl.querySelector(".open-claims")) flags.push("unproven");
            if (decl.querySelector(".missed")) flags.push("change");
            if (decl.hasAttribute("data-trust")) flags.push("trust");
            decl.dataset.review = flags.join(" ");
            var qualified = decl.id.slice(2);
            var title = decl.querySelector(".rule-name");
            if (title) decl.dataset.caption = title.lastChild.textContent.toLowerCase();
          });
          document.querySelectorAll(".decl, .decl [data-command], .decl a[data-result], [data-passage]").forEach(function (item) {
            if (item.matches(".decl")) return add(item, "", "");
            if (item.matches("[data-command]")) return add(item, item.dataset.command, "Command");
            if (item.matches("[data-passage]")) {
              var text = passageText(passageBox(item));
              if (text) add(item, "", item.dataset.passage + (item.dataset.verdict ? " · " + item.dataset.verdict : ""), text);
              return;
            }
            var row = item.parentElement;
            var parts = item.id.split("/");
            var position = parts[parts.length - 3] + "." + parts[parts.length - 1];
            var detail = "Example " + position + " · " + item.dataset.result + " · " + item.dataset.input;
            add(item, "", detail);
            choices[choices.length - 1].key += " " + passageText(row).toLowerCase();
            if (item.dataset.result === "failed") failed.push(item);
            item.href = "#" + item.id;
            item.textContent = position;
            item.setAttribute("aria-label", item.closest(".decl").id.slice(2) + " · " + detail);
            row.classList.add("case");
          });
          document.querySelectorAll('.decl a[href*="/row/"]:not([id])').forEach(function (link) {
            var anchor = document.getElementById(link.getAttribute("href").slice(1));
            if (!anchor || link.closest(".route")) return;
            var status = anchor.dataset.result;
            if (!status || status === "verified") return;
            if (link.closest(".matrix")) link.append(" · " + status);
            if (status === "failed") link.classList.add("row-failed");
          });
          var options = Array.from(review.options);
          options.forEach(function (option) {
            var total = option.value ? document.querySelectorAll('.decl[data-review~="' + option.value + '"]').length : directory.length;
            option.textContent += " · " + total;
          });
          if (directory.length) {
            var report = document.createElement("details");
            report.className = "report";
            var heading = document.createElement("summary");
            heading.textContent = "System evidence";
            report.append(heading);
            var counts = new Map();
            document.querySelectorAll(".decl a[data-result], .decl [data-examples]").forEach(function (row) {
              var result = row.dataset.result;
              counts.set(result, (counts.get(result) || 0) + Number(row.dataset.examples || 1));
            });
            if (counts.size) addText(report, "p", "Examples · " + Array.from(counts, function (entry) {
              return entry[1].toLocaleString("en-US") + " " + entry[0];
            }).join(" · "));
            var totals = addText(report, "p", "Declarations by result");
            totals.append(document.createElement("br"));
            options.slice(1).forEach(function (option) {
              var button = addText(totals, "button", option.textContent);
              button.disabled = !document.querySelector('.decl[data-review~="' + option.value + '"]');
              button.addEventListener("click", function () {
                input.value = "";
                trustOnly.checked = false;
                review.value = option.value;
                review.dispatchEvent(new Event("change"));
              });
            });
            if (byCapability.size) {
              var hosts = addText(report, "p", "Declarations by host input");
              hosts.append(document.createElement("br"));
              Array.from(byCapability.keys()).sort().forEach(function (name) {
                var button = addText(hosts, "button", name + " · " + byCapability.get(name));
                button.addEventListener("click", function () {
                  review.value = "";
                  trustOnly.checked = false;
                  input.value = "cap:" + name;
                  apply();
                  document.querySelector(".decl:not(.hidden)").scrollIntoView();
                });
              });
            }
            document.querySelectorAll("#sidebar > ul:last-child a").forEach(function (link) {
              if (["#trust-report", "#unresolved-comparisons", "#extern-justifications", "#obligation-map"].includes(link.hash))
                report.append(link.cloneNode(true));
            });
            var directoryTitle = document.querySelector(".directory > p");
            if (directoryTitle) directoryTitle.after(report);
            else if (indexPage) indexPage.prepend(report);
          }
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
          var shownResults = 100;
          // Shows the part of the passage that holds the first matching word, with each match marked.
          function mark(node, text, words) {
            node.className = "snippet";
            var lower = text.toLowerCase();
            words = words.filter(function (w) { return lower.includes(w); });
            var at = words.length ? lower.indexOf(words[0]) : 0;
            var start = at > 50 ? Math.min(text.indexOf(" ", at - 50) + 1, at) : 0;
            var end = Math.min(text.length, Math.max(at, start) + 140);
            var part = text.slice(start, end);
            var lowerPart = lower.slice(start, end);
            if (start > 0) node.append("… ");
            for (var i = 0; i < part.length;) {
              var next = -1, length = 0;
              words.forEach(function (w) {
                var k = lowerPart.indexOf(w, i);
                if (k >= 0 && (next < 0 || k < next || k === next && w.length > length)) { next = k; length = w.length; }
              });
              if (next < 0) { node.append(part.slice(i)); break; }
              if (next > i) node.append(part.slice(i, next));
              addText(node, "mark", part.slice(next, next + length));
              i = next + length;
            }
            if (end < text.length) node.append(" …");
          }
          function apply() {
            var terms = input.value.toLowerCase().split(/\s+/).filter(Boolean);
            if (trustOnly.checked) terms.push("trust:");
            var active = terms.length > 0 || !!review.value;
            var plain = terms.filter(function (t) { return !special.test(t); });
            results.replaceChildren();
            var hits = new Set();
            // The declaration or command of that exact name first, then names, then modules that hold every word, then other text.
            var phrase = plain.join(" ");
            var ranked = [[], [], [], [], []];
            if (active) choices.forEach(function (choice) {
              if (!choice.decl && (review.value || plain.length < terms.length)) return;
              if (review.value && !choice.decl.dataset.review.split(" ").includes(review.value)) return;
              if (choice.item !== choice.decl && terms.every(function (t) { return t.startsWith("cap:"); })) return;
              // A passage is a hit for its own words, not only for its owner's name.
              if (choice.lower !== undefined && !plain.some(function (t) { return choice.lower.includes(t); })) return;
              if (!terms.every(function (t) {
                return (choice.decl && matches(choice.decl, t)) || (!special.test(t) && choice.key.includes(t));
              })) return;
              if (choice.decl) hits.add(choice.decl);
              var title = choice.title.toLowerCase();
              var rank = !plain.length || !plain.every(function (t) { return choice.name.includes(t); }) ? 4
                : !plain.every(function (t) { return title.includes(t); }) ? 3
                : choice.own === phrase || choice.item === choice.decl && title === phrase ? 0 : choice.item !== choice.decl ? 2 : 1;
              ranked[rank].push(choice);
            });
            var matched = [].concat.apply([], ranked);
            var total = matched.length;
            matched.slice(0, shownResults).forEach(function (choice) {
              var li = document.createElement("li");
              var link = addText(li, "a", "");
              link.href = "#" + choice.item.id;
              var who = addText(link, "span", "");
              who.className = "owner";
              addText(who, "strong", choice.title);
              if (choice.scope) addText(who, "small", choice.scope);
              if (choice.detail) addText(link, "small", choice.detail);
              if (choice.text !== undefined) mark(addText(link, "span", ""), choice.text, plain);
              results.append(li);
            });
            empty.hidden = !active || total > 0;
            count.textContent = !active ? "" : total > shownResults ? shownResults + " of " + total + " results. Add a word to narrow them."
              : total + (total === 1 ? " result" : " results");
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
            review.value = "";
            input.value = "";
            trustOnly.checked = false;
            apply();
            if (location.hash === hash) follow(null, true);
            else location.hash = hash;
          });
          reader.querySelector(".home").addEventListener("click", function () {
            review.value = "";
            input.value = "";
            trustOnly.checked = false;
            apply();
          });
          input.addEventListener("input", apply);
          input.addEventListener("keydown", function (event) {
            if (event.key === "Enter" && results.firstChild) results.firstChild.firstChild.click();
          });
          trustOnly.addEventListener("change", apply);
          review.addEventListener("change", function () {
            apply();
            var first = document.querySelector("section.page:not(.hidden) .decl:not(.hidden)");
            if (review.value && first) first.scrollIntoView();
            else reader.scrollIntoView();
          });
          window.addEventListener("hashchange", function () { follow(null, true); });
          window.addEventListener("pageshow", function () { follow(); });
          reader.hidden = false;
          apply();
          follow();
        })();

        """.Replace("\r\n", "\n");
}
