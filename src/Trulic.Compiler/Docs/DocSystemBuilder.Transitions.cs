using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Docs;

/// <summary>The transition graph and coverage matrix of a <c>transitions</c> block.</summary>
public static partial class DocSystemBuilder
{
    /// <summary>
    /// The graph of <paramref name="transitions"/> over the states of
    /// <paramref name="statusUnion"/>, and its coverage matrix. The
    /// diagnostics it finds go to <paramref name="host"/>, in the order its
    /// page shows them: a state that is not a case of the union, then the
    /// references of the arrows, of the verify blocks and of the forall
    /// claims (<see cref="DiagnosticCodes.FulfillsUnknownTracker"/>).
    /// </summary>
    /// <param name="target">The host's module-qualified name, under which its claims and arrow rows are filed.</param>
    /// <param name="owner">The governed union with its module-qualified name, under which a decorating block's lent chains are filed (#744, Q5); null on a union's own block.</param>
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

        // The states are the union's cases, a type case named by its type
        // (#744 with #1241, D8); none when the union is not known here.
        var states = TransitionFacts.StatesOf(statusUnion);
        var graph = TransitionGraph.Of(transitions, statusUnion);

        // A decorating block shows its union's arrows with its own clauses
        // after the union's (#744, Q5); its diagram starts where the union's
        // creation transitions enter.
        var shown = TransitionDecoration.Displayed(transitions, statusUnion);
        var drawn = TransitionDecoration.Displayed(transitions, statusUnion, creation: true);

