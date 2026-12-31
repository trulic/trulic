using System.Globalization;
using System.IO;
using Trulic.Compiler.Config;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Docs;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Analysis;

internal sealed record DecisionTarget(string Module, string? Declaration, SyntaxNode Owner,
    DecisionMarkerSyntax Marker, bool Restricted)
{
    public DocDecisionReview? Review { get; internal set; }
    public DocDecisionExample? Example { get; internal set; }
    internal bool OnValue { get; init; }

    /// <summary>A named example supplies a value. Only a row, a block or a claim says what the rule must give.</summary>
    public bool StatesExpectation => Owner.Kind is SyntaxKind.VerifyRow or SyntaxKind.VerifyBlock or SyntaxKind.VerifyForallBlock;
}

internal sealed class BusinessDecision(string module, DecisionMarkerSyntax marker, DecisionDefinitionSyntax? definition)
{
    public DocDecisionReview? Review { get; internal set; }
    public string Module { get; } = module;
    public DecisionMarkerSyntax Marker { get; } = marker;
    public DecisionDefinitionSyntax? Definition { get; } = definition;
    public string Question => Definition?.Question ?? Marker.Question!;
    public List<DecisionTarget> Targets { get; } = [];
    public List<DocLostApproval> LostApprovals { get; } = [];
    public bool Settled => Definition?.Details.Any(f => f.Key == "decision") == true;
    public bool Restricted => Definition?.Tag is not null || RestrictedDuplicate || Targets.Any(t => t.Restricted);
    internal bool RestrictedDuplicate { get; set; }
}

/// <summary>A file of the project in <paramref name="Root"/> that a decision cites.</summary>
internal sealed record CitedFile(string Root, string Path)
{
    /// <summary>Whether the file is there now, inside the project also after its links resolve.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool Exists =>
        ProjectFolders.Resolve(Root, Path) is { } file && ProjectFolders.IsAtOrBelow(Root, file)
        && File.Exists(file) && ProjectFolders.IsAtOrBelow(ProjectFolders.Canonical(Root), ProjectFolders.Canonical(file));
}

/// <summary>Decision names have project scope. Only attachments contribute targets and sensitivity.</summary>
internal sealed class DecisionIndex(IReadOnlyDictionary<string, ProjectBoundaries.Project>? boundaries = null)
{
    public static readonly DecisionIndex Empty = new();
    private readonly List<BusinessDecision> _entries = [];
    private readonly Dictionary<SyntaxNode, BusinessDecision> _bindings = [];
    private readonly Dictionary<SyntaxNode, string> _destinations = [];
    private readonly List<(string? Project, string Module, string Name, bool Qualified)> _unresolved = [];
    private readonly Dictionary<string, List<CitedFile>> _citedFiles = new(StringComparer.Ordinal);

    private ProjectBoundaries.Project? Project(string name) =>
        boundaries is not null && boundaries.TryGetValue(name, out var project) ? project : null;

    public bool NameInUse(string module, string name) =>
        _unresolved.Any(use => use.Module == module && use.Name == name && use.Project == Project(module)?.Directory) ||
        _entries.Any(e => e.Module == module && e.Marker.Name == name);

    public bool HasUnresolvedQualifier(string module, string destination) =>
        _unresolved.Any(use => use.Qualified && (use.Module == module || use.Module == destination) &&
            use.Project == Project(module)?.Directory);

    public IReadOnlyList<BusinessDecision> Entries => _entries;
    public BusinessDecision? Resolve(SyntaxNode marker) => _bindings.TryGetValue(marker, out var item) ? item : null;
    public string? Destination(SyntaxNode field) => _destinations.TryGetValue(field, out var url) ? url : null;

    /// <summary>The project files that the decisions of each module cite.</summary>
    internal IReadOnlyDictionary<string, List<CitedFile>> CitedFiles => _citedFiles;

    /// <summary>The modules whose decisions <paramref name="module"/> names. A marker needs no import.</summary>
    internal static IEnumerable<string> LinkedModules(ParsedModule module) =>
        !MayHaveDecisions(module) ? []
            : module.SyntaxTree.Root.DescendantNodes()
                .Where(node => node.Kind == SyntaxKind.DecisionMarker)
                .Select(node => (SyntaxView.Of(node) as DecisionMarkerSyntax)?.Qualifier)
                .OfType<string>();

    internal static bool MayHaveDecisions(ParsedModule module)
    {
        if (module.SyntaxTree is not { } tree) return false;
        for (var at = tree.Text.IndexOf('#'); at >= 0; at = tree.Text.IndexOf('#', at + 1))
            if (tree.FindToken(at).Kind == TokenKind.Hash)
                return true;
        return false;
    }

