using System;
using ModuleDecl = Trulic.Compiler.Ast.ModuleDecl;

namespace Trulic.Compiler.Analysis;

public sealed class ExternTaintAnalyzer
{
    private readonly Dictionary<string, string> _reachedExtern;
    private readonly CallGraph _graph;

    private ExternTaintAnalyzer(CallGraph graph, Dictionary<string, string> reachedExtern)
    {
        _graph = graph;
        _reachedExtern = reachedExtern;
    }

    public IReadOnlyCollection<string> TaintedFunctions => _reachedExtern.Keys;

    public bool ReachesExtern(string fqn) =>
        _reachedExtern.ContainsKey(fqn) && !_graph.IsExtern(fqn);

    public string? ReachedExtern(string fqn) =>
        _reachedExtern.TryGetValue(fqn, out var ext) && !_graph.IsExtern(fqn) ? ext : null;

    public IReadOnlyList<string> ReachedExterns(string fqn)
    {
        if (!ReachesExtern(fqn)) return [];
        var seen = new HashSet<string>(StringComparer.Ordinal) { fqn };
        var stack = new Stack<string>();
        stack.Push(fqn);
        var externs = new List<string>();
        while (stack.Count > 0)
        {
            if (!_graph.BodyEdges.TryGetValue(stack.Pop(), out var callees)) continue;
            foreach (var callee in callees)
            {
                if (!seen.Add(callee)) continue;
                if (_graph.IsExtern(callee)) externs.Add(callee);
                else stack.Push(callee);
            }
        }
        externs.Sort(StringComparer.Ordinal);
        return externs;
    }

    public string? JustificationOf(string externFqn) =>
        _graph.ExternJustifications.TryGetValue(externFqn, out var because) && !string.IsNullOrWhiteSpace(because)
            ? because
            : null;

    public string TrustedBecause(string externFqn) =>
        JustificationOf(externFqn) is { } because ? $" (trusted because \"{because}\")" : "";

    public bool CallReachesExtern(string? qualifier, string shortName, string callerModule, out string? externFqn)
    {
        externFqn = null;
        var callee = _graph.Resolve(qualifier, shortName, callerModule);
        if (callee is null) return false;
        if (_graph.IsExtern(callee)) { externFqn = callee; return true; }
        if (_reachedExtern.TryGetValue(callee, out var ext)) { externFqn = ext; return true; }
        return false;
    }

    public static ExternTaintAnalyzer Analyze(IReadOnlyList<ModuleDecl> modules) =>
        From(CallGraph.Build(modules));

    public static ExternTaintAnalyzer From(CallGraph graph)
    {
        if (graph is null) throw new ArgumentNullException(nameof(graph));

        var reverse = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var edge in graph.BodyEdges)
            foreach (var callee in edge.Value)
            {
                if (!reverse.TryGetValue(callee, out var callers))
                {
                    callers = [];
                    reverse[callee] = callers;
                }
                callers.Add(edge.Key);
            }

        foreach (var callers in reverse.Values)
            callers.Sort(StringComparer.Ordinal);

        var reached = new Dictionary<string, string>(StringComparer.Ordinal);
        var queue = new Queue<string>();
        foreach (var ext in graph.ExternNodes.OrderBy(e => e, StringComparer.Ordinal))
        {
            reached[ext] = ext;
            queue.Enqueue(ext);
        }

        while (queue.Count > 0)
        {
            var node = queue.Dequeue();
            var ext = reached[node];
            if (!reverse.TryGetValue(node, out var callers)) continue;
            foreach (var caller in callers)
            {
                if (reached.ContainsKey(caller)) continue;
                reached[caller] = ext;
                queue.Enqueue(caller);
            }
        }

        var tainted = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var kv in reached)
            if (!graph.IsExtern(kv.Key))
                tainted[kv.Key] = kv.Value;

        return new ExternTaintAnalyzer(graph, tainted);
    }
}
