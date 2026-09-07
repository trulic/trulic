using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// Detects recursive call graphs across user functions. Trulic guarantees
/// termination by construction: no <c>pure</c> or <c>contextual</c> function
/// may call itself directly or transitively. Iteration is reserved for
/// built-in bounded operations (collection ops, projections, transitions).
/// <para>
/// <c>extern</c> declarations have no body and are inherently non-recursive
/// from the analyzer's perspective — the host is free to recurse internally,
/// but the spec does not see through the boundary.
/// </para>
/// <para>
/// Termination is a property of what EXECUTES, so the rule reads the edges a
/// call can follow at run time: bodies, check clauses, and the construction
/// edges a constrained type's checks close. A <c>verify</c> row is a fixture —
/// it evaluates its call once against the bodies, so any non-termination it
/// could reach is already a cycle among those edges, and a row naming its own
/// function closes nothing (#979). <see cref="CallGraph"/> therefore does not
/// carry verify-row edges.
/// </para>
/// Recursive *type* definitions remain allowed; the ban applies only to
/// call graphs.
/// </summary>
public static class RecursionAnalyzer
{
    /// <summary>
    /// Analyze the call graph across <paramref name="modules"/> and yield a
    /// <c>TRULIC2038</c> diagnostic for every function that participates in a
    /// cycle. All functions in each cycle are reported; the diagnostic
    /// message enumerates the actual cycle path so the user can break it at
    /// any point.
    /// </summary>
    public static IEnumerable<ModuleDiagnostic> Analyze(IReadOnlyList<ModuleDecl> modules)
    {
        // The shared call graph keeps externs as sink nodes; a sink can never
        // be in a cycle, so cycle detection is unchanged by their presence.
        var cg = CallGraph.Build(modules);
        return FindCycles(cg.Edges, cg.Locations, cg.DisplayNames, cg.Modules);
    }

    // -------------------------------------------------------------------------
    // Cycle detection (Tarjan's SCC algorithm, iterative)
    // -------------------------------------------------------------------------

