using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// Analyzes transition graphs for unreachable states, dead ends, and forbidden paths.
/// v0.4: graph proving, forbidden transition enforcement.
/// </summary>
public static class TransitionGraphAnalyzer
{
    /// <summary>
    /// Analyze the transition graph of a shape for structural issues.
    /// </summary>
    public static IReadOnlyList<Diagnostic> Analyze(
        ShapeDecl shape, SymbolTable symbols) =>
        AnalyzeCore(shape.Name, "shape", shape.Fields, shape.Transitions, symbols);

    /// <summary>
    /// Analyze the transition graph of an entity for structural issues.
    /// </summary>
    public static IReadOnlyList<Diagnostic> Analyze(
        EntityDecl entity, SymbolTable symbols) =>
        AnalyzeCore(entity.Name, "entity", entity.Fields, entity.Transitions, symbols);

    private static List<Diagnostic> AnalyzeCore(
        string declarationName,
        string declarationKind,
        IReadOnlyList<FieldDecl> fields,
        TransitionsBlock? transitions,
        SymbolTable symbols)
    {
        var diagnostics = new List<Diagnostic>();

        if (transitions is null)
            return diagnostics;

        // Find the field type for the transition target
        var targetField = fields
            .FirstOrDefault(f => f.Name == transitions.TargetField);
        if (targetField is null)
            return diagnostics;

        // Resolve the union type
        var entry = symbols.ResolveType(targetField.Type.Name);
        if (entry?.Declaration is not UnionDecl unionDecl)
            return diagnostics;

        var allVariants = new HashSet<string>(unionDecl.Variants.Select(v => v.Name));

        // Build adjacency list: source -> set of targets
        var graph = new Dictionary<string, HashSet<string>>();
        foreach (var variant in allVariants)
            graph[variant] = [];

        // Collect source → target edges from transition arrows. The set of
        // targeted variants is computed once here and threaded through the
        // individual checks — recomputing it (as dead-end analysis once did)
        // reintroduces the same target-resolution blind spot in a second place.
        var targetedVariants = new HashSet<string>();
        foreach (var transitionEntry in transitions.Entries)
        {
            foreach (var arrow in transitionEntry.Arrows)
            {
                var targetName = ResolveTargetVariantName(arrow.TargetVariant);
                if (targetName is null)
                {
                    // A target the graph cannot place (e.g. an arithmetic or
                    // otherwise non-variant expression) would silently drop its
                    // edge, voiding forbidden-path / reachability analysis. Report
                    // it instead of dropping it (#494).
                    diagnostics.Add(new Diagnostic(
                        DiagnosticCodes.UnrecognizedTransitionTarget,
                        $"Transition target in {declarationKind} '{declarationName}' is not a " +
                            "variant reference: expected a variant name (`Confirmed`), a qualified " +
                            "name (`Status.Confirmed`), or a payload-carrying variant call " +
                            "(`Cancelled(reason)`)",
                        DiagnosticSeverity.Error,
                        arrow.TargetVariant.Location));
                    continue;
                }

                targetedVariants.Add(targetName);
                foreach (var source in arrow.SourceVariants)
                {
                    if (graph.TryGetValue(source, out var targets))
                        targets.Add(targetName);
                }
            }
        }

        // Check forbidden transitions (direct violations)
        CheckForbiddenPaths(transitions, graph, diagnostics);

        // Check unreachable states: variants never targeted by any arrow
        CheckUnreachableStates(allVariants, targetedVariants, transitions, declarationName, declarationKind, diagnostics);

        // Check dead-end states: non-terminal states with no outgoing transitions
        CheckDeadEndStates(allVariants, targetedVariants, graph, transitions, declarationName, declarationKind, diagnostics);

        // Check transitive forbidden paths
        CheckTransitiveForbiddenPaths(transitions, graph, diagnostics);

        return diagnostics;
    }

    /// <summary>
    /// Resolves a transition arrow's target expression to the variant name it
    /// enters, or <c>null</c> when the target is not a variant reference. A bare
    /// name (<c>Confirmed</c>), a qualified name (<c>Status.Confirmed</c>), and a
    /// payload-carrying variant call (<c>Cancelled(reason)</c> — parsed as a
    /// <see cref="CallExpr"/>) all name a variant and must feed the graph;
    /// resolving only the first two silently drops payload-carrying edges (#494).
    /// </summary>
    private static string? ResolveTargetVariantName(AstNode target) => target switch
    {
        IdentifierExpr id => id.Name,
        QualifiedIdentifierExpr qid => qid.Parts[^1],
        CallExpr { Target: IdentifierExpr id } => id.Name,
        CallExpr { Target: QualifiedIdentifierExpr qid } => qid.Parts[^1],
        _ => null
    };

    private static void CheckForbiddenPaths(
        TransitionsBlock transitions,
        Dictionary<string, HashSet<string>> graph,
        List<Diagnostic> diagnostics)
    {
        // Check if any allowed transition directly matches a forbidden path
        foreach (var forbidden in transitions.Forbidden)
        {
            foreach (var source in forbidden.SourceVariants)
            {
                if (graph.TryGetValue(source, out var targets) &&
                    targets.Contains(forbidden.TargetVariant))
                {
                    diagnostics.Add(new Diagnostic(
                        DiagnosticCodes.ForbiddenTransition,
                        $"Forbidden transition '{source}' => '{forbidden.TargetVariant}' " +
                            "is directly allowed by an existing transition" +
                            (forbidden.Because is not null ? $" ({forbidden.Because})" : ""),
                        DiagnosticSeverity.Error,
                        forbidden.Location));
                }
            }
        }
    }

