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
/// Recursive *type* definitions remain allowed; the ban applies only to
/// call graphs.
/// </summary>
public static class RecursionAnalyzer
{
    /// <summary>
    /// Analyze the call graph across <paramref name="modules"/> and yield a
    /// <c>TRULIC2038</c> diagnostic for every function that participates in a
    /// cycle. All functions in each cycle are reported; the diagnostic
    /// message enumerates the cycle path so the user can break it at any
    /// point.
    /// </summary>
    public static IEnumerable<Diagnostic> Analyze(IReadOnlyList<ModuleDecl> modules)
    {
        var (graph, locations, displayNames) = BuildCallGraph(modules);
        return FindCycles(graph, locations, displayNames);
    }

    // -------------------------------------------------------------------------
    // Graph construction
    // -------------------------------------------------------------------------

    /// <summary>
    /// Build a directed graph keyed on fully-qualified function names
    /// (<c>"Module.Function"</c>). Edges point from caller to callee.
    /// </summary>
    private static (
        Dictionary<string, HashSet<string>> Graph,
        Dictionary<string, SourceLocation> Locations,
        Dictionary<string, string> DisplayNames)
        BuildCallGraph(IReadOnlyList<ModuleDecl> modules)
    {
        var graph = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        var locations = new Dictionary<string, SourceLocation>(StringComparer.Ordinal);
        var displayNames = new Dictionary<string, string>(StringComparer.Ordinal);

        // First pass: register every user function so name resolution can see
        // them, regardless of import visibility. Extern functions are skipped
        // since they have no body to inspect.
        var byShortName = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var module in modules)
        {
            foreach (var func in module.Declarations.OfType<FunctionDecl>())
            {
                if (func.Kind == FunctionKind.Extern || func.Body is null) continue;

                var qualified = module.Name + "." + func.Name;
                graph[qualified] = new HashSet<string>(StringComparer.Ordinal);
                locations[qualified] = func.Location;
                displayNames[qualified] = func.Name;

                if (!byShortName.TryGetValue(func.Name, out var owners))
                {
                    owners = [];
                    byShortName[func.Name] = owners;
                }
                owners.Add(module.Name);
            }
        }

        // Second pass: walk each function body and collect call edges.
        foreach (var module in modules)
        {
            var importedModules = new HashSet<string>(
                module.Imports.Select(i => i.ModulePath),
                StringComparer.Ordinal);

            foreach (var func in module.Declarations.OfType<FunctionDecl>())
            {
                if (func.Kind == FunctionKind.Extern || func.Body is null) continue;

                var qualified = module.Name + "." + func.Name;
                CollectCallEdges(func.Body, qualified, module.Name, importedModules, byShortName, graph);
            }
        }