    /// <summary>
    /// Find every cycle in the call graph and emit one diagnostic per
    /// function in each cycle. Uses Tarjan's strongly-connected-component
    /// algorithm. A non-trivial SCC (more than one node) is a cycle; a
    /// single-node SCC is a cycle only if the node has a self-loop edge.
    /// The diagnostic message reconstructs an actual cycle path (via DFS
    /// inside the SCC) so the user sees the true call chain, not an
    /// alphabetised name list.
    /// </summary>
    private static IEnumerable<ModuleDiagnostic> FindCycles(
        IReadOnlyDictionary<string, HashSet<string>> graph,
        IReadOnlyDictionary<string, SourceLocation> locations,
        IReadOnlyDictionary<string, string> displayNames,
        IReadOnlyDictionary<string, string> modules)
    {
        var index = new Dictionary<string, int>(StringComparer.Ordinal);
        var lowLink = new Dictionary<string, int>(StringComparer.Ordinal);
        var onStack = new HashSet<string>(StringComparer.Ordinal);
        var stack = new Stack<string>();
        var sccs = new List<List<string>>();
        var counter = 0;

        // Iterative Tarjan to avoid stack overflow on deep graphs.
        foreach (var root in graph.Keys)
        {
            if (index.ContainsKey(root)) continue;

            var work = new Stack<(string Node, IEnumerator<string> Iter, bool Started)>();
            work.Push((root, graph[root].GetEnumerator(), false));

            while (work.Count > 0)
            {
                var (v, iter, started) = work.Pop();

                if (!started)
                {
                    index[v] = counter;
                    lowLink[v] = counter;
                    counter++;
                    stack.Push(v);
                    onStack.Add(v);
                }

                var advanced = false;
                while (iter.MoveNext())
                {
                    var w = iter.Current;
                    if (!graph.TryGetValue(w, out var wEdges)) continue;

                    if (!index.TryGetValue(w, out var wIndex))
                    {
                        // Resume v after w's DFS finishes.
                        work.Push((v, iter, true));
                        work.Push((w, wEdges.GetEnumerator(), false));
                        advanced = true;
                        break;
                    }
                    else if (onStack.Contains(w))
                    {
                        lowLink[v] = Math.Min(lowLink[v], wIndex);
                    }
                }

                if (advanced) continue;

                // All successors visited — finalise v.
                if (lowLink[v] == index[v])
                {
                    var component = new List<string>();
                    string w;
                    do
                    {
                        w = stack.Pop();
                        onStack.Remove(w);
                        component.Add(w);
                    } while (!string.Equals(w, v, StringComparison.Ordinal));
                    sccs.Add(component);
                }

                // Propagate low-link to the caller frame, if any.
                if (work.Count > 0)
                {
                    var parent = work.Pop();
                    lowLink[parent.Node] = Math.Min(lowLink[parent.Node], lowLink[v]);
                    work.Push(parent);
                }
            }
        }

        foreach (var component in sccs)
        {
            // A cycle is either a non-trivial SCC, or a single-node SCC
            // that has a self-loop edge in the graph.
            bool isCycle;
            if (component.Count > 1)
                isCycle = true;
            else if (graph.TryGetValue(component[0], out var edges))
                isCycle = edges.Contains(component[0]);
            else
                isCycle = false;
            if (!isCycle) continue;

            var cyclePath = ReconstructCyclePath(component, graph);
            var pathDisplay = string.Join(" → ", cyclePath.Select(n => displayNames[n])) + " → " + displayNames[cyclePath[0]];

            // Report each function in the SCC, ordered by source location
            // so the diagnostic stream is deterministic regardless of how
            // Tarjan happened to pop the stack.
            foreach (var name in component.OrderBy(n => (locations[n].Line, locations[n].Column, n), Comparer<(int, int, string)>.Default))
            {
                yield return new ModuleDiagnostic(
                    modules.TryGetValue(name, out var module) ? module : null,
                    new Diagnostic(
                        DiagnosticCodes.RecursiveCallGraph,
                        $"Recursion detected in `{displayNames[name]}` (cycle: {pathDisplay}); " +
                        "Trulic functions must terminate by construction. Use a bounded " +
                        "collection operation (`.map`, `.filter`, `.fold`) or push traversal " +
                        "to the host.",
                        DiagnosticSeverity.Error,
                        locations[name]));
            }
        }
    }

    /// <summary>
    /// Reconstruct an actual call path through the SCC, returning a list
    /// whose first element calls the second, the second the third, and so
    /// on, with the last element calling the first to close the cycle.
    /// Falls back to the SCC's existing order if no path is found (which
    /// would be a bug, since the SCC by definition has one).
    /// </summary>
    private static List<string> ReconstructCyclePath(
        List<string> sccNodes,
        IReadOnlyDictionary<string, HashSet<string>> graph)
    {
        // Start from the lexicographically smallest node so the rendered
        // path is stable across runs even when the SCC has multiple equally
        // valid cycle starts.
        var start = sccNodes.OrderBy(n => n, StringComparer.Ordinal).First();
        var sccSet = new HashSet<string>(sccNodes, StringComparer.Ordinal);
        var path = new List<string> { start };
        var visited = new HashSet<string>(StringComparer.Ordinal) { start };

        if (TryFindCycle(start, start, graph, sccSet, path, visited))
            return path;

        // Defensive: if reconstruction fails (shouldn't happen for a real
        // SCC), fall back to the SCC's natural order.
        return sccNodes;
    }

    private static bool TryFindCycle(
        string current,
        string target,
        IReadOnlyDictionary<string, HashSet<string>> graph,
        HashSet<string> sccSet,
        List<string> path,
        HashSet<string> visited)
    {
        if (!graph.TryGetValue(current, out var edges))
            return false;

        foreach (var next in edges)
        {
            if (!sccSet.Contains(next)) continue;
            if (string.Equals(next, target, StringComparison.Ordinal) && path.Count > 0)
                return true;
            if (visited.Contains(next)) continue;

            visited.Add(next);
            path.Add(next);
            if (TryFindCycle(next, target, graph, sccSet, path, visited))
                return true;
            path.RemoveAt(path.Count - 1);
            visited.Remove(next);
        }

        return false;
    }
}
