using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// Checks the claims a <c>transitions</c> block makes about its arrow graph
/// (<see cref="TransitionGraph"/>): the <c>never</c> and <c>never ever</c>
/// claims, the entry, and the states no arrow reaches (#744).
/// </summary>
public static class TransitionGraphAnalyzer
{
    /// <summary>
    /// Analyze the transition graph of a shape for structural issues.
    /// </summary>
    public static IReadOnlyList<Diagnostic> Analyze(
        ShapeDecl shape, SymbolTable symbols, Func<AstNode, string?>? entered = null) =>
        AnalyzeHosted(shape.Name, "shape", shape.Fields, shape.Transitions, symbols, entered);

    /// <summary>
    /// Analyze the transition graph of an entity for structural issues.
    /// </summary>
    public static IReadOnlyList<Diagnostic> Analyze(
        EntityDecl entity, SymbolTable symbols, Func<AstNode, string?>? entered = null) =>
        AnalyzeHosted(entity.Name, "entity", entity.Fields, entity.Transitions, symbols, entered);

    /// <summary>
    /// Analyze the transition graph a union declares over its own value.
    /// <paramref name="entered"/> reads the state a target enters where the
    /// target is a value of a type case's type (<see cref="TransitionTargets"/>).
    /// </summary>
    public static IReadOnlyList<Diagnostic> Analyze(UnionDecl union, Func<AstNode, string?>? entered = null) =>
        union.Transitions is { } block
            ? AnalyzeCore(union.Name, "union", block, union, unionHost: true, entered)
            : [];

    private static List<Diagnostic> AnalyzeHosted(
        string declarationName,
        string declarationKind,
        IReadOnlyList<FieldDecl> fields,
        TransitionsBlock? transitions,
        SymbolTable symbols,
        Func<AstNode, string?>? entered)
    {
        if (transitions is null)
            return [];

        var targetField = fields.FirstOrDefault(f => f.Name == transitions.TargetField);
        if (targetField is null)
            return [];

        if (symbols.ResolveType(targetField.Type.Name)?.Declaration is not UnionDecl unionDecl)
            return [];

        return AnalyzeCore(declarationName, declarationKind, transitions, unionDecl, unionHost: false, entered);
    }

    private static List<Diagnostic> AnalyzeCore(
        string declarationName,
        string declarationKind,
        TransitionsBlock transitions,
        UnionDecl stateUnion,
        bool unionHost,
        Func<AstNode, string?>? entered)
    {
        var diagnostics = new List<Diagnostic>();
        var graph = TransitionGraph.Of(transitions, stateUnion, entered);

        // A target the graph cannot place (e.g. an arithmetic or otherwise
        // non-variant expression) would silently drop its edge, voiding the
        // `never` claims and reachability. Report it instead (#494).
        foreach (var arrow in graph.Unplaced)
        {
            diagnostics.Add(new Diagnostic(
                DiagnosticCodes.UnrecognizedTransitionTarget,
                $"Transition target in {declarationKind} '{declarationName}' is not a " +
                    "variant reference: expected a variant name (`Confirmed`), a qualified " +
                    "name (`Status.Confirmed`), a payload-carrying variant call " +
                    "(`Cancelled(reason)`), or `unchanged`",
                DiagnosticSeverity.Error,
                arrow.TargetVariant!.Location));
        }

        CheckCreationArrows(transitions, declarationName, declarationKind, unionHost, diagnostics);
        CheckNeverClaims(transitions, graph, diagnostics);
        // A decorating block's graph is its union's, which reports its own
        // unreachable states (#744, Q5).
        if (!TransitionDecoration.Decorates(transitions))
            CheckUnreachableStates(transitions, graph, declarationName, declarationKind, diagnostics);
        return diagnostics;
    }

    /// <summary>
    /// The entry is declared (<c>init State</c>) or made by creation arrows
    /// (<c>Start: init =&gt; State</c>), never both. Only a union block creates
    /// its state, and a creation transition holds creation arrows only.
    /// </summary>
    private static void CheckCreationArrows(
        TransitionsBlock transitions,
        string declarationName,
        string declarationKind,
        bool unionHost,
        List<Diagnostic> diagnostics)
    {
        foreach (var entry in transitions.Entries)
        {
            var creation = entry.Arrows.Where(a => a.FromInit).ToList();
            if (creation.Count == 0)
                continue;

            if ((transitions.InitState ?? (transitions.InitRecord is null ? null : "{ ... }")) is { } init)
            {
                diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.InitDeclaredAndUsed,
                    $"Transition '{entry.Name}' in {declarationKind} '{declarationName}' enters its target " +
                        $"from `init`, but the block also declares `init {init}`; the entry is declared " +
                        "or made by creation arrows, not both",
                    DiagnosticSeverity.Error,
                    creation[0].Location)
                {
                    Help = $"remove `init {init}`, or make '{entry.Name}' move an existing state",
                });
            }

