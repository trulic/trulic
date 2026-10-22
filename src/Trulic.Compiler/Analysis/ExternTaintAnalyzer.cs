using System;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// Computes, over the full parsed module set, which functions transitively
/// reach an <c>extern</c> declaration through the cross-module call graph.
/// An <c>extern</c> body cannot be expressed in Trulic and is opaque to the
/// SMT encoder, so any <c>verify … forall</c> claim on a function that reaches one can never
/// be discharged symbolically — the verification layer reports that as a
/// distinct <see cref="Diagnostics.DiagnosticCodes.ProofTaintedByExtern"/>
/// (TRULIC3013) outcome, and the doc emitters surface it as a per-function
/// <c>reachesExtern</c> flag.
/// <para>
/// Reachability is cross-module: a call to an imported <c>extern</c>
/// (<c>Standard.Security.Sha256</c>) taints its caller, while a call to an
/// imported <em>pure</em> function does not — distinguishing the two is the
/// whole point, since an over-broad "any out-of-module call" rule would taint
/// proofs that merely call an imported pure helper.
/// </para>
/// </summary>
public sealed class ExternTaintAnalyzer
{
    private readonly Dictionary<string, string> _reachedExtern;
    private readonly CallGraph _graph;

    private ExternTaintAnalyzer(CallGraph graph, Dictionary<string, string> reachedExtern)
    {
        _graph = graph;
        _reachedExtern = reachedExtern;
    }

    /// <summary>
    /// Every bodied-function FQN from which an <c>extern</c> is reachable. The
    /// <c>extern</c> sink nodes themselves are excluded — they <em>are</em> the
    /// boundary, not functions that reach across it.
    /// </summary>
    public IReadOnlyCollection<string> TaintedFunctions => _reachedExtern.Keys;

    /// <summary>
    /// Whether the function with the given FQN transitively reaches an
    /// <c>extern</c>. Returns <c>false</c> for the extern nodes themselves and
    /// for unknown names.
    /// </summary>
    public bool ReachesExtern(string fqn) =>
        _reachedExtern.ContainsKey(fqn) && !_graph.IsExtern(fqn);

    /// <summary>
    /// A representative <c>extern</c> FQN reachable from <paramref name="fqn"/>
    /// (the nearest one, ties broken lexicographically), for naming in the
    /// TRULIC3013 message. <c>null</c> when the function reaches no extern.
    /// </summary>
    public string? ReachedExtern(string fqn) =>
        _reachedExtern.TryGetValue(fqn, out var ext) && !_graph.IsExtern(fqn) ? ext : null;

    /// <summary>
    /// Every <c>extern</c> FQN reachable from <paramref name="fqn"/> over body
    /// edges, in ordinal order: all the host implementations its result rests
    /// on (#1047). Empty when the function reaches none, and for an extern.
    /// </summary>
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

    /// <summary>
    /// The <c>because "…"</c> text of the extern <paramref name="externFqn"/>, or
    /// <c>null</c> when it declares none (#1046). A blank one states no reason
    /// (TRULIC3019), so it is none too.
    /// </summary>
    public string? JustificationOf(string externFqn) =>
        _graph.ExternJustifications.TryGetValue(externFqn, out var because) && !string.IsNullOrWhiteSpace(because)
            ? because
            : null;

    /// <summary>
    /// The clause the ExternTaint messages add after the extern's name: the
    /// quoted justification, or nothing when the extern declares none.
    /// </summary>
    public string TrustedBecause(string externFqn) =>
        JustificationOf(externFqn) is { } because ? $" (trusted because \"{because}\")" : "";

    /// <summary>
    /// Resolve a written call target (its qualifier path and short name, as
    /// produced by the call-graph extractor) against the caller's module and
    /// report whether the callee is — or transitively reaches — an extern, and
    /// the extern's FQN for diagnostics.
    /// </summary>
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

    /// <summary>Overload reusing a pre-built call graph.</summary>
    public static ExternTaintAnalyzer From(CallGraph graph)
    {
        if (graph is null) throw new ArgumentNullException(nameof(graph));

        // Reverse the forward edges so we can flood out from the extern sinks.
        // Taint flows over BodyEdges only: proof discharge encodes a
        // function's own body and check clauses, so an edge the recursion
        // graph adds around them — the construction edge into a constrained
        // type's check node — must not surface as `reachesExtern` in docs.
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

        // Sort every caller list: Dictionary/HashSet iteration order is not
        // stable across processes (.NET randomizes string hashing), so without
        // this the BFS visit order — and therefore which of several
        // equidistant externs gets recorded as the "reached" one — would vary
        // between runs, churning TRULIC3013 messages and doc output.
        foreach (var callers in reverse.Values)
            callers.Sort(StringComparer.Ordinal);

        // Multi-source BFS from every extern node over reverse edges. Sorted
        // seeds + sorted adjacency lists make the "nearest extern,
        // lexicographic tie-break" naming deterministic across runs.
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

        // Drop the extern seeds themselves: TaintedFunctions is about bodied
        // functions that reach across the boundary, not the boundary nodes.
        var tainted = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var kv in reached)
            if (!graph.IsExtern(kv.Key))
                tainted[kv.Key] = kv.Value;

        return new ExternTaintAnalyzer(graph, tainted);
    }
}
