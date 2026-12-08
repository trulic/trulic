using System.Collections.Generic;
using Trulic.Compiler.Ast;

namespace Trulic.Verification.Smt;

internal static class RecursiveEnvelopeDetector
{
    public static IReadOnlySet<string> Collect(ModuleDecl module)
    {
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
                    casesByName[u.Name] = u.TypeCases;
                    break;
            }
        }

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