    public static DecisionIndex Bind(IReadOnlyList<ParsedModule> modules, IReadOnlyList<BoundModule> bound,
        TrulicProjectConfig? config, string? directory, IReadOnlyDictionary<string, ProjectBoundaries.Project>? projects,
        List<ModuleDiagnostic> diagnostics)
    {
        if (!modules.Any(MayHaveDecisions))
            return Empty;
        var index = new DecisionIndex(projects);
        var names = new Dictionary<(string Module, string Id), BusinessDecision>();
        var groups = new List<(int Module, DecisionGroupSyntax Group)>();
        var duplicates = new List<(BusinessDecision Entry, string Module, DecisionMarkerSyntax Marker, string Message)>();
        for (var i = 0; i < modules.Count; i++)
        {
            var module = modules[i];
            if (!MayHaveDecisions(module)) continue;
            foreach (var node in module.SyntaxTree.Root.DescendantNodes())
            {
                if (node.Kind == SyntaxKind.DecisionGroup)
                    groups.Add((i, (DecisionGroupSyntax)SyntaxView.Of(node)!));
                if (node.Kind != SyntaxKind.DecisionDefinition ||
                    SyntaxView.Of(node) is not DecisionDefinitionSyntax { Marker: { Name: { } id } marker } definition)
                    continue;
                if (definition.Tag is { Name: { } tag } application && bound[i].ResolveTag(tag) is { Declaration.Redacts: false })
                    diagnostics.Add(new ModuleDiagnostic(module.Name, new Diagnostic(DiagnosticCodes.InvalidDecision,
                        $"Tag '@{tag}' on a decision must declare `redacts`.", DiagnosticSeverity.Error, application.Location)
                        { RestrictedDecision = true }));
                var key = (module.Name, id);
                if (names.TryGetValue(key, out var previous))
                {
                    index._bindings.Add(marker.Node, previous);
                    previous.RestrictedDuplicate |= definition.Tag is not null;
                    duplicates.Add((previous, module.Name, marker, "Define each decision only once in the module."));
                    continue;
                }
                names.Add(key, Add(module.Name, marker, definition));
            }
        }
        if (groups.Count == 0 && names.Count == 0)
            return Empty;

        var disclosure = DocRedaction.ForBoundModules(bound);
        foreach (var (position, group) in groups)
        {
            var module = bound[position];
            var owner = group.Node.Parent!;
            var declaration = module.Declarations.FirstOrDefault(d => !d.Synthesized &&
                d.Syntax.Span.Start <= owner.Span.Start && d.Syntax.Span.End >= owner.Span.End);
            var restricted = owner.Kind == SyntaxKind.FieldDeclaration
                ? disclosure.HasProtectedTag(owner) || declaration is not null && disclosure.HasProtectedTag(declaration.Syntax)
                : declaration is null ? module.Declarations.Any(d => disclosure.Restricts(module, d)) : disclosure.Restricts(module, declaration);
            var seen = new HashSet<BusinessDecision>();
            foreach (var marker in group.Markers)
            {
                var decision = marker.Question is null ? Lookup(module.Name, marker, restricted) : Add(module.Name, marker, null);
                if (decision is null) continue;
                if (!seen.Add(decision) || (marker.Number is not null && decision.Targets.Count > 0))
                {
                    decision.RestrictedDuplicate |= restricted;
                    duplicates.Add((decision, module.Name, marker, "Use a numbered decision once and a named decision once per target."));
                    continue;
                }
                decision.Targets.Add(new DecisionTarget(module.Name, declaration?.Name, owner, marker, restricted)
                    { OnValue = declaration is BoundFunctionDecl or BoundConstDecl });
            }
        }

        foreach (var (entry, module, marker, message) in duplicates)
        {
            Error(module, marker, message, entry.Restricted);
            if (SyntaxView.Of(marker.Node.Parent) is DecisionDefinitionSyntax duplicate)
                foreach (var field in duplicate.Details)
                    if (field.Reference is { } citation)
                        Lookup(module, citation, entry.Restricted);
        }

        foreach (var entry in index.Entries)
        {
            if (entry.Targets.Count == 0)
                Error(entry.Module, entry.Marker, "Attach this decision to a target. A citation alone does not count.", entry.Restricted);
            if (entry.Definition is { } definition)
            {
                var keys = new HashSet<string>(StringComparer.Ordinal);
                foreach (var field in definition.Details)
                {
                    if (field.Key is not { } key) continue;
                    if (!keys.Add(key) && key is not ("alternative" or "reference" or "consequence"))
                        Error(entry.Module, field, "Write this decision field only once.", entry.Restricted);
                    if (key == "date" && !DateTime.TryParseExact(field.Text, "yyyy-MM-dd",
                        CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
                        Error(entry.Module, field, "Use a calendar date in YYYY-MM-DD format.", entry.Restricted);
                    if (field.Reference is { } reference)
                        Lookup(entry.Module, reference, entry.Restricted);
                    else if (key == "reference" && field.Text is { } value)
                        CheckReference(entry, field, value);
                }
                if (keys.Overlaps(["decision", "team", "date", "because", "method", "consequence"])
                    && !keys.IsSupersetOf(["decision", "date", "because"]))
                    Error(entry.Module, definition, "A settled decision needs a decision, a date and a reason with `because`.", entry.Restricted);
            }

            if (entry.Definition is { Tag: null } && entry.Targets.Any(t => t.Restricted) && entry.Targets.Any(t => !t.Restricted))
                Report(entry.Module, entry.Marker, DiagnosticCodes.RestrictedDecision, DiagnosticSeverity.Warning,
                    "A protected target restricts a shared decision.", restricted: true);
            if (!entry.Settled)
                Report(entry.Module, entry.Marker, DiagnosticCodes.OpenBusinessQuestion,
                    DiagnosticSeverity.Info, entry.Restricted ? "Restricted decision. Open." : "Open business question.", entry.Restricted);
        }
        return index;

        BusinessDecision Add(string module, DecisionMarkerSyntax marker, DecisionDefinitionSyntax? definition)
        {
            var decision = new BusinessDecision(module, marker, definition);
            index._entries.Add(decision);
            index._bindings.Add(marker.Node, decision);
            return decision;
        }

        BusinessDecision? Lookup(string module, DecisionMarkerSyntax marker, bool restricted)
        {
            var target = marker.Qualifier ?? module;
            if (marker.Name is { } name && names.TryGetValue((target, name), out var decision)
                && index.Project(module) == index.Project(target))
            {
                index._bindings[marker.Node] = decision;
                return decision;
            }
            if (marker.Name is { } missing)
                index._unresolved.Add((index.Project(module)?.Directory, target, missing, marker.Qualifier is not null));
            Report(module, marker, DiagnosticCodes.InvalidDecisionReference, DiagnosticSeverity.Error,
                "No such decision in this project. Use the full module name for a decision in another module.", restricted);
            return null;
        }

        void CheckReference(BusinessDecision entry, DecisionFieldSyntax field, string value)
        {
            var project = index.Project(entry.Module);
            if (TrackerLinkSubstitution.LooksLikeTrackerRef(value, out var prefix))
            {
                var trackers = (project?.Config ?? config ?? TrulicProjectConfig.Empty).Trackers;
                if (trackers.TryGetValue(prefix!, out var template))
                    index._destinations.Add(field.Node, template.Replace("{id}", value.Substring(prefix!.Length + 1)));
                else
                    Report(entry.Module, field, DiagnosticCodes.FulfillsUnknownTracker,
                        DiagnosticSeverity.Warning, "No tracker is configured for this decision reference.", entry.Restricted);
                return;
            }
            if (Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https")
            {
                index._destinations.Add(field.Node, value);
                return;
            }
            var root = project?.Directory ?? directory;
            var relative = ProjectFolders.Normalize(value);
            if (relative is not null && relative.IndexOfAny([':', '*', '?', '[', ']']) < 0
                && root is not null && new CitedFile(root, relative) is { Exists: true } cited)
            {
                index._destinations.Add(field.Node, relative);
                if (!index._citedFiles.TryGetValue(entry.Module, out var files))
                    index._citedFiles.Add(entry.Module, files = []);
                files.Add(cited);
                return;
            }
            Report(entry.Module, field, DiagnosticCodes.InvalidDecisionReference, DiagnosticSeverity.Error,
                "Reference a file inside the project, an HTTP(S) URL, a tracker ID or a decision.", entry.Restricted);
        }

        void Error(string module, SyntaxView at, string message, bool restricted = false) =>
            Report(module, at, DiagnosticCodes.InvalidDecision, DiagnosticSeverity.Error, message, restricted);

        void Report(string module, SyntaxView at, string code, DiagnosticSeverity severity, string message, bool restricted = false) =>
            diagnostics.Add(new ModuleDiagnostic(module, new Diagnostic(code, message, severity, at.Location)
            {
                RestrictedDecision = restricted,
            }));
    }
}
