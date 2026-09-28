using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis.Binding;

internal sealed class SubjectMemberBindings
{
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
