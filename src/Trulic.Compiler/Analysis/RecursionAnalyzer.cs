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
    /// message enumerates the actual cycle path so the user can break it at
    /// any point.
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
    internal static (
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

        // Second pass: walk each function body + check clauses + verify
        // blocks and collect call edges.
        foreach (var module in modules)
        {
            var importedModules = new HashSet<string>(
                module.Imports.Select(i => i.ModulePath),
                StringComparer.Ordinal);

            // Import aliases: every import implicitly aliases to the last
            // segment of its module path (matching SymbolTable.ImportFrom);
            // `import X as Y` overrides that with an explicit alias. Both
            // forms must be tracked so `import App.Inventory` lets the user
            // write `Inventory.F(...)` and `import App.Events as Ev` lets
            // them write `Ev.F(...)`.
            var importAliases = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var imp in module.Imports)
            {
                var alias = string.IsNullOrEmpty(imp.Alias)
                    ? imp.ModulePath.Split('.').Last()
                    : imp.Alias!;
                importAliases[alias] = imp.ModulePath;
            }

            foreach (var func in module.Declarations.OfType<FunctionDecl>())
            {
                if (func.Kind == FunctionKind.Extern) continue;

                var qualified = module.Name + "." + func.Name;
                CollectFromFunction(func, qualified, module.Name, importedModules, importAliases, byShortName, graph);
            }
        }

        return (graph, locations, displayNames);
    }

    /// <summary>
    /// Collect call edges from every expression context inside a function
    /// declaration — body, check-clause conditions and reject expressions,
    /// and verify-block assertions (both inputs and expectation values).
    /// A recursive call hidden in a precondition or a verify case still
    /// breaks the termination guarantee.
    /// </summary>
    private static void CollectFromFunction(
        FunctionDecl func,
        string callerQualified,
        string callerModule,
        HashSet<string> importedModules,
        Dictionary<string, string> importAliases,
        Dictionary<string, List<string>> byShortName,
        Dictionary<string, HashSet<string>> graph)
    {
        void Walk(AstNode node) =>
            CollectCallEdges(node, callerQualified, callerModule, importedModules, importAliases, byShortName, graph);

        if (func.Body is not null)
            Walk(func.Body);

        foreach (var check in func.Checks)
        {
            Walk(check.Condition);
            Walk(check.RejectsExpr);
        }

        foreach (var verify in func.VerifyBlocks)
        {
            foreach (var assertion in verify.Assertions)
            {
                foreach (var input in assertion.Inputs)
                    Walk(input);

                var expected = assertion.Expected;
                if (expected.EqualityValue is not null) Walk(expected.EqualityValue);
                if (expected.RejectsValue is not null) Walk(expected.RejectsValue);
                if (expected.PatternFields is not null)
                    foreach (var field in expected.PatternFields)
                        Walk(field);
                if (expected.EmitsValues is not null)
                    foreach (var emit in expected.EmitsValues)
                        Walk(emit);
            }
        }
    }

    private static void CollectCallEdges(
        AstNode node,
        string callerQualified,
        string callerModule,
        HashSet<string> importedModules,
        Dictionary<string, string> importAliases,
        Dictionary<string, List<string>> byShortName,
        Dictionary<string, HashSet<string>> graph)
    {
        foreach (var (qualifier, calleeName) in CollectCalleeRefs(node))
        {
            var calleeQualified = ResolveCallee(qualifier, calleeName, callerModule, importedModules, importAliases, byShortName);
            if (calleeQualified is not null && graph.ContainsKey(calleeQualified))
                graph[callerQualified].Add(calleeQualified);
        }
    }

    /// <summary>
    /// Resolve a call to its owning module. When the call is qualified
    /// (<c>X.F(...)</c>), prefer the explicit qualifier: it may name an
    /// import alias or a module path directly. Unqualified calls fall
    /// through to the caller's own module first, then its imports.
    /// </summary>
    private static string? ResolveCallee(
        string? qualifier,
        string shortName,
        string callerModule,
        HashSet<string> importedModules,
        Dictionary<string, string> importAliases,
        Dictionary<string, List<string>> byShortName)
    {
        if (qualifier is not null)
        {
            // Aliased import: qualifier is the alias, resolve to underlying module.
            if (importAliases.TryGetValue(qualifier, out var aliased))
                return aliased + "." + shortName;

            // Direct module path (e.g. `Test.B.F()`).
            if (importedModules.Contains(qualifier) || string.Equals(qualifier, callerModule, StringComparison.Ordinal))
                return qualifier + "." + shortName;

            // A qualifier that doesn't match any module or alias is most
            // likely a union/error variant constructor (e.g.
            // `Status.Cancelled(arg)`). Returning null prevents a spurious
            // edge to any function that happens to share the short name —
            // which would otherwise surface as a false-positive recursion
            // diagnostic.
            return null;
        }

        if (!byShortName.TryGetValue(shortName, out var owners) || owners.Count == 0)
            return null;

        if (owners.Contains(callerModule))
            return callerModule + "." + shortName;

        // First-wins across imports. Safe in well-formed code because
        // SymbolTable.ImportFrom rejects short-name conflicts upstream with
        // TRULIC2003 (DuplicateDeclaration) — two imports that both expose
        // the same short name into the caller's scope fail semantic
        // analysis before recursion detection runs.
        foreach (var owner in owners)
            if (importedModules.Contains(owner))
                return owner + "." + shortName;

        return null;
    }

    /// <summary>
    /// Walk the AST and yield <c>(qualifier?, name)</c> for every call
    /// target. <c>qualifier</c> is non-null when the call was written as
    /// <c>X.F(...)</c>; <c>X</c> may be an import alias, a module path, or a
    /// type name (the resolver disambiguates). UFCS calls
    /// (<c>obj.fn(args)</c>, represented pre-rewrite as
    /// <c>CallExpr(MemberAccessExpr(obj, "fn"), args)</c>) yield the bare
    /// member name, which lets the resolver find <c>fn</c> in the caller's
    /// own module or its imports — matching how <see cref="UfcsRewriter"/>
    /// rewrites them downstream.
    /// </summary>
    private static IEnumerable<(string? Qualifier, string Name)> CollectCalleeRefs(AstNode node)
    {
        switch (node)
        {
            case Block block:
                foreach (var stmt in block.Statements)
                    foreach (var r in CollectCalleeRefs(stmt))
                        yield return r;
                if (block.TrailingExpr is not null)
                    foreach (var r in CollectCalleeRefs(block.TrailingExpr))
                        yield return r;
                break;
            case ExprStatement expr:
                foreach (var r in CollectCalleeRefs(expr.Expression))
                    yield return r;
                break;
            case ReturnStatement ret:
                foreach (var r in CollectCalleeRefs(ret.Value))
                    yield return r;
                break;
            case LetStatement let:
                foreach (var r in CollectCalleeRefs(let.Value))
                    yield return r;
                break;
            case IfStatement ifs:
                foreach (var r in CollectCalleeRefs(ifs.Condition))
                    yield return r;
                foreach (var r in CollectCalleeRefs(ifs.ThenBlock))
                    yield return r;
                if (ifs.ElseBlock is not null)
                    foreach (var r in CollectCalleeRefs(ifs.ElseBlock))
                        yield return r;
                break;
            case CallExpr call:
                switch (call.Target)
                {
                    case IdentifierExpr id:
                        yield return (null, id.Name);
                        break;
                    case QualifiedIdentifierExpr qid when qid.Parts.Count >= 2:
                        // Treat all but the last segment as the qualifier
                        // path. For `A.B.F()` the qualifier is "A.B" so the
                        // resolver can match against either an alias or a
                        // direct module path.
                        var qual = string.Join(".", qid.Parts.Take(qid.Parts.Count - 1));
                        yield return (qual, qid.Parts[^1]);
                        break;
                    case QualifiedIdentifierExpr qid:
                        // Defensive: a single-segment qualified path
                        // degrades to an unqualified call.
                        yield return (null, qid.Parts[0]);
                        break;
                    case MemberAccessExpr ma:
                        // UFCS: `obj.fn(args)` ≡ `fn(obj, args)`. The
                        // receiver may itself contain calls.
                        yield return (null, ma.MemberName);
                        foreach (var r in CollectCalleeRefs(ma.Object))
                            yield return r;
                        break;
                    default:
                        // Closure invocation or other dynamic target —
                        // recurse to surface any nested calls inside it.
                        foreach (var r in CollectCalleeRefs(call.Target))
                            yield return r;
                        break;
                }
                foreach (var arg in call.Arguments)
                    foreach (var r in CollectCalleeRefs(arg))
                        yield return r;
                break;
            case MemberAccessExpr member:
                // Field access (not a call). The object expression may
                // contain nested calls (e.g. `foo().Field`).
                foreach (var r in CollectCalleeRefs(member.Object))
                    yield return r;
                break;
            case BinaryExpr bin:
                foreach (var r in CollectCalleeRefs(bin.Left))
                    yield return r;
                foreach (var r in CollectCalleeRefs(bin.Right))
                    yield return r;
                break;
            case UnaryExpr una:
                foreach (var r in CollectCalleeRefs(una.Operand))
                    yield return r;
                break;
            case IfExpr ife:
                foreach (var r in CollectCalleeRefs(ife.Condition))
                    yield return r;
                foreach (var r in CollectCalleeRefs(ife.ThenBranch))
                    yield return r;
                foreach (var r in CollectCalleeRefs(ife.ElseBranch))
                    yield return r;
                break;
            case IndexExpr idx:
                foreach (var r in CollectCalleeRefs(idx.Collection))
                    yield return r;
                foreach (var r in CollectCalleeRefs(idx.Index))
                    yield return r;
                break;
            case ListExpr list:
                foreach (var element in list.Elements)
                    foreach (var r in CollectCalleeRefs(element))
                        yield return r;
                break;
            case TableExpr table:
                foreach (var inp in table.InputVars)
                    foreach (var r in CollectCalleeRefs(inp))
                        yield return r;
                foreach (var row in table.Rows)
                {
                    foreach (var pat in row.Patterns)
                        foreach (var r in CollectCalleeRefs(pat))
                            yield return r;
                    foreach (var r in CollectCalleeRefs(row.Result))
                        yield return r;
                }
                break;
            case SomeExpr some:
                foreach (var r in CollectCalleeRefs(some.Value))
                    yield return r;
                break;
            case RoundedDivisionExpr rd:
                foreach (var r in CollectCalleeRefs(rd.Left))
                    yield return r;
                foreach (var r in CollectCalleeRefs(rd.Right))
                    yield return r;
                break;
            case WithExpr with:
                foreach (var r in CollectCalleeRefs(with.Base))
                    yield return r;
                foreach (var assignment in with.Assignments)
                    foreach (var r in CollectCalleeRefs(assignment))
                        yield return r;
                break;
            case FieldAssignment field:
                foreach (var r in CollectCalleeRefs(field.Value))
                    yield return r;
                break;
            case IndexedFieldAssignment indexed:
                foreach (var seg in indexed.Segments)
                    if (seg.Index is not null)
                        foreach (var r in CollectCalleeRefs(seg.Index))
                            yield return r;
                foreach (var r in CollectCalleeRefs(indexed.Value))
                    yield return r;
                break;
            case ConstructExpr ctor:
                foreach (var assignment in ctor.Assignments)
                    foreach (var r in CollectCalleeRefs(assignment.Value))
                        yield return r;
                break;
            case EmitStatement emit:
                foreach (var r in CollectCalleeRefs(emit.Event))
                    yield return r;
                break;
            case RejectStatement rej:
                foreach (var r in CollectCalleeRefs(rej.Error))
                    yield return r;
                break;
            case MatchExpr match:
                foreach (var r in CollectCalleeRefs(match.Subject))
                    yield return r;
                foreach (var arm in match.Arms)
                {
                    foreach (var r in CollectCalleeRefs(arm.Body))
                        yield return r;
                    if (arm.Guard is not null)
                        foreach (var r in CollectCalleeRefs(arm.Guard))
                            yield return r;
                }
                break;
            case LambdaExpr lambda:
                foreach (var r in CollectCalleeRefs(lambda.Body))
                    yield return r;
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
    /// The diagnostic message reconstructs an actual cycle path (via DFS
    /// inside the SCC) so the user sees the true call chain, not an
    /// alphabetised name list.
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

            var cyclePath = ReconstructCyclePath(component, graph);
            var pathDisplay = string.Join(" → ", cyclePath.Select(n => displayNames[n])) + " → " + displayNames[cyclePath[0]];

            // Report each function in the SCC, ordered by source location
            // so the diagnostic stream is deterministic regardless of how
            // Tarjan happened to pop the stack.
            foreach (var name in component.OrderBy(n => (locations[n].Line, locations[n].Column, n), Comparer<(int, int, string)>.Default))
            {
                yield return new Diagnostic(
                    DiagnosticCodes.RecursiveCallGraph,
                    $"Recursion detected in `{displayNames[name]}` (cycle: {pathDisplay}); " +
                    "Trulic functions must terminate by construction. Use a bounded " +
                    "collection operation (`.map`, `.filter`, `.fold`) or push traversal " +
                    "to the host.",
                    DiagnosticSeverity.Error,
                    locations[name]);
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
        Dictionary<string, HashSet<string>> graph)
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
        Dictionary<string, HashSet<string>> graph,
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
