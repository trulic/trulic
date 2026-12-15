using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax.Views;
using ModuleDecl = Trulic.Compiler.Ast.ModuleDecl;

namespace Trulic.Compiler.Analysis;

public static class ImportGraphAnalyzer
{
    public static IReadOnlyList<ModuleDiagnostic> Analyze(IReadOnlyList<ModuleDecl> modules)
    {
        var syntaxes = new List<ModuleSyntax>(modules.Count);
        foreach (var module in modules)
            if (module.SyntaxTree is { } tree && ModuleSyntax.Of(tree) is { } syntax)
                syntaxes.Add(syntax);
        return Analyze(syntaxes);
    }

    internal static IReadOnlyList<ModuleDiagnostic> Analyze(IReadOnlyList<ModuleSyntax> modules)
    {
        var byName = new Dictionary<string, ModuleSyntax>(StringComparer.Ordinal);
        foreach (var module in modules)
            if (module.Name is { } name && !byName.ContainsKey(name))
                byName[name] = module;

        var edges = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var edgeImport = new Dictionary<(string From, string To), ImportSyntax>();
        foreach (var entry in byName)
        {
            var moduleName = entry.Key;
            var module = entry.Value;
            var outgoing = new List<string>();
            foreach (var import in module.Imports)
            {
                if (import.ModulePath is not { } path || !byName.ContainsKey(path))
                    continue; // unknown module -> TRULIC2009 owns it
                outgoing.Add(path);
                var key = (moduleName, path);
                if (!edgeImport.ContainsKey(key))
                    edgeImport[key] = import;
            }
            edges[moduleName] = outgoing;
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

    internal static bool TryFindCycle<TCollection>(
        string current,
        string target,
        IReadOnlyDictionary<string, TCollection> edges,
        HashSet<string> sccSet,
        List<string> path,
        HashSet<string> visited,
        bool sortOutgoing = true) where TCollection : IEnumerable<string>
    {
        if (!edges.TryGetValue(current, out var outgoing))
            return false;

        IEnumerable<string> nextNodes = sortOutgoing ? outgoing.OrderBy(n => n, StringComparer.Ordinal) : outgoing;
        foreach (var next in nextNodes)
        {
            if (!sccSet.Contains(next))
                continue;
            if (string.Equals(next, target, StringComparison.Ordinal) && path.Count > 0)
                return true;
            if (visited.Contains(next))
                continue;

            visited.Add(next);
            path.Add(next);
            if (TryFindCycle(next, target, edges, sccSet, path, visited, sortOutgoing))
                return true;
            path.RemoveAt(path.Count - 1);
            visited.Remove(next);
        }

        return false;
    }

    // Iterative Tarjan SCC (avoids stack overflow on deep graphs).
    internal static List<List<string>> TarjanSccs<TCollection>(IReadOnlyDictionary<string, TCollection> graph)
        where TCollection : IEnumerable<string> =>
        TarjanSccs(graph, StringComparer.Ordinal);

    internal static List<List<TNode>> TarjanSccs<TNode, TCollection>(
        IReadOnlyDictionary<TNode, TCollection> graph, IEqualityComparer<TNode>? comparer = null)
        where TNode : notnull
        where TCollection : IEnumerable<TNode>
    {
        var cmp = comparer ?? EqualityComparer<TNode>.Default;
        var index = new Dictionary<TNode, int>(cmp);
        var lowLink = new Dictionary<TNode, int>(cmp);
        var onStack = new HashSet<TNode>(cmp);
        var stack = new Stack<TNode>();
        var sccs = new List<List<TNode>>();
        var counter = 0;

        foreach (var root in graph.Keys)
        {
            if (index.ContainsKey(root))
                continue;

            var work = new Stack<(TNode Node, IEnumerator<TNode> Iter, bool Started)>();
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
                    if (!graph.TryGetValue(w, out var wEdges))
                        continue;

                    if (!index.TryGetValue(w, out var wIndex))
                    {
                        work.Push((v, iter, true));
                        work.Push((w, wEdges.GetEnumerator(), false));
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
                    var component = new List<TNode>();
                    TNode w;
                    do
                    {
                        w = stack.Pop();
                        onStack.Remove(w);
                        component.Add(w);
                    } while (!cmp.Equals(w, v));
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