        return (graph, locations, displayNames);
    }

    /// <summary>
    /// Walk the AST and add an edge from <paramref name="callerQualified"/>
    /// to every callee resolved against the current module's scope or its
    /// imports.
    /// </summary>
    private static void CollectCallEdges(
        AstNode node,
        string callerQualified,
        string callerModule,
        HashSet<string> importedModules,
        Dictionary<string, List<string>> byShortName,
        Dictionary<string, HashSet<string>> graph)
    {
        foreach (var calleeName in CollectCalleeNames(node))
        {
            var calleeQualified = ResolveCallee(calleeName, callerModule, importedModules, byShortName);
            if (calleeQualified is not null && graph.ContainsKey(calleeQualified))
                graph[callerQualified].Add(calleeQualified);
        }
    }

    /// <summary>
    /// Best-effort name resolution: prefer the caller's own module, then
    /// fall through to imported modules. Returns the qualified name when
    /// any registered user function matches; <c>null</c> otherwise (which
    /// silently skips the edge, since the symbol may belong to an intrinsic,
    /// a host extern, or an unresolved identifier the caller will catch via
    /// other diagnostics).
    /// </summary>
    private static string? ResolveCallee(
        string shortName,
        string callerModule,
        HashSet<string> importedModules,
        Dictionary<string, List<string>> byShortName)
    {
        if (!byShortName.TryGetValue(shortName, out var owners) || owners.Count == 0)
            return null;

        if (owners.Contains(callerModule))
            return callerModule + "." + shortName;

        foreach (var owner in owners)
            if (importedModules.Contains(owner))
                return owner + "." + shortName;

        return null;
    }

    /// <summary>
    /// Walk the AST and yield the short identifier name of every direct
    /// call target. Qualified calls (<c>X.Y(args)</c>) yield the bare last
    /// segment so resolution can still see them; cross-module qualified
    /// calls additionally yield the explicit qualifier path.
    /// </summary>
    private static IEnumerable<string> CollectCalleeNames(AstNode node)
    {
        switch (node)
        {
            case Block block:
                foreach (var stmt in block.Statements)
                    foreach (var n in CollectCalleeNames(stmt))
                        yield return n;
                if (block.TrailingExpr is not null)
                    foreach (var n in CollectCalleeNames(block.TrailingExpr))
                        yield return n;
                break;
            case ExprStatement expr:
                foreach (var n in CollectCalleeNames(expr.Expression))
                    yield return n;
                break;
            case ReturnStatement ret:
                foreach (var n in CollectCalleeNames(ret.Value))
                    yield return n;
                break;
            case LetStatement let:
                foreach (var n in CollectCalleeNames(let.Value))
                    yield return n;
                break;
            case IfStatement ifs:
                foreach (var n in CollectCalleeNames(ifs.Condition))
                    yield return n;
                foreach (var n in CollectCalleeNames(ifs.ThenBlock))
                    yield return n;
                if (ifs.ElseBlock is not null)
                    foreach (var n in CollectCalleeNames(ifs.ElseBlock))
                        yield return n;
                break;
            case CallExpr call:
                switch (call.Target)
                {
                    case IdentifierExpr id:
                        yield return id.Name;
                        break;
                    case QualifiedIdentifierExpr qid when qid.Parts.Count >= 1:
                        // The last segment is the function name; earlier
                        // segments are the module path or type name. For
                        // recursion we only need the function name — owner
                        // resolution happens against the registered set.
                        yield return qid.Parts[^1];
                        break;
                }
                foreach (var arg in call.Arguments)
                    foreach (var n in CollectCalleeNames(arg))
                        yield return n;
                break;
            case BinaryExpr bin:
                foreach (var n in CollectCalleeNames(bin.Left))
                    yield return n;
                foreach (var n in CollectCalleeNames(bin.Right))
                    yield return n;
                break;
            case WithExpr with:
                foreach (var n in CollectCalleeNames(with.Base))
                    yield return n;
                foreach (var assignment in with.Assignments)
                    foreach (var n in CollectCalleeNames(assignment))
                        yield return n;
                break;
            case FieldAssignment field:
                foreach (var n in CollectCalleeNames(field.Value))
                    yield return n;
                break;
            case IndexedFieldAssignment indexed:
                foreach (var seg in indexed.Segments)
                    if (seg.Index is not null)
                        foreach (var n in CollectCalleeNames(seg.Index))
                            yield return n;
                foreach (var n in CollectCalleeNames(indexed.Value))
                    yield return n;
                break;
            case ConstructExpr ctor:
                foreach (var assignment in ctor.Assignments)
                    foreach (var n in CollectCalleeNames(assignment.Value))
                        yield return n;
                break;
            case EmitStatement emit:
                foreach (var n in CollectCalleeNames(emit.Event))
                    yield return n;
                break;
            case RejectStatement rej:
                foreach (var n in CollectCalleeNames(rej.Error))
                    yield return n;
                break;
            case MatchExpr match:
                foreach (var n in CollectCalleeNames(match.Subject))
                    yield return n;
                foreach (var arm in match.Arms)
                {
                    foreach (var n in CollectCalleeNames(arm.Body))
                        yield return n;
                    if (arm.Guard is not null)
                        foreach (var n in CollectCalleeNames(arm.Guard))
                            yield return n;
                }
                break;
            case LambdaExpr lambda:
                foreach (var n in CollectCalleeNames(lambda.Body))
                    yield return n;
                break;
        }
    }

    // -------------------------------------------------------------------------
    // Cycle detection (Tarjan's SCC algorithm, iterative)
    // -------------------------------------------------------------------------

    /// <summary>
    /// Find every cycle in the call graph and emit one diagnostic per
    /// function in each cycle. Uses Tarjan's strongly-connected-component
    /// algorithm. A non-trivial SCC (more than one node) is a cycle; a
    /// single-node SCC is a cycle only if the node has a self-loop edge.
    /// </summary>
    private static IEnumerable<Diagnostic> FindCycles(
        Dictionary<string, HashSet<string>> graph,
        Dictionary<string, SourceLocation> locations,
        Dictionary<string, string> displayNames)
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

            // Order the cycle deterministically by qualified name so the
            // emitted message is stable across runs and platforms.
            var ordered = component.OrderBy(n => n, StringComparer.Ordinal).ToList();
            var path = string.Join(" → ", ordered.Select(n => displayNames[n])) + " → " + displayNames[ordered[0]];

            foreach (var name in ordered)
            {
                yield return new Diagnostic(
                    DiagnosticCodes.RecursiveCallGraph,
                    $"Recursion detected in `{displayNames[name]}` (cycle: {path}); " +
                    "Trulic functions must terminate by construction. Use a bounded " +
                    "collection operation (`.map`, `.filter`, `.fold`) or push traversal " +
                    "to the host.",
                    DiagnosticSeverity.Error,
                    locations[name]);
            }
        }
    }
}
