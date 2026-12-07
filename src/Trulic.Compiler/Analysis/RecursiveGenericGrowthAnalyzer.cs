using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// Finds expanding cycles (ECMA-335 §II.9.2) in the type parameter bindings
/// that <see cref="CodeGen.WireFormWriter"/> reaches.
/// </summary>
/// <remarks>
/// An argument gives an edge from each parameter it mentions to the parameter
/// it fills, and the edge grows when the argument wraps that parameter.
/// The writer reaches types inside an argument only if it writes a value of
/// the parameter that the argument fills.
/// </remarks>
internal static class RecursiveGenericGrowthAnalyzer
{
    public static IEnumerable<Diagnostic> Analyze(ModuleDecl module, ModuleAnalysis analysis)
    {
        var edges = new Graph(analysis).Close(module);
        var component = Components(edges);
        var reported = new HashSet<Member>();
        foreach (var edge in edges)
        {
            if (edge.Argument.Identity is BoundTypeIdentity.TypeParameter
                || !string.Equals(edge.Site.Module, module.Name, System.StringComparison.Ordinal)
                || reported.Contains(edge.Site)
                || component[edge.From] != component[edge.To])
                continue;
            reported.Add(edge.Site);
            yield return new Diagnostic(
                DiagnosticCodes.RecursiveGenericGrowth,
                $"{edge.Site.Label} of '{edge.Site.Owner}' passes '{edge.Argument.Type.Format()}' for '{edge.To.Name}' " +
                $"in '{edge.Instance.Type.Format()}', and the recursion comes back to it, so the type argument grows " +
                "at every level and the boundary writer cannot be generated. Pass a type parameter unchanged or a fixed type.",
                DiagnosticSeverity.Error,
                edge.Site.Type.Location);
        }
    }

    private readonly record struct Member(string Module, string Owner, string Label, TypeRef Type);

    private sealed record Edge(
        BoundTypeIdentity.TypeParameter From,
        BoundTypeIdentity.TypeParameter To,
        BoundType Instance,
        BoundType Argument,
        Member Site);

    /// <summary>The strongly connected component of each parameter (Kosaraju,
    /// without recursion): an edge lies on a cycle when its ends share one.</summary>
    private static Dictionary<BoundTypeIdentity.TypeParameter, int> Components(List<Edge> edges)
    {
        var next = edges.GroupBy(edge => edge.From).ToDictionary(group => group.Key, group => group.Select(edge => edge.To).ToList());
        var back = edges.GroupBy(edge => edge.To).ToDictionary(group => group.Key, group => group.Select(edge => edge.From).ToList());
        var finished = new List<BoundTypeIdentity.TypeParameter>();
        var seen = new HashSet<BoundTypeIdentity.TypeParameter>();
        foreach (var root in next.Keys)
        {
            if (!seen.Add(root))
                continue;
            var open = new Stack<(BoundTypeIdentity.TypeParameter Node, int Index)>();
            open.Push((root, 0));
            while (open.Count > 0)
            {
                var (node, index) = open.Pop();
                if (next.TryGetValue(node, out var targets) && index < targets.Count)
                {
                    open.Push((node, index + 1));
                    if (seen.Add(targets[index]))
                        open.Push((targets[index], 0));
                }
                else
                {
                    finished.Add(node);
                }
            }
        }
        var component = new Dictionary<BoundTypeIdentity.TypeParameter, int>();
        for (var i = finished.Count - 1; i >= 0; i--)
        {
            if (component.ContainsKey(finished[i]))
                continue;
            component[finished[i]] = i;
            var pending = new Stack<BoundTypeIdentity.TypeParameter>();
            pending.Push(finished[i]);
            while (pending.Count > 0)
                if (back.TryGetValue(pending.Pop(), out var sources))
                    foreach (var source in sources)
                        if (!component.ContainsKey(source))
                        {
                            component[source] = i;
                            pending.Push(source);
                        }
        }
        return component;
    }

