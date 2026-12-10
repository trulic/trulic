using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Naming;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Docs;

public static partial class DocSystemBuilder
{
    private static (DocTransitionGraph Graph, DocTransitionCoverage? Coverage) Transitions(
        ModuleScope scope,
        AstNode host,
        TransitionsBlock transitions,
        UnionDecl statusUnion,
        string anchorBase,
        string target,
        (UnionDecl Decl, string Target)? owner)
    {
        var diagnostics = scope.DiagnosticsOf(host);
        var run = scope.Context.Run;

        var entered = TransitionTargets.EnteredCasesOf(scope.Analysis);
        var states = TransitionFacts.StatesOf(statusUnion);
        var graph = TransitionGraph.Of(transitions, statusUnion, entered);

        var shown = TransitionDecoration.Displayed(transitions, statusUnion);
        var drawn = TransitionDecoration.Displayed(transitions, statusUnion, creation: true);

        ValidateStates(drawn, transitions, statusUnion, states, entered, diagnostics);
        CheckTransitionTrackers(scope.Context, shown, transitions, diagnostics);

        // On a union's own block a row's subject is a state of that union.
        var stateUnion = transitions.TargetField is null ? statusUnion.Name : null;
        var verifications = transitions.VerifyBlocks.Select(block =>
        {
            CheckTrackers(scope.Context, block.Fulfills, block.Location, diagnostics);
            return Verification(scope, block, new RowHost(target, HostName(host), VerifyEntryNaming.EntryName, TransitionRows: true),
                redaction: null, assertion => NotAllowed(assertion, stateUnion));
        }).ToList();
        var foralls = transitions.ForallBlocks.Select(block =>
        {
            CheckTrackers(scope.Context, block.Fulfills, block.Location, diagnostics);
            return Forall(scope, block, target, redaction: null, transitionRows: true);
        }).ToList();

        IReadOnlyList<string>? factStates = transitions.WholeRecord ? null : states;
        var docGraph = new DocTransitionGraph(
            states.Count > 0 ? graph.StartStates.ToList() : [],
            states.Count > 0 ? graph.FinalStates.ToList() : null,
            [.. transitions.Handles.Select(group => new DocHandlesGroup(
                group.Union.Format(),
                scope.Context.Inferred.FactErrorOf(scope.Name, group),
                TransitionFacts.VariantsNamed(group).ToList(),
                FactMembers(scope.Context, group, factStates, $"{anchorBase}/handles/{group.Union.Name}", target, run.Claims?.UncertifiedArrows, entered)))],
            transitions.InitRecord?.Select(PathValue).ToList(),
            transitions.WholeRecord,
            transitions.WholeRecord ? RecordCommands(scope.Context, transitions, anchorBase) : [],
            transitions.Capabilities.ToList(),
            Edges(scope.Context, drawn, transitions, states, anchorBase, entered),
            [.. shown.Entries
                .Where(entry => entry.OtherwiseRejects is not null)
                .SelectMany(entry => TransitionChains.OpenSources(entry).Select(source => new DocOtherwise(
                    source == TransitionChains.Init ? TransitionGraph.Entry : source,
                    entry.Name,
                    DocRejections.Text(entry.OtherwiseRejects!, scope.Context.RejectionErrors))))],
            [.. transitions.Never.Select(claim => new DocNeverClaim(
                claim.FromInit ? claim.SourceVariants.Prepend(TransitionGraph.Entry).ToList() : claim.SourceVariants.ToList(),
                claim.TargetVariant,
                claim.Ever,
                claim.Because))],
            verifications,
            foralls,
            TransitionDecoration.Decorates(transitions) ? statusUnion.Name : null,
            states,
            entered.StartStateOf(transitions),
            [.. transitions.Entries
                .Where(entry => entry.Doc is not null)
                .Select(entry => new DocTransitionNote(entry.Name, DocCommentNormalizer.Normalize(entry.Doc!.Text)))],
            Rationale(shown, entered),
            [.. shown.Entries.SelectMany(entry => entry.Arrows
                .Where(arrow => arrow.Fulfills.Count > 0)
                .Select(arrow => new DocTransitionRequirement(entry.Name, GovernanceViews.FormatArrow(arrow, entered), arrow.Fulfills.ToList())))]);

        return (docGraph, transitions.WholeRecord ? null : Coverage(scope.Context, shown, states, target, run, owner, anchorBase, entered));
    }

    private static DocPathValue PathValue(FieldAssignment assignment) =>
        new(string.Join(".", assignment.Path), TrulicExpressionFormatter.Format(assignment.Value));

