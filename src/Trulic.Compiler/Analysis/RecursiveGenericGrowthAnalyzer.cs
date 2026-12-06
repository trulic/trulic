using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// Refuses a generic recursion that grows a type argument (#1576):
/// <c>Left: Option&lt;Node&lt;Wrap&lt;T&gt;&gt;&gt;</c> in <c>Node&lt;T&gt;</c>
/// reaches <c>Node&lt;Wrap&lt;Wrap&lt;T&gt;&gt;&gt;</c>, and so on. The boundary
/// writer (<see cref="CodeGen.WireFormWriter"/>) writes one method for each
/// closed type it meets, so it would never finish.
/// </summary>
/// <remarks>
/// The test is the expanding cycle of ECMA-335 §II.9.2, over the types the
/// writer writes: the members of a shape or an entity, the payloads and type
/// cases of a union, and the elements of an <c>Option</c>, a <c>List</c> and a
/// <c>Map</c>. Each type parameter is a node. A written type argument that
/// holds a parameter gives an edge from that parameter to the parameter it
/// fills, and the edge grows when the argument is more than the parameter
/// itself. A cycle through a growing edge gives types without end. A swap
/// (<c>Pair&lt;B, A&gt;</c>) or a fixed argument (<c>Node&lt;String&gt;</c>)
/// repeats a finite set. The writer writes an argument only where its
/// declaration writes that parameter, so only such an argument adds the types
/// inside it.
/// </remarks>
internal static class RecursiveGenericGrowthAnalyzer
{
    public static IEnumerable<Diagnostic> Analyze(ModuleDecl module, ModuleAnalysis analysis)
    {
        var graph = new Graph(analysis);
        foreach (var declaration in module.Declarations)
            graph.Add(module, declaration);
        var edges = graph.Close();
        var reported = new HashSet<Member>();
        foreach (var edge in edges)
        {
            if (!edge.Grows
                || !string.Equals(edge.Site.Module, module.Name, System.StringComparison.Ordinal)
                || reported.Contains(edge.Site)
                || !Reaches(edges, edge.To, edge.From))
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
        bool Grows,
        BoundType Instance,
        BoundType Argument,
        Member Site);

    private static bool Reaches(List<Edge> edges, BoundTypeIdentity.TypeParameter from, BoundTypeIdentity.TypeParameter to)
    {
        var seen = new HashSet<BoundTypeIdentity.TypeParameter> { from };
        var pending = new Queue<BoundTypeIdentity.TypeParameter>(seen);
        while (pending.Count > 0)
        {
            var node = pending.Dequeue();
            if (node == to)
                return true;
            foreach (var edge in edges)
                if (edge.From == node && seen.Add(edge.To))
                    pending.Enqueue(edge.To);
        }
        return false;
    }

    private sealed class Graph(ModuleAnalysis analysis)
    {
        private readonly List<(ModuleDecl Module, AstNode Declaration)> _declarations = [];
        private readonly HashSet<(string Module, string Name)> _seen = [];
        private readonly HashSet<BoundTypeIdentity.TypeParameter> _written = [];
        private readonly List<Edge> _edges = [];

        public void Add(ModuleDecl module, AstNode declaration)
        {
            if (ParametersOf(declaration) is { Count: > 0 } && _seen.Add((module.Name, NameOf(declaration))))
                _declarations.Add((module, declaration));
        }

        /// <summary>The edges, once the written parameters stop growing: a
        /// parameter found written adds the types inside its arguments.</summary>
        public List<Edge> Close()
        {
            int written;
            do
            {
                written = _written.Count;
                _edges.Clear();
                for (var i = 0; i < _declarations.Count; i++)
                    foreach (var member in MembersOf(_declarations[i].Module, _declarations[i].Declaration))
                        if (!string.IsNullOrEmpty(member.Type.Name)
                            && analysis.BindTypeIn(member.Type, member.Module) is { } type)
                            Walk(type, member);
            }
            while (_written.Count != written);
            return _edges;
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
                || ParametersOf(declared.Declaration) is not { } parameters
                || parameters.Count != type.TypeArguments.Count)
                return;
            Add(declared.Module, declared.Declaration);
            for (var i = 0; i < parameters.Count; i++)
            {
                var argument = type.TypeArguments[i];
                var filled = new BoundTypeIdentity.TypeParameter(declared.Module.Name, NameOf(declared.Declaration), parameters[i]);
                foreach (var parameter in ParametersIn(argument).Distinct())
                    _edges.Add(new Edge(parameter, filled, argument.Identity is not BoundTypeIdentity.TypeParameter, type, argument, site));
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

    private static IReadOnlyList<string>? ParametersOf(AstNode declaration) => declaration switch
    {
        ShapeDecl shape => shape.TypeParams,
        EntityDecl entity => entity.TypeParams,
        UnionDecl union => union.TypeParams,
        _ => null,
    };

    private static string NameOf(AstNode declaration) => declaration switch
    {
        ShapeDecl shape => shape.Name,
        EntityDecl entity => entity.Name,
        UnionDecl union => union.Name,
        _ => "",
    };
}
