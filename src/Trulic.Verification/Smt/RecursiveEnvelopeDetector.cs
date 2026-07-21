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
    /// built-in containers <c>Option</c> / <c>List</c> / <c>Map</c>, and through
    /// generic type arguments).
    /// </summary>
    public static IReadOnlySet<string> Collect(ModuleDecl module)
    {
        // Field lists keyed by declared type name, and the set of declared names
        // (the only nodes that participate in the type-reference graph).
        var declNames = new HashSet<string>(System.StringComparer.Ordinal);
        var fieldsByName = new Dictionary<string, IReadOnlyList<FieldDecl>>(System.StringComparer.Ordinal);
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
                    break;
            }
        }

        // Edges: declaration → every declared type name referenced anywhere in its
        // field types (head names and all nested generic arguments).
        var edges = new Dictionary<string, HashSet<string>>(System.StringComparer.Ordinal);
        foreach (var name in declNames)
        {
            var refs = new HashSet<string>(System.StringComparer.Ordinal);
            foreach (var field in fieldsByName[name])
                CollectDeclaredTypeNames(field.Type, declNames, refs);
            edges[name] = refs;
        }

        var recursive = new HashSet<string>(System.StringComparer.Ordinal);
        foreach (var name in declNames)
        {
            if (Reaches(name, name, edges, new HashSet<string>(System.StringComparer.Ordinal)))
                recursive.Add(name);
        }
        return recursive;
    }

    private static void CollectDeclaredTypeNames(
        TypeRef type, HashSet<string> declNames, HashSet<string> sink)
    {
        if (declNames.Contains(type.Name))
            sink.Add(type.Name);
        foreach (var arg in type.TypeArgs)
            CollectDeclaredTypeNames(arg, declNames, sink);
    }

    /// <summary>Whether <paramref name="current"/> can reach
    /// <paramref name="target"/> in the type-reference graph (a self-loop counts:
    /// a declaration whose own field references itself is recursive).</summary>
    private static bool Reaches(
        string current, string target,
        Dictionary<string, HashSet<string>> edges, HashSet<string> visited)
    {
        if (!visited.Add(current))
            return false;
        if (!edges.TryGetValue(current, out var neighbours))
            return false;
        foreach (var next in neighbours)
        {
            if (string.Equals(next, target, System.StringComparison.Ordinal))
                return true;
            if (Reaches(next, target, edges, visited))
                return true;
        }
        return false;
    }
}
