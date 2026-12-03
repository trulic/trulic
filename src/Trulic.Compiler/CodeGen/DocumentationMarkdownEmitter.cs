using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Trulic.Compiler.Docs;
using Trulic.Compiler.Docs.ClaimScopePolicy;

namespace Trulic.Compiler.CodeGen;

/// <summary>
/// Renders the <see cref="DocSystem"/> as Markdown: one page per module, the
/// module index and the derived views. It reads the model only (#1381); the
/// JSON artifact is the same model serialized.
/// </summary>
public static class DocumentationMarkdownEmitter
{
    /// <summary>
    /// Render the Requirements Coverage page: one section per referenced
    /// identifier, listing every site that claims to fulfil it, each heading
    /// linked through the system's trackers. Returns <c>null</c> when no
    /// <c>fulfills</c> annotation exists anywhere, so the caller can skip
    /// writing an empty page.
    /// </summary>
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
            sb.Append("## ").Append(TrackerLinkSubstitution.Apply(req.Id, docs.Trackers)).Append("\n\n");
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
                            sb.Append(" / verify `").Append(anchor.Verification).Append('`');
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

    /// <summary>
    /// Render the Tag Governance page: one section per tag, combining
    /// declarations, application sites, and propagation targets. Returns
    /// <c>null</c> when the system has no tags, so callers can skip writing
    /// an empty page.
    /// </summary>
    public static string? EmitTagGovernance(DocSystem docs)
    {
        if (docs is null) throw new ArgumentNullException(nameof(docs));
        if (docs.TagGovernance.Count == 0) return null;

        var sb = new StringBuilder();
        sb.Append("# Tag Governance\n\n");
        sb.Append("Every tag mentioned by the repo, with its declaration(s), ");
        sb.Append("application sites, and propagation targets. Tags that are ");
        sb.Append("applied but never declared are surfaced with an empty ");
        sb.Append("**Declared in** section so drift is visible.\n\n");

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
                    if (d.Blocks.Count > 0)
                        sb.Append(" — blocks [").Append(string.Join(", ", d.Blocks)).Append(']');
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

            sb.Append("**Propagates through:**");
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

    /// <summary>
    /// Render the module index as a tree of the module names: a heading for
    /// every name prefix that two or more modules share, a chain of prefixes
    /// with one child each collapsed into one name, and one entry per module
    /// linking its page, summarized by the rationale's first sentence when the
    /// module has one. The page states the system's numeric model once. Always
    /// returns a page.
    /// <para>
    /// Each entry carries its module's badge (#407) when the build ran its
    /// claims: <c>no claims</c> for a module that declares none, <c>no
    /// result</c> for one whose claims verification never answered, and the
    /// outcome otherwise. A build that ran no claims shows no badge. The
    /// system's measured evidence closes the page when the build measured it.
    /// </para>
    /// </summary>
    public static string EmitIndex(DocSystem docs, bool hasRequirements, bool hasGovernance)
    {
        if (docs is null) throw new ArgumentNullException(nameof(docs));
        var sb = new StringBuilder();
        sb.Append("# Modules\n\n");
        sb.Append("Auto-generated by `trulic compile`. Each build replaces this folder whole, ");
        sb.Append("so do not edit or add files here.\n");
        // One numeric model holds for every module of the system (#1383).
        sb.Append("\n_Numeric model: `").Append(docs.NumericModel).Append("` (language reference §4.8)._\n");

        WriteIndexGroup(sb, IndexNode.Build(docs.Modules), level: 1, docs.Trackers);

        if (hasRequirements || hasGovernance)
        {
            sb.Append("\n## Derived views\n\n");
            if (hasRequirements) sb.Append("- [Requirements Coverage](REQUIREMENTS.md)\n");
            if (hasGovernance) sb.Append("- [Tag Governance](GOVERNANCE.md)\n");
        }

        if (docs.Evidence is { } evidence)
            sb.Append("\n## System evidence\n\n**Evidence:** ").Append(evidence.Summary).Append('\n');

        return sb.ToString();
    }

    /// <summary>
    /// Writes one group of the index: its own module and its leaf modules as
    /// one list, then each subgroup under a heading one level deeper.
    /// Subgroups come last because a heading ends the list above it.
    /// </summary>
    private static void WriteIndexGroup(StringBuilder sb, IndexNode group, int level, IReadOnlyDictionary<string, string> trackers)
    {
        var shown = group.Children.Values.Select(IndexNode.Collapse).ToList();
        var entries = shown.Where(n => n.Children.Count == 0).ToList();
        var subgroups = shown.Where(n => n.Children.Count > 0).ToList();

        if (group.Module is not null || entries.Count > 0)
        {
            sb.Append('\n');
            if (group.Module is not null)
                WriteIndexEntry(sb, group.Module, group.FullName, trackers);
            foreach (var entry in entries)
            {
                var label = group.FullName.Length == 0
                    ? entry.FullName
                    : entry.FullName[(group.FullName.Length + 1)..];
                WriteIndexEntry(sb, entry.Module!, label, trackers);
            }
        }

        foreach (var subgroup in subgroups)
        {
            sb.Append('\n').Append('#', Math.Min(level + 1, 6))
              .Append(" `").Append(subgroup.FullName).Append("`\n");
            WriteIndexGroup(sb, subgroup, level + 1, trackers);
        }
    }

    private static void WriteIndexEntry(StringBuilder sb, DocModule module, string label, IReadOnlyDictionary<string, string> trackers)
    {
        // A module name is a dotted identifier, so it needs no URL escaping
        // and the link target is exactly the file name its page is written to.
        sb.Append("- [`").Append(label).Append("`](").Append(module.Name).Append(".md)");
        if (module.Badge is { } badge)
            sb.Append(" _[").Append(BadgeText(badge)).Append("]_");

        // A module without a rationale block is its link alone (#1383).
        if (module.Rationale is { } rationale)
            sb.Append(" — ").Append(SummarizeRationale(rationale, trackers));
        sb.Append('\n');
    }

    private static string BadgeText(DocModuleBadge badge) => badge switch
    {
        DocModuleBadge.NoClaims => "no claims",
        DocModuleBadge.NoResult => "no result",
        _ => DocJson.NameOf(badge),
    };

    /// <summary>One name segment of the index tree.</summary>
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

        /// <summary>
        /// Follows a chain of prefixes that are not modules and have one child
        /// each, so <c>Trulic.Lsp.LspPolicy</c> alone under <c>Trulic</c> shows
        /// as one entry rather than two headings over it.
        /// </summary>
        public static IndexNode Collapse(IndexNode node)
        {
            while (node.Module is null && node.Children.Count == 1)
                node = node.Children.Values.Single();
            return node;
        }
    }

