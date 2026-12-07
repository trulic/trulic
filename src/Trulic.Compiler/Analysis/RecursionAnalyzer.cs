using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Analysis;

public static class RecursionAnalyzer
{
    public static IEnumerable<ModuleDiagnostic> Analyze(IReadOnlyList<ModuleDecl> modules)
    {
        var cg = CallGraph.Build(modules);
        return FindCycles(cg.Edges, cg.Locations, cg.DisplayNames, cg.Modules);
    }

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

    private static List<string> ReconstructCyclePath(
        List<string> sccNodes,
        IReadOnlyDictionary<string, HashSet<string>> graph)
    {
        var start = sccNodes.OrderBy(n => n, StringComparer.Ordinal).First();
        var sccSet = new HashSet<string>(sccNodes, StringComparer.Ordinal);
        var path = new List<string> { start };
        var visited = new HashSet<string>(StringComparer.Ordinal) { start };

        if (TryFindCycle(start, start, graph, sccSet, path, visited))
            return path;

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
