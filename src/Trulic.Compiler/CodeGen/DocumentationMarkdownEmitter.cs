using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Trulic.Compiler.Docs;
using Trulic.Compiler.Formatting;
using Trulic.Compiler.Docs.ClaimScopePolicy;

namespace Trulic.Compiler.CodeGen;

public static partial class DocumentationMarkdownEmitter
{
    public static string? EmitRequirements(DocSystem docs)
    {
        if (docs is null) throw new ArgumentNullException(nameof(docs));
        if (docs.Requirements.Count == 0) return null;

        var sb = new StringBuilder();
        sb.Append("# Requirements Coverage\n\n");
        sb.Append("Every `fulfills(\"<id>\")` annotation in the repo, grouped by ");
        sb.Append("reference id (e.g. `REQ-*`, `SPEC-*`, `GH-*`, `JIRA-*`). ");
        sb.Append("Anchors point at the fulfilling function, verification ");
        sb.Append("(on a function, a type alias or a transitions block), ");
        sb.Append("or transition arrow.\n\n");

        foreach (var req in docs.Requirements)
        {
            sb.Append("## ").Append(TrackerLinkSubstitution.Apply(EscapeInline(req.Id), docs.Trackers)).Append("\n\n");
            foreach (var anchor in req.FulfilledBy)
            {
                sb.Append("- **").Append(anchor.Module).Append("** — ").Append(DocJson.NameOf(anchor.Kind));
                switch (anchor.Kind)
                {
                    case DocRequirementKind.Function:
                        sb.Append(" `").Append(anchor.Function).Append('`');
                        break;
                    case DocRequirementKind.Verification:
                        if (anchor.Function is not null)
                            sb.Append(" `").Append(anchor.Function).Append('`');
                        else if (anchor.Shape is not null)
                            sb.Append(" on `").Append(anchor.Shape).Append('`');
                        else if (anchor.TypeAlias is not null)
                            sb.Append(" on type `").Append(anchor.TypeAlias).Append('`');
                        if (anchor.Verification is not null)
                            sb.Append(" / verify ").Append(InlineCode(anchor.Verification));
                        if (anchor.Result is { } result)
                            sb.Append(" — ").Append(result.Label());
                        break;
                    case DocRequirementKind.Transition:
                        if (anchor.Shape is not null)
                            sb.Append(" on `").Append(anchor.Shape).Append('`');
                        if (anchor.Transition is not null)
                            sb.Append(" — `").Append(anchor.Transition).Append('`');
                        break;
                }
                sb.Append('\n');
            }
            sb.Append('\n');
        }

        return sb.ToString();
    }

    public static string? EmitTagGovernance(DocSystem docs)
    {
        if (docs is null) throw new ArgumentNullException(nameof(docs));
        if (docs.TagGovernance.Count == 0) return null;

        var sb = new StringBuilder();
        sb.Append("# Tag Governance\n\n");
        sb.Append("The signatures show which functions declare a tag on a parameter or return. ");
        sb.Append("The guide also hides results that depend on protected inputs. ");
        sb.Append("Use `redacts` to hide values and `blocks` to prohibit destinations.\n\n");

        foreach (var entry in docs.TagGovernance)
        {
            sb.Append("## @").Append(entry.Name).Append("\n\n");

            sb.Append("**Declared in:**");
            if (entry.DeclaredIn.Count == 0)
            {
                sb.Append(" _none_ — this tag is applied but not declared in any module.\n\n");
            }
            else
            {
                sb.Append('\n');
                foreach (var d in entry.DeclaredIn)
                {
                    sb.Append("- `").Append(d.Module).Append('`');
                    if (d.Propagates) sb.Append(" — propagates");
                    if (d.Redacts) sb.Append(" — redacts");
                    if (d.Blocks.Count > 0) sb.Append(" — blocks ").Append(string.Join(", ", d.Blocks.Select(name => $"`@{name}`")));
                    AppendDocSummary(sb, d.Docs);
                    sb.Append('\n');
                }
                sb.Append('\n');
            }

            sb.Append("**Applied to:**");
            if (entry.AppliedTo.Count == 0)
            {
                sb.Append(" _none_\n\n");
            }
            else
            {
                sb.Append('\n');
                foreach (var s in entry.AppliedTo)
                {
                    sb.Append("- `").Append(s.Module).Append("` — ").Append(DocJson.NameOf(s.Target));
                    sb.Append(" `").Append(s.Owner).Append('`');
                    if (s.Field is not null)
                        sb.Append(" (`").Append(s.Field).Append("`)");
                    sb.Append('\n');
                }
                sb.Append('\n');
            }

            sb.Append("**Signatures with this propagating tag:**");
            if (entry.PropagatesThrough.Count == 0)
            {
                sb.Append(" _none_\n\n");
            }
            else
            {
                sb.Append('\n');
                foreach (var fn in entry.PropagatesThrough)
                    sb.Append("- `").Append(fn).Append("`\n");
                sb.Append('\n');
            }
        }

        return sb.ToString();
    }

    /// <param name="badgeMark">As for <see cref="Emit"/>.</param>
    public static string EmitIndex(DocSystem docs, bool hasRequirements, bool hasGovernance, string badgeMark = "", bool hasJson = false) =>
        IndexPage(docs, hasRequirements, hasGovernance, badgeMark, hasJson).Markdown;

    public static HtmlDocPage IndexPage(DocSystem docs, bool hasRequirements, bool hasGovernance, string badgeMark, bool hasJson)
    {
        if (docs is null) throw new ArgumentNullException(nameof(docs));
        var sb = new StringBuilder();
        var failed = docs.Build is { Outcome: DocBuildOutcome.Failed } status ? status : null;
        sb.Append("# Modules\n\n");
        if (hasJson)
            sb.Append("[docs.json](docs.json)\n\n");
        if (failed is not null)
            WriteBuildFailureBanner(sb, failed);
        sb.Append("Auto-generated by `trulic compile`. Each build replaces this folder whole, ");
        sb.Append("so do not edit or add files here.\n");
        // One numeric model holds for every module of the system (#1383).
        sb.Append("\n_Numeric model: `").Append(docs.NumericModel).Append("` (language reference §4.8)._\n");
        if (docs.Revision is { } rev)
            WriteRevisionSummary(sb, rev);

        if (failed is not null)
            WriteBuildFailureSections(sb, docs, failed, badgeMark);

        // What failed the build in each module: its errors, and its results in build.rejectedClaims (#1949).
        var moduleErrors = failed is null
            ? new Dictionary<string, string>(StringComparer.Ordinal)
            : failed.Diagnostics.Where(d => d.Module is not null).Select(d => (Module: d.Module!, Rejected: false))
                .Concat(failed.RejectedClaims.Select(claim => (claim.Module, Rejected: true)))
                .GroupBy(item => item.Module, StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => string.Join(", ", new[]
                {
                    (Count: g.Count(item => !item.Rejected), One: "error", Many: "errors"),
                    (Count: g.Count(item => item.Rejected), One: "rejected result", Many: "rejected results"),
                }.Where(part => part.Count > 0).Select(part => part.Count.ToString(CultureInfo.InvariantCulture) + " " + (part.Count == 1 ? part.One : part.Many))),
                    StringComparer.Ordinal);

        WriteWeakEvidence(sb, docs, hasJson);
        var details = new StringBuilder();
        if (docs.Work is { } work)
        {
            sb.Append("\n## Verification work\n\n");
            foreach (var module in docs.Modules.Where(m => m.Work?.Totals.Failures > 0))
            {
                moduleErrors.TryGetValue(module.Name, out var existing);
                moduleErrors[module.Name] = (existing is null ? "" : existing + ", ") + "exploration failed";
                sb.Append("- **Exploration failed** in ").Append(InlineCode(module.Name)).Append(".\n");
            }
            sb.Append("- Results from ").Append(work.Modules).Append(" of ").Append(docs.Modules.Count).Append(" modules.\n");
            if (work.Claims > 0)
                sb.Append($"- Recorded claims {work.Claims}, unanswered {work.Unanswered}, missing independent checks {work.MissingChecks}.\n");
            WriteWorkTotals(sb, work, details);
        }

        if (docs.Modules.Count == 0 && failed is not null)
        {
            sb.Append("\n_No valid module model is available from this build attempt._\n");
        }
        else
        {
            var startLevel = 1;
            if (failed is not null && failed.UnavailableModules.Count > 0)
            {
                sb.Append("\n## Available modules\n");
                if (docs.Modules.All(m => m.Badge is null))
                    sb.Append("\n_Claims did not run in this attempt._\n");
                startLevel = 2;
            }
            WriteIndexGroup(sb, IndexNode.Build(docs.Modules), level: startLevel, docs.Trackers, badgeMark, moduleErrors);
        }

        if (docs.Decisions.Count > 0)
            sb.Append($"\n## Business decisions\n\n- [Decision log]({ViewFile(docs, DecisionLog)})\n");

        var hasGlossary = HasGlossary(docs);
        if (hasGlossary || hasRequirements || hasGovernance || docs.Events.Count > 0)
        {
            sb.Append("\n## Derived views\n\n");
            if (hasGlossary) sb.Append($"- [Glossary]({ViewFile(docs, Glossary)})\n");
            if (hasRequirements) sb.Append($"- [Requirements Coverage]({ViewFile(docs, Requirements)})\n");
            if (docs.Events.Count > 0) sb.Append("- [Event flow](EVENT-FLOW.md)\n");
            if (HasFlows(docs)) sb.Append($"- [Flows]({ViewFile(docs, Flows)})\n");
            if (hasGovernance) sb.Append($"- [Tag Governance]({ViewFile(docs, Governance)})\n");
        }

        if (docs.Evidence is { } evidence)
            sb.Append("\n## System evidence\n\n**Evidence:** ").Append(evidence.Summary).Append('\n');

        var reader = badgeMark.Length == 0 ? null : new ReaderPage("index", new DocEvidenceLinks(), badgeMark);
        if (details.Length > 0)
        {
            sb.Append("\n## Engine measurements\n\n");
            var start = sb.Length;
            sb.Append(details);
            reader?.Fold(start, sb.Length, "Show engine measurements", "evidence");
        }
        return new HtmlDocPage("index", "Modules", sb.ToString(), null) { Reader = reader };
    }

    public const string Glossary = "GLOSSARY", Requirements = "REQUIREMENTS", Flows = "FLOWS", Governance = "GOVERNANCE";

    /// <summary>The file of a derived view. A module of that name keeps the name, also where the file system ignores case,
    /// and no module name holds a hyphen.</summary>
    public static string ViewFile(DocSystem docs, string view)
    {
        if (docs is null) throw new ArgumentNullException(nameof(docs));
        return (docs.Modules.Any(module => string.Equals(module.Name, view, StringComparison.OrdinalIgnoreCase)) ? view + "-VIEW" : view) + ".md";
    }

    private static void WriteBuildFailureBanner(StringBuilder sb, DocBuildStatus failed)
    {
        sb.Append("> **Build failed:** This documentation reflects a failed `trulic compile` attempt and does not authorize release.\n");
        if (failed.Reasons.Count > 0)
        {
            sb.Append(">\n");
            foreach (var reason in failed.Reasons)
                sb.Append("> - ").Append(FlattenLine(reason)).Append('\n');
        }
        sb.Append('\n');
    }

    private static void WriteBuildFailureSections(StringBuilder sb, DocSystem docs, DocBuildStatus failed, string badgeMark)
    {
        var shownDiagnostics = new HashSet<int>();
        if (failed.UnavailableModules.Count > 0)
        {
            sb.Append("\n## Unavailable modules\n\n");
            foreach (var unavailable in failed.UnavailableModules)
            {
                sb.Append("- `").Append(unavailable.Name).Append('`');
                if (unavailable.File is { } file && !string.Equals(file, unavailable.Name, StringComparison.Ordinal))
                    sb.Append(" (`").Append(file).Append("`)");
                if (unavailable.Project is { } project)
                    sb.Append(" [project `").Append(project).Append("`]");
                if (unavailable.Kind == DocUnavailableKind.Invalid)
                {
                    sb.Append(" — _[").Append(badgeMark).Append("failed]_ invalid: could not be analyzed\n");
                }
                else
                {
                    sb.Append(" — blocked by ")
                      .Append(string.Join(", ", unavailable.BlockedBy.Select(dep => $"`{dep}`")))
                      .Append('\n');
                }
                for (var i = 0; i < failed.Diagnostics.Count; i++)
                {
                    if (!MatchesUnavailable(failed.Diagnostics[i], unavailable))
                        continue;
                    shownDiagnostics.Add(i);
                    sb.Append("  - ").Append(FormatDiagnostic(failed.Diagnostics[i])).Append('\n');
                }
            }
        }

        var remaining = new List<DocBuildDiagnostic>();
        for (var i = 0; i < failed.Diagnostics.Count; i++)
        {
            if (!shownDiagnostics.Contains(i))
                remaining.Add(failed.Diagnostics[i]);
        }
        if (remaining.Count > 0)
        {
            var rendered = new HashSet<string>(docs.Modules.Select(m => m.Name), StringComparer.Ordinal);
            sb.Append("\n## Build diagnostics\n\n");
            foreach (var diag in remaining)
            {
                sb.Append("- ");
                if (diag.Module is { } mod)
                {
                    if (rendered.Contains(mod))
                        sb.Append("[`").Append(mod).Append("`](").Append(mod).Append(".md) — ");
                    else
                        sb.Append('`').Append(mod).Append("` — ");
                }
                sb.Append(FormatDiagnostic(diag)).Append('\n');
            }
        }
    }