        ValidateStates(drawn, transitions, statusUnion, states, diagnostics);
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
                FactMembers(group, factStates, $"{anchorBase}/handles/{group.Union.Name}", target, run.Claims?.UncertifiedArrows)))],
            transitions.InitRecord?.Select(PathValue).ToList(),
            transitions.WholeRecord,
            transitions.WholeRecord ? RecordCommands(transitions, anchorBase) : [],
            transitions.Capabilities.ToList(),
            Edges(drawn, transitions, states, anchorBase),
            [.. shown.Entries
                .Where(entry => entry.OtherwiseRejects is not null)
                .SelectMany(entry => TransitionChains.OpenSources(entry).Select(source => new DocOtherwise(
                    source == TransitionChains.Init ? TransitionGraph.Entry : source,
                    entry.Name,
                    DocRejections.Text(entry.OtherwiseRejects!))))],
            [.. transitions.Never.Select(claim => new DocNeverClaim(
                claim.FromInit ? claim.SourceVariants.Prepend(TransitionGraph.Entry).ToList() : claim.SourceVariants.ToList(),
                claim.TargetVariant,
                claim.Ever,
                claim.Because))],
            verifications,
            foralls,
            TransitionDecoration.Decorates(transitions) ? statusUnion.Name : null,
            states,
            transitions.StartState,
            [.. transitions.Entries
                .Where(entry => entry.Doc is not null)
                .Select(entry => new DocTransitionNote(entry.Name, DocCommentNormalizer.Normalize(entry.Doc!.Text)))],
            Rationale(shown),
            [.. shown.Entries.SelectMany(entry => entry.Arrows
                .Where(arrow => arrow.Fulfills.Count > 0)
                .Select(arrow => new DocTransitionRequirement(entry.Name, GovernanceViews.FormatArrow(arrow), arrow.Fulfills.ToList())))]);

        return (docGraph, transitions.WholeRecord ? null : Coverage(shown, states, target, run, owner, anchorBase));
    }

    private static DocPathValue PathValue(FieldAssignment assignment) =>
        new(string.Join(".", assignment.Path), TrulicExpressionFormatter.Format(assignment.Value));

    /// <summary>
    /// The edges of the state graph: one per arrow and source of
    /// <paramref name="drawn"/> (a decorating block's union's arrows, its
    /// creation transitions included), then one per fact arrow that enters a
    /// state. A creation arrow leaves <c>init</c>; an arrow that keeps the
    /// state (<c>=&gt; unchanged</c>) ends where it starts. A fact arm an
    /// earlier unguarded arrow takes first is no arm of <c>Apply</c>
    /// (TRULIC2049), so it is no edge.
    /// </summary>
    private static List<DocTransitionEdge> Edges(
        TransitionsBlock drawn, TransitionsBlock transitions, IReadOnlyList<string> states, string anchorBase)
    {
        var edges = new List<DocTransitionEdge>();
        foreach (var entry in drawn.Entries)
        {
            foreach (var arrow in entry.Arrows)
            {
                var sources = arrow.FromInit ? arrow.SourceVariants.Prepend(TransitionGraph.Entry) : arrow.SourceVariants;
                foreach (var source in sources)
                {
                    var to = arrow.TargetVariant is { } entered ? EnteredState(arrow, entered) : source;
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
                        Checks(arrow.Checks, $"{anchorBase}/transitions/{entry.Name}/{source}-{to}", aliasName: null),
                        arrow.Fulfills.ToList()));
                }
            }
        }
        foreach (var (group, fact) in transitions.Handles.SelectMany(group => group.Facts.Select(fact => (group, fact))))
        {
            foreach (var arrow in fact.Arrows)
            {
                if (arrow.TargetVariant is not { } entered)
                    continue;
                foreach (var source in TransitionChains.FactArmSources(group, fact.Name, arrow, states))
                {
                    edges.Add(new DocTransitionEdge(
                        source,
                        EnteredState(arrow, entered),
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

    /// <summary>
    /// The state an arrow's target enters (#744 with #1241, D8): the type
    /// case a value enters, which the analysis writes on the arrow, or the
    /// state the target names.
    /// </summary>
    private static string EnteredState(TransitionArrow arrow, AstNode target) =>
        arrow.EnteredCase ?? CommonEmitter.ResolveVariantName(target);

    /// <summary>
    /// A <c>handles</c> group's facts (#744), each with its arrows as
    /// written. An arrow taken from no state is left out: an arm an earlier
    /// unguarded arrow takes first is no arm of <c>Apply</c> (TRULIC2049).
    /// <paramref name="states"/> are the block's states, null on a whole record.
    /// </summary>
    private static List<DocFact> FactMembers(
        HandlesGroup group, IReadOnlyList<string>? states, string anchorBase,
        string target, IReadOnlyCollection<string>? uncertifiedArrows)
    {
        // A check's anchor names its variant and the arrow's place among the
        // variant's arrows in the group, which two facts may share.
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
                // The solver could not state the arrow's chain (#744), as a
                // coverage cell's `uncertified` says of a command's.
                var uncertified = uncertifiedArrows is not null
                    && uncertifiedArrows.Contains(DocVerificationStatus.KeyFor(
                            TransitionChains.FactChainOwner(target, group, fact.Name),
                            DocVerificationStatus.Arrow, arrow.Location.Line, arrow.Location.Column));
                arrows.Add(new DocFactArrow(
                    arrow.FromInit ? [TransitionGraph.Entry] : taken.ToList(),
                    arrow.FromAny,
                    patterns,
                    arrow.TargetVariant is { } entered ? EnteredState(arrow, entered) : null,
                    arrow.TargetVariant is null && arrow.WithUpdates.Count == 0,
                    [.. arrow.WithUpdates.Select(PathValue)],
                    arrow.Guard is { } guard ? TrulicExpressionFormatter.Format(guard) : null,
                    arrow.StatedRationale,
                    Checks(arrow.Checks, $"{anchorBase}/{fact.Name}/{index}", aliasName: null),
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

    /// <summary>A fact's head as written (#744 with #1241, D16): the
    /// pattern, <c>Captured c</c>, <c>Captured(amount)</c> or the case alone.</summary>
    private static string FactHead(TransitionEntry fact) =>
        fact.HeadPattern is { } head ? TrulicExpressionFormatter.Format(head)
        : fact.Binding is { } binding ? $"{fact.Name} {binding}"
        : fact.Name;

    /// <summary>An arrow as written, from the sources in
    /// <paramref name="taken"/> (its written sources when null): each source
    /// as its pattern where it is one, the target or <c>unchanged</c>, the
    /// <c>with</c> updates and the guard.</summary>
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

    /// <summary>
    /// A whole record's commands (#744), which the graph cannot show: each
    /// with its parameters, its arrows and the <c>otherwise</c> its chain
    /// falls through to. An arrow an earlier unguarded arrow takes first
    /// (TRULIC2049) is left out, as the emitted switch leaves it out.
    /// </summary>
    private static List<DocCommand> RecordCommands(TransitionsBlock transitions, string anchorBase) =>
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
                    Checks(arrow.Checks, $"{anchor}/{index}", aliasName: null),
                    arrow.Fulfills.ToList(),
                    ArrowText(arrow, null)));
            }
            return new DocCommand(
                entry.Name,
                Docs(entry.Doc),
                entry.StatedRationale,
                [.. entry.Params.Select(p => new DocParam(p.Name, p.Type.Format(), TagUses(p.Tags)))],
                arrows,
                entry.OtherwiseRejects is { } otherwise ? DocRejections.Text(otherwise) : null);
        })];

    /// <summary>
    /// Why each transition and arrow is there (#744, §3.6.3): a header's
    /// <c>because</c>, then each arrow's; facts after the commands, named by
    /// their union and variant.
    /// </summary>
    private static List<DocTransitionRationale> Rationale(TransitionsBlock shown)
    {
        var lines = new List<DocTransitionRationale>();
        foreach (var entry in shown.Entries)
        {
            if (entry.StatedRationale is { } stated)
                lines.Add(new DocTransitionRationale(entry.Name, null, stated));
            foreach (var arrow in entry.Arrows)
                if (arrow.StatedRationale is { } why)
                    lines.Add(new DocTransitionRationale(entry.Name, GovernanceViews.FormatArrow(arrow), why));
        }
        foreach (var group in shown.Handles)
            foreach (var fact in group.Facts)
                foreach (var arrow in fact.Arrows)
                    if (arrow.StatedRationale is { } why)
                        lines.Add(new DocTransitionRationale($"{group.Union.Name}.{fact.Name}", GovernanceViews.FormatArrow(arrow), why));
        return lines;
    }

    /// <summary>
    /// The coverage matrix (#744): one cell per state and command the command
    /// takes part in, row by row. Null when the block has no command or the
    /// union's states are not known here.
    /// </summary>
    private static DocTransitionCoverage? Coverage(
        TransitionsBlock shown, IReadOnlyList<string> states, string target, DocRunFacts run, (UnionDecl Decl, string Target)? owner, string anchorBase)
    {
        var commands = TransitionCoverage.Commands(shown);
        if (commands.Count == 0 || states.Count == 0)
            return null;
        var cells = TransitionCoverage.Cells(shown, states, target, run.Claims?.UncertifiedArrows, owner, run.Evidence)
            .Select(cell => new DocCoverageCell(
                cell.State,
                cell.Command,
                cell.Allowed,
                [.. cell.Steps.Select(step => new DocCoverageArrow(
                    step.Target, !step.Plain, step.References, step.Unchanged, step.Pattern, step.When,
                    Checks(step.Checks, $"{anchorBase}/transitions/{cell.Command}/{cell.State}-{step.Target}", aliasName: null)))],
                cell.Otherwise,
                cell.Uncertified))
            .ToList();
        return new DocTransitionCoverage(commands, TransitionCoverage.Rows(shown, states), cells);
    }

    /// <summary>
    /// Reports each state the diagram names that is not a case of the
    /// governed union: the start, each arrow's target and sources, each fact
    /// arrow's target and each <c>never</c> claim's. A block the diagram
    /// does not draw (a whole record, or nothing to draw), and a union that
    /// is not known here, report nothing.
    /// </summary>
    private static void ValidateStates(
        TransitionsBlock drawn, TransitionsBlock transitions, UnionDecl statusUnion, IReadOnlyList<string> states,
        List<Diagnostic> diagnostics)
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

        if (drawn.StartState is not null && drawn.InitState is { } init)
            Validate(init, "start", drawn.InitLocation ?? drawn.Location);
        foreach (var arrow in drawn.Entries.SelectMany(entry => entry.Arrows))
        {
            if (arrow.TargetVariant is not { } target)
                continue;
            Validate(EnteredState(arrow, target), "target", arrow.Location);
            foreach (var source in arrow.SourceVariants)
                Validate(source, "source", arrow.Location);
        }
        foreach (var arrow in drawn.Handles.SelectMany(group => group.Facts).SelectMany(fact => fact.Arrows))
            if (arrow.TargetVariant is { } target)
                Validate(EnteredState(arrow, target), "target", arrow.Location);
        foreach (var claim in drawn.Never)
        {
            Validate(claim.TargetVariant, "target", claim.Location);
            foreach (var source in claim.SourceVariants)
                Validate(source, "source", claim.Location);
        }
    }

    /// <summary>
    /// Reports the references of the arrows the page lists (<see cref="DiagnosticCodes.FulfillsUnknownTracker"/>). A
    /// decorating block (#744, Q5) shows each of its union's arrows with the
    /// union's references and its own; the union's page reports the union's,
    /// and the block reports each reference it writes once, at the transition
    /// that writes it.
    /// </summary>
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
