using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Naming;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Docs;

public static partial class DocSystemBuilder
{
    /// <summary>The name a page gives the union a block moves when no union declaration answers its field.</summary>
    private const string UnknownUnion = "__unknown__";

    private static (DocTransitionGraph Graph, DocTransitionCoverage? Coverage) Transitions(
        ModuleScope scope,
        BoundDecl host,
        BoundTransitions transitions,
        BoundUnionDecl? statusUnion,
        BoundTypeDeclaration? statusType,
        string anchorBase,
        string target,
        (BoundUnionDecl Decl, string Target)? owner)
    {
        var diagnostics = scope.DiagnosticsOf(host);
        var run = scope.Context.Run;

        var entered = TransitionTargets.EnteredCasesOf(scope.Analysis);
        var states = statusUnion?.States ?? [];
        var unionName = statusUnion?.Name ?? UnknownUnion;

        var shown = transitions.Displayed(statusUnion);
        var drawn = transitions.Displayed(statusUnion, creation: true);

        ValidateStates(drawn, unionName, states, entered, diagnostics);
        CheckTransitionTrackers(scope.Context, shown, transitions, diagnostics);

        // On a union's own block a row's subject is a state of that union.
        var stateUnion = transitions.TargetField is null ? unionName : null;
        var verifications = transitions.Verify.Select(block =>
        {
            CheckTrackers(scope.Context, block.Fulfills, block.Location, diagnostics);
            return Verification(scope, block, new RowHost(target, host.Name, VerifyEntryNaming.EntryName, TransitionRows: true, TransitionHost: host, Transitions: transitions),
                function: null, row => NotAllowed(row, stateUnion));
        }).ToList();
        var foralls = transitions.Forall.Select(block =>
        {
            CheckTrackers(scope.Context, block.Fulfills, block.Location, diagnostics);
            return Forall(scope, block, target, host);
        }).ToList();

        IReadOnlyList<string>? factStates = transitions.WholeRecord ? null : states;
        var docGraph = new DocTransitionGraph(
            states.Count > 0 ? transitions.StartStatesOf(statusType!, scope.Analysis).ToList() : [],
            states.Count > 0 ? transitions.FinalStatesOf(statusType!, scope.Analysis).ToList() : null,
            [.. transitions.Handles.Select(group => new DocHandlesGroup(
                group.Union.Spelling,
                scope.Context.Inferred.FactErrorOf(scope.Name, group),
                group.VariantsNamed.ToList(),
                FactMembers(scope, group, factStates, $"{anchorBase}/handles/{group.Union.Head}", target, run.Claims?.UncertifiedArrows, entered)) { Key = group.Key })],
            transitions.InitRecord?.Select(field => PathValue(scope, field)).ToList(),
            transitions.WholeRecord,
            transitions.WholeRecord ? RecordCommands(scope, transitions, anchorBase) : [],
            transitions.CapabilitiesInForce.ToList(),
            Edges(scope, drawn, shown, transitions, states, anchorBase, entered, target, owner),
            [.. shown.Entries
                .Where(entry => entry.OtherwiseRejects is not null)
                .SelectMany(entry => entry.OpenSources.Select(source => new DocOtherwise(
                    source == TransitionChains.Init ? TransitionGraph.Entry : source,
                    TransitionCoverage.CommandKey(shown, entry),
                    scope.Rejection(entry.OtherwiseRejects!))))],
            [.. transitions.Never.Select(claim => new DocNeverClaim(
                claim.FromInit ? claim.Sources.Prepend(TransitionGraph.Entry).ToList() : claim.Sources.ToList(),
                claim.Target,
                claim.Ever,
                claim.Because))],
            verifications,
            foralls,
            transitions.HoldsLent ? unionName : null,
            states,
            entered.StartStateOf(transitions),
            [.. shown.Entries.Where(entry => entry.Doc is not null).Select(entry =>
                new DocTransitionNote(TransitionCoverage.CommandKey(shown, entry), DocCommentNormalizer.Normalize(entry.Doc!)))],
            Rationale(scope, shown, entered),
            [.. shown.Entries.SelectMany(entry => entry.Arrows
                .Where(arrow => arrow.Fulfills.Length > 0)
                .Select(arrow => new DocTransitionRequirement(TransitionCoverage.CommandKey(shown, entry),
                    GovernanceViews.FormatArrow(arrow, entered, scope.Disclose), arrow.Fulfills.ToList())))])
        {
            Docs = Docs(transitions.WrittenSyntax?.Doc?.Text),
            DecoratedBy = transitions.Decorated
                ? [.. scope.Context.Decorators[(scope.Name, host.Name)].OrderBy(name => name, StringComparer.Ordinal)]
                : [],
            Reach = HistorySearch(scope, target)?.Reach,
            StateCommands = transitions.WholeRecord ? [] : [.. shown.Entries.Select(entry =>
                new DocCommandSignature(entry.Name, TransitionCoverage.CommandKey(shown, entry), [.. entry.Parameters.Select(p => new DocParam(p.Name, p.Type.Spelling, TagUses(scope, p.Tags)))]))],
        };

        return (docGraph, transitions.WholeRecord ? null : Coverage(scope, shown, docGraph.StateCommands, states, target, run, owner, anchorBase, entered));
    }