    internal static bool MatchesUnavailable(DocBuildDiagnostic diagnostic, DocUnavailableModule unavailable)
    {
        if (diagnostic.Module is { } mod)
        {
            return string.Equals(mod, unavailable.Name, StringComparison.Ordinal)
                && (diagnostic.File is null || unavailable.File is null
                    || string.Equals(diagnostic.File, unavailable.File, StringComparison.Ordinal));
        }
        return diagnostic.File is { } file && unavailable.File is { } unavailableFile
            && string.Equals(file, unavailableFile, StringComparison.Ordinal);
    }

    private static string FormatDiagnostic(DocBuildDiagnostic diagnostic)
    {
        var severity = diagnostic.Severity switch
        {
            DocDiagnosticSeverity.Error => "ERR",
            DocDiagnosticSeverity.Warning => "WRN",
            _ => "INF",
        };
        var sb = new StringBuilder();
        sb.Append('`').Append(severity).Append(' ').Append(diagnostic.Code).Append('`');
        if (diagnostic.File is { } file)
        {
            sb.Append(" `").Append(file);
            if (diagnostic.Line is { } line && diagnostic.Column is { } col)
                sb.Append('(').Append(line.ToString(CultureInfo.InvariantCulture)).Append(',').Append(col.ToString(CultureInfo.InvariantCulture)).Append(')');
            sb.Append('`');
        }
        else if (diagnostic.Line is { } line && diagnostic.Column is { } col)
        {
            sb.Append(" `(").Append(line.ToString(CultureInfo.InvariantCulture)).Append(',').Append(col.ToString(CultureInfo.InvariantCulture)).Append(")`");
        }
        sb.Append(": ").Append(FlattenLine(diagnostic.Message));
        if (diagnostic.Help is { Length: > 0 } help)
            sb.Append(" _(help: ").Append(FlattenLine(help)).Append(")_");
        return sb.ToString();
    }

    private static string FlattenLine(string text) =>
        text.Replace("\r\n", " ").Replace('\r', ' ').Replace('\n', ' ').Trim();

    private static void WriteIndexGroup(
        StringBuilder sb,
        IndexNode group,
        int level,
        IReadOnlyDictionary<string, string> trackers,
        string badgeMark,
        IReadOnlyDictionary<string, string> moduleErrors)
    {
        var shown = group.Children.Values.Select(IndexNode.Collapse).ToList();
        var entries = shown.Where(n => n.Children.Count == 0).ToList();
        var subgroups = shown.Where(n => n.Children.Count > 0).ToList();

        if (group.Module is not null || entries.Count > 0)
        {
            sb.Append('\n');
            if (group.Module is not null)
                WriteIndexEntry(sb, group.Module, group.FullName, trackers, badgeMark, moduleErrors);
            foreach (var entry in entries)
            {
                var label = group.FullName.Length == 0
                    ? entry.FullName
                    : entry.FullName[(group.FullName.Length + 1)..];
                WriteIndexEntry(sb, entry.Module!, label, trackers, badgeMark, moduleErrors);
            }
        }

        foreach (var subgroup in subgroups)
        {
            sb.Append('\n').Append('#', Math.Min(level + 1, 6))
              .Append(" `").Append(subgroup.FullName).Append("`\n");
            WriteIndexGroup(sb, subgroup, level + 1, trackers, badgeMark, moduleErrors);
        }
    }

    private static void WriteIndexEntry(
        StringBuilder sb,
        DocModule module,
        string label,
        IReadOnlyDictionary<string, string> trackers,
        string badgeMark,
        IReadOnlyDictionary<string, string> moduleErrors)
    {
        sb.Append("- [`").Append(label).Append("`](").Append(module.Name).Append(".md)");
        if (module.Badge is { } badge)
            sb.Append(" _[").Append(badgeMark).Append(BadgeText(badge)).Append("]_");
        if (moduleErrors.TryGetValue(module.Name, out var errors) && module.Badge != DocModuleBadge.Failed)
            sb.Append(" (**build failed**: ").Append(errors).Append(')');

        // A module without a rationale block is its link alone (#1383).
        if (module.Rationale is { } rationale)
            sb.Append(" — ").Append(SummarizeRationale(rationale, trackers));
        sb.Append('\n');
    }

    internal static string BadgeText(DocModuleBadge badge) => badge switch
    {
        DocModuleBadge.NoClaims => "no claims",
        DocModuleBadge.NoResult => "no result",
        _ => DocJson.NameOf(badge),
    };

    private sealed class IndexNode(string fullName)
    {
        public string FullName { get; } = fullName;

        public DocModule? Module { get; private set; }

        public SortedDictionary<string, IndexNode> Children { get; } = new(StringComparer.Ordinal);

        public static IndexNode Build(IReadOnlyList<DocModule> modules)
        {
            var root = new IndexNode("");
            foreach (var module in modules)
            {
                var node = root;
                foreach (var segment in module.Name.Split('.'))
                {
                    if (!node.Children.TryGetValue(segment, out var child))
                    {
                        child = new IndexNode(node.FullName.Length == 0 ? segment : node.FullName + "." + segment);
                        node.Children.Add(segment, child);
                    }

                    node = child;
                }

                node.Module = module;
            }

            return root;
        }

        public static IndexNode Collapse(IndexNode node)
        {
            while (node.Module is null && node.Children.Count == 1)
                node = node.Children.Values.Single();
            return node;
        }
    }

    /// <param name="badgeMark">Text the emitter puts inside the brackets of each result it writes as
    /// <c>_[result]_</c>. The HTML page takes a mark the build made, so it can tell a recorded result
    /// from the same text in an author's prose. Empty for the Markdown page.</param>
    public static string Emit(DocSystem docs, DocModule module, string badgeMark = "")
    {
        if (docs is null) throw new ArgumentNullException(nameof(docs));
        if (module is null) throw new ArgumentNullException(nameof(module));
        return Emit(docs, module, new Page(docs, module, badgeMark, DocEvidenceLinks.Of(docs), EventsByDeclaration(docs, module.Name), null));
    }

