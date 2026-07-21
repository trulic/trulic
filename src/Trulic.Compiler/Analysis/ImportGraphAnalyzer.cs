using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// Enforces that the module import graph is acyclic (#401, TRULIC2081). A module
/// may not import itself, directly (<c>import Self</c>) or transitively
/// (<c>A → B → A</c>). Acyclicity is an established language value — the call
/// graph is already acyclic (<see cref="RecursionAnalyzer"/>, TRULIC2038) — and
/// import resolution, emit ordering, and the incremental driver's closure
/// partitioning all assume it.
/// <para>
/// The graph is keyed by module <see cref="ModuleDecl.Name"/>, the same key
/// import resolution resolves <see cref="ImportDecl.ModulePath"/> against. An
/// import of an unknown module contributes no edge — TRULIC2009 (unresolved
/// import) owns that broken line. Cycles are found with Tarjan's SCC algorithm;
/// each module in a cycle is reported once, located at its own offending
/// <c>import</c>, so every participating file is pointed at, and the message
/// renders the full cycle path so the author can break it at any edge.
/// </para>
/// </summary>
public static class ImportGraphAnalyzer
{
    public static IReadOnlyList<ModuleDiagnostic> Analyze(IReadOnlyList<ModuleDecl> modules)
    {
        // Index by name; import resolution is name-keyed. Duplicate module names
        // are TRULIC2060's concern — keep the first so the graph is well-defined.
        var byName = new Dictionary<string, ModuleDecl>(StringComparer.Ordinal);
        foreach (var module in modules)
            if (!byName.ContainsKey(module.Name))
                byName[module.Name] = module;

        // Adjacency (module -> imported known modules) plus the import statement
        // behind each edge, for precise attribution and location.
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
            // A cycle is a non-trivial SCC, or a single node with a self-loop
            // edge (self-import).
            var isCycle = scc.Count > 1
                || (edges.TryGetValue(scc[0], out var self) && self.Contains(scc[0]));
            if (!isCycle)
                continue;

            var sccSet = new HashSet<string>(scc, StringComparer.Ordinal);

            // One diagnostic per module in the cycle, ordered by source location
            // so the stream is deterministic regardless of Tarjan's pop order.
            foreach (var name in scc.OrderBy(
                n => (byName[n].Location.Line, byName[n].Location.Column, n),
                Comparer<(int, int, string)>.Default))
            {
                // Render a cycle that goes through THIS module — an SCC can hold
                // several simple cycles (A↔B and B↔C share one SCC {A,B,C}), and
                // a single shared path would leave some members' diagnostics
                // never mentioning themselves. The successor is this module's own
                // edge on the rendered cycle, so the location and the rendered
                // string can never disagree (they are derived from one traversal).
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

    /// <summary>
    /// Render a simple cycle that passes through <paramref name="member"/>, e.g.
    /// <c>Alpha → Beta → Alpha</c> (or <c>Solo → Solo</c> for a self-import), and
    /// return that member's immediate successor on the very cycle rendered so the
    /// diagnostic can be located at the edge the string actually shows. The cycle
    /// is rotated to begin at its lexicographically smallest node so the rendering
    /// is stable and every member of a single simple cycle produces the same
    /// canonical string — while in a multi-cycle SCC each member still gets a
    /// cycle that includes it.
    /// </summary>
    private static (string Path, string Successor) RenderCycleThrough(
        string member,
        Dictionary<string, List<string>> edges,
        HashSet<string> sccSet)
    {
        var ring = new List<string> { member };
        var visited = new HashSet<string>(StringComparer.Ordinal) { member };
        if (!TryFindCycle(member, member, edges, sccSet, ring, visited))
            return ($"{member} → {member}", member); // defensive; every SCC member is on a cycle

        // ring is [member, n1, …, nk] with nk → member closing the cycle. The
        // member's own outgoing edge on this cycle is member → ring[1] (or the
        // self-loop member → member when the cycle is just the member).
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
