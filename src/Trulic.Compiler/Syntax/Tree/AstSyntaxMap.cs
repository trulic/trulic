using System.Collections;
using System.Collections.Concurrent;
using System.Reflection;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Syntax.Tree;

/// <summary>Links each Ast node of a module to the node of the lossless tree that the same parse wrote for
/// it, so a reader can move to the tree while the core still keys on the Ast (ADR 0051). Ast nodes are
/// keyed by reference: two equal records at two places are two nodes.</summary>
internal sealed class AstSyntaxMap
{
    private static readonly ConcurrentDictionary<Type, PropertyInfo[]> ChildProperties = new();

    private readonly Dictionary<AstNode, SyntaxNode> _nodes = new(RejectionSites.ReferenceComparer<AstNode>.Instance);
    private readonly HashSet<AstNode> _desugared = new(RejectionSites.ReferenceComparer<AstNode>.Instance);
    private readonly Dictionary<SyntaxNode, AstNode> _asts = new();

    private AstSyntaxMap()
    {
    }

    /// <summary>The syntax node <paramref name="node"/> was parsed from. For a node that
    /// <see cref="IsDesugared"/>, the node the parser derived it from.</summary>
    public SyntaxNode? NodeOf(AstNode node) => _nodes.TryGetValue(node, out var syntax) ? syntax : null;

    /// <summary>The Ast node written as <paramref name="node"/>, or null when no Ast node has it as its own
    /// syntax.</summary>
    public AstNode? AstOf(SyntaxNode node) => _asts.TryGetValue(node, out var ast) ? ast : null;

    /// <summary>True when <paramref name="node"/> has no syntax node of its own: the parser made it up from
    /// the syntax of <see cref="NodeOf"/>, as it lowers an <c>is { f: v }</c> entry to <c>f == v</c>, or
    /// it stands for a token of that node, as the binder name of <c>Circle c</c>.</summary>
    public bool IsDesugared(AstNode node) => _desugared.Contains(node);

    /// <summary>Matches in two passes. The first takes only a node of an allowed kind with the Ast node's
    /// exact start and end, so a node the parser made up at the same place never takes a written node's
    /// syntax. The second takes a node of an allowed kind that starts at the Ast node, or else one that
    /// holds the token there (a declaration's location skips its doc comment). Each pass looks only below
    /// the syntax of the nearest written ancestor, and an outer node before an inner one. An Ast node that
    /// neither pass matches is desugared: it maps to the node with its exact span, or else to the
    /// innermost node that holds the token at its location, or else to its parent's node.</summary>
    internal static AstSyntaxMap Build(ModuleDecl module, SyntaxTree tree)
    {
        var map = new AstSyntaxMap();
        var starts = new Dictionary<SourceLocation, List<SyntaxNode>>();
        foreach (var node in tree.Root.DescendantNodesAndSelf())
        {
            if (!starts.TryGetValue(node.Location, out var list))
                starts[node.Location] = list = [];
            list.Add(node);
        }
        var tokens = new Dictionary<SourceLocation, SyntaxToken>();
        foreach (var token in tree.Root.DescendantTokens())
            tokens[token.Location] = token;

        var order = new List<(AstNode Node, AstNode? Parent)>();
        Collect(module, null, order, new HashSet<AstNode>(RejectionSites.ReferenceComparer<AstNode>.Instance));
        var parents = new Dictionary<AstNode, AstNode?>(RejectionSites.ReferenceComparer<AstNode>.Instance);
        foreach (var (node, parent) in order)
            parents[node] = parent;

        SyntaxNode RegionOf(AstNode node)
        {
            for (var parent = parents[node]; parent is not null; parent = parents[parent])
                if (!map._desugared.Contains(parent) && map._nodes.TryGetValue(parent, out var syntax))
                    return syntax;
            return tree.Root;
        }

        SyntaxNode? ParentNode(AstNode node) =>
            parents[node] is { } parent && map._nodes.TryGetValue(parent, out var syntax) ? syntax : null;

        foreach (var (node, _) in order)
        {
            if (node.End is not { } end || !starts.TryGetValue(node.Location, out var candidates))
                continue;
            var region = RegionOf(node);
            var match = candidates.FirstOrDefault(c =>
                map.Free(node, c) && Equals(c.EndLocation, end) && Within(c, region));
            if (match is not null)
                map.Add(node, match);
        }

        foreach (var (node, _) in order)
        {
            if (map._nodes.ContainsKey(node))
                continue;
            var region = RegionOf(node);
            var match = starts.TryGetValue(node.Location, out var candidates)
                ? candidates.FirstOrDefault(c => map.Free(node, c) && Within(c, region))
                : null;
            tokens.TryGetValue(node.Location, out var token);
            if (match is null && token is not null)
                match = Holders(token, region).LastOrDefault(c => map.Free(node, c));
            if (match is not null)
            {
                map.Add(node, match);
                continue;
            }
            map._nodes[node] = (node.End is { } end && candidates is not null
                    ? candidates.FirstOrDefault(c => Equals(c.EndLocation, end) && Within(c, region))
                    : null)
                ?? (token is not null ? Holders(token, region).First() : ParentNode(node) ?? region);
            map._desugared.Add(node);
        }

        return map;
    }

    private bool Free(AstNode node, SyntaxNode candidate) =>
        !_asts.ContainsKey(candidate) && AstSyntaxKinds.Allows(node, candidate.Kind);

    private void Add(AstNode node, SyntaxNode syntax)
    {
        _nodes[node] = syntax;
        _asts[syntax] = node;
    }

    private static bool Within(SyntaxNode node, SyntaxNode region)
    {
        for (var n = node; n is not null; n = n.Parent)
            if (ReferenceEquals(n, region))
                return true;
        return false;
    }

    /// <summary>The nodes from the token's parent up to <paramref name="region"/>, inner first.</summary>
    private static IEnumerable<SyntaxNode> Holders(SyntaxToken token, SyntaxNode region)
    {
        for (var n = token.Parent; n is not null; n = n.Parent)
        {
            yield return n;
            if (ReferenceEquals(n, region))
                yield break;
        }
    }

    private static void Collect(AstNode node, AstNode? parent, List<(AstNode, AstNode?)> order, HashSet<AstNode> seen)
    {
        if (!seen.Add(node))
            return;
        order.Add((node, parent));
        foreach (var child in Children(node))
            Collect(child, node, order, seen);
    }

    private static List<AstNode> Children(AstNode node)
    {
        var children = new List<AstNode>();
        foreach (var property in ChildProperties.GetOrAdd(node.GetType(), PropertiesOf))
        {
            switch (property.GetValue(node))
            {
                case AstNode child:
                    children.Add(child);
                    break;
                case IEnumerable items and not string:
                    foreach (var item in items)
                        if (item is AstNode child)
                            children.Add(child);
                    break;
            }
        }
        return children;
    }

    // A record pattern's written fields come before the fields the parser splits them into
    // (`ConstructExpr.WrittenAssignments`), so each written field takes its own node first.
    private static PropertyInfo[] PropertiesOf(Type type) =>
        type.GetProperties(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
            .Where(p => p.CanRead && p.CanWrite && p.GetIndexParameters().Length == 0 && p.Name != "EqualityContract"
                && (typeof(AstNode).IsAssignableFrom(p.PropertyType) || typeof(IEnumerable).IsAssignableFrom(p.PropertyType))
                && p.PropertyType != typeof(string))
            .OrderBy(p => p.Name == nameof(ConstructExpr.WrittenAssignments) ? 0 : 1)
            .ThenBy(p => p.MetadataToken)
            .ToArray();
}