            if (!unionHost)
            {
                diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.CreationArrowNotAllowed,
                    $"Transition '{entry.Name}' in {declarationKind} '{declarationName}' enters its target " +
                        $"from `init`, but a {declarationKind} block cannot create its state: the other " +
                        $"fields of '{declarationName}' have no value to start from",
                    DiagnosticSeverity.Error,
                    creation[0].Location)
                {
                    Help = "declare the transitions on the state union, or construct the value and move it with an arrow from a state",
                });
            }
            else if (creation.Count != entry.Arrows.Count
                     || creation.Any(a => a.SourceVariants.Count > 0))
            {
                diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.CreationArrowNotAllowed,
                    $"Transition '{entry.Name}' in {declarationKind} '{declarationName}' mixes a creation " +
                        "arrow (`init => ...`) with arrows from states; a creation transition takes no state",
                    DiagnosticSeverity.Error,
                    creation[0].Location)
                {
                    Help = $"split '{entry.Name}' into a creation transition and a transition from states",
                });
            }
            else if (creation.FindIndex(arrow => arrow.Guard is null) is var closing
                     && closing >= 0 && closing < creation.Count - 1)
            {
                // The entry takes no state to choose between arrows by, so
                // several creation arrows read as one chain only when guarded
                // (#744). An unguarded arrow closes the chain, so an arrow
                // below it is never taken, whatever guard that arrow carries.
                diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.CreationArrowNotAllowed,
                    !TransitionChains.IsGuarded(entry)
                        ? $"Transition '{entry.Name}' in {declarationKind} '{declarationName}' has {creation.Count} " +
                            "creation arrows and no `when` guard, so only the first is ever taken"
                        : $"Transition '{entry.Name}' in {declarationKind} '{declarationName}' closes its chain of " +
                            $"{creation.Count} creation arrows at arrow {closing + 1}, which has no `when` guard, " +
                            "so the arrows after it are never taken",
                    DiagnosticSeverity.Error,
                    creation[closing + 1].Location)
                {
                    Help = "keep one arrow from `init`, guard the earlier ones with `when`, or declare a creation transition for each start state",
                });
            }
            else if (creation.FirstOrDefault(a => a.IsUnchanged) is { } keeps)
            {
                diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.CreationArrowNotAllowed,
                    $"Transition '{entry.Name}' in {declarationKind} '{declarationName}' writes " +
                        "`init => unchanged`, but there is no state to keep before the value exists",
                    DiagnosticSeverity.Error,
                    keeps.Location)
                {
                    Help = $"name the state '{entry.Name}' creates: `{entry.Name}: init => State`",
                });
            }
        }
    }

    /// <summary>
    /// <c>never A =&gt; B</c> is false when an arrow goes from A to B
    /// (TRULIC2020), and draws a hint when a longer route exists.
    /// <c>never ever A =&gt; B</c> is false when any route exists (TRULIC2026),
    /// and the message prints the route.
    /// </summary>
    private static void CheckNeverClaims(
        TransitionsBlock transitions,
        TransitionGraph graph,
        List<Diagnostic> diagnostics)
    {
        foreach (var claim in transitions.Never)
        {
            var sources = claim.FromInit
                ? claim.SourceVariants.Prepend(TransitionGraph.Entry)
                : claim.SourceVariants;
            foreach (var source in sources)
            {
                var because = claim.Because is not null ? $" ({claim.Because})" : "";
                var route = graph.Route(source, claim.TargetVariant);
                if (claim.Ever)
                {
                    if (route is null)
                        continue;
                    diagnostics.Add(new Diagnostic(
                        DiagnosticCodes.NeverEverRouteExists,
                        $"'never ever {source} => {claim.TargetVariant}' is false: the route " +
                            $"{FormatRoute(route)} reaches '{claim.TargetVariant}'{because}",
                        DiagnosticSeverity.Error,
                        claim.Location));
                    continue;
                }

                if (graph.HasEdge(source, claim.TargetVariant))
                {
                    diagnostics.Add(new Diagnostic(
                        DiagnosticCodes.NeverArrowExists,
                        $"'never {source} => {claim.TargetVariant}' is false: an arrow goes from " +
                            $"'{source}' to '{claim.TargetVariant}'{because}",
                        DiagnosticSeverity.Error,
                        claim.Location));
                }
                else if (route is not null)
                {
                    diagnostics.Add(new Diagnostic(
                        DiagnosticCodes.NeverHoldsButRouteExists,
                        $"'{source}' still reaches '{claim.TargetVariant}' through {FormatRoute(route)}; " +
                            "write `never ever` to rule out the route",
                        DiagnosticSeverity.Info,
                        claim.Location));
                }
            }
        }
    }

    private static string FormatRoute(IReadOnlyList<string> route) => string.Join(" => ", route);

    /// <summary>
    /// With an entry, a state no route from it reaches is unreachable. Without
    /// one, a state that is neither a source nor a target of an arrow is.
    /// </summary>
    private static void CheckUnreachableStates(
        TransitionsBlock transitions,
        TransitionGraph graph,
        string declarationName,
        string declarationKind,
        List<Diagnostic> diagnostics)
    {
        IEnumerable<string> unreachable;
        if (graph.HasEntry)
        {
            var reached = graph.ReachableFromEntry();
            unreachable = graph.States.Where(s => !reached.Contains(s));
        }
        else
        {
            var named = new HashSet<string>(StringComparer.Ordinal);
            foreach (var state in graph.States)
            {
                if (graph.Successors(state).Count > 0)
                    named.Add(state);
                foreach (var target in graph.Successors(state))
                    named.Add(target);
            }
            foreach (var arrow in transitions.Entries.Concat(transitions.Handles.SelectMany(g => g.Facts)).SelectMany(e => e.Arrows))
                foreach (var source in arrow.SourceVariants)
                    named.Add(source);
            unreachable = graph.States.Where(s => !named.Contains(s));
        }

        foreach (var state in unreachable)
        {
            diagnostics.Add(new Diagnostic(
                DiagnosticCodes.UnreachableState,
                graph.HasEntry
                    ? $"State '{state}' in {declarationKind} '{declarationName}' is unreachable: no route from `init` enters it"
                    : $"State '{state}' in {declarationKind} '{declarationName}' is unreachable: never entered by any transition",
                DiagnosticSeverity.Warning,
                transitions.Location));
        }
    }
}