    private static List<DocTransitionEdge> Edges(
        Context context, TransitionsBlock drawn, TransitionsBlock transitions, IReadOnlyList<string> states, string anchorBase,
        TransitionTargets.EnteredCases entered)
    {
        var edges = new List<DocTransitionEdge>();
        foreach (var entry in drawn.Entries)
        {
            foreach (var arrow in entry.Arrows)
            {
                var sources = arrow.FromInit ? arrow.SourceVariants.Prepend(TransitionGraph.Entry) : arrow.SourceVariants;
                foreach (var source in sources)
                {
                    var to = arrow.TargetVariant is { } target ? EnteredState(arrow, target, entered) : source;
                    edges.Add(new DocTransitionEdge(
                        source,
                        to,
                        arrow.IsUnchanged,
                        entry.Name,
                        TransitionCoverage.SourcePattern(arrow, source),
                        arrow.Guard is { } guard ? TrulicExpressionFormatter.Format(guard) : null,
                        Docs(entry.Doc),
                        arrow.StatedRationale,
                        entry.StatedRationale,
                        Checks(context, arrow.Checks, $"{anchorBase}/{CheckAnchor.TransitionScope(drawn, entry, arrow, source, to, entered)}", aliasName: null),
                        arrow.Fulfills.ToList()));
                }
            }
        }
        foreach (var (group, fact) in transitions.Handles.SelectMany(group => group.Facts.Select(fact => (group, fact))))
        {
            foreach (var arrow in fact.Arrows)
            {
                if (arrow.TargetVariant is not { } target)
                    continue;
                foreach (var source in TransitionChains.FactArmSources(group, fact.Name, arrow, states))
                {
                    edges.Add(new DocTransitionEdge(
                        source,
                        EnteredState(arrow, target, entered),
                        false,
                        fact.Name,
                        TransitionCoverage.SourcePattern(arrow, source),
                        arrow.Guard is { } guard ? TrulicExpressionFormatter.Format(guard) : null,
                        null,
                        arrow.StatedRationale,
                        null,
                        [],
                        []));
                }
            }
        }
        return edges;
    }

    private static string EnteredState(TransitionArrow arrow, AstNode target, TransitionTargets.EnteredCases entered) =>
        entered.Of(arrow) ?? TransitionGraph.ResolveVariantName(target);