    private static void CheckUnreachableStates(
        HashSet<string> allVariants,
        HashSet<string> targetedVariants,
        TransitionsBlock transitions,
        string declarationName,
        string declarationKind,
        List<Diagnostic> diagnostics)
    {
        // Variants that are source-only (never a target) could be initial states
        var sourceVariants = new HashSet<string>();
        foreach (var entry in transitions.Entries)
            foreach (var arrow in entry.Arrows)
                foreach (var src in arrow.SourceVariants)
                    sourceVariants.Add(src);

        foreach (var variant in allVariants)
        {
            // A variant is unreachable if it's never a target AND never a source
            // (sources without targets are initial states, not unreachable)
            if (!targetedVariants.Contains(variant) && !sourceVariants.Contains(variant))
            {
                diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.UnreachableState,
                    $"State '{variant}' in {declarationKind} '{declarationName}' is unreachable: never entered by any transition",
                    DiagnosticSeverity.Warning,
                    transitions.Location));
            }
        }
    }

    private static void CheckDeadEndStates(
        HashSet<string> allVariants,
        HashSet<string> enteredStates,
        Dictionary<string, HashSet<string>> graph,
        TransitionsBlock transitions,
        string declarationName,
        string declarationKind,
        List<Diagnostic> diagnostics)
    {
        // A state is a dead end if it has incoming transitions but no outgoing ones
        // and other states do have outgoing transitions (so it's not just a terminal)
        var statesWithOutgoing = new HashSet<string>(graph.Where(kv => kv.Value.Count > 0).Select(kv => kv.Key));

        // If no state has outgoing transitions, there's nothing to check
        if (statesWithOutgoing.Count == 0) return;

        // `enteredStates` (the set of variants any arrow targets) is computed once
        // by the caller — see AnalyzeCore. Resolving targets here independently is
        // what let payload-carrying variants slip the dead-end analysis (#494).

        // A state named as a source in a `forbidden` clause is an intended
        // terminal: the author has explicitly reasoned about its outgoing
        // transitions and constrained them. Flagging such a state as a suspect
        // dead-end second-guesses that decision, and it is what made removing the
        // payload-target blind spot (#494) surface two legitimate terminals
        // (Shipped, Cancelled) as dead ends. Exclude them from the heuristic.
        var intendedTerminals = new HashSet<string>();
        foreach (var forbidden in transitions.Forbidden)
            foreach (var source in forbidden.SourceVariants)
                intendedTerminals.Add(source);

        static bool IsDeadEnd(string state, Dictionary<string, HashSet<string>> g) =>
            !g.TryGetValue(state, out var outgoing) || outgoing.Count == 0;

        // Heuristic: a single dead-end state is treated as a natural terminal
        // (e.g., Completed, Cancelled). Only warn when multiple dead-ends exist,
        // indicating at least one is likely unintentional. A future `terminal`
        // annotation on union variants would replace this heuristic.
        var deadEndCount = enteredStates.Count(e =>
            !intendedTerminals.Contains(e) && IsDeadEnd(e, graph));

        foreach (var variant in allVariants)
        {
            if (deadEndCount > 1 &&
                enteredStates.Contains(variant) &&
                !intendedTerminals.Contains(variant) &&
                IsDeadEnd(variant, graph))
            {
                diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.DeadEndState,
                    $"State '{variant}' in {declarationKind} '{declarationName}' is a dead end: entered but has no outgoing transitions",
                    DiagnosticSeverity.Warning,
                    transitions.Location));
            }
        }
    }

    private static void CheckTransitiveForbiddenPaths(
        TransitionsBlock transitions,
        Dictionary<string, HashSet<string>> graph,
        List<Diagnostic> diagnostics)
    {
        foreach (var forbidden in transitions.Forbidden)
        {
            foreach (var source in forbidden.SourceVariants)
            {
                // Skip if a direct edge exists — already reported as TRULIC2020
                if (graph.TryGetValue(source, out var directTargets) &&
                    directTargets.Contains(forbidden.TargetVariant))
                    continue;

                // Check if there's a transitive path from source to target
                if (HasPath(graph, source, forbidden.TargetVariant))
                {
                    diagnostics.Add(new Diagnostic(
                        DiagnosticCodes.TransitiveForbiddenPath,
                        $"Transitive path exists from '{source}' to '{forbidden.TargetVariant}' " +
                            "through allowed transitions, violating forbidden constraint",
                        DiagnosticSeverity.Warning,
                        forbidden.Location));
                }
            }
        }
    }

    private static bool HasPath(
        Dictionary<string, HashSet<string>> graph,
        string from, string to)
    {
        // BFS to find if there's a path from 'from' to 'to'
        var visited = new HashSet<string>();
        var queue = new Queue<string>();
        queue.Enqueue(from);
        visited.Add(from);

        while (queue.Count > 0)
        {
            var current = queue.Dequeue();
            if (!graph.TryGetValue(current, out var neighbors))
                continue;

            foreach (var next in neighbors)
            {
                if (next == to)
                    return true;
                if (visited.Add(next))
                    queue.Enqueue(next);
            }
        }

        return false;
    }
}
