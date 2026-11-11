using System.Text;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Config;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.CodeGen;

/// <summary>
/// Emits human-readable Markdown documentation for a module.
/// Sibling to <see cref="DocumentationJsonEmitter"/>: the JSON is the machine
/// contract, this is the committable rendering.
/// </summary>
public static class DocumentationMarkdownEmitter
{
    /// <summary>
    /// Render the Requirements Coverage page: one section per unique
    /// <c>REQ-*</c> identifier, listing every site that claims to fulfil
    /// it. This is a cross-module view — the full module list must be
    /// passed, not a single module. Returns <c>null</c> when no
    /// <c>fulfills</c> annotations exist anywhere in the repo, so the
    /// caller can skip writing an empty page. Each heading links its ID
    /// through the <see cref="TrulicProjectConfig.Trackers"/> of <paramref name="config"/>.
    /// </summary>
    public static string? EmitRequirements(IReadOnlyList<ModuleDecl> modules, TrulicProjectConfig? config = null)
    {
        var requirements = GovernanceViews.BuildRequirements(modules);
        if (requirements.Count == 0) return null;
        var trackers = (config ?? TrulicProjectConfig.Empty).Trackers;

        var sb = new StringBuilder();
        sb.Append("# Requirements Coverage\n\n");
        sb.Append("Every `fulfills(\"<id>\")` annotation in the repo, grouped by ");
        sb.Append("reference id (e.g. `REQ-*`, `SPEC-*`, `GH-*`, `JIRA-*`). ");
        sb.Append("Anchors point at the fulfilling function, verification ");
        sb.Append("(on a function or a transitions block), ");
        sb.Append("or transition arrow.\n\n");

        foreach (var req in requirements)
        {
            sb.Append("## ").Append(TrackerLinkSubstitution.Apply(req.Id, trackers)).Append("\n\n");
            foreach (var anchor in req.FulfilledBy)
            {
                sb.Append("- **").Append(anchor.Module).Append("** — ").Append(anchor.Kind);
                switch (anchor.Kind)
                {
                    case "function":
                        sb.Append(" `").Append(anchor.Function).Append('`');
                        break;
                    case "verification":
                        if (anchor.Function.Length > 0)
                            sb.Append(" `").Append(anchor.Function).Append('`');
                        else if (anchor.Shape is not null)
                            sb.Append(" on `").Append(anchor.Shape).Append('`');
                        if (anchor.Verification is not null)
                            sb.Append(" / verify `").Append(anchor.Verification).Append('`');
                        break;
                    case "transition":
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
    /// declarations, application sites, and propagation targets.
    /// Returns <c>null</c> when the repo has no tags, so callers can
    /// skip writing an empty page.
    /// </summary>
    public static string? EmitTagGovernance(IReadOnlyList<ModuleDecl> modules)
    {
        var entries = GovernanceViews.BuildTagGovernance(modules);
        if (entries.Count == 0) return null;

        var sb = new StringBuilder();
        sb.Append("# Tag Governance\n\n");
        sb.Append("Every tag mentioned by the repo, with its declaration(s), ");
        sb.Append("application sites, and propagation targets. Tags that are ");
        sb.Append("applied but never declared are surfaced with an empty ");
        sb.Append("**Declared in** section so drift is visible.\n\n");

        foreach (var entry in entries)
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
                    {
                        sb.Append(" — blocks [");
                        sb.Append(string.Join(", ", d.Blocks));
                        sb.Append(']');
                    }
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
                    sb.Append("- `").Append(s.Module).Append("` — ").Append(s.Target);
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
    /// linking the page <see cref="Emit(ModuleDecl)"/> writes, summarized by
    /// the rationale's first sentence. Always returns a page.
    /// <para>
    /// <paramref name="moduleStatus"/> maps module name to the worst badge
    /// across that module's claims (<c>DocClaimStatusMap.BuildModuleRollup</c>).
    /// Three badges, because three different things can be true: a module
    /// absent from the map declares no claim (<c>no claims</c>), a module
    /// mapped to <c>null</c> declares one that verification never answered
    /// (<c>no result</c>), and any other module carries its outcome. Passing
    /// <c>null</c> for the whole map renders no badge at all, because a build
    /// that ran no claims has no status to report (#407).
    /// </para>
    /// </summary>
    public static string EmitIndex(
        IReadOnlyList<ModuleDecl> modules,
        bool hasRequirements,
        bool hasGovernance,
        IReadOnlyDictionary<string, string?>? moduleStatus = null,
        TrulicProjectConfig? config = null)
    {
        var sb = new StringBuilder();
        sb.Append("# Modules\n\n");
        sb.Append("Auto-generated by `trulic compile`. Each build replaces this folder whole, ");
        sb.Append("so do not edit or add files here.\n");

        var tree = IndexNode.Build(modules);
        WriteIndexGroup(sb, tree, level: 1, moduleStatus, config ?? TrulicProjectConfig.Empty);

        if (hasRequirements || hasGovernance)
        {
            sb.Append("\n## Derived views\n\n");
            if (hasRequirements) sb.Append("- [Requirements Coverage](REQUIREMENTS.md)\n");
            if (hasGovernance) sb.Append("- [Tag Governance](GOVERNANCE.md)\n");
        }

        return sb.ToString();
    }

    /// <summary>
    /// Writes one group of the index: its own module and its leaf modules as
    /// one list, then each subgroup under a heading one level deeper.
    /// Subgroups come last because a heading ends the list above it.
    /// </summary>
    private static void WriteIndexGroup(
        StringBuilder sb,
        IndexNode group,
        int level,
        IReadOnlyDictionary<string, string?>? moduleStatus,
        TrulicProjectConfig config)
    {
        var shown = group.Children.Values.Select(IndexNode.Collapse).ToList();
        var entries = shown.Where(n => n.Children.Count == 0).ToList();
        var subgroups = shown.Where(n => n.Children.Count > 0).ToList();

        if (group.Module is not null || entries.Count > 0)
        {
            sb.Append('\n');
            if (group.Module is not null)
                WriteIndexEntry(sb, group.Module, group.FullName, moduleStatus, config);
            foreach (var entry in entries)
            {
                var label = group.FullName.Length == 0
                    ? entry.FullName
                    : entry.FullName[(group.FullName.Length + 1)..];
                WriteIndexEntry(sb, entry.Module!, label, moduleStatus, config);
            }
        }

        foreach (var subgroup in subgroups)
        {
            sb.Append('\n').Append('#', Math.Min(level + 1, 6))
              .Append(" `").Append(subgroup.FullName).Append("`\n");
            WriteIndexGroup(sb, subgroup, level + 1, moduleStatus, config);
        }
    }

    private static void WriteIndexEntry(
        StringBuilder sb,
        ModuleDecl module,
        string label,
        IReadOnlyDictionary<string, string?>? moduleStatus,
        TrulicProjectConfig config)
    {
        // A module name is a dotted identifier, so it needs no URL escaping
        // and the link target is exactly the file name `Emit` is written to.
        sb.Append("- [`").Append(label).Append("`](").Append(module.Name).Append(".md)");
        if (moduleStatus is not null)
        {
            var badge = moduleStatus.TryGetValue(module.Name, out var status)
                ? status ?? "no result"
                : "no claims";
            sb.Append(" _[").Append(badge).Append("]_");
        }

        sb.Append(" — ").Append(SummarizeRationale(module.Rationale, config)).Append('\n');
    }

    /// <summary>One name segment of the index tree.</summary>
    private sealed class IndexNode(string fullName)
    {
        public string FullName { get; } = fullName;

        public ModuleDecl? Module { get; private set; }

        public SortedDictionary<string, IndexNode> Children { get; } = new(StringComparer.Ordinal);

        public static IndexNode Build(IReadOnlyList<ModuleDecl> modules)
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
    /// Render a module to Markdown. The output is self-contained: it lists the
    /// module name, rationale, tags, types, traits, unions, errors, shapes,
    /// entities, and functions — each surfacing its doc comment when present.
    /// </summary>
    public static string Emit(ModuleDecl module) =>
        Emit(module, config: null, out _);

    /// <summary>
    /// Render a module to Markdown and surface any diagnostics collected by
    /// sub-emitters (e.g. <see cref="MermaidEmitter"/> transition-state
    /// validation warnings).
    /// </summary>
    public static string Emit(ModuleDecl module, out IReadOnlyList<Diagnostic> diagnostics) =>
        Emit(module, config: null, out diagnostics);

    /// <summary>
    /// Render a module to Markdown, applying tracker link substitution from
    /// <paramref name="config"/> to fulfills references and free-form doc strings.
    /// </summary>
    public static string Emit(
        ModuleDecl module,
        TrulicProjectConfig? config,
        out IReadOnlyList<Diagnostic> diagnostics)
        => Emit(module, config, externTaint: null, out diagnostics);

    /// <summary>
    /// Overload that surfaces the per-function <c>reachesExtern</c> flag (#280).
    /// The caller builds one <see cref="ExternTaintAnalyzer"/> over the full
    /// module set and passes it for every module so cross-module extern reach
    /// resolves; <c>null</c> omits the flag.
    /// </summary>
    public static string Emit(
        ModuleDecl module,
        TrulicProjectConfig? config,
        ExternTaintAnalyzer? externTaint,
        out IReadOnlyList<Diagnostic> diagnostics,
        IReadOnlyDictionary<string, string>? verificationStatus = null,
        IReadOnlyList<ModuleDecl>? allModules = null,
        IReadOnlyList<ModuleTrustEntry>? buildTrust = null,
        DocInferredTypes? inferred = null,
        IReadOnlyDictionary<string, DocCallerCredit>? callerCredit = null, DocEvidenceReport? evidence = null)
    {
        var collected = new List<Diagnostic>();
        var types = inferred ?? DocInferredTypes.None;
        var result = EmitCore(module, config ?? TrulicProjectConfig.Empty, externTaint, collected, verificationStatus, allModules, buildTrust,
            value => types.InferredOf(module.Name, value), callerCredit, evidence);
        diagnostics = collected;
        return result;
    }

    private static string EmitCore(ModuleDecl module, TrulicProjectConfig config, ExternTaintAnalyzer? externTaint, List<Diagnostic> diagnostics, IReadOnlyDictionary<string, string>? verificationStatus, IReadOnlyList<ModuleDecl>? allModules, IReadOnlyList<ModuleTrustEntry>? buildTrust, Func<AstNode, string?> inferredOf, IReadOnlyDictionary<string, DocCallerCredit>? callerCredit = null, DocEvidenceReport? evidence = null)
    {
        // An injected error variant (Unexpected) can originate in another
        // module — an extern returning Result<_, ThisError>. Resolve those over the full module set so the
        // Markdown error surface matches the JSON artifact; fall back to this
        // module alone when the caller renders a single module.
        var visibleModules = allModules ?? [module];
        // #406 / ADR-0017: tag names whose sample values and verify literals are
        // always redacted, collected over the visible module set so an imported
        // `@Secret` still redacts.
        var redactingTagNames = DocRedaction.CollectRedactingTagNames(visibleModules);
        // ADR-0017, review N20: a row's literal reads its tagged fields as the
        // placeholder, in every section that writes a row.
        using var taggedFields = DocTaggedFields.Use(DocTaggedFields.Of(visibleModules, redactingTagNames));
        var sb = new StringBuilder();
        var header = module.IsExtern ? "# Extern module: " : "# Module: ";
        sb.Append(header).Append(module.Name).Append("\n\n");
        sb.Append("_Numeric model: `").Append(DocumentationJsonEmitter.NumericModel).Append("` (language reference §4.8)._\n\n");

        // #306: surface the resolved emit namespace when a prefix moves the
        // generated C# away from the module name. The header keeps the Trulic
        // module name — the emit namespace is a host-binding annotation.
        var emitNamespace = EmitNamespaceResolver.Resolve(module, config);
        if (!string.Equals(emitNamespace, module.Name, StringComparison.Ordinal))
        {
            sb.Append("_Emit namespace: `").Append(emitNamespace).Append("`_\n\n");
        }

        // ADR-0005: surface the host C# implementation binding for extern modules.
        if (module.ImplPaths.Count > 0)
        {
            sb.Append("_Implemented by: ")
              .Append(string.Join(", ", module.ImplPaths.Select(p => $"`{p}`")))
              .Append("_\n\n");
        }

        if (module.Rationale is not null)
        {
            sb.Append("## Rationale\n\n");
            var rationaleText = TrackerLinkSubstitution.Apply(
                module.Rationale.Text.Trim(), config.Trackers);
            sb.Append("> ").Append(rationaleText.Replace("\n", "\n> ")).Append("\n\n");
        }

        var tags = module.Declarations.OfType<TagDecl>().ToList();
        if (tags.Count > 0)
            WriteTagsSection(sb, tags);

        // A field machine's states resolve through the module's imports, as
        // the generated IsTerminal resolves them.
        var moduleLookup = CSharpEmitter.BuildModuleLookup(visibleModules);
        var obligations = DocCallerCredit.ObligationsOf(module, visibleModules, callerCredit);
        var analysis = ModuleAnalysis.Build(module, visibleModules);
        var typed = analysis.Typed;
        void WriteDeclarations(DeclarationHeadings headings)
        {
            var declarations = module.Declarations.Where(d => headings.Shows(VisibilityRules.Of(d))).ToList();

            var types = declarations.OfType<TypeAliasDecl>().ToList();
            if (types.Count > 0)
                WriteTypesSection(sb, headings, module.Name, types, config, verificationStatus, inferredOf);

            var traits = declarations.OfType<TraitDecl>().ToList();
            if (traits.Count > 0)
                WriteTraitsSection(sb, headings, traits);

            var unions = declarations.OfType<UnionDecl>().ToList();
            if (unions.Count > 0)
                WriteUnionsSection(sb, headings, unions, diagnostics, config, module.Name, verificationStatus, inferredOf, evidence);

            var enums = declarations.OfType<EnumDecl>().ToList();
            if (enums.Count > 0)
                WriteEnumsSection(sb, headings, enums);

            var errors = declarations.OfType<ErrorDecl>().ToList();
            if (errors.Count > 0)
                WriteErrorsSection(sb, headings, errors, module.Name, ExternContracts.InjectedErrors(visibleModules));

            var shapes = declarations.OfType<ShapeDecl>().ToList();
            if (shapes.Count > 0)
                WriteShapesSection(sb, headings, shapes, module, moduleLookup, diagnostics, config, redactingTagNames, module.Name, verificationStatus, inferredOf, evidence);

            var entities = declarations.OfType<EntityDecl>().ToList();
            if (entities.Count > 0)
                WriteEntitiesSection(sb, headings, entities, module, moduleLookup, diagnostics, config, redactingTagNames, module.Name, verificationStatus, inferredOf, evidence);

            var functions = declarations.OfType<FunctionDecl>().ToList();
            if (functions.Count > 0)
                WriteFunctionsSection(sb, headings, functions, module.Name, externTaint, config, diagnostics, redactingTagNames, verificationStatus, obligations, inferredOf, typed.RowSlotOf, callerCredit, evidence);
        }

        WriteDeclarations(DeclarationHeadings.Public);
        if (module.Declarations.Any(d => VisibilityRules.Of(d) == Visibility.Private))
        {
            sb.Append("## Private\n\n");
            sb.Append("Only this module uses these declarations: another module cannot import them, and the host cannot call or name them.\n\n");
            WriteDeclarations(DeclarationHeadings.PrivateOnes);
        }

        if (evidence is not null)
        {
            var nonFunctions = DocOutcomeOwners.Of(module, analysis).Where(owner => owner.Kind != "function")
                .Where(owner => evidence.Owners.ContainsKey(owner.Target)).Select(owner =>
                    new KeyValuePair<string, DocOwnerEvidence>(owner.Target, evidence.Owners[owner.Target])).ToArray();
            if (nonFunctions.Length > 0)
            {
                sb.Append("## Outcome owner evidence\n\n");
                foreach (var owner in nonFunctions)
                    sb.Append("### `").Append(owner.Key).Append("`\n\n**Evidence:** ").Append(owner.Value.CoverageSummary).Append("\n\n**Mutation:** ").Append(owner.Value.Mutation?.Summary ?? "not measured").Append("\n\n");
            }
            if (evidence.Modules.TryGetValue(module.Name, out var total))
                sb.Append("## Module evidence\n\n**Evidence:** ").Append(total.CoverageSummary).Append("\n\n**Mutation:** ").Append(total.Mutation?.Summary ?? "not measured").Append("\n\n");
        }
        WriteTrustSection(sb, TrustReport.For(module, visibleModules, externTaint ?? ExternTaintAnalyzer.Analyze(visibleModules), buildTrust), evidence?.Modules.TryGetValue(module.Name, out var trustTotal) == true ? trustTotal : null);

        return sb.ToString();
    }

    // -------------------------------------------------------------------------
    // Sections
    // -------------------------------------------------------------------------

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

        public bool Shows(Visibility? visibility) => (visibility == Visibility.Private) == Private;

        public void Section(StringBuilder sb, string title)
        {
            if (!Private) sb.Append("## ").Append(title).Append("\n\n");
        }

        /// <summary>What a type's heading puts before its name.</summary>
        public string TypeLead(string keyword) => Private ? "private " + keyword + " " : "";
    }

    private static void WriteTagsSection(StringBuilder sb, List<TagDecl> tags)
    {
        sb.Append("## Tags\n\n");
        sb.Append("| Tag | Propagates | Blocks | Parameters |\n");
        sb.Append("|-----|:---------:|--------|------------|\n");
        foreach (var t in tags)
        {
            var blocks = t.Blocks.Count == 0 ? "—" : string.Join(", ", t.Blocks);
            var parameters = t.Fields.Count == 0
                ? "—"
                : string.Join(", ", t.Fields.Select(f => $"`{f.Name}: {f.Type.Format()}`"));
            sb.Append("| `@").Append(t.Name).Append("` | ")
              .Append(t.Propagates ? "yes" : "no").Append(" | ")
              .Append(blocks).Append(" | ")
              .Append(parameters).Append(" |\n");
        }
        sb.Append('\n');
    }

    private static void WriteTypesSection(
        StringBuilder sb, DeclarationHeadings headings, string moduleName, List<TypeAliasDecl> types,
        TrulicProjectConfig config, IReadOnlyDictionary<string, string>? verificationStatus, Func<AstNode, string?> inferredOf)
    {
        headings.Section(sb, "Types");
        foreach (var t in types)
        {
            sb.Append("### `").Append(headings.TypeLead("type")).Append(t.Name).Append("`\n\n");
            WriteDoc(sb, t.Doc);
            sb.Append("**Base type:** `").Append(t.BaseType.Format()).Append("`\n\n");
            if (t.Checks.Count > 0)
            {
                sb.Append("**Constraints:**\n\n");
                for (var i = 0; i < t.Checks.Count; i++)
                    WriteCheckClauseBullet(sb, t.Checks[i], config, "/types/" + t.Name, i);
                sb.Append('\n');
            }
            if (t.VerifyBlocks.Count > 0)
            {
                sb.Append("**Verified construction:**\n\n");
                foreach (var v in t.VerifyBlocks)
                {
                    sb.Append("- **").Append(v.Name).Append("**");
                    if (v.Doc is not null)
                        sb.Append(" — ").Append(EscapePipe(SummarizeDoc(v.Doc)));
                    AppendStatus(
                        sb, verificationStatus, CheckOwners.CheckTarget(moduleName, t.Name),
                        DocVerificationStatus.Verify, v.Location);
                    sb.Append('\n');
                    foreach (var assertion in v.Assertions)
                        sb.Append("  - ").Append(FormatVerifyAssertion(assertion, inferredOf, [])).Append('\n');
                }
                sb.Append('\n');
            }
        }
    }

    /// <summary>
    /// Renders a check clause as a Markdown bullet. Format:
    /// <c>- `condition` rejects `rejects-expr`</c> optionally followed by
    /// <c>— &lt;because&gt;</c> when the check carries a rationale.
    /// </summary>
    private static void WriteCheckClauseBullet(
        StringBuilder sb, CheckClause check, TrulicProjectConfig config, string anchorBase, int index)
    {
        var condition = EscapePipe(TrulicExpressionFormatter.Format(check.Condition));
        var rejects = EscapePipe(TrulicExpressionFormatter.Format(check.RejectsExpr));
        sb.Append("- ");
        if (check.Label is not null)
        {
            // #210: a labelled check surfaces its label and carries a stable
            // anchor (the fragment minus its leading `#`, since an HTML id has
            // no `#`) so it can be linked and referenced by name across
            // refactors. Unlabelled checks keep the plain bullet.
            var fragment = CheckAnchor.Fragment(anchorBase, check.Label, index);
            sb.Append("<a id=\"").Append(fragment.Substring(1)).Append("\"></a>")
              .Append('`').Append(check.Label).Append("` ");
        }
        sb.Append('`').Append(condition).Append("` rejects `").Append(rejects).Append('`');
        if (check.Because is not null)
        {
            var because = TrackerLinkSubstitution.Apply(check.Because, config.Trackers);
            sb.Append(" — ").Append(EscapePipe(because));
        }
        sb.Append('\n');
    }

    private static void WriteTraitsSection(StringBuilder sb, DeclarationHeadings headings, List<TraitDecl> traits)
    {
        headings.Section(sb, "Traits");
        foreach (var t in traits)
        {
            sb.Append("### `").Append(headings.TypeLead("trait")).Append(t.Name).Append("`\n\n");
            WriteDoc(sb, t.Doc);
            if (t.Fields.Count > 0)
                WriteFieldsTable(sb, t.Fields);
        }
    }

    private static void WriteUnionsSection(
        StringBuilder sb, DeclarationHeadings headings, List<UnionDecl> unions, List<Diagnostic> diagnostics, TrulicProjectConfig config,
        string moduleName, IReadOnlyDictionary<string, string>? verificationStatus, Func<AstNode, string?> inferredOf, DocEvidenceReport? evidence)
    {
        headings.Section(sb, "Unions");
        foreach (var u in unions)
        {
            sb.Append("### `").Append(headings.TypeLead("union")).Append(WithTypeParams(u.Name, u.TypeParams)).Append("`\n\n");
            WriteDoc(sb, u.Doc);
            // A case named by a type (#1241, D8) is listed first, by the name
            // a pattern and the wire tag use, before the inline cases.
            foreach (var typeCase in u.TypeCases)
                sb.Append("- **`").Append(Analysis.UnionCases.NameOf(typeCase)).Append("`** _(type case: `")
                  .Append(typeCase.Format()).Append("`)_\n");
            WriteVariantList(sb, u.Variants);
            if (u.Transitions is not null)
                WriteTransitionDiagram(sb, u.Transitions, u, config, diagnostics, TargetOf(moduleName, u.Name), verificationStatus, inferredOf, evidence: evidence);
        }
    }

    /// <summary>
    /// One table per enum (#353): member, discriminant, wire string, doc. The
    /// discriminant column shows the host numbering an unwritten member takes,
    /// so the stored value a reader sees is the one the emitted enum has.
    /// </summary>
    private static void WriteEnumsSection(StringBuilder sb, DeclarationHeadings headings, List<EnumDecl> enums)
    {
        headings.Section(sb, "Enums");
        foreach (var en in enums)
        {
            sb.Append("### `").Append(headings.TypeLead("enum")).Append(en.Name).Append("`\n\n");
            WriteDoc(sb, en.Doc);
            sb.Append("| Member | Value | Wire string | Description |\n");
            sb.Append("|---|---|---|---|\n");
            foreach (var (member, value) in en.EffectiveDiscriminants())
            {
                sb.Append("| `").Append(member.Name).Append("` | ")
                  .Append(value.ToString(System.Globalization.CultureInfo.InvariantCulture)).Append(" | `")
                  .Append(EscapePipe(member.WireString)).Append("` | ")
                  .Append(member.Doc is null ? "—" : EscapePipe(SummarizeDoc(member.Doc)))
                  .Append(" |\n");
            }
            sb.Append('\n');
        }
    }

    /// <summary>
    /// A declaration name with its generic type parameters appended
    /// (<c>Page&lt;T&gt;</c>), or the bare name when it has none. Type parameters
    /// are introduced only by shape/union/entity declarations (§3.9.1).
    /// </summary>
    private static string WithTypeParams(string name, IReadOnlyList<string> typeParams) =>
        typeParams.Count == 0 ? name : $"{name}<{string.Join(", ", typeParams)}>";

    private static void WriteErrorsSection(
        StringBuilder sb, DeclarationHeadings headings, List<ErrorDecl> errors, string declaringModule,
        HashSet<(string Module, string Name)> injected)
    {
        headings.Section(sb, "Errors");
        foreach (var e in errors)
        {
            sb.Append("### `").Append(headings.TypeLead("error")).Append(e.Name).Append("`\n\n");
            WriteDoc(sb, e.Doc);
            // #380: render the effective surface — declared variants plus any
            // codegen injects (Unexpected) — marking the injected
            // ones, so the rendered docs match the emitted error type.
            var declaredNames = new HashSet<string>(
                e.Variants.Select(v => v.Name), System.StringComparer.Ordinal);
            var effective = ExternContracts.GetEffectiveErrorVariants(
                declaringModule, e.Name, e.Variants, injected);
            var injectedNames = new HashSet<string>(
                effective.Select(v => v.Name).Where(n => !declaredNames.Contains(n)),
                System.StringComparer.Ordinal);
            WriteVariantList(sb, effective, injectedNames);
        }
    }

    private static void WriteShapesSection(StringBuilder sb, DeclarationHeadings headings, List<ShapeDecl> shapes, ModuleDecl module, IReadOnlyDictionary<string, ModuleDecl> moduleLookup, List<Diagnostic> diagnostics, TrulicProjectConfig config, IReadOnlyCollection<string> redactingTagNames, string moduleName, IReadOnlyDictionary<string, string>? verificationStatus, Func<AstNode, string?> inferredOf, DocEvidenceReport? evidence)
    {
        headings.Section(sb, "Shapes");
        foreach (var s in shapes)
        {
            sb.Append("### `").Append(headings.TypeLead("shape")).Append(WithTypeParams(s.Name, s.TypeParams)).Append("`\n\n");
            WriteDoc(sb, s.Doc);
            WriteTypeLevelTags(sb, s.Tags);
            if (s.TraitImpls.Count > 0)
                sb.Append("**Implements:** ").Append(string.Join(", ", s.TraitImpls.Select(t => $"`{t.Format()}`"))).Append("\n\n");
            if (s.Fields.Count > 0)
                WriteFieldsTable(sb, s.Fields);
            if (s.Checks.Count > 0)
                WriteInvariantsSection(sb, s.Checks, config, "/shapes/" + s.Name);
            WriteImplementBlocks(sb, s.ImplementBlocks);
            if (s.Examples.Count > 0)
                WriteExamplesSection(sb, s.Examples, s.Fields, redactingTagNames, inferredOf);
            if (s.Transitions is not null)
            {
                var statusUnion = MermaidEmitter.ResolveStatusUnion(s.Transitions, s.Fields, module, moduleLookup);
                WriteTransitionDiagram(sb, s.Transitions, statusUnion, config, diagnostics, TargetOf(moduleName, s.Name), verificationStatus, inferredOf,
                    TransitionCoverage.UnionOwner(statusUnion, module, moduleLookup), evidence);
            }
        }
    }

    private static void WriteEntitiesSection(StringBuilder sb, DeclarationHeadings headings, List<EntityDecl> entities, ModuleDecl module, IReadOnlyDictionary<string, ModuleDecl> moduleLookup, List<Diagnostic> diagnostics, TrulicProjectConfig config, IReadOnlyCollection<string> redactingTagNames, string moduleName, IReadOnlyDictionary<string, string>? verificationStatus, Func<AstNode, string?> inferredOf, DocEvidenceReport? evidence)
    {
        headings.Section(sb, "Entities");
        foreach (var e in entities)
        {
            sb.Append("### `").Append(headings.TypeLead("entity")).Append(WithTypeParams(e.Name, e.TypeParams)).Append("`\n\n");
            WriteDoc(sb, e.Doc);
            WriteTypeLevelTags(sb, e.Tags);
            if (e.TraitImpls.Count > 0)
                sb.Append("**Implements:** ").Append(string.Join(", ", e.TraitImpls.Select(t => $"`{t.Format()}`"))).Append("\n\n");

            var identity = EntityIdentityAnalyzer.ResolveForCodeGen(e);
            if (identity.Count > 0)
                sb.Append("**Identity:** ").Append(string.Join(", ", identity.Select(id => $"`{id}`"))).Append("\n\n");

            if (e.Fields.Count > 0)
                WriteFieldsTable(sb, e.Fields);
            if (e.Checks.Count > 0)
                WriteInvariantsSection(sb, e.Checks, config, "/entities/" + e.Name);
            WriteImplementBlocks(sb, e.ImplementBlocks);
            if (e.Examples.Count > 0)
                WriteExamplesSection(sb, e.Examples, e.Fields, redactingTagNames, inferredOf);
            if (e.Transitions is not null)
            {
                var statusUnion = MermaidEmitter.ResolveStatusUnion(e.Transitions, e.Fields, module, moduleLookup);
                WriteTransitionDiagram(sb, e.Transitions, statusUnion, config, diagnostics, TargetOf(moduleName, e.Name), verificationStatus, inferredOf,
                    TransitionCoverage.UnionOwner(statusUnion, module, moduleLookup), evidence);
            }
        }
    }

    /// <summary>
    /// Renders shape/entity-level tag applications (#408) as a
    /// <c>**Tags:**</c> line — e.g. <c>`@DataOwner(Team: "Compliance")`</c> —
    /// so a type's governance owner is visible in docs. Nothing is written when
    /// the type carries no tags.
    /// </summary>
    private static void WriteTypeLevelTags(StringBuilder sb, IReadOnlyList<TagApplication> tags)
    {
        if (tags.Count == 0) return;
        sb.Append("**Tags:** ")
          .Append(string.Join(" ", tags.Select(t => $"`{TrulicExpressionFormatter.FormatTag(t)}`")))
          .Append("\n\n");
    }

    /// <summary>
    /// Renders <c>implement</c> blocks (#408) as a <c>**Trait mappings:**</c>
    /// bullet list, one bullet per aliased field: <c>`Trait.Field` ← `Source.Path`</c>.
    /// Documents how the shape/entity satisfies a trait contract when field
    /// names differ. Nothing is written when there are no implement blocks.
    /// </summary>
    private static void WriteImplementBlocks(StringBuilder sb, IReadOnlyList<ImplementBlock> blocks)
    {
        if (blocks.Count == 0) return;
        sb.Append("**Trait mappings:**\n\n");
        foreach (var block in blocks)
            foreach (var m in block.Mappings)
                sb.Append("- `").Append(block.TraitName).Append('.').Append(m.TraitField)
                  .Append("` ← `").Append(string.Join(".", m.SourcePath)).Append("`\n");
        sb.Append('\n');
    }

    /// <summary>
    /// Renders a shape or entity's <c>check</c> clauses as a
    /// <c>**Invariants:**</c> bullet list. Mirrors the type-alias
    /// <c>**Constraints:**</c> list; named differently because shapes declare
    /// invariants over composed state rather than simple value constraints.
    /// </summary>
    private static void WriteInvariantsSection(
        StringBuilder sb, IReadOnlyList<CheckClause> checks, TrulicProjectConfig config, string anchorBase)
    {
        sb.Append("**Invariants:**\n\n");
        for (var i = 0; i < checks.Count; i++)
            WriteCheckClauseBullet(sb, checks[i], config, anchorBase, i);
        sb.Append('\n');
    }

    /// <summary>
    /// Renders a tag-application list as a signature prefix: <c>@PII @Secret </c>
    /// (trailing space included), or the empty string when there are no tags.
    /// </summary>
    private static string FormatTagPrefix(IReadOnlyList<TagApplication> tags) =>
        tags.Count == 0
            ? string.Empty
            : string.Concat(tags.Select(t => TrulicExpressionFormatter.FormatTag(t) + " "));

    /// <summary>
    /// The page's last section (#1047): what the module's claims rest on, one
    /// row per entry, or "No trust entries." when nothing does. It is never
    /// left out, so an empty report reads as a statement.
    /// </summary>
    private static void WriteTrustSection(StringBuilder sb, IReadOnlyList<TrustEntry> entries, DocOwnerEvidence? totals = null)
    {
        sb.Append("## Trust\n\n");
        if (totals is not null)
            sb.Append("**Totals:** ").Append(totals.Summary).Append("\n\n");
        if (entries.Count == 0)
        {
            sb.Append("No trust entries.\n\n");
            return;
        }
        sb.Append("| Kind | Declaration | Rests on | Reason |\n");
        sb.Append("|------|-------------|----------|--------|\n");
        foreach (var entry in entries)
        {
            sb.Append("| ").Append(TrustKind.Label(entry.Kind))
              .Append(" | `").Append(entry.Declaration).Append('`')
              .Append(" | `").Append(TableCell(entry.Subject)).Append('`')
              .Append(" | ").Append(entry.Reason is null ? "_none stated_" : TableCell(entry.Reason))
              .Append(" |\n");
        }
        sb.Append('\n');
    }

    private static string TableCell(string text) =>
        EscapePipe(text.Replace("\r", "").Replace("\n", " "));

    private static void WriteFunctionsSection(StringBuilder sb, DeclarationHeadings headings, List<FunctionDecl> functions, string moduleName, ExternTaintAnalyzer? externTaint, TrulicProjectConfig config, List<Diagnostic> diagnostics, IReadOnlyCollection<string> redactingTagNames, IReadOnlyDictionary<string, string>? verificationStatus, Dictionary<string, FunctionObligations> obligations, Func<AstNode, string?> inferredOf, Func<AstNode, RowSlot?> rowSlotOf, IReadOnlyDictionary<string, DocCallerCredit>? callerCredit, DocEvidenceReport? evidence)
    {
        headings.Section(sb, "Functions");
        foreach (var f in functions)
        {
            IReadOnlyCollection<int>? RedactedFor(VerifyAssertion assertion) =>
                ComputeRedactedInputIndexes(f.Params, redactingTagNames, assertion, rowSlotOf);
            // Signatures render tag annotations exactly as written in source:
            // `name: @Tag Type` for parameters, `): @Tag Type` for the return.
            var paramList = string.Join(", ", f.Params.Select(p => $"{p.Name}: {FormatTagPrefix(p.Tags)}{p.Type.Format()}"));
            var returnPart = $"{FormatTagPrefix(f.ReturnTags)}{f.ReturnType.Format()}";
            // The modifier as the source writes it: `public` on a host-callable
            // extern (ADR-0005), `private` on a private function (#1247).
            var visibilityPrefix = f.Visibility switch
            {
                Visibility.Public when f.Kind == FunctionKind.Extern => "public ",
                Visibility.Private => "private ",
                _ => "",
            };
            sb.Append("### `").Append(visibilityPrefix).Append(f.Kind.ToString().ToLowerInvariant()).Append(' ')
              .Append(f.Name).Append('(').Append(paramList).Append("): ").Append(returnPart).Append("`\n\n");

            if (f.Visibility == Visibility.Internal)
                sb.Append("_(internal — not host-callable)_\n\n");

            WriteDoc(sb, f.Doc);

            // #280: flag functions whose call graph reaches an extern — a
            // forall claim here is undischargeable (TRULIC3013); verify rows
            // are the executable obligations.
            if (externTaint is not null && externTaint.ReachesExtern(moduleName + "." + f.Name))
                sb.Append("_Reaches an `extern`: a `verify … forall` claim on this function cannot be proven (TRULIC3013); use `verify` rows._\n\n");

            // #1046: what the domain relies on in an extern's host implementation.
            // A blank one states no reason (TRULIC3019), so it is left out.
            if (f.Because is { } because && !string.IsNullOrWhiteSpace(because))
                sb.Append("**Trusted because:** ").Append(because.Replace("\r", "").Replace("\n", " ")).Append("\n\n");

            if (evidence?.Owners.TryGetValue(moduleName + "." + f.Name, out var measured) == true)
                sb.Append("**Evidence:** ").Append(measured.CoverageSummary).Append("\n\n**Mutation:** ").Append(measured.Mutation?.Summary ?? "not measured").Append("\n\n");

            var effectiveRejects = ExternContracts.GetEffectiveRejects(f);
            if (effectiveRejects is not null)
                sb.Append("**Rejects:** `")
                  .Append(f.Kind == FunctionKind.Extern
                      ? effectiveRejects.Format()
                      : string.Join(" | ", f.RejectsChannels.Select(c => c.Format())))
                  .Append("`\n\n");

            if (f.Capabilities.Count > 0)
                sb.Append("**Uses capabilities:** ")
                  .Append(string.Join(", ", f.Capabilities.Select(c => $"`{c}`")))
                  .Append("\n\n");

            if (f.Checks.Count > 0)
            {
                sb.Append("**Preconditions:**\n\n");
                for (var i = 0; i < f.Checks.Count; i++)
                    WriteCheckClauseBullet(sb, f.Checks[i], config, "/functions/" + f.Name, i);
                sb.Append('\n');
            }

            var allFulfills = f.Fulfills
                .Concat(f.VerifyBlocks.SelectMany(v => v.Fulfills))
                .Concat(f.ForallBlocks.SelectMany(p => p.Fulfills))
                .Distinct()
                .ToList();
            if (allFulfills.Count > 0)
            {
                var rendered = allFulfills.Select(x => RenderFulfillsRef(x, config, diagnostics, f.Location));
                sb.Append("**Fulfills:** ").Append(string.Join(", ", rendered)).Append("\n\n");
            }

            var targetFunction = moduleName + "." + f.Name;

            if (f.VerifyBlocks.Count > 0)
            {
                sb.Append("**Verified behaviors:**\n\n");
                foreach (var v in f.VerifyBlocks)
                {
                    sb.Append("- **").Append(v.Name).Append("**");
                    if (v.Doc is not null)
                        sb.Append(" — ").Append(EscapePipe(SummarizeDoc(v.Doc)));
                    AppendStatus(sb, verificationStatus, targetFunction, DocVerificationStatus.Verify, v.Location);
                    AppendFulfills(sb, v, config, diagnostics);
                    sb.Append('\n');
                    foreach (var assertion in v.Assertions)
                    {
                        sb.Append("  - ").Append(FormatVerifyAssertion(assertion, inferredOf, RedactedFor(assertion))).Append('\n');
                    }
                }
                sb.Append('\n');
            }

            // #1278 D: the rows of other functions that took this function's
            // outcomes, quoted call by call. CallerRows.Quotes redacts them
            // (ADR-0017): an argument at this function's redacting
            // parameter, and an input at the caller's.
            if (callerCredit is not null && callerCredit.TryGetValue(targetFunction, out var credit) && credit.Quotes.Count > 0)
            {
                sb.Append("**Verified through callers:** ").Append(EscapePipe(credit.Summary)).Append("\n\n");
                foreach (var quote in credit.Quotes)
                    sb.Append("- `").Append(EscapePipe(quote)).Append("`\n");
                sb.Append('\n');
            }

            if (f.ForallBlocks.Count > 0)
                WriteForallSection(sb, f.ForallBlocks, config, diagnostics, verificationStatus, targetFunction, RedactedFor, inferredOf);
        }
    }

    /// <summary>
    /// Renders the "Forall claims:" section. Each block lists its
    /// name, forall-binding list (with explicit type annotation when the
    /// source supplied one), optional `where` clause, optional `fulfills`,
    /// and each assertion through the shared verify formatter — the
    /// expectation formatter honours the assertion's comparison operator,
    /// so `&lt;= item` / `&gt;= 0` round-trip faithfully.
    /// </summary>
    private static void WriteForallSection(
        StringBuilder sb,
        IReadOnlyList<ForallBlock> blocks,
        TrulicProjectConfig config,
        List<Diagnostic> diagnostics,
        IReadOnlyDictionary<string, string>? verificationStatus,
        string targetFunction,
        Func<VerifyAssertion, IReadOnlyCollection<int>?> redactedFor,
        Func<AstNode, string?> inferredOf)
    {
        sb.Append("**Forall claims:**\n\n");
        foreach (var block in blocks)
        {
            var bindingList = string.Join(", ", block.Bindings.Select(b =>
                b.Type is null ? b.Name : $"{b.Name}: {b.Type.Format()}"));
            sb.Append("- **").Append(block.Name).Append("**");
            AppendStatus(sb, verificationStatus, targetFunction, DocVerificationStatus.Forall, block.Location);
            sb.Append(" — `forall (").Append(bindingList).Append(')');
            if (block.Where is not null)
                sb.Append(" where ").Append(TrulicExpressionFormatter.Format(block.Where));
            sb.Append('`');
            if (block.Fulfills.Count > 0)
            {
                var rendered = block.Fulfills.Select(x => RenderFulfillsRef(x, config, diagnostics, block.Location));
                sb.Append(" — fulfills ").Append(string.Join(", ", rendered));
            }
            sb.Append('\n');
            if (verificationStatus is not null
                && verificationStatus.TryGetValue(
                    DocVerificationStatus.EvidenceKeyFor(
                        targetFunction, DocVerificationStatus.Forall, block.Location.Line, block.Location.Column),
                    out var evidence))
            {
                sb.Append("  - Assumption evidence: ").Append(evidence).Append('\n');
            }
            foreach (var assertion in block.Assertions)
                sb.Append("  - ").Append(FormatVerifyAssertion(assertion, inferredOf, redactedFor(assertion))).Append('\n');
        }
        sb.Append('\n');
    }

    /// <summary>
    /// The status-map key's owner for a claim that hangs off a declaration
    /// rather than a function. The verification driver files those rows under
    /// <c>Module.Decl</c> (<c>IncrementalDriver.BuildEntries</c>), so the
    /// renderers and <c>DocClaimStatusMap</c> have to spell it the same way or
    /// the module summary badges a claim no page can show.
    /// </summary>
    private static string TargetOf(string moduleName, string declName) =>
        moduleName.Length == 0 ? declName : moduleName + "." + declName;

    /// <summary>
    /// Append a per-claim verification status badge (<c> _[verified]_</c>,
    /// <c> _[refused]_</c>, …) when a status map is supplied and carries an
    /// entry for this claim. Omitted entirely when no verification was run, so
    /// a render without claims runs exactly as before (#407).
    /// </summary>
    private static void AppendStatus(
        StringBuilder sb,
        IReadOnlyDictionary<string, string>? verificationStatus,
        string targetFunction,
        string claimKind,
        SourceLocation location)
    {
        if (verificationStatus is null) return;
        var key = DocVerificationStatus.KeyFor(targetFunction, claimKind, location.Line, location.Column);
        if (verificationStatus.TryGetValue(key, out var status))
            sb.Append(" _[").Append(status == DocVerificationStatus.Skipped ? "skipped: rows failed" : status).Append("]_");
    }

    /// <summary>The verify header's references, each through the tracker
    /// links, so every verify site renders the clause the same way.</summary>
    private static void AppendFulfills(StringBuilder sb, VerifyBlock v, TrulicProjectConfig config, List<Diagnostic> diagnostics)
    {
        if (v.Fulfills.Count == 0) return;
        var rendered = v.Fulfills.Select(x => RenderFulfillsRef(x, config, diagnostics, v.Location));
        sb.Append(" — fulfills ").Append(string.Join(", ", rendered));
    }

    /// <summary>
    /// Render a structured fulfills reference, applying tracker link
    /// substitution. Emits <see cref="DiagnosticCodes.FulfillsUnknownTracker"/>
    /// when the reference looks like a tracker ID but no matching tracker is
    /// configured.
    /// </summary>
    private static string RenderFulfillsRef(
        string id,
        TrulicProjectConfig config,
        List<Diagnostic> diagnostics,
        SourceLocation location)
    {
        // Try to apply configured tracker link substitution. Compare by
        // content, not reference: Regex.Replace always returns a fresh
        // string instance when it invokes the evaluator, so a reference
        // check would treat "matched but no template configured" as
        // "substituted" and skip the missing-tracker diagnostic below.
        var substituted = TrackerLinkSubstitution.Apply(id, config.Trackers);
        if (!string.Equals(substituted, id, StringComparison.Ordinal))
            return substituted;

        // The string was not substituted. Check if it looks like a tracker
        // reference (PREFIX-digits) but no tracker is configured for it.
        if (TrackerLinkSubstitution.LooksLikeTrackerRef(id, out var prefix)
            && !config.Trackers.ContainsKey(prefix!))
        {
            diagnostics.Add(new Diagnostic(
                DiagnosticCodes.FulfillsUnknownTracker,
                $"Fulfills reference '{id}' uses prefix '{prefix}' but no tracker is configured for it. " +
                $"Add a '{prefix}' entry to the 'trackers' map in trulic.json to enable linking.",
                DiagnosticSeverity.Warning,
                location));
        }

        return $"`{id}`";
    }

    // -------------------------------------------------------------------------
    // Helpers
    // -------------------------------------------------------------------------

    private static void WriteDoc(StringBuilder sb, DocComment? doc)
    {
        if (doc is null) return;
        var cleaned = DocCommentNormalizer.Normalize(doc.Text);
        if (cleaned.Length == 0) return;
        sb.Append(cleaned).Append("\n\n");
    }

    private static void WriteFieldsTable(StringBuilder sb, IReadOnlyList<FieldDecl> fields)
    {
        sb.Append("| Field | Type | Tags | Description |\n");
        sb.Append("|-------|------|------|-------------|\n");
        foreach (var f in fields)
        {
            var tagList = f.Tags.Count == 0
                ? "—"
                : string.Join(" ", f.Tags.Select(t => $"`{TrulicExpressionFormatter.FormatTag(t)}`"));
            var desc = f.Doc is null ? "—" : EscapePipe(SummarizeDoc(f.Doc));
            sb.Append("| `").Append(f.Name).Append("` | `").Append(f.Type.Format()).Append("` | ")
              .Append(tagList).Append(" | ").Append(desc).Append(" |\n");
        }
        sb.Append('\n');
    }

    private static void WriteVariantList(
        StringBuilder sb,
        IReadOnlyList<UnionVariant> variants,
        HashSet<string>? injectedNames = null)
    {
        foreach (var v in variants)
        {
            sb.Append("- **`").Append(v.Name).Append('`');
            if (v.Fields.Count > 0)
            {
                // Variant fields render their tag annotations (`@PII Email: String`),
                // matching the source form.
                sb.Append('(').Append(string.Join(", ", v.Fields.Select(f => $"{FormatTagPrefix(f.Tags)}{f.Name}: {f.Type.Format()}"))).Append(')');
            }
            sb.Append("**");
            // #380: mark a codegen-injected variant (Unexpected)
            // so the rendered surface matches the JSON artifact and the emitted
            // code, distinguished from the source declaration.
            if (injectedNames is not null && injectedNames.Contains(v.Name))
                sb.Append(" _(injected)_");
            if (v.Doc is not null)
            {
                sb.Append(" — ").Append(EscapePipe(SummarizeDoc(v.Doc)));
            }
            sb.Append('\n');
        }
        sb.Append('\n');
    }

    /// <summary>
    /// Renders every <c>example</c> block. A header line labels the example
    /// (with optional documentation). Examples that carry field assignments
    /// render them as a fenced <c>trulic</c> block; examples without any
    /// assignments emit only the header line (no placeholder is inserted).
    /// A value assigned to a field carrying a redacting tag (<c>@Secret</c> /
    /// any <c>blocks [...]</c> tag) renders as the redaction placeholder
    /// (#406 / ADR-0017) — always, with no opt-out.
    /// </summary>
    private static void WriteExamplesSection(
        StringBuilder sb, IReadOnlyList<ExampleBlock> examples,
        IReadOnlyList<FieldDecl> fields,
        IReadOnlyCollection<string> redactingTagNames,
        Func<AstNode, string?> inferredOf)
    {
        foreach (var ex in examples)
        {
            sb.Append("**Example `").Append(ex.Name)
              .Append(ex.Type is null ? "" : ": " + ex.Type.Format()).Append("`**");
            if (ex.Doc is not null)
                sb.Append(" — ").Append(EscapePipe(SummarizeDoc(ex.Doc)));
            sb.Append("\n\n");

            if (ex.Assignments.Count == 0)
                continue;

            sb.Append("```trulic\n");
            foreach (var a in ex.Assignments)
            {
                var field = a.Path.Count > 0
                    ? fields.FirstOrDefault(f => f.Name == a.Path[0])
                    : null;
                var redacted = field is not null && DocRedaction.ShouldRedact(field.Tags, redactingTagNames);
                var value = redacted ? DocRedaction.Placeholder : TrulicExpressionFormatter.Format(a.Value);
                sb.Append(string.Join(".", a.Path))
                  .Append(": ")
                  .Append(value);
                // #1241 (D5): the type of a value whose text does not name it.
                if (!redacted && inferredOf(a.Value) is { } inferredType)
                    sb.Append("  // ").Append(inferredType);
                sb.Append('\n');
            }
            sb.Append("```\n\n");
        }
    }

    private static void WriteTransitionDiagram(
        StringBuilder sb,
        TransitionsBlock transitions,
        UnionDecl statusUnion,
        TrulicProjectConfig config,
        List<Diagnostic> diagnostics,
        string targetDeclaration,
        IReadOnlyDictionary<string, string>? verificationStatus,
        Func<AstNode, string?> inferredOf,
        (UnionDecl Decl, string Target)? union = null, DocEvidenceReport? evidence = null)
    {
        // Only the DIAGRAM depends on there being edges to draw. A block that
        // declares nothing but a `verify` still owns a claim the rollup folds
        // into the module badge, so returning here would badge a claim with
        // no page to explain it — the same disagreement one tier down.
        WriteDecorates(sb, transitions, statusUnion);
        WriteBuiltFrom(sb, transitions);
        WriteInitRecord(sb, transitions);
        if (transitions.WholeRecord)
            WriteRecordCommands(sb, transitions);
        WriteFacts(sb, transitions, transitions.WholeRecord ? null : TransitionFacts.StatesOf(statusUnion),
            targetDeclaration, verificationStatus);
        // A decorating block shows its union's arrows with its own clauses
        // after the union's (#744, Q5). A whole record is one state, so it
        // has neither the table nor the diagram (#744, D6).
        var shown = TransitionDecoration.Displayed(transitions, statusUnion);
        if (!transitions.WholeRecord)
        {
            WriteCoverageMatrix(sb, shown, statusUnion, targetDeclaration, verificationStatus, union, evidence);
            // A decorating block draws its union's graph, which a union whose
            // every transition creates still has.
            if (transitions.Entries.Count > 0 || transitions.Never.Count > 0 || transitions.Handles.Count > 0
                || TransitionDecoration.Decorates(transitions))
                WriteTransitionStateDiagram(sb, transitions, statusUnion, diagnostics);
        }

        WriteTransitionFulfills(sb, shown, transitions, config, diagnostics);
        WriteTransitionRationale(sb, shown);
        // On a union's own block the row subject is a state of that union.
        var stateUnion = transitions.TargetField is null ? statusUnion.Name : null;
        WriteTransitionVerifications(sb, transitions, stateUnion, config, diagnostics, targetDeclaration, verificationStatus, inferredOf);
    }

    /// <summary>The unions a block's facts come from (#744): a read model
    /// is "Built from" the events it folds.</summary>
    private static void WriteBuiltFrom(StringBuilder sb, TransitionsBlock transitions)
    {
        if (transitions.Handles.Count == 0)
            return;
        sb.Append("**Built from:** ")
          .Append(string.Join(", ", transitions.Handles.Select(group => group.Rejects is null
              ? $"`{group.Union.Format()}`"
              : $"`{group.Union.Format()}` (rejects `{group.Rejects.Format()}`)")))
          .Append("\n\n");
    }

    /// <summary>The record a block's <c>init { … }</c> seeds (#744): a read
    /// model's first state, as a projection's page showed its <c>init</c>.</summary>
    private static void WriteInitRecord(StringBuilder sb, TransitionsBlock transitions)
    {
        if (transitions.InitRecord is not { Count: > 0 } record)
            return;
        sb.Append("**Initial record:** ")
          .Append(string.Join(", ", record.Select(assignment =>
              $"`{EscapePipe(string.Join(".", assignment.Path) + ": " + TrulicExpressionFormatter.Format(assignment.Value))}`")))
          .Append("\n\n");
    }

    /// <summary>
    /// Each fact's arrows (#744), one row each, as written: the sources,
    /// the target or <c>unchanged</c>, the <c>with</c> updates and the
    /// guard, then each <c>check</c>. A projection's page listed its
    /// handlers the same way. An arm an earlier unguarded arrow takes first
    /// is no arm of <c>Apply</c> (TRULIC2049): a listed arrow shows the
    /// sources it is taken from, and one taken from none is left out.
    /// <paramref name="states"/> are the block's states, null on a whole record.
    /// "(uncertified)" marks an arrow whose chain the solver could not state,
    /// as the coverage matrix marks a command's cell.
    /// </summary>
    private static void WriteFacts(
        StringBuilder sb, TransitionsBlock transitions, IReadOnlyList<string>? states,
        string targetDeclaration, IReadOnlyDictionary<string, string>? verificationStatus)
    {
        var facts = transitions.Handles.SelectMany(group => group.Facts.Select(fact => (group, fact))).ToList();
        if (facts.Count == 0)
            return;
        sb.Append("| Fact | Arrow |\n|------|-------|\n");
        foreach (var (group, fact) in facts)
        {
            var name = EscapePipe(FactHead(fact));
            foreach (var arrow in fact.Arrows)
            {
                var taken = TransitionChains.FactArmSources(group, fact.Name, arrow, states);
                if (taken.Count == 0 && !arrow.FromInit)
                    continue;
                var checks = string.Concat(arrow.Checks.Select(check =>
                    $" `check {EscapePipe(TrulicExpressionFormatter.Format(check.Condition))} rejects {EscapePipe(TrulicExpressionFormatter.Format(check.RejectsExpr))}`"));
                var uncertified = verificationStatus is not null
                    && verificationStatus.TryGetValue(
                        DocVerificationStatus.KeyFor(
                            TransitionChains.FactChainOwner(targetDeclaration, group, fact.Name),
                            DocVerificationStatus.Arrow, arrow.Location.Line, arrow.Location.Column),
                        out var status)
                    && status == DocVerificationStatus.Uncertified;
                sb.Append("| `").Append(name).Append("` | `").Append(EscapePipe(FactArrow(arrow, arrow.FromAny ? null : taken))).Append('`')
                  .Append(uncertified ? " (uncertified)" : "").Append(checks).Append(" |\n");
            }
        }
        sb.Append('\n');
    }

    /// <summary>
    /// A whole record's commands (#744), one row per arrow as written: the
    /// command with its parameters, the arrow from <c>_</c> with its
    /// <c>with</c> updates or <c>unchanged</c> and its guard, then each
    /// <c>check</c>; a command's <c>otherwise</c> is a row of its own. The
    /// record is one state, so the page has no coverage matrix or diagram
    /// to show them; this is where they are listed. An arrow an earlier
    /// unguarded arrow takes first (TRULIC2049) is left out, as the emitted
    /// switch leaves it out.
    /// </summary>
    private static void WriteRecordCommands(StringBuilder sb, TransitionsBlock transitions)
    {
        if (transitions.Entries.Count == 0)
            return;
        sb.Append("| Command | Arrow |\n|---------|-------|\n");
        foreach (var entry in transitions.Entries)
        {
            var name = entry.Params.Count == 0
                ? entry.Name
                : $"{entry.Name}({string.Join(", ", entry.Params.Select(p => $"{p.Name}: {p.Type.Format()}"))})";
            foreach (var arrow in entry.Arrows)
            {
                if (TransitionChains.Shadowed(entry, arrow))
                    continue;
                var checks = string.Concat(arrow.Checks.Select(check =>
                    $" `check {EscapePipe(TrulicExpressionFormatter.Format(check.Condition))} rejects {EscapePipe(TrulicExpressionFormatter.Format(check.RejectsExpr))}`"));
                sb.Append("| `").Append(EscapePipe(name)).Append("` | `").Append(EscapePipe(FactArrow(arrow, null))).Append('`')
                  .Append(checks).Append(" |\n");
            }
            if (entry.OtherwiseRejects is { } otherwise)
                sb.Append("| `").Append(EscapePipe(name)).Append("` | `otherwise rejects ")
                  .Append(EscapePipe(TrulicExpressionFormatter.Format(otherwise))).Append("` |\n");
        }
        sb.Append('\n');
    }

    /// <summary>A fact's head as written (#744 with #1241, D16): the
    /// pattern, <c>Captured c</c>, <c>Captured(amount)</c> or the case
    /// alone.</summary>
    private static string FactHead(TransitionEntry fact) =>
        fact.HeadPattern is { } head ? TrulicExpressionFormatter.Format(head)
        : fact.Binding is { } binding ? $"{fact.Name} {binding}"
        : fact.Name;

    private static string FactArrow(TransitionArrow arrow, IReadOnlyList<string>? taken)
    {
        var listed = (taken ?? arrow.SourceVariants)
            .Select(state => TransitionPatterns.SourceFor(arrow, state) is { } pattern
                ? TrulicExpressionFormatter.Format(pattern)
                : state)
            .ToList();
        var source = arrow.FromAny || listed.Count == 0 ? "_"
            : listed.Count == 1 ? listed[0]
            : $"[{string.Join(", ", listed)}]";
        var updates = arrow.WithUpdates.Count == 0 ? null
            : "with { " + string.Join(", ", arrow.WithUpdates.Select(update =>
                $"{string.Join(".", update.Path)}: {TrulicExpressionFormatter.Format(update.Value)}")) + " }";
        var target = arrow.TargetVariant is { } written
            ? TrulicExpressionFormatter.Format(written) + (updates is null ? "" : " " + updates)
            : updates ?? "unchanged";
        var guard = arrow.Guard is { } condition ? " when " + TrulicExpressionFormatter.Format(condition) : "";
        return $"{source} => {target}{guard}";
    }

    /// <summary>
    /// The line a decorating block's page opens with (#744, Q5): the graph is
    /// the union's, and each transition takes the union's parameters before
    /// the block's own, as the rows below pass them.
    /// </summary>
    private static void WriteDecorates(StringBuilder sb, TransitionsBlock transitions, UnionDecl statusUnion)
    {
        if (!TransitionDecoration.Decorates(transitions))
            return;
        sb.Append("**Decorates:** the transitions of union `").Append(statusUnion.Name)
          .Append("`, which declares the graph. Each transition takes the union's parameters first, then this block's own.\n\n");
    }

    /// <summary>
    /// "Commands by state" (#744): the block's coverage matrix, one row per
    /// state and one column per command, read from <see cref="TransitionCoverage"/>
    /// as the JSON artifact's <c>transitionCoverage</c> is. A cell reads
    /// "→ `Paid` when `amount &gt;= 10`", "keeps `Open`", "otherwise rejects
    /// `E.M`", "not allowed", or "—" where the command takes no part in the
    /// row; "(uncertified)" marks a chain the solver could not state. Omitted
    /// when the block has no command or the governed union's states are not
    /// known here.
    /// </summary>
    private static void WriteCoverageMatrix(
        StringBuilder sb,
        TransitionsBlock transitions,
        UnionDecl statusUnion,
        string targetDeclaration,
        IReadOnlyDictionary<string, string>? verificationStatus,
        (UnionDecl Decl, string Target)? union, DocEvidenceReport? evidence = null)
    {
        var commands = TransitionCoverage.Commands(transitions);
        var states = TransitionGraph.Of(transitions, statusUnion).States;
        if (commands.Count == 0 || states.Count == 0)
            return;

        sb.Append("**Commands by state:**\n\n| State |");
        foreach (var command in commands)
            sb.Append(" `").Append(command).Append("` |");
        sb.Append("\n|").Append(string.Concat(Enumerable.Repeat(" --- |", commands.Count + 1))).Append('\n');
        foreach (var state in TransitionCoverage.Rows(transitions, states))
        {
            sb.Append("| `").Append(state).Append("` |");
            foreach (var command in commands)
            {
                sb.Append(' ');
                if (TransitionCoverage.CellOf(transitions, state, command, targetDeclaration, verificationStatus, union, evidence) is not { } cell)
                    sb.Append('—');
                else if (!cell.Allowed)
                    sb.Append("not allowed");
                else
                {
                    // A source pattern (#744 with #1241, D16) is written
                    // before its arrow: the guard reads the names it binds.
                    var parts = cell.Steps.Select(step =>
                        (step.Pattern is { } pattern ? $"`{EscapePipe(pattern)}` " : "")
                        + (step.Unchanged ? $"keeps `{step.Target}`" : $"→ `{step.Target}`")
                        + (step.When is { } when ? $" when `{EscapePipe(when)}`" : "")
                        + (step.Plain ? " (plain arrow; no row owed)" : "")
                        + (step.References.Count == 0 ? "" : " [" + string.Join(", ", step.References.Select(reference => $"{reference.Kind} `{reference.Target}.{reference.Entry}`")) + "]"));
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

    private static void WriteTransitionStateDiagram(
        StringBuilder sb,
        TransitionsBlock transitions,
        UnionDecl statusUnion,
        List<Diagnostic> diagnostics)
    {
        var result = MermaidEmitter.Emit(transitions, statusUnion);

        diagnostics.AddRange(result.Diagnostics);

        var mermaid = result.Diagram;
        if (string.IsNullOrWhiteSpace(mermaid))
            return;

        sb.Append("**State transitions:**\n\n");

        // #504: the `using [...]` capability clause on the transitions block —
        // otherwise the docs hide that state changes require e.g. `Moment`.
        if (transitions.Capabilities.Count > 0)
            sb.Append("**Uses capabilities:** ")
              .Append(string.Join(", ", transitions.Capabilities.Select(c => $"`{c}`")))
              .Append("\n\n");

        var documentedEntries = transitions.Entries.Where(e => e.Doc is not null).ToList();
        if (documentedEntries.Count > 0)
        {
            sb.Append("**Transition notes:**\n\n");
            foreach (var entry in documentedEntries)
                sb.Append("- **").Append(entry.Name).Append("** — ")
                  .Append(EscapePipe(SummarizeDoc(entry.Doc!))).Append('\n');
            sb.Append('\n');
        }

        sb.Append("```mermaid\n").Append(mermaid);
        // Guaranteed non-whitespace by the IsNullOrWhiteSpace check above; just
        // ensure the closing fence sits on its own line.
        if (mermaid[mermaid.Length - 1] != '\n') sb.Append('\n');
        sb.Append("```\n\n");

        WriteStartAndFinalStates(sb, transitions, statusUnion);
        WriteNeverClaims(sb, transitions);
    }

    /// <summary>
    /// "Starts as" and "Final states" (#744, #936): the states the entry
    /// enters, and the states no arrow leaves. Read from the block's graph, so
    /// the page says what <c>IsTerminal</c> answers.
    /// </summary>
    private static void WriteStartAndFinalStates(StringBuilder sb, TransitionsBlock transitions, UnionDecl statusUnion)
    {
        if (TransitionFacts.StatesOf(statusUnion).Count == 0)
            return;
        var graph = TransitionGraph.Of(transitions, statusUnion);
        if (graph.StartStates.Count > 0)
            sb.Append("**Starts as:** ").Append(string.Join(", ", graph.StartStates.Select(s => $"`{s}`"))).Append("\n\n");
        if (graph.FinalStates.Count > 0)
            sb.Append("**Final states:** ").Append(string.Join(", ", graph.FinalStates.Select(s => $"`{s}`"))).Append("\n\n");
    }

    /// <summary>
    /// The block's <c>never</c> claims, one line each with its <c>because</c>.
    /// <c>never ever</c> reads "never, by any route" (#744).
    /// </summary>
    private static void WriteNeverClaims(StringBuilder sb, TransitionsBlock transitions)
    {
        if (transitions.Never.Count == 0)
            return;
        sb.Append("**Never:**\n\n");
        foreach (var claim in transitions.Never)
        {
            var sources = claim.FromInit ? claim.SourceVariants.Prepend("init") : claim.SourceVariants;
            sb.Append("- `").Append(string.Join("`, `", sources)).Append("` never reaches `")
              .Append(claim.TargetVariant).Append('`')
              .Append(claim.Ever ? ", by any route" : " by one arrow");
            if (claim.Because is not null)
                sb.Append(" — ").Append(EscapePipe(FlattenWhitespace(MermaidEmitter.SanitizeLabel(claim.Because))));
            sb.Append('\n');
        }
        sb.Append('\n');
    }

    private static void WriteTransitionFulfills(
        StringBuilder sb,
        TransitionsBlock shown,
        TransitionsBlock transitions,
        TrulicProjectConfig config,
        List<Diagnostic> diagnostics)
    {
        var linked = shown.Entries
            .SelectMany(e => e.Arrows.Where(a => a.Fulfills.Count > 0).Select(a => (Entry: e, Arrow: a)))
            .ToList();
        if (linked.Count == 0) return;

        // A decorating block (#744, Q5) shows each of its union's arrows with
        // the union's references and its own. The union's page warns for the
        // union's; the block warns once for each reference it writes, at the
        // transition that writes it, since an arrow's position is the union's
        // and its clauses are copies of the one written.
        var decorating = TransitionDecoration.Decorates(transitions);
        List<Diagnostic> shownDiagnostics = decorating ? [] : diagnostics;
        sb.Append("**Transition requirements:**\n\n");
        foreach (var (entry, arrow) in linked)
        {
            var rendered = arrow.Fulfills.Select(x => RenderFulfillsRef(x, config, shownDiagnostics, arrow.Location));
            sb.Append("- **").Append(entry.Name).Append(": ").Append(GovernanceViews.FormatArrow(arrow))
              .Append("** — fulfills ").Append(string.Join(", ", rendered)).Append('\n');
        }
        sb.Append('\n');
        if (!decorating) return;
        foreach (var entry in transitions.Entries)
            foreach (var arrow in entry.Arrows.Where(arrow => !arrow.ClauseCopy))
                foreach (var id in arrow.Fulfills)
                    RenderFulfillsRef(id, config, diagnostics, TransitionDecoration.SiteOf(transitions, entry, arrow));
    }

    /// <summary>
    /// Why each transition and arrow is there (#744, §3.6.3): a header's
    /// <c>because</c> under the transition's name, an arrow's beside the
    /// arrow, as the requirements list shows a <c>fulfills</c>. Facts come
    /// after the commands, named by their union and variant.
    /// </summary>
    private static void WriteTransitionRationale(StringBuilder sb, TransitionsBlock shown)
    {
        var lines = new List<(string Head, string Rationale)>();
        foreach (var entry in shown.Entries)
        {
            if (entry.StatedRationale is { } stated)
                lines.Add((entry.Name, stated));
            foreach (var arrow in entry.Arrows)
                if (arrow.StatedRationale is { } why)
                    lines.Add(($"{entry.Name}: {GovernanceViews.FormatArrow(arrow)}", why));
        }
        foreach (var group in shown.Handles)
            foreach (var fact in group.Facts)
                foreach (var arrow in fact.Arrows)
                    if (arrow.StatedRationale is { } why)
                        lines.Add(($"{group.Union.Name}.{fact.Name}: {GovernanceViews.FormatArrow(arrow)}", why));
        if (lines.Count == 0) return;

        sb.Append("**Transition rationale:**\n\n");
        foreach (var (head, rationale) in lines)
            sb.Append("- **").Append(head).Append("** — ").Append(FlattenWhitespace(rationale)).Append('\n');
        sb.Append('\n');
    }

    /// <summary>
    /// Transition-level <c>verify</c> blocks, in the same shape as the
    /// function-level "Verified behaviors" list. They generate real verify
    /// entries, so a shape verified exclusively through them documents that
    /// behavior — and carries the outcome, since the module rollup folds
    /// these claims too.
    /// </summary>
    private static void WriteTransitionVerifications(
        StringBuilder sb,
        TransitionsBlock transitions,
        string? stateUnion,
        TrulicProjectConfig config,
        List<Diagnostic> diagnostics,
        string targetDeclaration,
        IReadOnlyDictionary<string, string>? verificationStatus,
        Func<AstNode, string?> inferredOf)
    {
        if (transitions.VerifyBlocks.Count > 0)
        {
            sb.Append("**Verified transitions:**\n\n");
            foreach (var v in transitions.VerifyBlocks)
            {
                sb.Append("- **").Append(v.Name).Append("**");
                if (v.Doc is not null)
                    sb.Append(" — ").Append(EscapePipe(SummarizeDoc(v.Doc)));
                AppendStatus(sb, verificationStatus, targetDeclaration, DocVerificationStatus.Verify, v.Location);
                AppendFulfills(sb, v, config, diagnostics);
                sb.Append('\n');
                foreach (var assertion in v.Assertions)
                    sb.Append("  - ").Append(NotAllowedSentence(assertion, stateUnion) ?? FormatVerifyAssertion(assertion, inferredOf)).Append('\n');
            }
            sb.Append('\n');
        }
        // A claim over a transition (#744) reads as a function's does, under
        // the host its status is filed under.
        if (transitions.ForallBlocks.Count > 0)
            WriteForallSection(sb, transitions.ForallBlocks, config, diagnostics, verificationStatus,
                targetDeclaration, _ => null, inferredOf);
    }

    /// <summary>
    /// A row that expects the block's own refusal reads as a sentence
    /// (#744): <c>Ship(Draft) rejects NotAllowed</c> is "`Ship` is not
    /// allowed while `Draft`". On a union's own block a subject the union
    /// qualifies (<c>Post.Draft</c>) names the state bare. On a field machine
    /// the subject is an example of the record, not a state, so the row reads
    /// "`Ship` is not allowed on `Order.Draft`". Null for any other row.
    /// </summary>
    private static string? NotAllowedSentence(VerifyAssertion assertion, string? stateUnion)
    {
        if (assertion.Expected.RejectsValue is not { } rejects
            || !TransitionRejections.NamesNotAllowed(rejects)
            || assertion.Inputs.Count != 1
            || assertion.Inputs[0] is not CallExpr { Target: IdentifierExpr entry, Arguments.Count: > 0 } call)
        {
            return null;
        }
        var subject = TrulicExpressionFormatter.Format(call.Arguments[0]);
        if (stateUnion is null)
            return $"`{entry.Name}` is not allowed on `{EscapePipe(subject)}`";
        if (subject.StartsWith(stateUnion + ".", StringComparison.Ordinal)
            && subject.IndexOf('.', stateUnion.Length + 1) < 0)
        {
            subject = subject[(stateUnion.Length + 1)..];
        }
        return $"`{entry.Name}` is not allowed while `{EscapePipe(subject)}`";
    }

    /// <summary>
    /// Produces a single-line summary of a doc comment for use in Markdown table cells.
    /// Normalizes leading whitespace via the shared helper, then flattens any
    /// internal whitespace into single spaces in a single linear pass.
    /// </summary>
    private static string SummarizeDoc(DocComment doc) =>
        FlattenWhitespace(DocCommentNormalizer.Normalize(doc.Text));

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
    /// The index cell for a module's rationale: its first sentence, with the
    /// same tracker substitution the page applies to the body, so an issue
    /// reference is a link in both artifacts or in neither.
    /// <para>
    /// A module with no <c>rationale</c> block and one whose block is empty
    /// are different facts, and the page shows the difference — it renders a
    /// Rationale section whenever the block exists. The summary says which.
    /// </para>
    /// </summary>
    private static string SummarizeRationale(RationaleBlock? rationale, TrulicProjectConfig config)
    {
        if (rationale is null) return "_no rationale_";

        var flattened = FlattenWhitespace(rationale.Text.Trim());
        if (flattened.Length == 0) return "_empty rationale_";

        // Cut first, substitute second: the sentence boundary is a fact about
        // the authored text, not about a link the emitter injected. No fixture
        // separates the two orders today, because an injected
        // `[PREFIX-id](url)` cannot span a boundary — neither half holds a
        // terminator followed by a space — and for the same reason cutting
        // first can never split a token the substitution would replace.
        return TrackerLinkSubstitution.Apply(FirstSentence(flattened), config.Trackers);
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

    /// <summary>
    /// Renders a <see cref="VerifyAssertion"/> as a single-line Markdown
    /// bullet body. The expectation rendering comes from the shared
    /// <see cref="VerifyExpectationFormatter"/>; this method adds the
    /// Markdown-specific escaping (backtick-wrapping inputs, escaping `|`
    /// so table cells survive). An input at a redacted index (#406 /
    /// ADR-0017 — the parameter carries <c>@Secret</c> or another
    /// <c>blocks [...]</c> tag) renders as the redaction placeholder.
    /// </summary>
    private static string FormatVerifyAssertion(
        VerifyAssertion assertion,
        Func<AstNode, string?> inferredOf,
        IReadOnlyCollection<int>? redactedInputIndexes = null)
    {
        // A value written at a tagged field reads as the placeholder (N20).
        if (DocTaggedFields.Current is { } tagged)
            assertion = tagged.Redact(assertion);
        var inputs = string.Join(", ", assertion.Inputs.Select((input, i) =>
            redactedInputIndexes is not null && redactedInputIndexes.Contains(i)
                ? RedactedInput(input)
                : TrulicExpressionFormatter.Format(input)));
        // A row of facts that names its starting state (#744) reads as written.
        var inputBlock = TransitionFacts.FromStateOf(assertion) is { } from
            ? $"{TrulicExpressionFormatter.Format(assertion.Inputs[0])} from {TrulicExpressionFormatter.Format(from)}"
            : assertion.Inputs.Count == 1 ? inputs : $"({inputs})";
        var expected = VerifyExpectationFormatter.Format(assertion.Expected);
        // #1241 (D5): the type of each value whose text does not name it.
        var values = assertion.Inputs
            .Where((_, i) => redactedInputIndexes is null || !redactedInputIndexes.Contains(i))
            .Append(assertion.Expected.EqualityValue)
            .Append(assertion.Expected.RejectsValue);
        var inferred = values
            .Where(value => value is not null)
            .Select(value => value is FieldAssignment named ? named.Value : value!)
            .Select(value => inferredOf(value) is { } type ? $"`{EscapePipe(TrulicExpressionFormatter.Format(value))}: {type}`" : null)
            .Where(entry => entry is not null)
            .Distinct(StringComparer.Ordinal)
            .ToList();
        var suffix = inferred.Count == 0 ? "" : " — inferred: " + string.Join(", ", inferred);
        return $"`{EscapePipe(inputBlock)}` {EscapePipe(expected)}{suffix}";
    }

    private static string RedactedInput(AstNode input) => input is FieldAssignment named
        ? $"{string.Join(".", named.Path)}: {DocRedaction.Placeholder}"
        : DocRedaction.Placeholder;

    /// <summary>
    /// The written verify-row input indexes whose typer-owned slots name a
    /// redacting parameter. <c>null</c> when no parameter is tagged.
    /// </summary>
    private static HashSet<int>? ComputeRedactedInputIndexes(
        IReadOnlyList<ParamDecl> parameters,
        IReadOnlyCollection<string> redactingTagNames,
        VerifyAssertion assertion,
        Func<AstNode, RowSlot?> rowSlotOf)
    {
        var redacting = new HashSet<string>(parameters
            .Where(parameter => DocRedaction.ShouldRedact(parameter.Tags, redactingTagNames))
            .Select(parameter => parameter.Name), StringComparer.Ordinal);
        if (redacting.Count == 0)
            return null;
        HashSet<int>? indexes = null;
        for (var i = 0; i < assertion.Inputs.Count; i++)
            if (rowSlotOf(assertion.Inputs[i]) is { Kind: RowSlotKind.Parameter } slot
                && redacting.Contains(slot.Name))
                (indexes ??= new HashSet<int>()).Add(i);
        return indexes;
    }
}