    public static IEnumerable<HtmlDocPage> ModulePages(DocSystem docs, string badgeMark, CancellationToken cancellationToken = default)
    {
        var links = DocEvidenceLinks.Of(docs);
        var events = EventsByDeclaration(docs);
        foreach (var module in docs.Modules)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var reader = badgeMark.Length == 0 ? null : new ReaderPage("m-" + module.Name, links, badgeMark);
            var text = Emit(docs, module, new Page(docs, module, badgeMark, links, events, reader));
            yield return new HtmlDocPage("m-" + module.Name, module.Name, text, module.Name) { Reader = reader };
        }
    }

    internal static string? SourceUrl(DocModule module)
    {
        if (module.SourceFile is not { } file) return null;
        var path = module.Project is { } project ? project + "/" + file : file;
        if (!DocModule.IsSourceFile(path)) return null;
        // The CLI writes both formats in docs/generated, two levels below the build root.
        return "../../" + string.Join("/", path.Split('/').Select(Uri.EscapeDataString));
    }

    private static string Emit(DocSystem docs, DocModule module, Page page)
    {
        var sb = page.Builder;
        sb.Append(module.IsExtern ? "# Extern module: " : "# Module: ").Append(module.Name).Append("\n\n");
        if (SourceUrl(module) is { } source)
            sb.Append("[Source file](").Append(source).Append(")\n\n");

        switch (BuildOf(docs, module))
        {
            case (ModuleBuild.Own, var diagnostics, var rejected):
                sb.Append(diagnostics.Count > 0
                    ? "> **Build failed:** This module has errors in this `trulic compile` attempt and does not authorize release.\n>\n"
                    : "> **Build failed:** This module fails this `trulic compile` attempt and does not authorize release.\n>\n");
                foreach (var diag in diagnostics)
                    sb.Append("> - ").Append(FormatDiagnostic(diag)).Append('\n');
                if (module.Work?.Totals.Failures > 0)
                    sb.Append("> - Exploration confirmed a failure in this module.\n");
                foreach (var rejection in Rejections(page, module, rejected))
                    sb.Append("> - ").Append(rejection).Append('\n');
                sb.Append('\n');
                break;
            case (ModuleBuild.Elsewhere, _, _):
                sb.Append("> **Build failed:** Another part of this `trulic compile` attempt failed (see [Modules](README.md)). This build does not authorize release.\n\n");
                break;
        }

        // ADR-0050: the workspace member that declares the module.
        if (module.Project is { } project)
            sb.Append("_Project: `").Append(project).Append("`_\n\n");

        var imports = sb.Length;
        if (module.EmitNamespace is { } emitNamespace)
            sb.Append("_Emit namespace: `").Append(emitNamespace).Append("`_\n\n");

        // ADR-0005: the host C# implementation an extern module binds.
        if (module.ImplPaths.Count > 0)
            sb.Append("_Implemented by: ")
              .Append(string.Join(", ", module.ImplPaths.Select(p => $"`{p}`")))
              .Append("_\n\n");

        if (module.Imports.Count > 0)
            sb.Append("**Imports:** ").Append(string.Join(", ", module.Imports.Select(i =>
                (docs.Modules.Count(m => m.Name == i.Module) == 1 ? $"[{i.Module}]({i.Module}.md)" : i.Module)
                + (i.Alias is null ? "" : " as `" + i.Alias + "`")
                + (i.Symbols.Count == 0 ? "" : " { " + string.Join(", ", i.Symbols) + " }"))))
                .Append("\n\n");
        if (module.UsedBy.Count > 0)
            sb.Append("**Used by (imports):** ").Append(string.Join(", ", module.UsedBy.Select(n => $"[{n}]({n}.md)"))).Append("\n\n");

        page.Part(imports, "contract");
        if (module.Rationale is { } rationale)
        {
            var start = sb.Length;
            sb.Append("## Rationale\n\n");
            sb.Append("> ").Append(page.Link(rationale).Replace("\n", "\n> ")).Append("\n\n");
            page.Reader?.Fold(start, sb.Length, "Author’s rationale", passage: ("/rationale", "Rationale"));
        }

        WriteClaimOverview(page, module);
        if (module.Summary is not null || docs.Build is not null)
            WriteSummary(page, docs, module);
        else if (module.Badge is { } badge)
            sb.Append("**Claims:** ").Append(BadgeText(badge)).Append("\n\n");

        var publicFunctions = module.Functions.Where(d => DeclarationHeadings.Public.Shows(d.Visibility)).ToList();
        if (publicFunctions.Count > 0)
            WriteFunctionsSection(page, DeclarationHeadings.Public, publicFunctions);

        if (module.Tags.Count > 0)
            WriteTagsSection(sb, module.Tags);

        void WriteDeclarations(DeclarationHeadings headings, bool functions)
        {
            var constants = module.Constants.Where(d => headings.Shows(d.Visibility)).ToList();
            if (constants.Count > 0)
                WriteConstantsSection(page, headings, constants);

            var types = module.Types.Where(d => headings.Shows(d.Visibility)).ToList();
            if (types.Count > 0)
                WriteTypesSection(page, headings, types);

            var traits = module.Traits.Where(d => headings.Shows(d.Visibility)).ToList();
            if (traits.Count > 0)
                WriteTraitsSection(page, headings, traits);

            var unions = module.Unions.Where(d => headings.Shows(d.Visibility)).ToList();
            if (unions.Count > 0)
                WriteUnionsSection(page, headings, unions);

            var enums = module.Enums.Where(d => headings.Shows(d.Visibility)).ToList();
            if (enums.Count > 0)
                WriteEnumsSection(page, headings, enums);

            var errors = module.Errors.Where(d => headings.Shows(d.Visibility)).ToList();
            if (errors.Count > 0)
                WriteErrorsSection(page, headings, errors);

            var shapes = module.Shapes.Where(d => headings.Shows(d.Visibility)).ToList();
            if (shapes.Count > 0)
                WriteShapesSection(page, headings, shapes);

            var entities = module.Entities.Where(d => headings.Shows(d.Visibility)).ToList();
            if (entities.Count > 0)
                WriteEntitiesSection(page, headings, entities);

            var shown = functions ? module.Functions.Where(d => headings.Shows(d.Visibility)).ToList() : [];
            if (shown.Count > 0)
                WriteFunctionsSection(page, headings, shown);
        }

        WriteDeclarations(DeclarationHeadings.Public, functions: false);
        if (HasPrivate(module))
        {
            sb.Append("## Private\n\n");
            sb.Append("Only this module uses these declarations: another module cannot import them, and the host cannot call or name them.\n\n");
            WriteDeclarations(DeclarationHeadings.PrivateOnes, functions: true);
        }

        page.Decisions?.Remaining(page);
        if (module.Work is { } work) WriteWork(page, work);

        // The module's figure, once (#1382): the trust report does not repeat it.
        if (module.Evidence is { } total)
        {
            if (module.Summary is not null) sb.Append(page.Anchor(EvidenceAnchor)).Append("\n\n");
            sb.Append("## Module evidence\n\n");
            var figure = sb.Length;
            WriteFigure(sb, total);
            page.Reader?.Fold(figure, sb.Length, "Coverage and mutations", "evidence");
        }
        if (module.Trust.Count > 0 || page.Reader is null)
        {
            if (module.Summary is not null && module.Trust.Count > 0) sb.Append(page.Anchor(TrustAnchor)).Append("\n\n");
            WriteTrustSection(sb, module.Trust);
        }

        return sb.ToString();
    }

    private sealed class Page(DocSystem docs, DocModule module, string badgeMark, DocEvidenceLinks evidenceLinks,
        Dictionary<(string Module, string Kind, string Name), List<DocEventCase>> events, ReaderPage? reader)
    {
        public StringBuilder Builder { get; } = new();

        public string BadgeMark { get; } = badgeMark;

        public string Module { get; } = module.Name;
        public IReadOnlyList<DocDecision> Related => docs.Decisions;
        public DocSearch? HistorySearch => module.Work?.Searches.FirstOrDefault(search =>
            search.Focus == "History" && search.Target == Module + "." + Current?.Target.Name && !search.Withheld);

        private IReadOnlyDictionary<string, string> Trackers { get; } = docs.Trackers;

        public ILookup<(bool Function, string Declaration), DocOutcomeOwner> Owners { get; } = module.OutcomeOwners
            .Where(owner => owner.Evidence is not null)
            .ToLookup(owner => (owner.Kind == DocOutcomeOwnerKind.Function, owner.Declaration));

        public DocEvidenceLinks Links { get; } = evidenceLinks;
        public ReaderPage? Reader { get; } = reader;
        public void Part(int start, string kind, (string Anchor, string Kind)? passage = null)
        {
            if (Builder.Length > start)
                Reader?.Wrap(start, Builder.Length, kind, passage);
        }

        /// <summary>The anchor of a passage that belongs to the current declaration, under <paramref name="leaf"/>.</summary>
        public string? DeclarationPassage(string leaf) => Current is { } links ? links.Target.Anchor + "/" + leaf : null;

        public DocBranchLabels? Labels(string owner) =>
            docs.Explanations is { Language: "en" } layer && layer.Items.TryGetValue(owner, out var labels)
                ? new(EscapeInline(labels.WhenTrue), EscapeInline(labels.WhenFalse)) : null;

        public DecisionPassages? Decisions { get; } = docs.Decisions.Count == 0 ? null : new(docs, module.Name);

        public string Link(string text) => TrackerLinkSubstitution.Apply(text, Trackers);

        public string Anchor(string anchor) => Reader?.Anchor(anchor) ?? $"<a id=\"{anchor}\"></a>";

        public string AnchorAt(string anchor) =>
            Reader?.Anchor(anchor) ?? (Links.AnchorAt(Module, anchor) is not null ? $"<a id=\"{anchor}\"></a>" : "");

        public void Label(string name)
        {
            if (Reader is not null) Builder.Append("Author label · ");
            Builder.Append("**").Append(EscapeInline(name)).Append("**");
        }

        public string Reference(string id)
        {
            var linked = Link(id);
            return string.Equals(linked, id, StringComparison.Ordinal) ? InlineCode(id) : linked;
        }

        public string References(IEnumerable<string> ids) => string.Join(", ", ids.Select(Reference));
        private ILookup<(string Kind, string Name), DocDeclarationLinks> Declarations { get; } =
            module.DeclarationLinks.ToLookup(links => (links.Target.Kind, links.Target.Name));

        private DocDeclarationLinks? Current { get; set; }

        public void Declaration(string kind, string name)
        {
            Current = Declarations[(kind, name)].SingleOrDefault();
            if (Current is { } links)
                Builder.Append(Reader?.Anchor(links.Target.Anchor) ?? $"<a id=\"{links.Target.Anchor}\"></a>").Append("\n\n");
        }

        public void PolicyQuestions()
        {
            if (Current is null || module.PolicyQuestions.Count == 0) return;
            var first = true;
            foreach (var item in module.PolicyQuestions.Where(q => q.Rule == Current.Target))
            {
                if (first)
                    Builder.Append("**Generated questions**\n\nAsk the policy owner for the expected result. Each replay shows what the current rule does.\n\n");
                first = false;
                Builder.Append("- ").Append(Reader?.Passage(item.Anchor, "Generated question") ?? Anchor(item.Anchor))
                    .Append("**").Append(EscapeInline(item.Question)).Append("**\n  ")
                    .Append(InlineCode(item.Input))
                    .Append(item.Command is not null && item.Execution == DocExecution.Returned
                        ? " reached " + InlineCode(item.Observed)
                        : " " + DocDecisionExample.OutcomeText(item.Execution, item.Observed, InlineCode))
                    .Append(". Based on ").Append(EvidenceReference(this, item.SourceExample)).Append(".\n");
            }
            if (!first) Builder.Append('\n');
        }

        public bool HasListing => Reader is not null && Current?.Listing is not null;

        public void Listing(string? rule = null) => Reader?.Listing(Builder.Length, Current, rule);

        public void Relationships()
        {
            if (Current is not { } links) return;
            Decisions?.Remaining(this, links.Target.Name);
            if (links.Target.Kind != "function")
                Reader?.Title(Builder.Length, links.Target.Name);
            var start = Builder.Length;
            if (links.UsedBy.Count > 0)
                Builder.Append("**Used by:** ").Append(string.Join(", ", links.UsedBy.Select(n => $"[{n}]({n}.md)"))).Append("\n\n");
            void Write(string label, IReadOnlyList<DocDeclarationTarget> targets)
            {
                if (targets.Count > 0)
                    Builder.Append("**").Append(label).Append(":** ").Append(string.Join(", ", targets.Select(t =>
                        $"[{t.Module}.{t.Name}]({t.Module}.md#{t.Anchor})"))).Append("\n\n");
            }
            Write("Calls", links.Calls);
            Write("Called by Trulic functions", links.CalledBy);
            if (events.TryGetValue((Module, links.Target.Kind, links.Target.Name), out var rows))
                WriteEventLinks(Builder, rows, links.Target);
            if (links.Reads.Count > 0)
                Builder.Append("**Reads constants:** ").Append(string.Join(", ", links.Reads.Select(t =>
                    $"[{t.Module}.{t.Name}]({t.Module}.md#{t.Anchor})"
                    + (ConstantNamed(t) is { Value: { } value } ? $" = `{ValueText(value)}`" : "")))).Append("\n\n");
            Part(start, "contract");
        }

        public ReaderPage.TypeMeaning? Meaning(string spelling) =>
            Reader is null ? null : ReaderPage.Meaning(Current?.Types.SingleOrDefault(t => t.Text == spelling));

        public string FieldType(string spelling)
        {
            var raw = Type(spelling);
            return Meaning(spelling) is { } meaning
                ? $"{char.ToUpperInvariant(meaning.Short[0])}{meaning.Short.Substring(1)} ({raw})" : raw;
        }

        private DocConstant? ConstantNamed(DocDeclarationTarget target) =>
            docs.Modules.FirstOrDefault(m => m.Name == target.Module)?.Constants.FirstOrDefault(c => c.Name == target.Name);

        public string Type(string spelling)
        {
            var type = Current?.Types.SingleOrDefault(t => t.Text == spelling);
            if (Current is not null && type is null)
                throw new InvalidOperationException($"Missing type text for {Current.Target.Module}.{Current.Target.Name}: {spelling}");
            return type is null || type.Parts.All(p => p.Target is null) ? $"`{spelling}`" : string.Concat(type.Parts.Select(p =>
                p.Target is { } t ? $"[{p.Text}]({t.Module}.md#{t.Anchor})" : p.Text.Replace("<", "\\<").Replace(">", "\\>")));
        }

    }

    private static bool HasPrivate(DocModule module) =>
        module.Constants.Any(d => d.Visibility == DocVisibility.Private)
        || module.Types.Any(d => d.Visibility == DocVisibility.Private)
        || module.Traits.Any(d => d.Visibility == DocVisibility.Private)
        || module.Unions.Any(d => d.Visibility == DocVisibility.Private)
        || module.Enums.Any(d => d.Visibility == DocVisibility.Private)
        || module.Errors.Any(d => d.Visibility == DocVisibility.Private)
        || module.Shapes.Any(d => d.Visibility == DocVisibility.Private)
        || module.Entities.Any(d => d.Visibility == DocVisibility.Private)
        || module.Functions.Any(d => d.Visibility == DocVisibility.Private);

    private sealed record DeclarationHeadings(bool Private)
    {
        public static readonly DeclarationHeadings Public = new(false);
        public static readonly DeclarationHeadings PrivateOnes = new(true);

        public bool Shows(DocVisibility visibility) => (visibility == DocVisibility.Private) == Private;

        public void Section(StringBuilder sb, string title)
        {
            if (!Private) sb.Append("## ").Append(title).Append("\n\n");
        }

        public string TypeLead(string keyword) => Private ? "private " + keyword + " " : "";
    }

    private static void WriteTagsSection(StringBuilder sb, IReadOnlyList<DocTag> tags)
    {
        sb.Append("## Tags\n\n");
        WriteTable(sb,
            [("Tag", "-----", false), ("Propagates", ":---------:", false), ("Declares `redacts`", ":----------------:", false), ("Blocks", "--------", true), ("Parameters", "------------", true)],
            [.. tags.Select(t => new[]
            {
                $"`@{t.Name}`",
                t.Propagates ? "yes" : "no",
                t.Redacts ? "yes" : "no",
                t.Blocks.Count == 0 ? null : string.Join(", ", t.Blocks.Select(name => $"`@{name}`")),
                t.Fields.Count == 0 ? null : string.Join(", ", t.Fields.Select(f => $"`{f.Name}: {f.Type}`")),
            })]);
    }

    private static void WriteTable(StringBuilder sb, IReadOnlyList<(string Header, string Rule, bool Optional)> columns,
        IReadOnlyList<IReadOnlyList<string?>> rows)
    {
        var shown = Enumerable.Range(0, columns.Count)
            .Where(column => !columns[column].Optional || rows.Any(row => row[column] is not null))
            .ToList();
        sb.Append('|').Append(string.Concat(shown.Select(column => $" {columns[column].Header} |"))).Append('\n');
        sb.Append('|').Append(string.Concat(shown.Select(column => columns[column].Rule + "|"))).Append('\n');
        foreach (var row in rows)
            sb.Append('|').Append(string.Concat(shown.Select(column => $" {row[column] ?? "—"} |"))).Append('\n');
        sb.Append('\n');
    }

    private static void WriteConstantsSection(Page page, DeclarationHeadings headings, List<DocConstant> constants)
    {
        var sb = page.Builder;
        headings.Section(sb, "Constants");
        foreach (var c in constants)
        {
            page.Declaration("const", c.Name);
            sb.Append("### `").Append(FormatTagPrefix(c.Tags)).Append(headings.TypeLead("const")).Append(c.Name).Append("`\n\n");
            page.Relationships();
            WriteDoc(page, c.Docs);
            sb.Append("**Type:** ").Append(page.Type(c.Type)).Append("\n\n");
            if (c.Value is { } value)
                sb.Append("**Value:** `").Append(ValueText(value)).Append("`\n\n");
            if (c.Value is not { } shown || ValueText(shown) != ValueText(c.Definition))
                sb.Append("**Defined as:** `").Append(ValueText(c.Definition)).Append("`\n\n");
        }
    }

    private static void WriteTypesSection(Page page, DeclarationHeadings headings, List<DocTypeAlias> types)
    {
        var sb = page.Builder;
        headings.Section(sb, "Types");
        foreach (var t in types)
        {
            page.Declaration("alias", t.Name);
            sb.Append("### `").Append(headings.TypeLead("type")).Append(t.Name).Append("`\n\n");
            page.Relationships();
            WriteDoc(page, t.Docs);
            if (page.Meaning(t.BaseType) is { } meaning)
                sb.Append(meaning.Description).Append(" (").Append(page.Type(t.BaseType)).Append(")\n\n");
            else
                sb.Append("**Base type:** ").Append(page.Type(t.BaseType)).Append("\n\n");
            if (t.Checks.Count > 0)
            {
                sb.Append("**Constraints:**\n\n");
                foreach (var check in t.Checks)
                    WriteCheckClauseBullet(page, check);
                sb.Append('\n');
            }
            if (t.Verifications.Count > 0)
            {
                var examples = sb.Length;
                sb.Append(page.Reader is null ? "**Verified construction:**\n\n" : "**Construction examples**\n\n");
                WriteVerifications(page, t.Verifications, DocEvidenceLinks.Base("types", t.Name));
                sb.Append('\n');
                page.Reader?.Examples(examples, sb.Length, t.Verifications, DocEvidenceLinks.Base("types", t.Name), true);
            }
            WriteEvidence(page, t.Name);
            page.Listing();
        }
    }

    private static void WriteCheckClauseBullet(Page page, DocCheck check)
    {
        var sb = page.Builder;
        sb.Append("- ");
        var id = check.Anchor.Substring(1);
        if (page.Reader is { } reader)
            sb.Append(reader.Passage(id, "Check"));
        if (check.Label is not null)
        {
            if (page.Reader is not null) sb.Append("Author label · ");
            else sb.Append($"<a id=\"{id}\"></a>");
            sb.Append(InlineCode(check.Label)).Append(' ');
        }
        sb.Append(InlineCode(check.Condition)).Append(" rejects ").Append(InlineCode(check.Rejects));
        sb.Append(page.Decisions?.At(page, check.DecisionTarget));
        if (check.Because is not null)
        {
            if (page.Reader is not null) sb.Append(" · Author’s reason");
            sb.Append(" — ").Append(page.Link(check.Because));
        }
        sb.Append('\n');
    }

    private static void WriteTraitsSection(Page page, DeclarationHeadings headings, List<DocTrait> traits)
    {
        var sb = page.Builder;
        headings.Section(sb, "Traits");
        foreach (var t in traits)
        {
            page.Declaration("trait", t.Name);
            sb.Append("### `").Append(headings.TypeLead("trait")).Append(t.Name).Append("`\n\n");
            page.Relationships();
            WriteDoc(page, t.Docs);
            if (t.Fields.Count > 0)
                WriteFieldsTable(page, t.Fields);
            page.Listing();
        }
    }

    private static void WriteEvidence(Page page, string declaration, DocFunction? function = null)
    {
        var owners = page.Owners[(function is not null, page.Module + "." + declaration)].ToList();
        if (owners.Count == 0)
            return;
        var sb = page.Builder;
        var start = sb.Length;
        if (function is not null)
        {
            foreach (var owner in owners)
                WriteFigure(sb, owner.Evidence!);
        }
        else
        {
            sb.Append("**Evidence:**\n\n");
            foreach (var owner in owners)
                sb.Append("- ").Append(owner switch
                {
                    { Name: null } => "checks",
                    { Kind: DocOutcomeOwnerKind.Facts } => $"`{owner.Name}` facts",
                    _ => $"`{owner.Name}`",
                }).Append(": ").Append(owner.Evidence!.Summary).Append('\n');
            sb.Append('\n');
        }
        if (page.Reader is { } reader)
        {
            reader.Fold(start, sb.Length, "Coverage and complexity", "coverage");
            reader.Mutations(sb.Length, owners, function);
        }
        else
            WriteCatches(page, owners);
    }

    private static void WriteCatches(Page page, List<DocOutcomeOwner> owners)
    {
        var wrote = false;
        foreach (var variant in owners.SelectMany(owner => owner.Evidence!.Variants ?? [])
            .Where(variant => variant.CaughtBy is { Count: > 0 } || variant.Verdict == DocMutationVerdict.Indistinguishable).Distinct())
        {
            if (variant.Verdict == DocMutationVerdict.Indistinguishable)
            {
                page.Builder.Append("- The checks missed a change · ").Append(InlineCode(variant.Edit));
                if (variant.Draft is { } draft)
                    page.Builder.Append(" · What result does the policy require? ").Append(InlineCode(draft));
                page.Builder.Append('\n');
                wrote = true;
                continue;
            }
            var links = variant.CaughtBy!.Where(row => page.Links.Find(row) is not null)
                .Select(row => $"{InlineCode(row.Target)} {EvidenceReference(page, row)}").ToList();
            if (links.Count == 0) continue;
            page.Builder.Append("- ").Append(InlineCode(variant.Edit)).Append(" (occurrence ").Append(variant.Occurrence)
                .Append(") caught by ").Append(string.Join(", ", links)).Append('\n');
            wrote = true;
        }
        if (wrote) page.Builder.Append('\n');
    }

    private static void WriteFigure(StringBuilder sb, DocOwnerEvidence evidence) =>
        sb.Append("**Evidence:** ").Append(evidence.CoverageSummary)
          .Append("\n\n**Mutation:** ").Append(DocMutationCounts.Describe(evidence.Mutation)).Append("\n\n");

    private static void WriteUnionsSection(Page page, DeclarationHeadings headings, List<DocUnion> unions)
    {
        var sb = page.Builder;
        headings.Section(sb, "Unions");
        foreach (var u in unions)
        {
            page.Declaration("union", u.Name);
            sb.Append("### `").Append(headings.TypeLead("union")).Append(WithTypeParams(u.Name, u.TypeParams)).Append("`\n\n");
            page.Relationships();
            WriteDoc(page, u.Docs);
            foreach (var typeCase in u.Cases.Where(c => c.Kind == DocUnionCaseKind.Type))
                sb.Append("- **`").Append(typeCase.Name).Append("`** _(type case: ")
                  .Append(page.Type(typeCase.Type!)).Append(")_\n");
            WriteVariantList(page, u.Variants);
            if (u.Lifecycle is { } lifecycle)
                WriteLifecycleSection(page, lifecycle);
            if (u.TransitionGraph is { } graph)
                WriteTransitions(page, graph, u.TransitionCoverage, DocEvidenceLinks.Base("unions", u.Name));
            WriteEvidence(page, u.Name);
            page.Listing();
        }
    }

    private static void WriteEnumsSection(Page page, DeclarationHeadings headings, List<DocEnumeration> enums)
    {
        var sb = page.Builder;
        headings.Section(sb, "Enums");
        foreach (var en in enums)
        {
            page.Declaration("enum", en.Name);
            sb.Append("### `").Append(headings.TypeLead("enum")).Append(en.Name).Append("`\n\n");
            page.Relationships();
            WriteDoc(page, en.Docs);
            WriteTable(sb,
                [("Member", "---", false), ("Value", "---", false), ("Wire string", "---", false), ("Description", "---", true)],
                [.. en.Members.Select(member => new[]
                {
                    $"`{member.Name}`",
                    member.Value.ToString(CultureInfo.InvariantCulture),
                    $"`{EscapePipe(member.WireString)}`",
                    member.Docs is null ? null : EscapePipe(FlattenWhitespace(member.Docs)),
                })]);
            page.Listing();
        }
    }

    private static string WithTypeParams(string name, IReadOnlyList<string> typeParams) =>
        typeParams.Count == 0 ? name : $"{name}<{string.Join(", ", typeParams)}>";

    private static void WriteErrorsSection(Page page, DeclarationHeadings headings, List<DocError> errors)
    {
        var sb = page.Builder;
        headings.Section(sb, "Errors");
        foreach (var e in errors)
        {
            page.Declaration("error", e.Name);
            sb.Append("### `").Append(headings.TypeLead("error")).Append(e.Name).Append("`\n\n");
            page.Relationships();
            WriteDoc(page, e.Docs);
            WriteVariantList(page, e.Variants);
            page.Listing();
        }
    }

    private static void WriteShapesSection(Page page, DeclarationHeadings headings, List<DocShape> shapes)
    {
        var sb = page.Builder;
        headings.Section(sb, "Shapes");
        foreach (var s in shapes)
        {
            page.Declaration("shape", s.Name);
            sb.Append("### `").Append(headings.TypeLead("shape")).Append(WithTypeParams(s.Name, s.TypeParams)).Append("`\n\n");
            page.Relationships();
            WriteDoc(page, s.Docs);
            WriteTypeLevelTags(sb, s.Tags);
            if (s.Traits.Count > 0)
                sb.Append("**Implements:** ").Append(string.Join(", ", s.Traits.Select(page.Type))).Append("\n\n");
            var fields = sb.Length;
            if (s.Fields.Count > 0)
                WriteFieldsTable(page, s.Fields);
            if (s.TransitionGraph is not null) page.Reader?.Fold(fields, sb.Length, "Fields");
            if (s.Checks.Count > 0)
                WriteInvariantsSection(page, s.Checks);
            WriteImplementBlocks(sb, s.ImplementBlocks);
            var examples = sb.Length;
            if (s.Examples.Count > 0)
                WriteExamplesSection(sb, s.Examples);
            page.Reader?.Fold(examples, sb.Length, s.Examples.Count == 1 ? $"Named example · {s.Examples[0].Name}" : "Named examples");
            if (s.Lifecycle is { } lifecycle)
                WriteLifecycleSection(page, lifecycle);
            if (s.TransitionGraph is { } graph)
                WriteTransitions(page, graph, s.TransitionCoverage, DocEvidenceLinks.Base("shapes", s.Name));
            WriteEvidence(page, s.Name);
            page.Listing();
        }
    }

    private static void WriteEntitiesSection(Page page, DeclarationHeadings headings, List<DocEntity> entities)
    {
        var sb = page.Builder;
        headings.Section(sb, "Entities");
        foreach (var e in entities)
        {
            page.Declaration("entity", e.Name);
            sb.Append("### `").Append(headings.TypeLead("entity")).Append(WithTypeParams(e.Name, e.TypeParams)).Append("`\n\n");
            page.Relationships();
            WriteDoc(page, e.Docs);
            WriteTypeLevelTags(sb, e.Tags);
            if (e.Traits.Count > 0)
                sb.Append("**Implements:** ").Append(string.Join(", ", e.Traits.Select(page.Type))).Append("\n\n");
            var identity = sb.Length;
            if (e.IdentityFields.Count > 0)
                sb.Append("**Identity:** ").Append(string.Join(", ", e.IdentityFields.Select(id => $"`{id}`"))).Append("\n\n");
            page.Part(identity, "contract");
            var fields = sb.Length;
            if (e.Fields.Count > 0)
                WriteFieldsTable(page, e.Fields);
            if (e.TransitionGraph is not null) page.Reader?.Fold(fields, sb.Length, "Fields");
            if (e.Checks.Count > 0)
                WriteInvariantsSection(page, e.Checks);
            WriteImplementBlocks(sb, e.ImplementBlocks);
            var examples = sb.Length;
            if (e.Examples.Count > 0)
                WriteExamplesSection(sb, e.Examples);
            page.Reader?.Fold(examples, sb.Length, e.Examples.Count == 1 ? $"Named example · {e.Examples[0].Name}" : "Named examples");
            if (e.Lifecycle is { } lifecycle)
                WriteLifecycleSection(page, lifecycle);
            if (e.TransitionGraph is { } graph)
                WriteTransitions(page, graph, e.TransitionCoverage, DocEvidenceLinks.Base("entities", e.Name));
            WriteEvidence(page, e.Name);
            page.Listing();
        }
    }

    private static void WriteTypeLevelTags(StringBuilder sb, IReadOnlyList<DocTagUse> tags)
    {
        if (tags.Count == 0) return;
        sb.Append("**Tags:** ")
          .Append(string.Join(" ", tags.Select(t => $"`{t.Text}`")))
          .Append("\n\n");
    }

    private static void WriteImplementBlocks(StringBuilder sb, IReadOnlyList<DocImplementBlock> blocks)
    {
        if (blocks.Count == 0) return;
        sb.Append("**Trait mappings:**\n\n");
        foreach (var block in blocks)
            foreach (var m in block.Mappings)
                sb.Append("- `").Append(block.Trait).Append('.').Append(m.TraitField)
                  .Append("` ← `").Append(m.Source).Append("`\n");
        sb.Append('\n');
    }

    private static void WriteInvariantsSection(Page page, IReadOnlyList<DocCheck> checks)
    {
        page.Builder.Append("**Invariants:**\n\n");
        foreach (var check in checks)
            WriteCheckClauseBullet(page, check);
        page.Builder.Append('\n');
    }

    private static string FormatTagPrefix(IReadOnlyList<DocTagUse> tags) =>
        string.Concat(tags.Select(t => t.Text + " "));

    private static void WriteTrustSection(StringBuilder sb, IReadOnlyList<TrustEntry> entries)
    {
        sb.Append("## Trust\n\n");
        if (entries.Count == 0)
        {
            sb.Append("No trust entries.\n\n");
            return;
        }
        sb.Append("| Kind | Declaration | Rests on | Reason |\n");
        sb.Append("|------|-------------|----------|--------|\n");
        foreach (var entry in entries)
        {
            sb.Append("| ").Append(entry.Kind.Label())
              .Append(" | `").Append(entry.Declaration).Append('`')
              .Append(" | ").Append(InlineCode(TableCell(entry.Subject)))
              .Append(" | ").Append(entry.Reason is null ? "_none stated_" : TableCell(entry.Reason))
              .Append(" |\n");
        }
        sb.Append('\n');
    }

    private static string TableCell(string text) =>
        EscapePipe(text.Replace("\r", "").Replace("\n", " "));

    private static void WriteFunctionsSection(Page page, DeclarationHeadings headings, List<DocFunction> functions)
    {
        var sb = page.Builder;
        headings.Section(sb, "Functions");
        foreach (var f in functions)
        {
            page.Declaration("function", f.Name);
            var paramList = string.Join(", ", f.Params.Select(p => $"{EscapeInline(p.Name)}: {FormatTagPrefix(p.Tags)}{page.Type(p.Type)}"));
            var returnPart = $"{FormatTagPrefix(f.ReturnTags)}{page.Type(f.Returns)}";
            var visibilityPrefix = f.Visibility switch
            {
                DocVisibility.Public when f.Kind == DocFunctionKind.Extern => "public ",
                DocVisibility.Private => "private ",
                _ => "",
            };
            sb.Append("### `").Append(visibilityPrefix).Append(DocJson.NameOf(f.Kind)).Append(' ')
              .Append(f.Name).Append("`(").Append(paramList).Append("): ").Append(returnPart).Append("\n\n");

            page.Reader?.Function(sb.Length, f);
            if (page.Reader is not null) WriteTypeGuide(page, f);
            if (f.Visibility == DocVisibility.Internal)
                sb.Append("_(internal — not host-callable)_\n\n");

            if (page.Reader is null) WriteDoc(page, f.Docs);

            WriteTypeLevelTags(sb, f.Tags);
            if (f.Protected is { } hidden)
            {
                sb.Append("**Implementation protected.**\n\n");
                if (page.Reader is { } guide)
                    guide.ProtectedResults(sb.Length, hidden);
                else
                {
                    WriteCounts("Examples", hidden.Examples);
                    WriteCounts("Claims about all inputs", hidden.ForallClaims);
                }

                void WriteCounts(string label, IReadOnlyList<DocResultCount> counts)
                {
                    if (counts.Count > 0)
                        sb.Append("**").Append(label).Append(":** ").Append(string.Join(" · ",
                            counts.Select(c => $"{c.Count} {c.Result.Label()}"))).Append("\n\n");
                }
            }
            else if (f.Kind != DocFunctionKind.Extern && f.Rule is null)
                sb.Append("_The guide omits the function body. See the signature and verification evidence._\n\n");

            foreach (var operation in f.Operations)
                sb.Append('`').Append(operation.Name).Append("` ").Append(operation.Behavior).Append("\n\n");

            if (f.ReachesExtern)
                sb.Append("_Reaches an `extern`: a `verify … forall` claim on this function cannot be proven (TRULIC3013); use `verify` rows._\n\n");

            // #1046: what the domain relies on in an extern's host implementation.
            if (f.Because is { } because)
            {
                var start = sb.Length;
                sb.Append("**Trusted because:** ").Append(because.Replace("\r", "").Replace("\n", " ")).Append("\n\n");
                page.Reader?.Author(start, sb.Length, "Author’s reason for trust", page.DeclarationPassage("because"));
            }

            if (f.Rejects is { } rejects)
                sb.Append("**Rejects:** ").Append(f.RejectsChannels.Count > 0
                    ? string.Join(" | ", f.RejectsChannels.Select(page.Type)) : page.Type(rejects)).Append("\n\n");

            if (page.Reader is null && f.Capabilities.Count > 0)
                sb.Append("**Uses capabilities:** ")
                  .Append(string.Join(", ", f.Capabilities.Select(c => $"`{c}`")))
                  .Append("\n\n");

            if (f.Checks.Count > 0)
            {
                sb.Append("**Preconditions:**\n\n");
                foreach (var check in f.Checks)
                    WriteCheckClauseBullet(page, check);
                sb.Append('\n');
            }

            if (f.Fulfills.Count > 0)
                sb.Append("**Fulfills:** ").Append(page.References(f.Fulfills)).Append("\n\n");

            var ruleAnchor = DocEvidenceLinks.Base("functions", f.Name) + "/rule";
            var listedRule = false;
            if (f.Rule is { } rule)
            {
                var owner = page.Module + "." + f.Name;
                var compact = f.Capabilities.Count == 0 && rule is DocRule.Conditional { Steps.Count: 0, Test: not null } decision && page.Labels(owner) is not null
                    && page.Reader?.Decision(sb.Length, decision, f, page.Owners[(true, owner)], ruleAnchor) == true;
                listedRule = page.HasListing && rule is DocRule.Source;
                // A listing that is the only rule stands where the rule stands, before the examples (#1946).
                if (listedRule) page.Listing(ruleAnchor);
                if (!compact && !listedRule)
                {
                    var start = sb.Length;
                    WriteRule(page, rule, owner);
                    if (rule is DocRule.Table or DocRule.Cases or DocRule.Conditional)
                        page.Part(start, "decision", (ruleAnchor, "Rule"));
                    else if (rule is DocRule.Formula { Steps.Count: 0 } && f.Verifications.Count > 0 && !page.HasListing)
                        page.Reader?.Fold(start, sb.Length, "Exact formula", passage: (ruleAnchor, "Rule"));
                    else
                        page.Part(start, "rule", (ruleAnchor, "Rule"));
                }
            }

            page.Relationships();

            if (f.Verifications.Count > 0)
            {
                var examples = sb.Length;
                sb.Append(page.Reader is null ? "**Verified behaviors:**\n\n" : "**Examples**\n\n");
                WriteVerifications(page, f.Verifications, DocEvidenceLinks.Base("functions", f.Name));
                sb.Append('\n');
                page.Reader?.Examples(examples, sb.Length, f.Verifications, DocEvidenceLinks.Base("functions", f.Name),
                    f.Capabilities.Count > 0 || f.Rule is DocRule.Formula or DocRule.Source, f.Params);
            }

            page.PolicyQuestions();
            if (f.Callers is { Quotes.Count: > 0 } callers)
            {
                var start = sb.Length;
                sb.Append("**Verified through callers:** ").Append(callers.Summary).Append("\n\n");
                foreach (var quote in callers.Quotes)
                    sb.Append("- `").Append(quote).Append("`\n");
                sb.Append('\n');
                page.Part(start, "callers");
            }

            if (f.ForallClaims.Count > 0)
                WriteForallSection(page, f.ForallClaims, DocEvidenceLinks.Base("functions", f.Name));

            WriteDiscoveredLimits(page, f.DiscoveredLimits);
            WriteEvidence(page, f.Name, f);
            if (!listedRule) page.Listing();
            if (page.Reader is not null) WriteDoc(page, f.Docs);
        }
    }

    private static void WriteRule(Page page, DocRule rule, string owner)
    {
        var sb = page.Builder;
        var measured = page.Links.Measured(owner);
        var labels = rule is DocRule.Conditional { Test: not null } ? page.Labels(owner) : null;
        if (rule.Steps.Count > 0)
        {
            sb.Append("**Calculations**\n\n");
            foreach (var step in rule.Steps)
            {
                var name = step.Type is null ? step.Name : step.Name + ": " + step.Type;
                sb.Append("- ").Append(InlineCode(name)).Append(" = ").Append(CodeSpan(step.Value)).Append('\n');
            }
            sb.Append('\n');
        }
        switch (rule)
        {
            case DocRule.Formula { Text: var text } when !ValueText(text).Contains('\n'):
                sb.Append("**Rule:** ").Append(InlineCode(ValueText(text))).Append("\n\n");
                break;
            case DocRule.Formula formula:
                sb.Append("**Rule:**\n\n");
                WriteCode(sb, ValueText(formula.Text));
                break;
            case DocRule.Conditional conditional
                when ValueText(conditional.Condition).Contains('\n')
                    || ValueText(conditional.Then).Contains('\n')
                    || ValueText(conditional.Else).Contains('\n'):
                sb.Append(page.Reader is null ? "**Rule:** conditional\n\n" : "**Decision**\n\n");
                var heading = labels is null ? "**when**" : $"{labels.WhenTrue} ({CodeSpan(conditional.Condition)})";
                WriteConditionalBranch(sb, page, heading, labels is null ? conditional.Condition : null,
                    conditional.Then, conditional.ThenOutcome, measured);
                WriteConditionalBranch(sb, page, labels?.WhenFalse ?? "_otherwise_", condition: null, conditional.Else, conditional.ElseOutcome, measured);
                if (!measured)
                    sb.Append("_No run joined these outcomes to examples._\n\n");
                break;
            case DocRule.Conditional conditional:
                sb.Append(page.Reader is null ? "**Rule:** conditional\n\n" : "**Decision**\n\n");
                WriteTable(sb,
                    [("when", "---", false), ("result", "---", false), ("shown by", "---", true)],
                    [
                        [labels is null ? CodeCell(conditional.Condition) : $"{labels.WhenTrue} ({CodeCell(conditional.Condition)})", CodeCell(conditional.Then), measured ? ShownBy(page, conditional.ThenOutcome) : null],
                        [labels?.WhenFalse ?? "_otherwise_", CodeCell(conditional.Else), measured ? ShownBy(page, conditional.ElseOutcome) : null],
                    ]);
                if (!measured)
                    sb.Append("_No run joined these outcomes to examples._\n\n");
                break;
            case DocRule.Table table:
                sb.Append("**Rule:** decision table\n\n");
                WriteTable(sb,
                    [.. table.Columns.Select(column => (CodeCell(column), "---", false)), ("result", "---", false), ("shown by", "---", true)],
                    [.. table.Rows.Select(row => (IReadOnlyList<string?>)
                        [.. row.Cells.Select(CodeCell), CodeCell(row.Result), measured ? ShownBy(page, row.Outcome) : null])]);
                if (!measured)
                    sb.Append("_No run joined these rows to examples._\n\n");
                break;
            case DocRule.Cases cases:
                if (cases.IsFold)
                    sb.Append("**Rule:** fold ").Append(CodeSpan(cases.Subject))
                        .Append(". Each child gives its result before the parent uses it.\n\n");
                else
                    sb.Append("**Rule:** cases of ").Append(CodeSpan(cases.Subject)).Append("\n\n");
                WriteTable(sb,
                    [("case", "---", false), ("when", "---", true), ("result", "---", false), ("shown by", "---", true)],
                    [.. cases.Arms.Select(arm => new[]
                    {
                        CodeCell(arm.Pattern),
                        arm.Guard is null ? null : CodeCell(arm.Guard),
                        CodeCell(arm.Result),
                        measured ? ShownBy(page, arm.Outcome) : null,
                    })]);
                if (!measured)
                    sb.Append("_No run joined these cases to examples._\n\n");
                break;
            case DocRule.Source source:
                if (page.Reader is null) sb.Append("**Rule:**\n\n");
                sb.Append(MarkdownHtml.SourceOpen).Append("\n\n");
                WriteCode(sb, ValueText(source.Body));
                sb.Append(MarkdownHtml.SourceClose).Append("\n\n");
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(rule), rule, "not a rule");
        }
    }

    private static void WriteConditionalBranch(
        StringBuilder sb,
        Page page,
        string heading,
        DocValue? condition,
        DocValue result,
        DocOutcomeId outcome,
        bool measured)
    {
        var shownBy = measured && page.Reader is null ? $" — shown by {ShownBy(page, outcome)}" : string.Empty;
        if (condition is null)
        {
            sb.Append(heading).Append(shownBy).Append(":\n\n");
        }
        else
        {
            var condText = ValueText(condition);
            if (condText.Contains('\n'))
            {
                sb.Append(heading).Append(shownBy).Append(":\n\n");
                WriteCode(sb, condText);
                sb.Append("Result:\n\n");
            }
            else
            {
                sb.Append(heading).Append(' ').Append(InlineCode(condText)).Append(shownBy).Append(":\n\n");
            }
        }

        var resultText = ValueText(result);
        if (resultText.Contains('\n'))
            WriteCode(sb, resultText);
        else
            sb.Append(InlineCode(resultText)).Append("\n\n");
        if (measured && page.Reader is not null)
            sb.Append(ShownBy(page, outcome, standalone: true)).Append("\n\n");
    }

    private static string CodeCell(DocValue value) => CodeSpan(value, tableCell: true);

    private static string CodeSpan(DocValue value, bool tableCell = false)
    {
        var text = Formatter.JoinLines(ValueText(value));
        return InlineCode(tableCell ? EscapePipe(text) : text);
    }

    private static string InlineCode(string text)
    {
        var longest = Regex.Matches(text, "`+").Cast<Match>().Select(run => run.Length).DefaultIfEmpty(0).Max();
        var delim = new string('`', longest + 1);
        var needsPad = text.Length > 0 && (text[0] == '`' || text[text.Length - 1] == '`'
            || (text[0] == ' ' && text[text.Length - 1] == ' ' && text.Trim().Length > 0));
        return needsPad ? $"{delim} {text} {delim}" : $"{delim}{text}{delim}";
    }

    private static void WriteCode(StringBuilder sb, string code)
    {
        var longest = Regex.Matches(code, "`+").Cast<Match>().Select(run => run.Length).DefaultIfEmpty(0).Max();
        var fence = new string('`', Math.Max(3, longest + 1));
        sb.Append(fence).Append("trulic\n").Append(code).Append('\n').Append(fence).Append("\n\n");
    }

    private static string ShownBy(Page page, DocOutcomeId outcome, bool standalone = false)
    {
        var evidence = page.Links.Outcome(outcome);
        if (page.Reader is { } reader)
            return reader.ShownBy(page.Module, evidence, standalone);
        if (evidence is null)
            return "no outcome recorded";
        var rows = evidence.References.Where(reference => reference.Kind == DocEvidenceReferenceKind.Row)
            .Select(reference => EvidenceReference(page, reference)).ToList();
        var claims = evidence.References.Where(reference => reference.Kind != DocEvidenceReferenceKind.Row)
            .Select(reference => EvidenceReference(page, reference)).ToList();
        var shown = rows.Count > 0
            ? string.Join(", ", rows)
            : evidence.Evidence == DocCoverageKind.Dead ? "no row; proved unreachable" : "no row";
        return claims.Count == 0 ? shown : shown + "; " + string.Join(", ", claims);
    }

    private static void WriteVerifications(Page page, IReadOnlyList<DocVerification> verifications, string anchorBase)
    {
        var sb = page.Builder;
        for (var block = 0; block < verifications.Count; block++)
        {
            var v = verifications[block];
            sb.Append("- ");
            if (page.Reader is { } reader)
                sb.Append(reader.Passage(DocEvidenceLinks.BlockAnchor(anchorBase, block), "Examples", v.Result));
            page.Label(v.Name);
            sb.Append(page.Decisions?.At(page, v.DecisionTarget));
            AppendDocSummary(sb, v.Docs);
            if (v.Because is { } reason) sb.Append(" — because ").Append(EscapeInline(reason));
            if (v.Result is ClaimResult.Verified && v.Assertions.Any(a => a.Example?.Result is not ClaimResult.Verified))
                sb.Append(" _[").Append(page.BadgeMark).Append(v.Result.Label()).Append("]_ — block only");
            else
                AppendResult(page, v.Result);
            if (v.Fulfills.Count > 0)
                sb.Append(" — fulfills ").Append(page.References(v.Fulfills));
            sb.Append('\n');
            for (var row = 0; row < v.Assertions.Count; row++)
            {
                var assertion = v.Assertions[row];
                var startBadge = assertion.StartKind switch
                {
                    "initial" => " _(starts in `init`)_",
                    "demonstrated" => " _(demonstrated sequence)_",
                    "assumed" => " _(assumed start)_",
                    _ => "",
                };
                var anchor = DocEvidenceLinks.RowAnchor(anchorBase, block, row);
                sb.Append("  - ").Append(page.Reader?.Example(anchor, assertion) ?? page.AnchorAt(anchor));
                if (assertion.History is { } history)
                    sb.Append("Step ").Append(history.Step).Append(" · ");
                sb.Append(FormatVerifyAssertion(assertion)).Append(assertion.History is { Step: > 1 } ? "" : startBadge);
                foreach (var cap in assertion.Capabilities)
                    if (cap.VerificationDefault is { } value)
                        sb.Append(" · ").Append(InlineCode(cap.Name)).Append(" verification default ").Append(InlineCode(value));
                    else if (cap.Input is null)
                        sb.Append(" · ").Append(InlineCode(cap.Name)).Append(" omitted");
                if (assertion.Example is { Result: not ClaimResult.NotRun } example)
                {
                    sb.Append(" _[").Append(page.BadgeMark).Append(example.Result.Label()).Append("]_");
                    var execution = example.Execution switch
                    {
                        DocExecution.Returned when example.Observed is DocValue.Shown value => $"— returned {InlineCode(value.Text)}",
                        DocExecution.Returned => "— returned a value",
                        DocExecution.Rejected => "— rejected",
                        DocExecution.Threw => "— threw an exception",
                        _ => "— execution unknown",
                    };
                    sb.Append(' ').Append(execution);
                }
                sb.Append(page.Decisions?.At(page, assertion.DecisionTarget));
                sb.Append('\n');
                if (page.Reader is null && assertion.History?.Observation is { } step)
                    sb.Append("    - ").Append(InlineCode(RouteText.Description(step, assertion))).Append('\n');
                AppendChecks(sb, assertion);
            }
        }
    }

    /// <summary>A line under a row that names what it compares, when that is more than its whole result.</summary>
    private static void AppendChecks(StringBuilder sb, DocAssertion assertion)
    {
        if (ChecksText(assertion) is { } text)
            sb.Append("    - ").Append(text).Append('\n');
    }

    internal static string? ChecksText(DocAssertion assertion)
    {
        // A check of the whole result or the rejection member says what the row text says.
        if (assertion.Checks.All(check => check.Path is "result" or "rejection"))
            return null;
        return "checks " + string.Join(", ", assertion.Checks.Select(check => InlineCode(check.Path) + check.By switch
        {
            DocRowCheckKind.Identity => " (identity)",
            DocRowCheckKind.Predicate => " (predicate)",
            DocRowCheckKind.Member => " (member)",
            DocRowCheckKind.Events => " (count, order and cases)",
            DocRowCheckKind.NotChecked => " not checked",
            _ => "",
        }));
    }

    private static void WriteForallSection(Page page, IReadOnlyList<DocForallClaim> claims, string anchorBase)
    {
        var sb = page.Builder;
        var start = sb.Length;
        sb.Append("**Claims about all inputs:**\n\n");
        for (var index = 0; index < claims.Count; index++)
        {
            var claim = claims[index];
            var claimAnchor = DocEvidenceLinks.ClaimAnchor(anchorBase, index);
            sb.Append("- ").Append(page.Reader?.Passage(claimAnchor, "Claim", claim.Result) ?? page.AnchorAt(claimAnchor));
            page.Label(claim.Name);
            sb.Append(page.Decisions?.At(page, claim.DecisionTarget));
            AppendDocSummary(sb, claim.Docs);
            if (claim.Because is { } reason) sb.Append(" — because ").Append(EscapeInline(reason));
            AppendResult(page, claim.Result);
            sb.Append(" — ").Append(InlineCode(claim.Scope));
            if (claim.Fulfills.Count > 0)
                sb.Append(" — fulfills ").Append(page.References(claim.Fulfills));
            sb.Append('\n');
            foreach (var call in claim.NarrowedBy)
                sb.Append($"  - Row {call.Row} excludes inputs that {InlineCode(call.Target)} rejects (line {call.Line}, column {call.Column}).\n");
            if (claim.Result is ClaimResult.Proven { Assumptions: { } assumptions })
                sb.Append("  - Assumption evidence: ").Append(assumptions).Append('\n');
            foreach (var assertion in claim.Assertions)
            {
                sb.Append("  - ").Append(FormatVerifyAssertion(assertion));
                sb.Append(page.Decisions?.At(page, assertion.DecisionTarget));
                sb.Append('\n');
                AppendChecks(sb, assertion);
            }
        }
        sb.Append('\n');
        if (claims.All(claim => claim.Result is ClaimResult.Proven))
            page.Reader?.Fold(start, sb.Length, "Proofs and their scope", "proofs");
        else
            page.Part(start, "open-claims");
    }

    private static void WriteDiscoveredLimits(Page page, IReadOnlyList<DocDiscoveredLimit> limits)
    {
        if (limits.Count == 0) return;
        var sb = page.Builder;
        var start = sb.Length;
        if (page.Reader is null) sb.Append("**Discovered limits**\n\n");
        sb.Append(limits.Count == 1 ? "Trulic found this limit in the current code. The author does not require it.\n\n"
            : "Trulic found these limits in the current code. The author does not require them.\n\n");
        foreach (var limit in limits)
            sb.Append("- Every result is ").Append(EscapeInline(limit.Text)).Append(".\n");
        var inputs = limits.Min(limit => limit.CheckedInputs);
        sb.Append("\n_Proven for every input that the rule accepts, and checked by running ")
          .Append(limits.All(limit => limit.CheckedInputs == inputs) ? "" : "at least ")
          .Append(inputs == 1 ? "1 input" : inputs + " inputs")
          .Append(". This does not show that any input reaches ")
          .Append(EscapeInline(string.Join(" or ", limits.Select(limit => limit.Name)))).Append("._\n\n");
        page.Reader?.Fold(start, sb.Length, "Discovered limits", "discovered");
    }

    private static void AppendResult(Page page, ClaimResult result)
    {
        var sb = page.Builder;
        sb.Append(" _[").Append(page.BadgeMark).Append(result.Label()).Append("]_");
        var scope = ClaimScopePolicyFunctions.Describe(result is ClaimResult.Sampled ? "sampled" : result.Label());
        if (scope.Length > 0)
            sb.Append(" — ").Append(scope);
    }

    internal static string ValueText(DocValue value) => value switch
    {
        DocValue.Shown shown => shown.Text,
        DocValue.Redacted => "[redacted]",
        _ => throw new ArgumentOutOfRangeException(nameof(value), value, "not a value"),
    };

    private static void AppendDocSummary(StringBuilder sb, string? docs)
    {
        if (docs is not null)
            sb.Append(" — ").Append(FlattenWhitespace(docs));
    }

    private static void WriteDoc(Page page, string? docs)
    {
        if (docs is null) return;
        var start = page.Builder.Length;
        page.Builder.Append(docs).Append("\n\n");
        page.Reader?.Author(start, page.Builder.Length, "Author’s description", page.DeclarationPassage("description"));
    }

    private static void WriteTypeGuide(Page page, DocFunction function)
    {
        var result = page.Meaning(function.Returns);
        var inputs = function.Params.Select(p => (p.Name, p.Type, Hint: page.Meaning(p.Type))).ToList();
        if (result is null && inputs.All(p => p.Hint is null)) return;

        var start = page.Builder.Length;
        var lead = inputs switch
        {
            [] => "No parameters",
            [var p] when p.Hint is not null => ReaderPage.Caption(p.Name) + " · " + p.Hint.Short,
            [_] => "1 input",
            _ => $"{inputs.Count} inputs",
        };
        var label = lead + " → " + (result?.Short ?? function.Returns);
        var values = inputs.Select(p => (Name: EscapeInline(ReaderPage.Caption(p.Name)), p.Type, p.Hint))
            .Append((Name: "Return value", Type: function.Returns, Hint: result));
        WriteTable(page.Builder,
            [("Value", "-----", false), ("Type", "----", false)],
            [.. values.GroupBy(p => p.Type, StringComparer.Ordinal).Select(group => new[]
            {
                string.Join(", ", group.Select(p => p.Name)),
                group.First().Hint is { } hint ? $"{hint.Description} ({page.Type(group.Key)})" : page.Type(group.Key),
            })]);
        page.Reader!.Fold(start, page.Builder.Length, label, "kinds");
    }

    private static void WriteFieldsTable(Page page, IReadOnlyList<DocField> fields) =>
        WriteTable(page.Builder,
            [("Field", "-------", false), ("Type", "------", false), ("Tags", "------", true), ("Description", "-------------", true)],
            [.. fields.Select(f => new[]
            {
                $"`{f.Name}`",
                page.FieldType(f.Type),
                f.Tags.Count == 0 ? null : string.Join(" ", f.Tags.Select(t => $"`{t.Text}`")),
                f.Docs is null ? null : EscapePipe(FlattenWhitespace(f.Docs)),
            })]);

    private static void WriteVariantList(Page page, IReadOnlyList<DocVariant> variants)
    {
        var sb = page.Builder;
        foreach (var v in variants)
        {
            sb.Append("- **`").Append(v.Name).Append('`');
            if (v.Fields.Count > 0)
                sb.Append('(').Append(string.Join(", ", v.Fields.Select(f => $"{FormatTagPrefix(f.Tags)}{f.Name}: {page.Type(f.Type)}"))).Append(')');
            sb.Append("**");
            // #380: a variant code generation adds (Unexpected).
            if (v.Injected)
                sb.Append(" _(injected)_");
            AppendDocSummary(sb, v.Docs);
            sb.Append('\n');
        }
        sb.Append('\n');
    }

    private static void WriteExamplesSection(StringBuilder sb, IReadOnlyList<DocExample> examples)
    {
        foreach (var ex in examples)
        {
            sb.Append("**Example `").Append(ex.Name)
              .Append(ex.Type is null ? "" : ": " + ex.Type).Append("`**")
              .Append(ex.StartKind == "assumed" ? " _(assumed start)_" : "");
            AppendDocSummary(sb, ex.Docs);
            sb.Append("\n\n");

            if (ex.Assignments.Count == 0)
                continue;

            sb.Append("```trulic\n");
            foreach (var a in ex.Assignments)
            {
                sb.Append(a.Path).Append(": ").Append(ValueText(a.Value));
                // #1241 (D5): the type of a value whose text does not name it.
                if (a.InferredType is { } inferredType)
                    sb.Append("  // ").Append(inferredType);
                sb.Append('\n');
            }
            sb.Append("```\n\n");
        }
    }

    private static void WriteRevisionSummary(StringBuilder sb, DocRevision rev)
    {
        var shortSource = rev.SourceDigest.Length > 12 ? rev.SourceDigest.Substring(0, 12) : rev.SourceDigest;
        var shortLogic = rev.LogicDigest.Length > 12 ? rev.LogicDigest.Substring(0, 12) : rev.LogicDigest;
        sb.Append("\n_Revision: source `").Append(shortSource)
          .Append("` · logic `").Append(shortLogic)
          .Append("` · toolchain `").Append(rev.ReleaseOrDevelopment()).Append("`._\n");
        if (rev.StaleEvidence)
        {
            sb.Append("\n> **Stale evidence:** recorded evidence revision `")
              .Append(rev.EvidenceRevision ?? "unknown")
              .Append("` does not match this domain revision. Stale verdicts are withheld rather than mixed with current rules.\n");
        }
    }

    private static void WriteLifecycleSection(Page page, DocLifecycle lifecycle)
    {
        var sb = page.Builder;
        var start = sb.Length;
        sb.Append("**Creation and restoration:**\n\n");
        sb.Append("- **Creation mode:** `").Append(lifecycle.CreationMode).Append('`');
        if (lifecycle.InitState is { } init)
            sb.Append(" (`init ").Append(init).Append("`)");
        sb.Append('\n');
        foreach (var input in lifecycle.CreationInputs)
            sb.Append("- **Create:** ").Append(input).Append('\n');
        foreach (var input in lifecycle.RestorationInputs)
            sb.Append("- **Restore:** ").Append(input).Append('\n');
        sb.Append("- **Host choice:** ").Append(lifecycle.HostChoicePoint).Append('\n');
        if (lifecycle.ReachableStates.Count > 0 || lifecycle.RestorableOnlyStates.Count > 0)
        {
            sb.Append("- **Reachable from creation:** ")
              .Append(lifecycle.ReachableStates.Count == 0
                  ? "_none_"
                  : string.Join(", ", lifecycle.ReachableStates.Select(s => $"`{s}`")))
              .Append('\n');
            sb.Append("- **Restorable only (not reachable from creation):** ")
              .Append(lifecycle.RestorableOnlyStates.Count == 0
                  ? "_none_"
                  : string.Join(", ", lifecycle.RestorableOnlyStates.Select(s => $"`{s}`")))
              .Append('\n');
        }
        sb.Append('\n');

        page.Part(start, "integration");
        if (lifecycle.FieldEffects.Count > 0 && lifecycle.FieldEffects[0].Fields.Count > 0)
        {
            var effects = sb.Length;
            var fields = lifecycle.FieldEffects[0].Fields.Select(f => f.Field).ToList();
            sb.Append("**Action field effects:**\n\n| Action | From |");
            foreach (var f in fields)
                sb.Append(" `").Append(EscapePipe(f)).Append("` |");
            sb.Append("\n| --- | --- |");
            foreach (var _ in fields)
                sb.Append(" --- |");
            sb.Append('\n');
            foreach (var action in lifecycle.FieldEffects)
            {
                var from = action.FromStates.Count == 0
                    ? "—"
                    : string.Join(", ", action.FromStates.Select(s => $"`{EscapePipe(s)}`"));
                var label = action.PreservesStatus ? $"`{EscapePipe(action.Action)}` _(keeps status)_" : $"`{EscapePipe(action.Action)}`";
                sb.Append("| ").Append(label).Append(" | ").Append(from).Append(" |");
                foreach (var effect in action.Fields)
                    sb.Append(' ').Append(effect.Effect).Append(" |");
                sb.Append('\n');
            }
            sb.Append('\n');
            page.Reader?.Fold(effects, sb.Length, "Changes to fields");
        }
    }

    private static void WriteTransitions(Page page, DocTransitionGraph graph, DocTransitionCoverage? coverage, string anchorBase)
    {
        var sb = page.Builder;
        if (graph.Decorates is { } union)
            sb.Append("**Decorates:** the transitions of union `").Append(union)
              .Append("`, which declares the graph. Each transition takes the union's parameters first, then this block's own.\n\n");
        if (graph.DecoratedBy.Count > 0)
            sb.Append("**Records that use these transitions** — ")
              .Append(string.Join(", ", graph.DecoratedBy.Select(InlineCode))).Append("\n\n");
        WriteBuiltFrom(sb, graph);
        if (graph.Init is { Count: > 0 } record)
            sb.Append("**Initial record:** ")
              .Append(string.Join(", ", record.Select(assignment => $"`{assignment.Path + ": " + assignment.Value}`")))
              .Append("\n\n");
        if (page.Reader is null && graph.StateCommands.Count > 0)
        {
            sb.Append("**State commands:**\n\n");
            foreach (var command in graph.StateCommands)
                sb.Append("- <a id=\"").Append(anchorBase).Append("/command/").Append(ReaderPage.CommandId(command.Key))
                    .Append("\"></a>").Append(InlineCode(Signature(command))).Append('\n');
            sb.Append('\n');
        }
        page.Reader?.Commands(sb.Length, anchorBase, graph, coverage);
        if (graph.WholeRecord)
            WriteRecordCommands(page, graph.Commands, anchorBase);
        WriteFacts(page, graph);
        if (!graph.WholeRecord)
        {
            if (coverage is not null)
            {
                var start = sb.Length;
                WriteCoverageMatrix(page, coverage);
                page.Part(start, "matrix");
            }
            WriteTransitionStateDiagram(page, graph, anchorBase);
        }
        else if (page.Reader is { } reader)
            reader.Histories(sb.Length, graph, page.HistorySearch, page.Related, []);

        if (graph.Requirements.Count > 0)
        {
            sb.Append("**Transition requirements:**\n\n");
            foreach (var requirement in graph.Requirements)
                sb.Append("- **").Append(EscapeInline(requirement.Command)).Append(": ").Append(requirement.Arrow)
                  .Append("** — fulfills ").Append(page.References(requirement.Fulfills)).Append('\n');
            sb.Append('\n');
        }

        if (graph.Rationale.Count > 0)
        {
            var start = sb.Length;
            sb.Append("**Transition rationale:**\n\n");
            foreach (var line in graph.Rationale)
                sb.Append("- **").Append(EscapeInline(line.Command)).Append(line.Arrow is null ? "" : $": {line.Arrow}")
                  .Append("** — ").Append(FlattenWhitespace(line.Because)).Append('\n');
            sb.Append('\n');
            page.Reader?.Fold(start, sb.Length, "Author’s transition notes", passage: ($"{anchorBase}/rationale", "Transition rationale"));
        }

        if (graph.Verifications.Count > 0)
        {
            var examples = sb.Length;
            sb.Append(page.Reader is null ? "**Verified transitions:**\n\n" : "**Transition examples**\n\n");
            WriteVerifications(page, graph.Verifications, anchorBase);
            sb.Append('\n');
            page.Reader?.Examples(examples, sb.Length, graph.Verifications, anchorBase, false);
        }
        page.PolicyQuestions();
        // A claim over a transition reads as a function's does.
        if (graph.ForallClaims.Count > 0)
            WriteForallSection(page, graph.ForallClaims, anchorBase);
    }

    private static string GroupName(DocHandlesGroup group) => InlineCode(group.Union +
        (group.Key.Count == 0 ? "" : " by " + string.Join(", ", group.Key)));

    private static void WriteBuiltFrom(StringBuilder sb, DocTransitionGraph graph)
    {
        if (graph.Handles.Count == 0)
            return;
        sb.Append("**Built from:** ")
          .Append(string.Join(", ", graph.Handles.Select(group => GroupName(group) + (group.Rejects is null
              ? "" : $" (rejects `{group.Rejects}`)"))))
          .Append("\n\n");
    }

    private static void WriteFacts(Page page, DocTransitionGraph graph)
    {
        var sb = page.Builder;
        var facts = graph.Handles.SelectMany(group => group.Members).ToList();
        if (facts.Count == 0)
            return;
        sb.Append("| Fact | Arrow |\n|------|-------|\n");
        foreach (var fact in facts)
        {
            var name = InlineCode(EscapePipe(fact.Text));
            foreach (var arrow in fact.Arrows)
                sb.Append("| ").Append(name).Append(" | ").Append(InlineCode(EscapePipe(arrow.Text)))
                  .Append(arrow.Uncertified ? " (uncertified)" : "").Append(CheckSpans(page, arrow.Checks)).Append(" |\n");
        }
        sb.Append('\n');
    }

    private static string CheckSpans(Page page, IReadOnlyList<DocCheck> checks) =>
        string.Concat(checks.Select(check => " " + CheckCode(check) + page.Decisions?.At(page, check.DecisionTarget)));

    private static string CheckCode(DocCheck check) =>
        InlineCode($"check {EscapePipe(check.Condition)} rejects {EscapePipe(check.Rejects)}");

    internal static string Signature(DocCommandSignature command) =>
        Signature(command.Key.StartsWith("init ", StringComparison.Ordinal) ? "init " + command.Name : command.Name, command.Params);

    private static string Signature(string name, IReadOnlyList<DocParam> parameters) =>
        parameters.Count == 0 ? name : $"{name}({string.Join(", ", parameters.Select(p => $"{p.Name}: {p.Type}"))})";

    private static void WriteRecordCommands(Page page, IReadOnlyList<DocCommand> commands, string anchorBase)
    {
        var sb = page.Builder;
        if (commands.Count == 0)
            return;
        sb.Append("| Command | Arrow |\n|---------|-------|\n");
        for (var index = 0; index < commands.Count; index++)
        {
            var command = commands[index];
            var name = Signature(command.Name, command.Params);
            var first = true;
            foreach (var arrow in command.Arrows)
            {
                sb.Append("| ");
                if (first && page.Reader is not null)
                    sb.Append(page.Reader.Command(command.Anchor(anchorBase, index), name));
                if (first && page.Reader is null)
                    sb.Append($"<a id=\"{command.Anchor(anchorBase, index)}\"></a>");
                first = false;
                if (page.Reader is not null && arrow.Anchor.Length > 0)
                    sb.Append(page.Reader.Passage(arrow.Anchor, "Arrow"));
                sb.Append(InlineCode(EscapePipe(name))).Append(" | ").Append(InlineCode(EscapePipe(arrow.Text)))
                  .Append(CheckSpans(page, arrow.Checks)).Append(" |\n");
            }
            if (command.Otherwise is { } otherwise)
                sb.Append("| ").Append(InlineCode(EscapePipe(name))).Append(" | ")
                  .Append(InlineCode("otherwise rejects " + EscapePipe(otherwise))).Append(" |\n");
        }
        sb.Append('\n');
    }

    private static void WriteCoverageMatrix(Page page, DocTransitionCoverage coverage)
    {
        var sb = page.Builder;
        var cells = coverage.Cells.ToDictionary(cell => (cell.State, cell.Command));
        sb.Append("**Commands by state:**\n\n| State |");
        foreach (var command in coverage.Commands)
            sb.Append(" `").Append(command).Append("` |");
        sb.Append("\n|").Append(string.Concat(Enumerable.Repeat(" --- |", coverage.Commands.Count + 1))).Append('\n');
        foreach (var state in coverage.Rows)
        {
            sb.Append("| `").Append(state).Append("` |");
            foreach (var command in coverage.Commands)
            {
                sb.Append(' ');
                if (!cells.TryGetValue((state, command), out var cell))
                    sb.Append('—');
                else if (!cell.Allowed)
                    sb.Append("not allowed");
                else
                {
                    var parts = cell.Arrows.Select(step =>
                        (step.Pattern is { } pattern ? $"`{EscapePipe(pattern)}` " : "")
                        + (step.Unchanged ? $"keeps `{step.To}`" : $"→ `{step.To}`")
                        + string.Concat(step.Emits.Select(e => $", emits `{EscapePipe(e.Name)}`"))
                        + (step.When is { } when ? $" when `{EscapePipe(when)}`" : "")
                        + CheckSpans(page, step.Checks)
                        + (step.RequiresEvidence ? "" : " (plain arrow; no row owed)")
                        + (step.References.Count == 0 ? "" : " \\[" + string.Join(", ", step.References.Select(reference => EvidenceReference(page, reference))) + "\\]"));
                    if (cell.Otherwise is { } rejects)
                        parts = parts.Append($"otherwise rejects `{EscapePipe(rejects)}`");
                    sb.Append(string.Join("; ", parts));
                    if (cell.Uncertified)
                        sb.Append(" (uncertified)");
                }
                sb.Append(" |");
            }
            sb.Append('\n');
        }
        sb.Append('\n');
    }

    /// <summary>A link to the row or claim, with the row's result when it ran and did not pass: a failed row reached
    /// its outcome but is not its evidence (ADR-0076).</summary>
    private static string EvidenceReference(Page page, DocEvidenceReference reference) =>
        reference.Protected == true ? reference.ProtectedLabel :
        page.Links.Find(reference) is { } destination
            ? $"[{EscapeInline(destination.Text)}]({destination.Module}.md#{destination.Anchor})"
                + (destination.Row?.Example?.Result is { } result and not (ClaimResult.Verified or ClaimResult.NotRun) ? $" ({result.Label()})" : "")
            : $"{DocJson.NameOf(reference.Kind)} `{reference.Target}.{reference.Entry}`";

    /// <summary>Escapes only what opens a Markdown construct, so an ordinary value stays readable in the raw file.</summary>
    private static string EscapeValue(string text) => MarkdownInValue.Replace(text, @"\$0");

    private static readonly Regex MarkdownInValue = new(
        @"[\\`|]|[*~](?!\s)|(?<!\w)_|<(?=[A-Za-z/!?])|&(?=[A-Za-z#])|\](?=[(\[])", RegexOptions.CultureInvariant);

    private static string EscapeInline(string text)
    {
        var sb = new StringBuilder(text.Length);
        foreach (var ch in ShownText.Visible(text))
        {
            if (ch is '\\' or '`' or '*' or '_' or '[' or ']' or '<' or '>' or '|' or '&' or '~')
                sb.Append('\\');
            sb.Append(ch);
        }
        return sb.ToString();
    }

    private static void WriteTransitionStateDiagram(Page page, DocTransitionGraph graph, string anchorBase)
    {
        var sb = page.Builder;
        var diagrams = page.Reader is null ? [MermaidEmitter.Emit(graph)] : MermaidEmitter.Interactive(graph);
        if (diagrams.Count == 0 || diagrams[0].Length == 0)
            return;

        sb.Append("**State transitions:**\n\n");
        WriteDoc(page, graph.Docs);

        // #504: the `using [...]` capability clause on the transitions block.
        if (page.Reader is null && graph.Capabilities.Count > 0)
            sb.Append("**Uses capabilities:** ")
              .Append(string.Join(", ", graph.Capabilities.Select(c => $"`{c}`")))
              .Append("\n\n");

        if (graph.Notes.Count > 0)
        {
            var start = sb.Length;
            sb.Append("**Transition notes:**\n\n");
            foreach (var note in graph.Notes)
                sb.Append("- **").Append(EscapeInline(note.Command)).Append("** — ")
                  .Append(FlattenWhitespace(note.Docs)).Append('\n');
            sb.Append('\n');
            page.Reader?.Fold(start, sb.Length, "Author’s transition notes", passage: ($"{anchorBase}/notes", "Transition notes"));
        }

        if (page.Reader is { } reader)
            reader.Histories(sb.Length, graph, page.HistorySearch, page.Related, diagrams);
        else
        {
            sb.Append("```mermaid\n").Append(diagrams[0]).Append("```\n\n");
            foreach (var edge in graph.Transitions)
                sb.Append("- ").Append(InlineCode($"{edge.Name} · {edge.From} → {edge.To}")).Append(" · ")
                    .Append(RouteText.Evidence(edge)).Append('\n');
            sb.Append('\n');
        }

        if (graph.Reach is { } reach) WriteReach(page, reach, anchorBase);

        if (graph.StartStates.Count > 0)
            sb.Append("**Starts as:** ").Append(string.Join(", ", graph.StartStates.Select(s => $"`{s}`"))).Append("\n\n");
        if (graph.FinalStates is { Count: > 0 } finals)
            sb.Append("**Final states:** ").Append(string.Join(", ", finals.Select(s => $"`{s}`"))).Append("\n\n");

        if (graph.Never.Count > 0)
        {
            sb.Append("**Never:**\n\n");
            for (var index = 0; index < graph.Never.Count; index++)
            {
                var claim = graph.Never[index];
                sb.Append("- ").Append(page.Reader?.Passage(
                    $"{anchorBase}/never/{(index + 1).ToString(CultureInfo.InvariantCulture)}", "Never") ?? "").Append('`').Append(string.Join("`, `", claim.From)).Append("` never reaches `")
                  .Append(claim.To).Append('`')
                  .Append(claim.Ever ? ", by any route" : " by one arrow");
                if (claim.Reason is not null)
                {
                    if (page.Reader is not null) sb.Append(" · Author’s reason");
                    sb.Append(" — ").Append(FlattenWhitespace(MermaidEmitter.SanitizeLabel(claim.Reason)));
                }
                sb.Append('\n');
            }
            sb.Append('\n');
        }
    }

    private static void WriteReach(Page page, DocReach reach, string anchorBase)
    {
        var sb = page.Builder;
        string Written(IEnumerable<(string Text, bool Code)> parts) =>
            string.Concat(parts.Select(part => part.Code ? InlineCode(part.Text) : EscapeInline(part.Text)));
        // The page puts the table next to the diagram, under the first of these headings.
        var separate = page.Reader is not null && reach.Search != DocReachSearch.NotRun;
        sb.Append(separate ? "**How far the search went:**\n\n" : "**States that can occur:**\n\n").Append(Written(reach.Summary())).Append("\n\n");
        if (separate || reach.Search == DocReachSearch.NotRun) return;
        sb.Append("| State | Shortest history |\n| --- | --- |\n");
        foreach (var state in reach.States)
            sb.Append("| <a id=\"").Append(anchorBase).Append("/state/").Append(state.State).Append("\"></a>`").Append(state.State).Append("` | ")
                .Append(TableCell(Written(state.Phrase()))).Append(" |\n");
        sb.Append('\n');
    }

    internal static string InputBlock(DocAssertion assertion)
    {
        // A row of facts that names its starting state (#744) reads as written.
        var inputs = assertion.Inputs.Select(input =>
            input.Path is null ? ValueText(input.Value) : $"{input.Path}: {ValueText(input.Value)}").ToList();
        if (assertion.History is { Kind: DocHistoryKind.Query } query)
            return $"and {query.Name}({string.Join(", ", inputs)})";
        if (assertion.History is { Step: > 1 })
            return "then " + inputs[0];
        return assertion.From is { } from
            ? $"{inputs[0]} from {from}"
            : inputs.Count == 1 ? inputs[0] : $"({string.Join(", ", inputs)})";
    }

    private static string FormatVerifyAssertion(DocAssertion assertion)
    {
        var inferred = assertion.Inferred.Select(value => InlineCode($"{value.Value}: {value.Type}")).Distinct(StringComparer.Ordinal).ToList();
        var suffix = inferred.Count == 0 ? "" : " — inferred: " + string.Join(", ", inferred);
        if (assertion.Expected is DocExpected.Law law)
            return $"law {(law.Condition is DocValue.Shown shown ? InlineCode(shown.Text) : ValueText(law.Condition))}{suffix}";
        var inputBlock = InputBlock(assertion);
        if (assertion.NotAllowed is { } refusal)
            return refusal.State is { } state
                ? $"{InlineCode(inputBlock)} is not allowed while {InlineCode(state)}"
                : $"{InlineCode(inputBlock)} is not allowed on {InlineCode(refusal.Record ?? "")}";
        return $"{InlineCode(inputBlock)} {EscapeValue(FormatExpected(assertion.Expected))}{suffix}";
    }

    internal static string FormatExpected(DocExpected expected) => expected switch
    {
        DocExpected.Compares compares => FormatCompares(compares),
        DocExpected.Matches matches => "is { " + string.Join(", ", matches.Items.Select(item => item switch
        {
            DocPatternItem.Field field => $"{field.Path}: {ValueText(field.Value)}",
            DocPatternItem.Predicate predicate => ValueText(predicate.Condition),
            _ => throw new ArgumentOutOfRangeException(nameof(expected), item, "not a pattern item"),
        })) + " }" + EmitsText(matches.Emits),
        DocExpected.NeverRejects => "never rejects",
        DocExpected.Rejects rejects => "rejects " + ValueText(rejects.Value),
        DocExpected.Law law => "assert " + ValueText(law.Condition),
        _ => throw new ArgumentOutOfRangeException(nameof(expected), expected, "not an expectation"),
    };

    private static string FormatCompares(DocExpected.Compares compares) =>
        $"{compares.Op.Text()} {ValueText(compares.Value)}" + EmitsText(compares.Emits);

    private static string EmitsText(IReadOnlyList<string>? emits) =>
        emits is null ? "" : " emits [" + string.Join(", ", emits) + "]";

    private static string SummarizeRationale(string rationale, IReadOnlyDictionary<string, string> trackers)
    {
        var flattened = FlattenWhitespace(rationale);
        if (flattened.Length == 0) return "_empty rationale_";

        return TrackerLinkSubstitution.Apply(FirstSentence(flattened), trackers);
    }

    private static string FlattenWhitespace(string text)
    {
        if (text.Length == 0) return text;

        var sb = new StringBuilder(text.Length);
        var previousWasWhitespace = false;

        foreach (var ch in text)
        {
            if (char.IsWhiteSpace(ch))
            {
                if (!previousWasWhitespace)
                {
                    sb.Append(' ');
                    previousWasWhitespace = true;
                }
                continue;
            }

            sb.Append(ch);
            previousWasWhitespace = false;
        }

        return sb.ToString();
    }

    private static string FirstSentence(string flattened)
    {
        for (var i = 0; i < flattened.Length - 1; i++)
        {
            if (flattened[i] is not ('.' or '?' or '!')) continue;
            if (flattened[i + 1] != ' ') continue;
            if (i + 2 < flattened.Length && char.IsLower(flattened[i + 2])) continue;
            if (IsEscaped(flattened, i)) continue;
            if (InsideLink(flattened, i)) continue;

            return flattened[..(i + 1)];
        }

        return flattened;
    }

    private static bool InsideLink(string s, int index)
    {
        for (var open = s.IndexOf('['); open >= 0 && open < index; open = s.IndexOf('[', open + 1))
        {
            var close = MatchingBracket(s, open);
            if (close < 0) continue;
            if (close + 1 >= s.Length || s[close + 1] != '(') continue;

            var end = s.IndexOf(')', close + 1);
            if (end >= 0 && index < end) return true;
        }

        return false;
    }

    private static int MatchingBracket(string s, int open)
    {
        if (IsEscaped(s, open)) return -1;

        var depth = 0;
        for (var i = open; i < s.Length; i++)
        {
            if (s[i] is not ('[' or ']') || IsEscaped(s, i)) continue;
            if (s[i] == '[') depth++;
            else if (--depth == 0) return i;
        }

        return -1;
    }

    private static bool IsEscaped(string s, int index)
    {
        var backslashes = 0;
        for (var i = index - 1; i >= 0 && s[i] == '\\'; i--) backslashes++;

        return backslashes % 2 == 1;
    }

    /// <summary>A pipe splits a table row even inside a code span, so a table cell escapes it. In a code
    /// span outside a table, the backslash would show.</summary>
    private static string EscapePipe(string s) =>
        s.Replace("|", "\\|");

}
