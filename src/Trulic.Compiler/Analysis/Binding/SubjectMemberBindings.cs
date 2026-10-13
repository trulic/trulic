using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis.Binding;

internal sealed class SubjectMemberBindings
{
    public static ISet<string> FieldNames(TypeRef? subject, ModuleAnalysis analysis) =>
        new HashSet<string>(FieldTypes(subject, analysis).Keys, StringComparer.Ordinal);

    public static IReadOnlyDictionary<string, TypeRef> FieldTypes(TypeRef? subject, ModuleAnalysis analysis)
    {
        var bound = subject is null ? null : analysis.BindType(subject);
        var declaration = bound is not null
            ? analysis.ResolvedDeclarationOf(bound)
            : null;
        var fields = declaration?.Declaration switch
        {
            ShapeDecl shape => shape.Fields,
            EntityDecl entity => entity.Fields,
            TraitDecl trait => trait.Fields,
            _ => null,
        };
        return (fields ?? Enumerable.Empty<FieldDecl>())
            .GroupBy(field => field.Name, StringComparer.Ordinal)
            .Where(group => group.Count() == 1)
            .ToDictionary(
                group => group.Key,
                group => bound is not null
                    ? analysis.MemberTypeOf(bound, group.Key)?.Type ?? group.Single().Type
                    : group.Single().Type,
                StringComparer.Ordinal);
    }

    private readonly ISet<NodeKey> _nodes;
    private readonly ISet<NodeKey> _lexicalNodes;

    private SubjectMemberBindings(ISet<NodeKey> nodes, ISet<NodeKey> lexicalNodes)
    {
        _nodes = nodes;
        _lexicalNodes = lexicalNodes;
    }

    public static SubjectMemberBindings Collect(
        AstNode root,
        ISet<string> subjectFields,
        ModuleAnalysis analysis)
    {
        var sites = BoundSites.Collect(
            root,
            new Dictionary<string, string>(StringComparer.Ordinal),
            analysis,
            Array.Empty<PathGuard>(),
            static node => node is IdentifierExpr or QualifiedIdentifierExpr);
        return new SubjectMemberBindings(
            new HashSet<NodeKey>(sites
            .Where(site => HeadOf(site.Node) is { } head
                && subjectFields.Contains(head)
                && !site.Binders.Contains(head))
            .Select(site => NodeKey.Of(site.Node))),
            new HashSet<NodeKey>(sites
                .Where(site => HeadOf(site.Node) is { } head && site.Binders.Contains(head))
                .Select(site => NodeKey.Of(site.Node))));
    }

    public bool Contains(AstNode node) => _nodes.Contains(NodeKey.Of(node));

    public bool IsLexicallyBound(AstNode node) => _lexicalNodes.Contains(NodeKey.Of(node));

    private static string? HeadOf(AstNode node) => node switch
    {
        IdentifierExpr identifier => identifier.Name,
        QualifiedIdentifierExpr { Parts.Count: > 0 } qualified => qualified.Parts[0],
        _ => null,
    };

    private readonly record struct NodeKey(
        Type Type,
        SourceLocation Location,
        SourceLocation? End,
        string Head)
    {
        public static NodeKey Of(AstNode node) =>
            new(node.GetType(), node.Location, node.End, HeadOf(node) ?? string.Empty);
    }
}
