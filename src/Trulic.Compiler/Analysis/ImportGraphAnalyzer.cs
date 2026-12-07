using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Analysis;

public static class ImportGraphAnalyzer
{
    public static IReadOnlyList<ModuleDiagnostic> Analyze(IReadOnlyList<ModuleDecl> modules)
    {
        var byName = new Dictionary<string, ModuleDecl>(StringComparer.Ordinal);
        foreach (var module in modules)
            if (!byName.ContainsKey(module.Name))
                byName[module.Name] = module;

        var edges = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var edgeImport = new Dictionary<(string From, string To), ImportDecl>();
        foreach (var module in byName.Values)
        {
            var outgoing = new List<string>();
            foreach (var import in module.Imports)
            {
                if (!byName.ContainsKey(import.ModulePath))
                    continue; // unknown module -> TRULIC2009 owns it
                outgoing.Add(import.ModulePath);
                var key = (module.Name, import.ModulePath);
                if (!edgeImport.ContainsKey(key))
                    edgeImport[key] = import;
            }
            edges[module.Name] = outgoing;
        }

        var diagnostics = new List<ModuleDiagnostic>();
        foreach (var scc in TarjanSccs(edges))
        {
            var isCycle = scc.Count > 1
                || (edges.TryGetValue(scc[0], out var self) && self.Contains(scc[0]));
            if (!isCycle)
                continue;

            var sccSet = new HashSet<string>(scc, StringComparer.Ordinal);

            foreach (var name in scc.OrderBy(
                n => (byName[n].Location.Line, byName[n].Location.Column, n),
                Comparer<(int, int, string)>.Default))
            {
                var (pathDisplay, successor) = RenderCycleThrough(name, edges, sccSet);
                var import = edgeImport[(name, successor)];
                diagnostics.Add(new ModuleDiagnostic(name, new Diagnostic(
                    DiagnosticCodes.ImportCycle,
                    $"Import cycle detected: {pathDisplay}. The module import graph must be " +
                    "acyclic — a module may not import itself, directly or transitively. Break " +
                    "the cycle by removing one of the imports or by extracting the shared " +
                    "declarations into a separate module.",
                    DiagnosticSeverity.Error,
                    import.Location)));
            }
        }

        return diagnostics;
    }

    private static (string Path, string Successor) RenderCycleThrough(
        string member,
        Dictionary<string, List<string>> edges,
        HashSet<string> sccSet)
    {
        var ring = new List<string> { member };
        var visited = new HashSet<string>(StringComparer.Ordinal) { member };
        if (!TryFindCycle(member, member, edges, sccSet, ring, visited))
            return ($"{member} → {member}", member); // defensive; every SCC member is on a cycle

        var successor = ring.Count > 1 ? ring[1] : member;

        // Rotate so the smallest node leads, then close the ring back to that node.
        var minIndex = 0;
        for (var i = 1; i < ring.Count; i++)
            if (string.CompareOrdinal(ring[i], ring[minIndex]) < 0)
                minIndex = i;

        var rotated = ring.Skip(minIndex).Concat(ring.Take(minIndex)).ToList();
        return (string.Join(" → ", rotated) + " → " + rotated[0], successor);
    }

    private static bool TryFindCycle(
        string current,
        string target,
        Dictionary<string, List<string>> edges,
        HashSet<string> sccSet,
        List<string> path,
        HashSet<string> visited)
    {
        if (!edges.TryGetValue(current, out var outgoing))
            return false;

        foreach (var next in outgoing.OrderBy(n => n, StringComparer.Ordinal))
        {
            if (!sccSet.Contains(next))
                continue;
            if (string.Equals(next, target, StringComparison.Ordinal) && path.Count > 0)
                return true;
            if (visited.Contains(next))
                continue;

            visited.Add(next);
            path.Add(next);
            if (TryFindCycle(next, target, edges, sccSet, path, visited))
                return true;
            path.RemoveAt(path.Count - 1);
            visited.Remove(next);
        }

        return false;
    }

    // Iterative Tarjan SCC (avoids stack overflow on deep import chains).
    private static List<List<string>> TarjanSccs(Dictionary<string, List<string>> graph)
    {
        var index = new Dictionary<string, int>(StringComparer.Ordinal);
        var lowLink = new Dictionary<string, int>(StringComparer.Ordinal);
        var onStack = new HashSet<string>(StringComparer.Ordinal);
        var stack = new Stack<string>();
        var sccs = new List<List<string>>();
        var counter = 0;

        foreach (var root in graph.Keys)
        {
            if (index.ContainsKey(root))
                continue;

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
                    if (!graph.ContainsKey(w))
                        continue;

                    if (!index.TryGetValue(w, out var wIndex))
                    {
                        work.Push((v, iter, true));
                        work.Push((w, graph[w].GetEnumerator(), false));
                        advanced = true;
                        break;
                    }

                    if (onStack.Contains(w))
                        lowLink[v] = Math.Min(lowLink[v], wIndex);
                }

                if (advanced)
                    continue;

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

                if (work.Count > 0)
                {
                    var parent = work.Pop();
                    lowLink[parent.Node] = Math.Min(lowLink[parent.Node], lowLink[v]);
                    work.Push(parent);
                }
            }
        }

        return sccs;
    }
}