    /// <summary>
    /// Render <paramref name="module"/>'s page: its name, rationale, tags,
    /// types, traits, unions, enums, errors, shapes, entities and functions,
    /// each with its doc comment and, after its rows and claims, its evidence;
    /// then the module's evidence and its trust report.
    /// <paramref name="docs"/> gives the trackers its references link through.
    /// </summary>
    public static string Emit(DocSystem docs, DocModule module)
    {
        if (docs is null) throw new ArgumentNullException(nameof(docs));
        if (module is null) throw new ArgumentNullException(nameof(module));
        var page = new Page(docs, module);
        var sb = page.Builder;
        sb.Append(module.IsExtern ? "# Extern module: " : "# Module: ").Append(module.Name).Append("\n\n");

        // #306: the emit namespace, when a prefix moves the generated C# away
        // from the module name. The header keeps the Trulic module name.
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

        if (module.Rationale is { } rationale)
        {
            sb.Append("## Rationale\n\n");
            sb.Append("> ").Append(page.Link(rationale).Replace("\n", "\n> ")).Append("\n\n");
        }

        // The first screen (#1380, #1384): whether the module's claims hold,
        // then its public functions, each with its rule, before the
        // declarations that support them.
        if (module.Badge is { } badge)
            sb.Append("**Claims:** ").Append(BadgeText(badge)).Append("\n\n");

        var publicFunctions = module.Functions.Where(d => DeclarationHeadings.Public.Shows(d.Visibility)).ToList();
        if (publicFunctions.Count > 0)
            WriteFunctionsSection(page, DeclarationHeadings.Public, publicFunctions);

        if (module.Tags.Count > 0)
            WriteTagsSection(sb, module.Tags);

        void WriteDeclarations(DeclarationHeadings headings, bool functions)
        {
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

        // The module's figure, once (#1382): the trust report does not repeat it.
        if (module.Evidence is { } total)
        {
            sb.Append("## Module evidence\n\n");
            WriteFigure(sb, total);
        }
        WriteTrustSection(sb, module.Trust);

        return sb.ToString();
    }

    /// <summary>A module page being written: the trackers its references
    /// link through, its evidence by declaration, and where a coverage
    /// reference leads.</summary>
    private sealed class Page(DocSystem docs, DocModule module)
    {
        public StringBuilder Builder { get; } = new();

        public string Module { get; } = module.Name;

        private IReadOnlyDictionary<string, string> Trackers { get; } = docs.Trackers;

        /// <summary>The measured owners of each declaration: a function's own,
        /// apart from the checks, transitions and fact groups of a type of the
        /// same name.</summary>
        public ILookup<(bool Function, string Declaration), DocOutcomeOwner> Owners { get; } = module.OutcomeOwners
            .Where(owner => owner.Evidence is not null)
            .ToLookup(owner => (owner.Kind == DocOutcomeOwnerKind.Function, owner.Declaration));

        public DocEvidenceLinks Links { get; } = DocEvidenceLinks.Of(docs);

        /// <summary><paramref name="text"/> with each tracker reference linked.</summary>
        public string Link(string text) => TrackerLinkSubstitution.Apply(text, Trackers);

        /// <summary>The anchor of a row or claim that a coverage reference leads to; empty otherwise.</summary>
        public string AnchorAt(string anchor) =>
            Links.AnchorAt(Module, anchor) is { } linked ? $"<a id=\"{linked}\"></a>" : "";

        /// <summary>A <c>fulfills</c> reference: linked through its tracker, or as code.</summary>
        public string Reference(string id)
        {
            // Compare by content: Regex.Replace returns a fresh string
            // whenever its evaluator runs, matched or not.
            var linked = Link(id);
            return string.Equals(linked, id, StringComparison.Ordinal) ? $"`{id}`" : linked;
        }

        public string References(IEnumerable<string> ids) => string.Join(", ", ids.Select(Reference));
        private DocDeclarationLinks? Current { get; set; }

        public void Declaration(string kind, string name)
        {
            Current = module.DeclarationLinks.SingleOrDefault(d => d.Target.Kind == kind && d.Target.Name == name);
            if (Current is { } links)
                Builder.Append("<a id=\"").Append(links.Target.Anchor).Append("\"></a>\n\n");
        }

        public void Relationships()
        {
            if (Current is not { } links) return;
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
        }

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
        module.Types.Any(d => d.Visibility == DocVisibility.Private)
        || module.Traits.Any(d => d.Visibility == DocVisibility.Private)
        || module.Unions.Any(d => d.Visibility == DocVisibility.Private)
        || module.Enums.Any(d => d.Visibility == DocVisibility.Private)
        || module.Errors.Any(d => d.Visibility == DocVisibility.Private)
        || module.Shapes.Any(d => d.Visibility == DocVisibility.Private)
        || module.Entities.Any(d => d.Visibility == DocVisibility.Private)
        || module.Functions.Any(d => d.Visibility == DocVisibility.Private);

    /// <summary>
    /// How one group of a module page's declarations is headed (#1247). The
    /// public ones get one <c>##</c> heading per kind. The private ones follow
    /// under the page's <c>## Private</c>, and each one's <c>###</c> heading
    /// names <c>private</c> and its kind. Every declaration keeps a
    /// <c>###</c> heading, which the HTML page reads as its block
    /// (<see cref="DocumentationHtmlEmitter.DeclarationName"/>).
    /// </summary>
    private sealed record DeclarationHeadings(bool Private)
    {
        public static readonly DeclarationHeadings Public = new(false);
        public static readonly DeclarationHeadings PrivateOnes = new(true);

        public bool Shows(DocVisibility visibility) => (visibility == DocVisibility.Private) == Private;

        public void Section(StringBuilder sb, string title)
        {
            if (!Private) sb.Append("## ").Append(title).Append("\n\n");
        }

        /// <summary>What a type's heading puts before its name.</summary>
        public string TypeLead(string keyword) => Private ? "private " + keyword + " " : "";
    }

    private static void WriteTagsSection(StringBuilder sb, IReadOnlyList<DocTag> tags)
    {
        sb.Append("## Tags\n\n");
        WriteTable(sb,
            [("Tag", "-----", false), ("Propagates", ":---------:", false), ("Blocks", "--------", true), ("Parameters", "------------", true)],
            [.. tags.Select(t => new[]
            {
                $"`@{t.Name}`",
                t.Propagates ? "yes" : "no",
                t.Blocks.Count == 0 ? null : string.Join(", ", t.Blocks),
                t.Fields.Count == 0 ? null : string.Join(", ", t.Fields.Select(f => $"`{f.Name}: {f.Type}`")),
            })]);
    }

    /// <summary>
    /// A table whose optional columns hold <c>null</c> where a row has
    /// nothing to show (#1383). A column that is optional and empty in every
    /// row is left out; a column that is kept reads "—" in such a row. A cell
    /// that states "no", "not allowed" or a zero is not empty.
    /// </summary>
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

    private static void WriteTypesSection(Page page, DeclarationHeadings headings, List<DocTypeAlias> types)
    {
        var sb = page.Builder;
        headings.Section(sb, "Types");
        foreach (var t in types)
        {
            page.Declaration("alias", t.Name);
            sb.Append("### `").Append(headings.TypeLead("type")).Append(t.Name).Append("`\n\n");
            page.Relationships();
            WriteDoc(sb, t.Docs);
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
                sb.Append("**Verified construction:**\n\n");
                WriteVerifications(page, t.Verifications, DocEvidenceLinks.Base("types", t.Name));
                sb.Append('\n');
            }
            WriteEvidence(page, t.Name, function: false);
        }
    }

    /// <summary>
    /// Renders a check clause as a Markdown bullet. Format:
    /// <c>- `condition` rejects `rejects-expr`</c> optionally followed by
    /// <c>— &lt;because&gt;</c> when the check carries a rationale.
    /// </summary>
    private static void WriteCheckClauseBullet(Page page, DocCheck check)
    {
        var sb = page.Builder;
        sb.Append("- ");
        if (check.Label is not null)
        {
            // #210: a labelled check surfaces its label and carries a stable
            // anchor (the fragment minus its leading `#`, since an HTML id has
            // no `#`) so it can be linked and referenced by name across
            // refactors. Unlabelled checks keep the plain bullet.
            sb.Append("<a id=\"").Append(check.Anchor.Substring(1)).Append("\"></a>")
              .Append('`').Append(check.Label).Append("` ");
        }
        sb.Append('`').Append(check.Condition).Append("` rejects `").Append(check.Rejects).Append('`');
        if (check.Because is not null)
            sb.Append(" — ").Append(EscapePipe(page.Link(check.Because)));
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
            WriteDoc(sb, t.Docs);
            if (t.Fields.Count > 0)
                WriteFieldsTable(page, t.Fields);
        }
    }

