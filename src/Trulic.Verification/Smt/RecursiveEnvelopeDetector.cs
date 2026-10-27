using System.Collections.Generic;
using Trulic.Compiler.Ast;

namespace Trulic.Verification.Smt;

/// <summary>
/// Finds the <em>recursive envelopes</em> in a module — shape / entity / union
/// declarations that transitively contain themselves through their fields, such
/// as <c>shape TreeNode&lt;T&gt; { Left: Option&lt;TreeNode&lt;T&gt;&gt; }</c> or
/// a non-generic <c>shape Node { Next: Option&lt;Node&gt; }</c> (#399 case 2).
///
/// <para>The SMT encoder maps every envelope to a single uninterpreted sort
/// (<c>SmtTypeMapping.SortFor</c>), which cannot model a self-referential
/// structure soundly, so verification obligations whose subject is a recursive
/// envelope are refused rather than discharged against an opaque sort. This
/// detector is the membership test those refusals key on.</para>
///
/// <para>A declaration is recursive iff it lies on a directed cycle in the
/// type-reference graph. That is exactly the set of nodes whose strongly-connected
/// component is non-trivial (size &gt; 1) together with any node carrying a
/// self-edge. The set is computed in a single graph pass with an iterative
/// Tarjan SCC (matching <c>ImportGraphAnalyzer</c>'s shape), so the cost is
/// linear in the graph — O(V + E) — rather than a separate reachability
/// traversal per declaration. A node that merely <em>points into</em> a cycle
/// without the cycle pointing back is <em>not</em> on a cycle and is not
/// flagged.</para>
///
/// <para>Detection is per-module and that is complete for type recursion: a
/// recursive cycle in the type-reference graph requires every edge's referencing
/// declaration to name the referenced type, and a name is only visible if its
/// module is imported — so a cross-module cycle would be an import cycle, which
/// is already banned (TRULIC2081, the import DAG). Every type-recursion cycle is
/// therefore confined to a single module.</para>
/// </summary>
internal static class RecursiveEnvelopeDetector
{
    /// <summary>
    /// The names of every shape / entity / union in <paramref name="module"/>
    /// that can reach itself through field-type references (directly, through the
    /// built-in containers <c>Option</c> / <c>List</c> / <c>Map</c>, through
    /// generic type arguments, and through the type cases a union lists).
    /// </summary>
    public static IReadOnlySet<string> Collect(ModuleDecl module)
    {
        // Field lists keyed by declared type name, and the set of declared names
        // (the only nodes that participate in the type-reference graph).
        var declNames = new HashSet<string>(System.StringComparer.Ordinal);
        var fieldsByName = new Dictionary<string, IReadOnlyList<FieldDecl>>(System.StringComparer.Ordinal);
        var casesByName = new Dictionary<string, IReadOnlyList<TypeRef>>(System.StringComparer.Ordinal);
        foreach (var decl in module.Declarations)
        {
            switch (decl)
            {
                case ShapeDecl s:
                    declNames.Add(s.Name);
                    fieldsByName[s.Name] = s.Fields;
                    break;
                case EntityDecl e:
                    declNames.Add(e.Name);
                    fieldsByName[e.Name] = e.Fields;
                    break;
                case UnionDecl u:
                    declNames.Add(u.Name);
                    var variantFields = new List<FieldDecl>();
                    foreach (var variant in u.Variants)
                        variantFields.AddRange(variant.Fields);
                    fieldsByName[u.Name] = variantFields;
                    // A type case holds a value of its type, as a field does
                    // (#1241, D8), so `union Link(Node)` beside
                    // `shape Node { Next: Link }` is a cycle.
                    casesByName[u.Name] = u.TypeCases;
                    break;
            }
        }

        // Edges: declaration → every declared type name referenced anywhere in its
        // field types (head names and all nested generic arguments).
        var edges = new Dictionary<string, List<string>>(System.StringComparer.Ordinal);
        foreach (var name in declNames)
        {
            var refs = new HashSet<string>(System.StringComparer.Ordinal);
            foreach (var field in fieldsByName[name])
                CollectDeclaredTypeNames(field.Type, declNames, refs);
            if (casesByName.TryGetValue(name, out var cases))
                foreach (var typeCase in cases)
                    CollectDeclaredTypeNames(typeCase, declNames, refs);
            edges[name] = new List<string>(refs);
        }

        return CycleMembers(edges);
    }

    private static void CollectDeclaredTypeNames(
        TypeRef type, HashSet<string> declNames, HashSet<string> sink)
    {
        if (declNames.Contains(type.Name))
            sink.Add(type.Name);
        foreach (var arg in type.TypeArgs)
            CollectDeclaredTypeNames(arg, declNames, sink);
    }

    /// <summary>
    /// Every node that lies on a directed cycle in <paramref name="edges"/>,
    /// found in a single pass with an iterative Tarjan SCC. A node is on a cycle
    /// iff its strongly-connected component has more than one member, or it has a
    /// self-edge (a size-one SCC that references itself). The iterative form
    /// avoids stack overflow on deep type chains; the recursion stack is the
    /// explicit <c>work</c> stack.
    /// </summary>
    private static HashSet<string> CycleMembers(Dictionary<string, List<string>> edges)
    {
        var index = new Dictionary<string, int>(System.StringComparer.Ordinal);
        var lowLink = new Dictionary<string, int>(System.StringComparer.Ordinal);
        var onStack = new HashSet<string>(System.StringComparer.Ordinal);
        var sccStack = new Stack<string>();
        var recursive = new HashSet<string>(System.StringComparer.Ordinal);
        var counter = 0;

        foreach (var root in edges.Keys)
        {
            if (index.ContainsKey(root))
                continue;

            var work = new Stack<(string Node, IEnumerator<string> Iter, bool Started)>();
            work.Push((root, edges[root].GetEnumerator(), false));

            while (work.Count > 0)
            {
                var (v, iter, started) = work.Pop();

                if (!started)
                {
                    index[v] = counter;
                    lowLink[v] = counter;
                    counter++;
                    sccStack.Push(v);
                    onStack.Add(v);
                }

                var advanced = false;
                while (iter.MoveNext())
                {
                    var w = iter.Current;
                    if (!edges.ContainsKey(w))
                        continue;

                    if (!index.TryGetValue(w, out var wIndex))
                    {
                        work.Push((v, iter, true));
                        work.Push((w, edges[w].GetEnumerator(), false));
                        advanced = true;
                        break;
                    }

                    if (onStack.Contains(w))
                        lowLink[v] = System.Math.Min(lowLink[v], wIndex);
                }

                if (advanced)
                    continue;

                if (lowLink[v] == index[v])
                {
                    // Pop the SCC. A component with more than one node is a cycle;
                    // every member is recursive. A singleton is recursive only when
                    // it has a self-edge.
                    var component = new List<string>();
                    string w;
                    do
                    {
                        w = sccStack.Pop();
                        onStack.Remove(w);
                        component.Add(w);
                    } while (!string.Equals(w, v, System.StringComparison.Ordinal));

                    if (component.Count > 1)
                    {
                        foreach (var member in component)
                            recursive.Add(member);
                    }
                    else if (edges[v].Contains(v))
                    {
                        recursive.Add(v);
                    }
                }

                if (work.Count > 0)
                {
                    var parent = work.Pop();
                    lowLink[parent.Node] = System.Math.Min(lowLink[parent.Node], lowLink[v]);
                    work.Push(parent);
                }
            }
        }

        return recursive;
    }
}