    private sealed class Graph(ModuleAnalysis analysis)
    {
        private readonly List<(ModuleDecl Module, AstNode Declaration)> _declarations = [];
        private readonly HashSet<(string Module, string Name)> _seen = [];
        private readonly HashSet<BoundTypeIdentity.TypeParameter> _written = [];
        private readonly List<Edge> _edges = [];

        public List<Edge> Close(ModuleDecl module)
        {
            foreach (var declaration in module.Declarations)
                if (SignatureOf(declaration) is { Parameters.Count: > 0 } signature)
                    Add(module, declaration, signature.Name);

            // A newly written parameter exposes its supplied arguments on the next pass.
            int written;
            do
            {
                written = _written.Count;
                _edges.Clear();
                for (var i = 0; i < _declarations.Count; i++)
                    foreach (var member in MembersOf(_declarations[i].Module, _declarations[i].Declaration))
                        if (analysis.BindTypeIn(member.Type, member.Module) is { } type)
                            Walk(type, member);
            }
            while (_written.Count != written);
            return _edges;
        }

        private void Add(ModuleDecl module, AstNode declaration, string name)
        {
            if (_seen.Add((module.Name, name)))
                _declarations.Add((module, declaration));
        }

        private void Walk(BoundType type, Member site)
        {
            switch (type.Identity)
            {
                case BoundTypeIdentity.TypeParameter parameter:
                    _written.Add(parameter);
                    return;
                case BoundTypeIdentity.BuiltIn { Name: "Option" or "List" or "Map" }:
                    foreach (var element in type.TypeArguments)
                        Walk(element, site);
                    return;
            }
            if (analysis.DeclarationOf(type) is not { } declared
                || SignatureOf(declared.Declaration) is not { Parameters.Count: > 0 } signature
                || signature.Parameters.Count != type.TypeArguments.Count)
                return;
            var (name, parameters) = signature;
            Add(declared.Module, declared.Declaration, name);
            for (var i = 0; i < parameters.Count; i++)
            {
                var argument = type.TypeArguments[i];
                var filled = new BoundTypeIdentity.TypeParameter(declared.Module.Name, name, parameters[i]);
                foreach (var parameter in ParametersIn(argument).Distinct())
                    _edges.Add(new Edge(parameter, filled, type, argument, site));
                if (_written.Contains(filled))
                    Walk(argument, site);
            }
        }
    }

    private static IEnumerable<BoundTypeIdentity.TypeParameter> ParametersIn(BoundType type) =>
        type.Identity is BoundTypeIdentity.TypeParameter parameter
            ? [parameter]
            : type.TypeArguments.SelectMany(ParametersIn);

    private static IEnumerable<Member> MembersOf(ModuleDecl module, AstNode declaration)
    {
        switch (declaration)
        {
            case ShapeDecl shape:
                return shape.Fields.Select(field => new Member(module.Name, shape.Name, $"Field '{field.Name}'", field.Type));
            case EntityDecl entity:
                return entity.Fields.Select(field => new Member(module.Name, entity.Name, $"Field '{field.Name}'", field.Type));
            case UnionDecl union:
                return union.Variants
                    .SelectMany(variant => variant.Fields.Select(field =>
                        new Member(module.Name, union.Name, $"Field '{field.Name}' of case '{variant.Name}'", field.Type)))
                    .Concat(union.TypeCases.Select(typeCase =>
                        new Member(module.Name, union.Name, $"Case '{typeCase.Format()}'", typeCase)));
            default:
                return [];
        }
    }

    private static (string Name, IReadOnlyList<string> Parameters)? SignatureOf(AstNode declaration) => declaration switch
    {
        ShapeDecl shape => (shape.Name, shape.TypeParams),
        EntityDecl entity => (entity.Name, entity.TypeParams),
        UnionDecl union => (union.Name, union.TypeParams),
        _ => null,
    };
}