    private static DocPathValue PathValue(ModuleScope scope, BoundFieldInit assignment) =>
        new(string.Join(".", assignment.Path), scope.Disclose(assignment.Value));

    // A shared arrow records calls through every extension. A record's page cannot claim another record's checks.
    private static bool AppliesToRecord(DocEvidenceReference reference, string target, string? union) =>
        union is null || reference.Target == target || reference.Target == union;

    private static DocSearch? HistorySearch(ModuleScope scope, string target) =>
        scope.Context.Run.Work?.TryGetValue(scope.Name, out var work) == true
            ? work.Searches.Concat(work.ProtectedHistories).FirstOrDefault(s => s.Target == target && s.Focus == "History") : null;

    private static List<DocTransitionEdge> Edges(
        ModuleScope scope, BoundTransitions drawn, BoundTransitions shown, BoundTransitions transitions, IReadOnlyList<string> states, string anchorBase,
        TransitionTargets.EnteredCases entered, string target, (BoundUnionDecl Decl, string Target)? owner)
    {
        var run = scope.Context.Run;
        var search = HistorySearch(scope, target) is { Withheld: false } found ? found : null;
        DocTransitionEdge Evidence(DocTransitionEdge edge, BoundTransitionEntry entry, BoundTransitionArrow arrow, string command)
        {
            var site = new RouteSite(command, arrow.Location.Line, arrow.Location.Column, edge.From);
            return edge with
            {
                DecisionTargets = [.. new[] { Attached(scope, entry.Syntax), Attached(scope, arrow.Syntax) }
                    .OfType<DocDecisionLocation>().Distinct()],
                Examples = run.Evidence?.Routes.TryGetValue(site, out var rows) == true
                    ? [.. rows.Where(row => AppliesToRecord(row.Reference, target, transitions.Decorating ? owner?.Target : null))]
                    : [],
                Explored = search?.Routes.Contains((site, false)) == true,
                ExploredRejection = search?.Routes.Contains((site, true)) == true,
                ExplorationFailed = search is { OriginalHistory.Count: > 0 } && search.OriginalHistory[search.OriginalHistory.Count - 1].Site == site,
                ReachSteps = search?.Reach is not { } reach ? [] : [.. reach.States.SelectMany(state => state.Route.Select((step, i) => (step, i))
                    .Where(pair => pair.step.Site == site).Select(pair => (state.State, pair.i + 1)))],
                FailureSteps = search is null ? [] : [.. search.OriginalHistory.Select((step, i) => (step, i))
                    .Where(pair => pair.step.Site == site).Select(pair => pair.i + 1)],
            };
        }
        var edges = new List<DocTransitionEdge>();
        foreach (var entry in drawn.Entries)
        {
            foreach (var arrow in entry.Arrows)
            {
                var sources = arrow.FromInit ? arrow.Sources.Prepend(TransitionGraph.Entry) : arrow.Sources;
                foreach (var source in sources)
                {
                    var to = arrow.TargetState is not null ? EnteredState(arrow, entered) : source;
                    edges.Add(Evidence(new DocTransitionEdge(
                        source,
                        to,
                        arrow.IsUnchanged,
                        TransitionCoverage.CommandKey(entry.IsCreation ? drawn : shown, entry),
                        TransitionCoverage.SourcePattern(arrow, source),
                        arrow.Guard is { } guard ? scope.Disclose(guard) : null,
                        Docs(entry.Doc),
                        arrow.Rationale,
                        entry.Rationale,
                        Checks(scope, arrow.Checks, $"{anchorBase}/{CheckAnchor.TransitionScope(drawn, entry, arrow, source, to, entered)}", aliasName: null),
                        arrow.Fulfills.ToList())
                    {
                        Destination = ArrowDestination(scope, arrow),
                        Emits = EventsOf(scope, arrow.Events),
                    }, entry, arrow, drawn.ChainOwnerOf(target, entry, owner)));
                }
            }
        }
        var factNumbers = new Dictionary<(BoundHandlesGroup, string), int>();
        foreach (var (group, fact) in transitions.Handles.SelectMany(group => group.Facts.Select(fact => (group, fact))))
        {
            foreach (var arrow in fact.Arrows)
            {
                factNumbers.TryGetValue((group, fact.Name), out var index);
                factNumbers[(group, fact.Name)] = index + 1;
                if (arrow.TargetState is null)
                    continue;
                foreach (var source in arrow.FromInit ? new[] { TransitionGraph.Entry } : group.FactArmSources(fact.Name, arrow, states))
                {
                    edges.Add(Evidence(new DocTransitionEdge(
                        source,
                        EnteredState(arrow, entered),
                        false,
                        fact.Name,
                        TransitionCoverage.SourcePattern(arrow, source),
                        arrow.Guard is { } guard ? scope.Disclose(guard) : null,
                        null,
                        arrow.Rationale,
                        null,
                        Checks(scope, arrow.Checks, $"{anchorBase}/handles/{group.Union.Head}/{fact.Name}/{index}", aliasName: null),
                        []) { Emits = EventsOf(scope, arrow.Events) }, fact, arrow, BoundTransitions.FactTarget(target, group)));
                }
            }
        }
        return edges;
    }