    private static List<DocFact> FactMembers(
        Context context, HandlesGroup group, IReadOnlyList<string>? states, string anchorBase,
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
                var taken = TransitionChains.FactArmSources(group, fact.Name, arrow, states);
                if (taken.Count == 0 && !arrow.FromInit)
                    continue;
                var patterns = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var state in taken)
                    if (TransitionPatterns.SourceFor(arrow, state) is { } pattern)
                        patterns[state] = TrulicExpressionFormatter.Format(pattern);
                var uncertified = uncertifiedArrows is not null
                    && uncertifiedArrows.Contains(DocVerificationStatus.KeyFor(
                            TransitionChains.FactChainOwner(target, group, fact.Name),
                            DocVerificationStatus.Arrow, arrow.Location.Line, arrow.Location.Column));
                arrows.Add(new DocFactArrow(
                    arrow.FromInit ? [TransitionGraph.Entry] : taken.ToList(),
                    arrow.FromAny,
                    patterns,
                    arrow.TargetVariant is { } written ? EnteredState(arrow, written, entered) : null,
                    arrow.TargetVariant is null && arrow.WithUpdates.Count == 0,
                    [.. arrow.WithUpdates.Select(PathValue)],
                    arrow.Guard is { } guard ? TrulicExpressionFormatter.Format(guard) : null,
                    arrow.StatedRationale,
                    Checks(context, arrow.Checks, $"{anchorBase}/{fact.Name}/{index}", aliasName: null),
                    uncertified,
                    ArrowText(arrow, arrow.FromAny ? null : taken)));
            }
            facts.Add(new DocFact(
                fact.Name,
                fact.Binding,
                fact.Binding is null && TransitionPatterns.Binds(fact.HeadPattern) ? TrulicExpressionFormatter.Format(fact.HeadPattern!) : null,
                arrows,
                FactHead(fact)));
        }
        return facts;
    }

    private static string FactHead(TransitionEntry fact) =>
        fact.HeadPattern is { } head ? TrulicExpressionFormatter.Format(head)
        : fact.Binding is { } binding ? $"{fact.Name} {binding}"
        : fact.Name;

    private static string ArrowText(TransitionArrow arrow, IReadOnlyList<string>? taken)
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

    private static List<DocCommand> RecordCommands(Context context, TransitionsBlock transitions, string anchorBase) =>
        [.. transitions.Entries.Select(entry =>
        {
            var anchor = $"{anchorBase}/commands/{TransitionChains.OverloadName(transitions, entry)}";
            var arrows = new List<DocCommandArrow>();
            for (var index = 0; index < entry.Arrows.Count; index++)
            {
                var arrow = entry.Arrows[index];
                if (TransitionChains.Shadowed(entry, arrow))
                    continue;
                arrows.Add(new DocCommandArrow(
                    [.. TransitionChains.SourcesOf(arrow).Select(source => source == TransitionChains.Init ? TransitionGraph.Entry : source)],
                    arrow.FromAny,
                    arrow.WithUpdates.Count == 0,
                    [.. arrow.WithUpdates.Select(PathValue)],
                    arrow.Guard is { } guard ? TrulicExpressionFormatter.Format(guard) : null,
                    arrow.StatedRationale,
                    Checks(context, arrow.Checks, $"{anchor}/{index}", aliasName: null),
                    arrow.Fulfills.ToList(),
                    ArrowText(arrow, null)));
            }
            return new DocCommand(
                entry.Name,
                Docs(entry.Doc),
                entry.StatedRationale,
                [.. entry.Params.Select(p => new DocParam(p.Name, p.Type.Format(), TagUses(context, p.Tags)))],
                arrows,
                entry.OtherwiseRejects is { } otherwise ? DocRejections.Text(otherwise, context.RejectionErrors) : null);
        })];

    private static List<DocTransitionRationale> Rationale(TransitionsBlock shown, TransitionTargets.EnteredCases entered)
    {
        var lines = new List<DocTransitionRationale>();
        foreach (var entry in shown.Entries)
        {
            if (entry.StatedRationale is { } stated)
                lines.Add(new DocTransitionRationale(entry.Name, null, stated));
            foreach (var arrow in entry.Arrows)
                if (arrow.StatedRationale is { } why)
                    lines.Add(new DocTransitionRationale(entry.Name, GovernanceViews.FormatArrow(arrow, entered), why));
        }
        foreach (var group in shown.Handles)
            foreach (var fact in group.Facts)
                foreach (var arrow in fact.Arrows)
                    if (arrow.StatedRationale is { } why)
                        lines.Add(new DocTransitionRationale($"{group.Union.Name}.{fact.Name}", GovernanceViews.FormatArrow(arrow, entered), why));
        return lines;
    }

    private static DocTransitionCoverage? Coverage(
        Context context, TransitionsBlock shown, IReadOnlyList<string> states, string target, DocRunFacts run, (UnionDecl Decl, string Target)? owner, string anchorBase,
        TransitionTargets.EnteredCases entered)
    {
        var commands = TransitionCoverage.Commands(shown);
        if (commands.Count == 0 || states.Count == 0)
            return null;
        var cells = TransitionCoverage.Cells(shown, states, target, entered, run.Claims?.UncertifiedArrows, owner, run.Evidence, context.RejectionErrors)
            .Select(cell => new DocCoverageCell(
                cell.State,
                cell.Command,
                cell.Allowed,
                [.. cell.Steps.Select(step => new DocCoverageArrow(
                    step.Target, !step.Plain, step.References, step.Unchanged, step.Pattern, step.When,
                    Checks(context, step.Checks, $"{anchorBase}/{step.CheckScope}", aliasName: null)))],
                cell.Otherwise,
                cell.Uncertified))
            .ToList();
        return new DocTransitionCoverage(commands, TransitionCoverage.Rows(shown, states), cells);
    }

    private static void ValidateStates(
        TransitionsBlock drawn, TransitionsBlock transitions, UnionDecl statusUnion, IReadOnlyList<string> states,
        TransitionTargets.EnteredCases entered, List<Diagnostic> diagnostics)
    {
        if (drawn.WholeRecord
            || (drawn.Entries.Count == 0 && drawn.Never.Count == 0 && drawn.Handles.Count == 0)
            || states.Count == 0)
            return;
        var valid = new HashSet<string>(states, StringComparer.Ordinal);
        void Validate(string name, string role, SourceLocation location)
        {
            if (!valid.Contains(name))
                diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.UnknownTransitionState,
                    $"Transition {role} '{name}' is not a variant of union '{statusUnion.Name}'.",
                    DiagnosticSeverity.Warning,
                    location));
        }

        if (drawn.InitState is { } init)
            Validate(init, "start", drawn.InitLocation ?? drawn.Location);
        foreach (var arrow in drawn.Entries.SelectMany(entry => entry.Arrows))
        {
            if (arrow.TargetVariant is not { } target)
                continue;
            Validate(EnteredState(arrow, target, entered), "target", arrow.Location);
            foreach (var source in arrow.SourceVariants)
                Validate(source, "source", arrow.Location);
        }
        foreach (var arrow in drawn.Handles.SelectMany(group => group.Facts).SelectMany(fact => fact.Arrows))
            if (arrow.TargetVariant is { } target)
                Validate(EnteredState(arrow, target, entered), "target", arrow.Location);
        foreach (var claim in drawn.Never)
        {
            Validate(claim.TargetVariant, "target", claim.Location);
            foreach (var source in claim.SourceVariants)
                Validate(source, "source", claim.Location);
        }
    }

    private static void CheckTransitionTrackers(
        Context context, TransitionsBlock shown, TransitionsBlock transitions, List<Diagnostic> diagnostics)
    {
        var linked = shown.Entries.SelectMany(entry => entry.Arrows).Where(arrow => arrow.Fulfills.Count > 0).ToList();
        if (linked.Count == 0)
            return;
        if (!TransitionDecoration.Decorates(transitions))
        {
            foreach (var arrow in linked)
                CheckTrackers(context, arrow.Fulfills, arrow.Location, diagnostics);
            return;
        }
        foreach (var entry in transitions.Entries)
            foreach (var arrow in entry.Arrows.Where(arrow => !arrow.ClauseCopy))
                CheckTrackers(context, arrow.Fulfills, TransitionDecoration.SiteOf(transitions, entry, arrow), diagnostics);
    }
}