    /// <summary>
    /// The measured figures of a declaration's owners, after its rows and
    /// claims (#1382). A function's owner is the function, so its figures
    /// read as two lines. A type lists its checks and each transition and
    /// fact group it holds by name, with the mutation figures after a
    /// semicolon.
    /// </summary>
    private static void WriteEvidence(Page page, string declaration, bool function)
    {
        var owners = page.Owners[(function, page.Module + "." + declaration)].ToList();
        if (owners.Count == 0)
            return;
        var sb = page.Builder;
        if (function)
        {
            foreach (var owner in owners)
                WriteFigure(sb, owner.Evidence!);
            return;
        }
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

    /// <summary>The coverage line and the mutation line of one figure.</summary>
    private static void WriteFigure(StringBuilder sb, DocOwnerEvidence evidence) =>
        sb.Append("**Evidence:** ").Append(evidence.CoverageSummary)
          .Append("\n\n**Mutation:** ").Append(evidence.Mutation?.Summary ?? "not measured").Append("\n\n");

    private static void WriteUnionsSection(Page page, DeclarationHeadings headings, List<DocUnion> unions)
    {
        var sb = page.Builder;
        headings.Section(sb, "Unions");
        foreach (var u in unions)
        {
            page.Declaration("union", u.Name);
            sb.Append("### `").Append(headings.TypeLead("union")).Append(WithTypeParams(u.Name, u.TypeParams)).Append("`\n\n");
            page.Relationships();
            WriteDoc(sb, u.Docs);
            // A case named by a type (#1241, D8) is listed first, by the name
            // a pattern and the wire tag use, before the inline cases.
            foreach (var typeCase in u.Cases.Where(c => c.Kind == DocUnionCaseKind.Type))
                sb.Append("- **`").Append(typeCase.Name).Append("`** _(type case: ")
                  .Append(page.Type(typeCase.Type!)).Append(")_\n");
            WriteVariantList(page, u.Variants);
            if (u.TransitionGraph is { } graph)
                WriteTransitions(page, graph, u.TransitionCoverage, DocEvidenceLinks.Base("unions", u.Name));
            WriteEvidence(page, u.Name, function: false);
        }
    }

    /// <summary>
    /// One table per enum (#353): member, discriminant, wire string, doc. The
    /// discriminant column shows the host numbering an unwritten member takes,
    /// so the stored value a reader sees is the one the emitted enum has.
    /// </summary>
    private static void WriteEnumsSection(Page page, DeclarationHeadings headings, List<DocEnumeration> enums)
    {
        var sb = page.Builder;
        headings.Section(sb, "Enums");
        foreach (var en in enums)
        {
            page.Declaration("enum", en.Name);
            sb.Append("### `").Append(headings.TypeLead("enum")).Append(en.Name).Append("`\n\n");
            page.Relationships();
            WriteDoc(sb, en.Docs);
            WriteTable(sb,
                [("Member", "---", false), ("Value", "---", false), ("Wire string", "---", false), ("Description", "---", true)],
                [.. en.Members.Select(member => new[]
                {
                    $"`{member.Name}`",
                    member.Value.ToString(CultureInfo.InvariantCulture),
                    $"`{EscapePipe(member.WireString)}`",
                    member.Docs is null ? null : EscapePipe(FlattenWhitespace(member.Docs)),
                })]);
        }
    }

    /// <summary>
    /// A declaration name with its generic type parameters appended
    /// (<c>Page&lt;T&gt;</c>), or the bare name when it has none.
    /// </summary>
    private static string WithTypeParams(string name, IReadOnlyList<string> typeParams) =>
        typeParams.Count == 0 ? name : $"{name}<{string.Join(", ", typeParams)}>";

    /// <summary>
    /// The errors, each with its effective variants (#380): the declared ones
    /// and those code generation adds, marked, so the page matches the
    /// emitted error type.
    /// </summary>
    private static void WriteErrorsSection(Page page, DeclarationHeadings headings, List<DocError> errors)
    {
        var sb = page.Builder;
        headings.Section(sb, "Errors");
        foreach (var e in errors)
        {
            page.Declaration("error", e.Name);
            sb.Append("### `").Append(headings.TypeLead("error")).Append(e.Name).Append("`\n\n");
            page.Relationships();
            WriteDoc(sb, e.Docs);
            WriteVariantList(page, e.Variants);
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
            WriteDoc(sb, s.Docs);
            WriteTypeLevelTags(sb, s.Tags);
            if (s.Traits.Count > 0)
                sb.Append("**Implements:** ").Append(string.Join(", ", s.Traits.Select(page.Type))).Append("\n\n");
            if (s.Fields.Count > 0)
                WriteFieldsTable(page, s.Fields);
            if (s.Checks.Count > 0)
                WriteInvariantsSection(page, s.Checks);
            WriteImplementBlocks(sb, s.ImplementBlocks);
            if (s.Examples.Count > 0)
                WriteExamplesSection(sb, s.Examples);
            if (s.TransitionGraph is { } graph)
                WriteTransitions(page, graph, s.TransitionCoverage, DocEvidenceLinks.Base("shapes", s.Name));
            WriteEvidence(page, s.Name, function: false);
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
            WriteDoc(sb, e.Docs);
            WriteTypeLevelTags(sb, e.Tags);
            if (e.Traits.Count > 0)
                sb.Append("**Implements:** ").Append(string.Join(", ", e.Traits.Select(page.Type))).Append("\n\n");
            if (e.IdentityFields.Count > 0)
                sb.Append("**Identity:** ").Append(string.Join(", ", e.IdentityFields.Select(id => $"`{id}`"))).Append("\n\n");
            if (e.Fields.Count > 0)
                WriteFieldsTable(page, e.Fields);
            if (e.Checks.Count > 0)
                WriteInvariantsSection(page, e.Checks);
            WriteImplementBlocks(sb, e.ImplementBlocks);
            if (e.Examples.Count > 0)
                WriteExamplesSection(sb, e.Examples);
            if (e.TransitionGraph is { } graph)
                WriteTransitions(page, graph, e.TransitionCoverage, DocEvidenceLinks.Base("entities", e.Name));
            WriteEvidence(page, e.Name, function: false);
        }
    }

    private static void WriteTypeLevelTags(StringBuilder sb, IReadOnlyList<DocTagUse> tags)
    {
        if (tags.Count == 0) return;
        sb.Append("**Tags:** ")
          .Append(string.Join(" ", tags.Select(t => $"`{t.Text}`")))
          .Append("\n\n");
    }

    /// <summary>
    /// Renders <c>implement</c> blocks (#408) as a <c>**Trait mappings:**</c>
    /// bullet list, one bullet per aliased field: <c>`Trait.Field` ← `Source.Path`</c>.
    /// Nothing is written when there are no implement blocks.
    /// </summary>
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

    /// <summary>
    /// Renders a shape or entity's <c>check</c> clauses as a
    /// <c>**Invariants:**</c> bullet list, as a type alias's are its
    /// <c>**Constraints:**</c>.
    /// </summary>
    private static void WriteInvariantsSection(Page page, IReadOnlyList<DocCheck> checks)
    {
        page.Builder.Append("**Invariants:**\n\n");
        foreach (var check in checks)
            WriteCheckClauseBullet(page, check);
        page.Builder.Append('\n');
    }

    /// <summary>
    /// Renders a tag list as a signature prefix: <c>@PII @Secret </c>
    /// (trailing space included), or the empty string when there are no tags.
    /// </summary>
    private static string FormatTagPrefix(IReadOnlyList<DocTagUse> tags) =>
        string.Concat(tags.Select(t => t.Text + " "));

    /// <summary>
    /// The page's last section (#1047): what the module's claims rest on, one
    /// row per entry, or "No trust entries." when nothing does. It is never
    /// left out, so an empty report reads as a statement.
    /// </summary>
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
              .Append(" | `").Append(TableCell(entry.Subject)).Append('`')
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
            // Signatures render tag annotations exactly as written in source:
            // `name: @Tag Type` for parameters, `): @Tag Type` for the return.
            var paramList = string.Join(", ", f.Params.Select(p => $"{p.Name}: {FormatTagPrefix(p.Tags)}{page.Type(p.Type)}"));
            var returnPart = $"{FormatTagPrefix(f.ReturnTags)}{page.Type(f.Returns)}";
            // The modifier as the source writes it: `public` on a host-callable
            // extern (ADR-0005), `private` on a private function (#1247).
            var visibilityPrefix = f.Visibility switch
            {
                DocVisibility.Public when f.Kind == DocFunctionKind.Extern => "public ",
                DocVisibility.Private => "private ",
                _ => "",
            };
            sb.Append("### `").Append(visibilityPrefix).Append(DocJson.NameOf(f.Kind)).Append(' ')
              .Append(f.Name).Append("`(").Append(paramList).Append("): ").Append(returnPart).Append("\n\n");

            if (f.Visibility == DocVisibility.Internal)
                sb.Append("_(internal — not host-callable)_\n\n");

            WriteDoc(sb, f.Docs);

            // #280: a function whose call graph reaches an extern: a forall
            // claim here is undischargeable (TRULIC3013); verify rows are the
            // executable obligations.
            if (f.ReachesExtern)
                sb.Append("_Reaches an `extern`: a `verify … forall` claim on this function cannot be proven (TRULIC3013); use `verify` rows._\n\n");

            // #1046: what the domain relies on in an extern's host implementation.
            if (f.Because is { } because)
                sb.Append("**Trusted because:** ").Append(because.Replace("\r", "").Replace("\n", " ")).Append("\n\n");

            if (f.Rejects is { } rejects)
                sb.Append("**Rejects:** ").Append(f.RejectsChannels.Count > 0
                    ? string.Join(" | ", f.RejectsChannels.Select(page.Type)) : page.Type(rejects)).Append("\n\n");

            if (f.Capabilities.Count > 0)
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

            if (f.Rule is { } rule)
                WriteRule(page, rule, page.Module + "." + f.Name);

            page.Relationships();

            if (f.Verifications.Count > 0)
            {
                sb.Append("**Verified behaviors:**\n\n");
                WriteVerifications(page, f.Verifications, DocEvidenceLinks.Base("functions", f.Name));
                sb.Append('\n');
            }

            // #1278 D: the rows of other functions that took this function's
            // outcomes, quoted call by call, redacted (ADR-0017).
            if (f.Callers is { Quotes.Count: > 0 } callers)
            {
                sb.Append("**Verified through callers:** ").Append(EscapePipe(callers.Summary)).Append("\n\n");
                foreach (var quote in callers.Quotes)
                    sb.Append("- `").Append(quote).Append("`\n");
                sb.Append('\n');
            }

            if (f.ForallClaims.Count > 0)
                WriteForallSection(page, f.ForallClaims, DocEvidenceLinks.Base("functions", f.Name));

            WriteEvidence(page, f.Name, function: true);
        }
    }

    /// <summary>
    /// The rule of a function (#1384), above its examples. A formula is
    /// code; a table and the cases of a match are tables whose last column
    /// names the rows that took each outcome, when the build ran them; any
    /// other body is its source, collapsed.
    /// </summary>
    private static void WriteRule(Page page, DocRule rule, string owner)
    {
        var sb = page.Builder;
        var measured = page.Links.Measured(owner);
        switch (rule)
        {
            case DocRule.Formula { Text: var text } when !ValueText(text).Contains('\n'):
                sb.Append("**Rule:** `").Append(ValueText(text)).Append("`\n\n");
                break;
            case DocRule.Formula formula:
                sb.Append("**Rule:**\n\n");
                WriteCode(sb, ValueText(formula.Text));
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
                sb.Append("**Rule:**\n\n").Append(MarkdownHtml.SourceOpen).Append("\n\n");
                WriteCode(sb, ValueText(source.Body));
                sb.Append(MarkdownHtml.SourceClose).Append("\n\n");
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(rule), rule, "not a rule");
        }
    }

    /// <summary>A rule's value as code in a table cell: its lines joined by spaces.</summary>
    private static string CodeCell(DocValue value) => CodeSpan(value, tableCell: true);

    private static string CodeSpan(DocValue value, bool tableCell = false)
    {
        var text = Regex.Replace(ValueText(value), @"\s*\n\s*", " ");
        return "`" + (tableCell ? EscapePipe(text) : text) + "`";
    }

    /// <summary>Source as a fenced block whose fence no line of the source can close.</summary>
    private static void WriteCode(StringBuilder sb, string code)
    {
        var longest = Regex.Matches(code, "`+").Cast<Match>().Select(run => run.Length).DefaultIfEmpty(0).Max();
        var fence = new string('`', Math.Max(3, longest + 1));
        sb.Append(fence).Append("trulic\n").Append(code).Append('\n').Append(fence).Append("\n\n");
    }

    /// <summary>
    /// The rows that took a rule's outcome, linked to each row; then each
    /// claim that proved or sampled it, which runs no row. An outcome no row
    /// took says so, and one the build recorded no outcome for (a case the
    /// emitted code drops) says that instead.
    /// </summary>
    private static string ShownBy(Page page, DocOutcomeId outcome)
    {
        if (page.Links.Outcome(outcome) is not { } measured)
            return "no outcome recorded";
        var rows = measured.References.Where(reference => reference.Kind == DocEvidenceReferenceKind.Row)
            .Select(reference => EvidenceReference(page, reference)).ToList();
        var claims = measured.References.Where(reference => reference.Kind != DocEvidenceReferenceKind.Row)
            .Select(reference => EvidenceReference(page, reference)).ToList();
        var shown = rows.Count > 0
            ? string.Join(", ", rows) + (measured.Evidence == DocCoverageKind.UnverifiedOnly ? " (unverified)" : "")
            : measured.Evidence == DocCoverageKind.Dead ? "no row; proved unreachable" : "no row";
        return claims.Count == 0 ? shown : shown + "; " + string.Join(", ", claims);
    }

    /// <summary>Each verify block with its outcome and references, then its
    /// rows. A transitions block's row that expects the block's own refusal
    /// reads as a sentence (#744). A row that a coverage reference names
    /// carries its anchor (#1383).</summary>
    private static void WriteVerifications(Page page, IReadOnlyList<DocVerification> verifications, string anchorBase)
    {
        var sb = page.Builder;
        for (var block = 0; block < verifications.Count; block++)
        {
            var v = verifications[block];
            sb.Append("- **").Append(v.Name).Append("**");
            AppendDocSummary(sb, v.Docs);
            AppendResult(sb, v.Result);
            if (v.Fulfills.Count > 0)
                sb.Append(" — fulfills ").Append(page.References(v.Fulfills));
            sb.Append('\n');
            for (var row = 0; row < v.Assertions.Count; row++)
                sb.Append("  - ").Append(page.AnchorAt(DocEvidenceLinks.RowAnchor(anchorBase, block, row)))
                  .Append(NotAllowedSentence(v.Assertions[row].NotAllowed) ?? FormatVerifyAssertion(v.Assertions[row])).Append('\n');
        }
    }

    /// <summary>
    /// Renders the "Forall claims:" section. Each claim lists its name, its
    /// bindings (with the type the source wrote), its <c>where</c> clause,
    /// its references, and each row, whose comparison operator the
    /// expectation keeps, so <c>&lt;= item</c> / <c>&gt;= 0</c> round-trip.
    /// </summary>
    private static void WriteForallSection(Page page, IReadOnlyList<DocForallClaim> claims, string anchorBase)
    {
        var sb = page.Builder;
        sb.Append("**Forall claims:**\n\n");
        for (var index = 0; index < claims.Count; index++)
        {
            var claim = claims[index];
            var bindingList = string.Join(", ", claim.Bindings.Select(b => b.Type is null ? b.Name : $"{b.Name}: {b.Type}"));
            sb.Append("- ").Append(page.AnchorAt(DocEvidenceLinks.ClaimAnchor(anchorBase, index))).Append("**").Append(claim.Name).Append("**");
            AppendResult(sb, claim.Result);
            sb.Append(" — `forall (").Append(bindingList).Append(')');
            if (claim.Where is not null)
                sb.Append(" where ").Append(claim.Where);
            sb.Append('`');
            if (claim.Fulfills.Count > 0)
                sb.Append(" — fulfills ").Append(page.References(claim.Fulfills));
            sb.Append('\n');
            if (claim.Result is ClaimResult.Proven { Assumptions: { } assumptions })
                sb.Append("  - Assumption evidence: ").Append(assumptions).Append('\n');
            foreach (var assertion in claim.Assertions)
                sb.Append("  - ").Append(FormatVerifyAssertion(assertion)).Append('\n');
        }
        sb.Append('\n');
    }

    /// <summary>A claim's badge (<c> _[verified]_</c>, <c> _[sampled(40)]_</c>,
    /// <c> _[not run]_</c>): every claim has one (#407, #1392).</summary>
    private static void AppendResult(StringBuilder sb, ClaimResult result)
    {
        sb.Append(" _[").Append(result.Label()).Append("]_");
        var scope = ClaimScopePolicyFunctions.Describe(result is ClaimResult.Sampled ? "sampled" : result.Label());
        if (scope.Length > 0)
            sb.Append(" — ").Append(scope);
    }

    /// <summary>What a page shows for a value: its text, or the redaction marker (ADR-0017).</summary>
    private static string ValueText(DocValue value) => value switch
    {
        DocValue.Shown shown => shown.Text,
        DocValue.Redacted => "[redacted]",
        _ => throw new ArgumentOutOfRangeException(nameof(value), value, "not a value"),
    };

    private static void AppendDocSummary(StringBuilder sb, string? docs)
    {
        if (docs is not null)
            sb.Append(" — ").Append(EscapePipe(FlattenWhitespace(docs)));
    }

    private static void WriteDoc(StringBuilder sb, string? docs)
    {
        if (docs is not null)
            sb.Append(docs).Append("\n\n");
    }

    private static void WriteFieldsTable(Page page, IReadOnlyList<DocField> fields) =>
        WriteTable(page.Builder,
            [("Field", "-------", false), ("Type", "------", false), ("Tags", "------", true), ("Description", "-------------", true)],
            [.. fields.Select(f => new[]
            {
                $"`{f.Name}`",
                page.Type(f.Type),
                f.Tags.Count == 0 ? null : string.Join(" ", f.Tags.Select(t => $"`{t.Text}`")),
                f.Docs is null ? null : EscapePipe(FlattenWhitespace(f.Docs)),
            })]);

    private static void WriteVariantList(Page page, IReadOnlyList<DocVariant> variants)
    {
        var sb = page.Builder;
        foreach (var v in variants)
        {
            sb.Append("- **`").Append(v.Name).Append('`');
            // Variant fields render their tag annotations (`@PII Email: String`),
            // matching the source form.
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

    /// <summary>
    /// Renders every <c>example</c> block. A header line labels the example
    /// (with its doc). An example with assignments renders them as a fenced
    /// <c>trulic</c> block; one without emits only the header line. A value
    /// at a field that carries a redacting tag renders as the placeholder
    /// (#406, ADR-0017).
    /// </summary>
    private static void WriteExamplesSection(StringBuilder sb, IReadOnlyList<DocExample> examples)
    {
        foreach (var ex in examples)
        {
            sb.Append("**Example `").Append(ex.Name)
              .Append(ex.Type is null ? "" : ": " + ex.Type).Append("`**");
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

    /// <summary>
    /// A <c>transitions</c> block (#744): the union a decorating block takes
    /// over, the unions it is built from, its seed, a whole record's
    /// commands, the facts' arrows, the coverage matrix and the diagram, the
    /// requirements and rationale of its arrows, then its claims. Only the
    /// diagram depends on there being edges to draw: a block that declares
    /// nothing but a <c>verify</c> still owns a claim the module badge folds.
    /// </summary>
    private static void WriteTransitions(Page page, DocTransitionGraph graph, DocTransitionCoverage? coverage, string anchorBase)
    {
        var sb = page.Builder;
        if (graph.Decorates is { } union)
            sb.Append("**Decorates:** the transitions of union `").Append(union)
              .Append("`, which declares the graph. Each transition takes the union's parameters first, then this block's own.\n\n");
        WriteBuiltFrom(sb, graph);
        if (graph.Init is { Count: > 0 } record)
            sb.Append("**Initial record:** ")
              .Append(string.Join(", ", record.Select(assignment => $"`{assignment.Path + ": " + assignment.Value}`")))
              .Append("\n\n");
        if (graph.WholeRecord)
            WriteRecordCommands(sb, graph.Commands);
        WriteFacts(sb, graph);
        // A whole record is one state, so it has neither the table nor the
        // diagram (#744, D6).
        if (!graph.WholeRecord)
        {
            if (coverage is not null)
                WriteCoverageMatrix(page, coverage);
            WriteTransitionStateDiagram(sb, graph);
        }

        if (graph.Requirements.Count > 0)
        {
            sb.Append("**Transition requirements:**\n\n");
            foreach (var requirement in graph.Requirements)
                sb.Append("- **").Append(requirement.Command).Append(": ").Append(requirement.Arrow)
                  .Append("** — fulfills ").Append(page.References(requirement.Fulfills)).Append('\n');
            sb.Append('\n');
        }

        if (graph.Rationale.Count > 0)
        {
            sb.Append("**Transition rationale:**\n\n");
            foreach (var line in graph.Rationale)
                sb.Append("- **").Append(line.Arrow is null ? line.Command : $"{line.Command}: {line.Arrow}")
                  .Append("** — ").Append(FlattenWhitespace(line.Because)).Append('\n');
            sb.Append('\n');
        }

        if (graph.Verifications.Count > 0)
        {
            sb.Append("**Verified transitions:**\n\n");
            WriteVerifications(page, graph.Verifications, anchorBase);
            sb.Append('\n');
        }
        // A claim over a transition reads as a function's does.
        if (graph.ForallClaims.Count > 0)
            WriteForallSection(page, graph.ForallClaims, anchorBase);
    }

    /// <summary>The unions a block's facts come from (#744): a read model
    /// is "Built from" the events it folds.</summary>
    private static void WriteBuiltFrom(StringBuilder sb, DocTransitionGraph graph)
    {
        if (graph.Handles.Count == 0)
            return;
        sb.Append("**Built from:** ")
          .Append(string.Join(", ", graph.Handles.Select(group => group.Rejects is null
              ? $"`{group.Union}`"
              : $"`{group.Union}` (rejects `{group.Rejects}`)")))
          .Append("\n\n");
    }

    /// <summary>
    /// Each fact's arrows (#744), one row each, as written, then each
    /// <c>check</c>. "(uncertified)" marks an arrow whose chain the solver
    /// could not state, as the coverage matrix marks a command's cell.
    /// </summary>
    private static void WriteFacts(StringBuilder sb, DocTransitionGraph graph)
    {
        var facts = graph.Handles.SelectMany(group => group.Members).ToList();
        if (facts.Count == 0)
            return;
        sb.Append("| Fact | Arrow |\n|------|-------|\n");
        foreach (var fact in facts)
        {
            var name = EscapePipe(fact.Text);
            foreach (var arrow in fact.Arrows)
                sb.Append("| `").Append(name).Append("` | `").Append(EscapePipe(arrow.Text)).Append('`')
                  .Append(arrow.Uncertified ? " (uncertified)" : "").Append(CheckSpans(arrow.Checks)).Append(" |\n");
        }
        sb.Append('\n');
    }

    private static string CheckSpans(IReadOnlyList<DocCheck> checks) =>
        string.Concat(checks.Select(check => " " + CheckCode(check)));

    private static string CheckCode(DocCheck check)
    {
        var text = $"check {EscapePipe(check.Condition)} rejects {EscapePipe(check.Rejects)}";
        var longest = Regex.Matches(text, "`+").Cast<Match>().Select(run => run.Length).DefaultIfEmpty(0).Max();
        var delimiter = new string('`', longest + 1);
        return delimiter + text + delimiter;
    }

    /// <summary>
    /// A whole record's commands (#744), one row per arrow as written: the
    /// command with its parameters, the arrow, then each <c>check</c>; a
    /// command's <c>otherwise</c> is a row of its own. The record is one
    /// state, so this is where its commands are listed.
    /// </summary>
    private static void WriteRecordCommands(StringBuilder sb, IReadOnlyList<DocCommand> commands)
    {
        if (commands.Count == 0)
            return;
        sb.Append("| Command | Arrow |\n|---------|-------|\n");
        foreach (var command in commands)
        {
            var name = command.Params.Count == 0
                ? command.Name
                : $"{command.Name}({string.Join(", ", command.Params.Select(p => $"{p.Name}: {p.Type}"))})";
            foreach (var arrow in command.Arrows)
                sb.Append("| `").Append(EscapePipe(name)).Append("` | `").Append(EscapePipe(arrow.Text)).Append('`')
                  .Append(CheckSpans(arrow.Checks)).Append(" |\n");
            if (command.Otherwise is { } otherwise)
                sb.Append("| `").Append(EscapePipe(name)).Append("` | `otherwise rejects ")
                  .Append(EscapePipe(otherwise)).Append("` |\n");
        }
        sb.Append('\n');
    }

    /// <summary>
    /// "Commands by state" (#744): one row per state and one column per
    /// command. A cell reads "→ `Paid` when `amount &gt;= 10`", "keeps
    /// `Open`", "otherwise rejects `E.M`", "not allowed", or "—" where the
    /// command takes no part in the row; "(uncertified)" marks a chain the
    /// solver could not state. The rows and claims that took an arrow follow
    /// it in brackets (#1383).
    /// </summary>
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
                    // A source pattern (#744 with #1241, D16) is written
                    // before its arrow: the guard reads the names it binds.
                    var parts = cell.Arrows.Select(step =>
                        (step.Pattern is { } pattern ? $"`{EscapePipe(pattern)}` " : "")
                        + (step.Unchanged ? $"keeps `{step.To}`" : $"→ `{step.To}`")
                        + (step.When is { } when ? $" when `{EscapePipe(when)}`" : "")
                        + CheckSpans(step.Checks)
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

    /// <summary>
    /// A row or claim that took an arrow (#1383): its source block's label
    /// and one-based row, or the claim and how it held, linked to that row
    /// or claim. A reference no block names keeps its recorded identity and
    /// gets no link. The brackets around the list are escaped, so no reader
    /// takes one for the start of a link.
    /// </summary>
    private static string EvidenceReference(Page page, DocEvidenceReference reference) =>
        page.Links.Find(reference) is { } destination
            ? $"[{EscapeInline(destination.Text)}]({destination.Module}.md#{destination.Anchor})"
            : $"{DocJson.NameOf(reference.Kind)} `{reference.Target}.{reference.Entry}`";

    /// <summary>Authored text as literal link text inside a table cell:
    /// each character that could open or end inline markup is escaped.</summary>
    private static string EscapeInline(string text)
    {
        var sb = new StringBuilder(text.Length);
        foreach (var ch in text)
        {
            if (ch is '\r' or '\n')
            {
                sb.Append(ch == '\r' ? "\\r" : "\\n");
                continue;
            }
            if (ch is '\\' or '`' or '*' or '_' or '[' or ']' or '<' or '>' or '|')
                sb.Append('\\');
            sb.Append(ch);
        }
        return sb.ToString();
    }

    private static void WriteTransitionStateDiagram(StringBuilder sb, DocTransitionGraph graph)
    {
        var mermaid = MermaidEmitter.Emit(graph);
        if (mermaid.Length == 0)
            return;

        sb.Append("**State transitions:**\n\n");

        // #504: the `using [...]` capability clause on the transitions block.
        if (graph.Capabilities.Count > 0)
            sb.Append("**Uses capabilities:** ")
              .Append(string.Join(", ", graph.Capabilities.Select(c => $"`{c}`")))
              .Append("\n\n");

        if (graph.Notes.Count > 0)
        {
            sb.Append("**Transition notes:**\n\n");
            foreach (var note in graph.Notes)
                sb.Append("- **").Append(note.Command).Append("** — ")
                  .Append(EscapePipe(FlattenWhitespace(note.Docs))).Append('\n');
            sb.Append('\n');
        }

        sb.Append("```mermaid\n").Append(mermaid).Append("```\n\n");

        // "Starts as" and "Final states" (#744, #936): the states the entry
        // enters, and the states no arrow leaves, as `IsTerminal` answers.
        if (graph.StartStates.Count > 0)
            sb.Append("**Starts as:** ").Append(string.Join(", ", graph.StartStates.Select(s => $"`{s}`"))).Append("\n\n");
        if (graph.FinalStates is { Count: > 0 } finals)
            sb.Append("**Final states:** ").Append(string.Join(", ", finals.Select(s => $"`{s}`"))).Append("\n\n");

        // The `never` claims, one line each with its `because`; `never ever`
        // reads "by any route" (#744).
        if (graph.Never.Count > 0)
        {
            sb.Append("**Never:**\n\n");
            foreach (var claim in graph.Never)
            {
                sb.Append("- `").Append(string.Join("`, `", claim.From)).Append("` never reaches `")
                  .Append(claim.To).Append('`')
                  .Append(claim.Ever ? ", by any route" : " by one arrow");
                if (claim.Reason is not null)
                    sb.Append(" — ").Append(EscapePipe(FlattenWhitespace(MermaidEmitter.SanitizeLabel(claim.Reason))));
                sb.Append('\n');
            }
            sb.Append('\n');
        }
    }

    /// <summary>
    /// A row that expects the block's own refusal (#744):
    /// <c>Ship(Draft) rejects NotAllowed</c> reads "`Ship` is not allowed
    /// while `Draft`", and on a field machine "`Ship` is not allowed on
    /// `Order.Draft`". Null for any other row.
    /// </summary>
    private static string? NotAllowedSentence(DocNotAllowed? notAllowed) => notAllowed switch
    {
        null => null,
        { State: { } state } => $"`{notAllowed.Command}` is not allowed while `{state}`",
        _ => $"`{notAllowed.Command}` is not allowed on `{notAllowed.Record ?? ""}`",
    };

    /// <summary>
    /// A row as a single-line Markdown bullet body: its inputs as code, its
    /// expectation as written, and the type of each value whose text does
    /// not name it (#1241, D5). Code spans retain their literal text.
    /// </summary>
    private static string FormatVerifyAssertion(DocAssertion assertion)
    {
        // A row of facts that names its starting state (#744) reads as written.
        var inputs = assertion.Inputs.Select(input =>
            input.Path is null ? ValueText(input.Value) : $"{input.Path}: {ValueText(input.Value)}").ToList();
        var inputBlock = assertion.From is { } from
            ? $"{inputs[0]} from {from}"
            : inputs.Count == 1 ? inputs[0] : $"({string.Join(", ", inputs)})";
        var inferred = assertion.Inferred.Select(value => $"`{value.Value}: {value.Type}`").Distinct(StringComparer.Ordinal).ToList();
        var suffix = inferred.Count == 0 ? "" : " — inferred: " + string.Join(", ", inferred);
        return $"`{inputBlock}` {EscapePipe(FormatExpected(assertion.Expected))}{suffix}";
    }

    /// <summary>
    /// An expectation as written, compound forms such as <c>== value emits
    /// [...]</c> and <c>is value tagged [@Tag]</c> included. A comparison
    /// row prints in the spelling it was written with (#744; local review N6):
    /// <c>is</c> or <c>is not</c>, or its operator.
    /// </summary>
    private static string FormatExpected(DocExpected expected) => expected switch
    {
        DocExpected.Compares compares => FormatCompares(compares),
        DocExpected.Matches matches => "is { " + string.Join(", ", matches.Items.Select(item => item switch
        {
            DocPatternItem.Field field => $"{field.Path}: {ValueText(field.Value)}",
            DocPatternItem.Predicate predicate => ValueText(predicate.Condition),
            _ => throw new ArgumentOutOfRangeException(nameof(expected), item, "not a pattern item"),
        })) + " }",
        DocExpected.Rejects rejects => "rejects " + ValueText(rejects.Value),
        _ => throw new ArgumentOutOfRangeException(nameof(expected), expected, "not an expectation"),
    };

    private static string FormatCompares(DocExpected.Compares compares)
    {
        var keyword = (compares.Op, compares.SpelledIs) switch
        {
            (DocComparison.Equal, true) => "is",
            (DocComparison.NotEqual, true) => "is not",
            var (op, _) => op.Text(),
        };
        var parts = new List<string> { $"{keyword} {ValueText(compares.Value)}" };
        if (compares.Emits is { } emits)
            parts.Add("emits [" + string.Join(", ", emits) + "]");
        if (compares.Tagged is { } tagged)
            parts.Add((tagged.Not ? "not tagged [" : "tagged [") + string.Join(", ", tagged.Tags) + "]");
        return string.Join(" ", parts);
    }

    /// <summary>
    /// The index cell for a module's rationale: its first sentence, with the
    /// same tracker substitution the page applies to the body, so an issue
    /// reference is a link in both artifacts or in neither.
    /// <para>
    /// A block that is empty still exists, and the page renders a Rationale
    /// section for it, so the summary says it is empty. A module with no
    /// block gets no summary.
    /// </para>
    /// </summary>
    private static string SummarizeRationale(string rationale, IReadOnlyDictionary<string, string> trackers)
    {
        var flattened = FlattenWhitespace(rationale);
        if (flattened.Length == 0) return "_empty rationale_";

        // Cut first, substitute second: the sentence boundary is a fact about
        // the authored text, not about a link the emitter injected. No fixture
        // separates the two orders today, because an injected
        // `[PREFIX-id](url)` cannot span a boundary — neither half holds a
        // terminator followed by a space — and for the same reason cutting
        // first can never split a token the substitution would replace.
        return TrackerLinkSubstitution.Apply(FirstSentence(flattened), trackers);
    }

    /// <summary>
    /// Collapses every run of whitespace — newlines included — into a single
    /// space, in one linear pass. A Markdown table cell cannot hold a newline,
    /// so every cell built from authored prose goes through this first.
    /// </summary>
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


    /// <summary>
    /// The first sentence of already-flattened prose: text up to an unescaped
    /// <c>.</c> / <c>?</c> / <c>!</c> followed by a space and then by a
    /// non-lowercase character. Text with no such boundary is returned whole.
    /// <para>
    /// The lookahead is lowercase-follower only and guesses at no English:
    /// it keeps "e.g. the parser" intact, and it cuts "U.S. GAAP" at "U.S.".
    /// A terminator inside a closing <c>"</c> or <c>)</c> has no space after
    /// it, so it never cuts. Both limits are pinned by
    /// <c>EmitIndex_TheSentenceRuleCutsUnlessTheFollowerIsLowercase</c>.
    /// </para>
    /// <para>
    /// A backslash-escaped terminator never cuts: GFM renders <c>U.S\. GAAP</c>
    /// as "U.S. GAAP", so the escape is the author's control for an
    /// abbreviation, pinned by <c>EmitIndex_AnEscapedTerminator_IsNotASentenceBoundary</c>.
    /// </para>
    /// </summary>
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

    /// <summary>
    /// Whether <paramref name="index"/> falls inside a <c>[text](target)</c>
    /// link, the one inline construct a cut damages rather than blemishes:
    /// the target is lost outright, while every other construct survives as a
    /// stray literal delimiter that costs a character and no information.
    /// <para>
    /// A <c>[</c> opens a link only when its <c>]</c> is followed immediately
    /// by <c>(</c>, so <c>[0, n)</c> beside a later <c>[the docs]</c> opens
    /// nothing — which is what GFM does with it. A backslash-escaped bracket
    /// is not a delimiter; see <see cref="MatchingBracket"/>.
    /// </para>
    /// </summary>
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

    /// <summary>
    /// The <c>]</c> that closes the <c>[</c> at <paramref name="open"/>,
    /// counting nesting and skipping escaped brackets, or <c>-1</c> when none
    /// does. Taking the FIRST <c>]</c> instead reads <c>[a [b] c](url)</c> as
    /// ending at the inner bracket, finds no <c>(</c> after it, and concludes
    /// there is no link — so the cut it was meant to refuse is allowed and the
    /// target is lost. Counting an escaped bracket loses the same target:
    /// <c>[a [b] c](url)</c>, <c>[a \] b](url)</c> and <c>[a \[ b](url)</c>
    /// are all real links in GFM. An escaped <c>\[</c> opens nothing, so it
    /// has no close: without that, the scan runs on and returns a LATER
    /// bracket's <c>]</c>, and a boundary outside every link reads as inside
    /// one.
    /// </summary>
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

    /// <summary>
    /// Whether the character at <paramref name="index"/> carries a backslash
    /// escape, by the parity of the backslash run before it: <c>\]</c> is a
    /// literal bracket, <c>\\]</c> a live one after an escaped backslash.
    /// </summary>
    private static bool IsEscaped(string s, int index)
    {
        var backslashes = 0;
        for (var i = index - 1; i >= 0 && s[i] == '\\'; i--) backslashes++;

        return backslashes % 2 == 1;
    }

    /// <summary>
    /// Escape every <c>|</c> so it cannot split a table row.
    /// <para>
    /// Unconditionally, so the rule can be stated. A backslash the author
    /// wrote immediately before a pipe joins the added escape as
    /// <c>\\|</c>; GFM unescapes twice, so the row survives and the authored
    /// backslash is silently dropped from the cell — a known limit, and the
    /// behaviour at the base of this change.
    /// <b>Normalizing an already-escaped pipe first does not remove that
    /// limit, it moves it</b>: a backslash RUN before a pipe is decidable only
    /// by parity, which a replace cannot do, so the same rendering then
    /// appears for <c>\\|</c> instead. Whichever input hits it, the row
    /// survives and one authored backslash is dropped. A rule that escapes
    /// the run as well as the pipe would close it, and is the owner's call
    /// rather than this method's.
    /// </para>
    /// <para>
    /// The pipe is the only character touched. Authored prose IS Markdown here
    /// — <see cref="DocCommentNormalizer"/> preserves relative indentation for
    /// exactly that reason (#196), and a rationale body reaches the page raw —
    /// so escaping any other metacharacter renders a backslash the author never
    /// wrote, and inside a code span, where a backslash is literal, it changes
    /// the expression on display. Where authored text can break its CONTAINER
    /// rather than its own rendering, this repo sanitizes instead of escaping;
    /// <c>MermaidEmitter.SanitizeLabel</c> is that decision (#519).
    /// </para>
    /// </summary>
    private static string EscapePipe(string s) =>
        s.Replace("|", "\\|");

}