    private static string EnteredState(BoundTransitionArrow arrow, TransitionTargets.EnteredCases entered) =>
        entered.Of(arrow) ?? arrow.TargetState!;

    private static List<DocFact> FactMembers(
        ModuleScope scope, BoundHandlesGroup group, IReadOnlyList<string>? states, string anchorBase,
        string target, IReadOnlyCollection<string>? uncertifiedArrows, TransitionTargets.EnteredCases entered)
    {
        var ordinal = new Dictionary<string, int>(StringComparer.Ordinal);
        var facts = new List<DocFact>();
        foreach (var fact in group.Facts)
        {
            var arrows = new List<DocFactArrow>();
            foreach (var arrow in fact.Arrows)
            {
                var index = ordinal.TryGetValue(fact.Name, out var seen) ? seen : 0;
                ordinal[fact.Name] = index + 1;
                var taken = group.FactArmSources(fact.Name, arrow, states);
                if (taken.Count == 0 && !arrow.FromInit)
                    continue;
                var patterns = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var state in taken)
                    if (arrow.SourceSpelling(state) is { } pattern)
                        patterns[state] = pattern;
                var uncertified = uncertifiedArrows is not null
                    && uncertifiedArrows.Contains(DocVerificationStatus.KeyFor(
                            group.FactChainOwner(target, fact.Name),
                            DocVerificationStatus.Arrow, arrow.Location.Line, arrow.Location.Column));
                arrows.Add(new DocFactArrow(
                    arrow.FromInit ? [TransitionGraph.Entry] : taken.ToList(),
                    arrow.FromAny,
                    patterns,
                    arrow.TargetState is not null ? EnteredState(arrow, entered) : null,
                    arrow.TargetState is null && arrow.Updates.Length == 0,
                    [.. arrow.Updates.Select(field => PathValue(scope, field))],
                    arrow.Guard is { } guard ? scope.Disclose(guard) : null,
                    arrow.Rationale,
                    Checks(scope, arrow.Checks, $"{anchorBase}/{fact.Name}/{index}", aliasName: null),
                    uncertified,
                    ArrowText(scope, arrow, arrow.FromAny ? null : taken)) { Emits = EventsOf(scope, arrow.Events) });
            }
            facts.Add(new DocFact(
                fact.Name,
                fact.Binding,
                fact.Binding is null && fact.HeadBinds ? fact.HeadPattern!.Spelling : null,
                arrows,
                FactHead(fact)));
        }
        return facts;
    }

    private static string FactHead(BoundTransitionEntry fact) =>
        fact.HeadPattern is { } head ? head.Spelling
        : fact.Binding is { } binding ? $"{fact.Name} {binding}"
        : fact.Name;

    private static IReadOnlyList<DocArrowEvent> EventsOf(ModuleScope scope, IReadOnlyList<BoundExpr> values)
    {
        if (values.Count == 0) return [];
        return [.. values.Select(value =>
        {
            var expression = scope.Disclose(value);
            if (HirBinder.Unwrap(value).Type is not { } type) return new DocArrowEvent(expression, expression);
            var name = TransitionFacts.KnownCaseOf(value, type);
            var union = HirInferredTypes.Spell(type);
            return new DocArrowEvent(name is null ? union : $"{union}.{name}", expression);
        })];
    }

    private static string ArrowText(ModuleScope scope, BoundTransitionArrow arrow, IReadOnlyList<string>? taken)
    {
        var listed = (taken ?? arrow.Sources)
            .Select(state => arrow.SourceSpelling(state) ?? state)
            .ToList();
        var source = arrow.FromInit ? TransitionGraph.Entry : arrow.FromAny || listed.Count == 0 ? "_"
            : listed.Count == 1 ? listed[0]
            : $"[{string.Join(", ", listed)}]";
        var target = ArrowDestination(scope, arrow);
        var guard = arrow.Guard is { } condition ? " when " + scope.Disclose(condition) : "";
        return $"{source} => {target}{guard}" + string.Concat(EventsOf(scope, arrow.Events).Select(e => $" emits {e.Name}"));
    }

    private static string ArrowDestination(ModuleScope scope, BoundTransitionArrow arrow)
    {
        var updates = arrow.Updates.Length == 0 ? null
            : "with { " + string.Join(", ", arrow.Updates.Select(update =>
                $"{string.Join(".", update.Path)}: {scope.Disclose(update.Value)}")) + " }";
        return arrow.Target is { } written
            ? scope.Disclose(written) + (updates is null ? "" : " " + updates)
            : updates ?? "unchanged";
    }

    private static List<DocCommand> RecordCommands(ModuleScope scope, BoundTransitions transitions, string anchorBase) =>
        [.. transitions.Entries.Select(entry =>
        {
            var anchor = $"{anchorBase}/commands/{transitions.OverloadName(entry)}";
            var arrows = new List<DocCommandArrow>();
            for (var index = 0; index < entry.Arrows.Length; index++)
            {
                var arrow = entry.Arrows[index];
                if (entry.Shadowed(arrow))
                    continue;
                arrows.Add(new DocCommandArrow(
                    [.. arrow.ChainSources.Select(source => source == TransitionChains.Init ? TransitionGraph.Entry : source)],
                    arrow.FromAny,
                    arrow.Updates.Length == 0,
                    [.. arrow.Updates.Select(field => PathValue(scope, field))],
                    arrow.Guard is { } guard ? scope.Disclose(guard) : null,
                    arrow.Rationale,
                    Checks(scope, arrow.Checks, $"{anchor}/{index}", aliasName: null),
                    arrow.Fulfills.ToList(),
                    ArrowText(scope, arrow, null))
                {
                    Anchor = $"{anchor}/{index}",
                    DecisionTargets = [.. new[] { Attached(scope, entry.Syntax), Attached(scope, arrow.Syntax) }
                        .OfType<DocDecisionLocation>().Distinct()],
                    Emits = EventsOf(scope, arrow.Events),
                });
            }
            return new DocCommand(
                entry.Name,
                Docs(entry.Doc),
                entry.Rationale,
                [.. entry.Parameters.Select(p => new DocParam(p.Name, p.Type.Spelling, TagUses(scope, p.Tags)))],
                arrows,
                entry.OtherwiseRejects is { } otherwise ? scope.Rejection(otherwise) : null) { Key = transitions.CommandKey(entry) };
        })];

    private static List<DocTransitionRationale> Rationale(ModuleScope scope, BoundTransitions shown, TransitionTargets.EnteredCases entered)
    {
        var lines = new List<DocTransitionRationale>();
        foreach (var entry in shown.Entries)
        {
            if (entry.Rationale is { } stated)
                lines.Add(new DocTransitionRationale(TransitionCoverage.CommandKey(shown, entry), null, stated));
            foreach (var arrow in entry.Arrows)
                if (arrow.Rationale is { } why)
                    lines.Add(new DocTransitionRationale(TransitionCoverage.CommandKey(shown, entry), GovernanceViews.FormatArrow(arrow, entered, scope.Disclose), why));
        }
        foreach (var group in shown.Handles)
            foreach (var fact in group.Facts)
                foreach (var arrow in fact.Arrows)
                    if (arrow.Rationale is { } why)
                        lines.Add(new DocTransitionRationale($"{group.Union.Head}.{fact.Name}", GovernanceViews.FormatArrow(arrow, entered, scope.Disclose), why));
        return lines;
    }

    private static DocTransitionCoverage? Coverage(
        ModuleScope scope, BoundTransitions shown, IReadOnlyList<DocCommandSignature> signatures,
        IReadOnlyList<string> states, string target, DocRunFacts run,
        (BoundUnionDecl Decl, string Target)? owner, string anchorBase, TransitionTargets.EnteredCases entered)
    {
        var commands = signatures.Select(signature => signature.Key).ToList();
        if (commands.Count == 0 || states.Count == 0)
            return null;
        var cells = TransitionCoverage.Cells(shown, states, commands, target, entered, run.Claims?.UncertifiedArrows, owner, run.Evidence, scope.Rejection, scope.Disclose)
            .Select(cell => new DocCoverageCell(
                cell.State,
                cell.Command,
                cell.Allowed,
                [.. cell.Steps.Select(step => new DocCoverageArrow(
                    step.Target, !step.Plain,
                    [.. step.References.Where(r => AppliesToRecord(r, target, shown.Decorating ? owner?.Target : null))],
                    step.Unchanged, step.Pattern, step.When,
                    Checks(scope, step.Checks, $"{anchorBase}/{step.CheckScope}", aliasName: null))
                {
                    Route = $"{anchorBase}/{step.CheckScope}",
                    Emits = EventsOf(scope, step.Events),
                })],
                cell.Otherwise,
                cell.Uncertified))
            .ToList();
        return new DocTransitionCoverage(commands, TransitionCoverage.Rows(shown, states), cells);
    }

    private static void ValidateStates(
        BoundTransitions drawn, string statusUnion, IReadOnlyList<string> states,
        TransitionTargets.EnteredCases entered, List<Diagnostic> diagnostics)
    {
        if (drawn.WholeRecord
            || (drawn.Entries.Length == 0 && drawn.Never.Length == 0 && drawn.Handles.Length == 0)
            || states.Count == 0)
            return;
        var valid = new HashSet<string>(states, StringComparer.Ordinal);
        void Validate(string name, string role, SourceLocation location)
        {
            if (!valid.Contains(name))
                diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.UnknownTransitionState,
                    $"Transition {role} '{name}' is not a variant of union '{statusUnion}'.",
                    DiagnosticSeverity.Warning,
                    location));
        }

        if (drawn.InitState is { } init)
            Validate(init, "start", drawn.InitSite);
        foreach (var arrow in drawn.Entries.SelectMany(entry => entry.Arrows))
        {
            if (arrow.TargetState is null)
                continue;
            Validate(EnteredState(arrow, entered), "target", arrow.Location);
            foreach (var source in arrow.Sources)
                Validate(source, "source", arrow.Location);
        }
        foreach (var arrow in drawn.Handles.SelectMany(group => group.Facts).SelectMany(fact => fact.Arrows))
            if (arrow.TargetState is not null)
                Validate(EnteredState(arrow, entered), "target", arrow.Location);
        foreach (var claim in drawn.Never)
        {
            Validate(claim.Target, "target", claim.Location);
            foreach (var source in claim.Sources)
                Validate(source, "source", claim.Location);
        }
    }

    private static void CheckTransitionTrackers(
        Context context, BoundTransitions shown, BoundTransitions transitions, List<Diagnostic> diagnostics)
    {
        var linked = shown.Entries.SelectMany(entry => entry.Arrows).Where(arrow => arrow.Fulfills.Length > 0).ToList();
        if (linked.Count == 0)
            return;
        if (!transitions.HoldsLent)
        {
            foreach (var arrow in linked)
                CheckTrackers(context, arrow.Fulfills, arrow.Location, diagnostics);
            return;
        }
        foreach (var entry in transitions.Entries)
            foreach (var arrow in entry.Arrows.Where(arrow => !arrow.ClauseCopy))
                CheckTrackers(context, arrow.Fulfills, transitions.SiteOf(entry, arrow), diagnostics);
    }
}
