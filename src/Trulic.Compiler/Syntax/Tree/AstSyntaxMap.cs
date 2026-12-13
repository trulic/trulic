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
    /// <see cref="IsDesugared"/>, the node the parser derived it from. Null for a node that matches no
    /// syntax and no known desugaring (<see cref="AstSyntaxKinds.IsKnownDesugaring"/>).</summary>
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
    /// neither pass matches maps to the node with its exact span, or else to the innermost node that holds
    /// the token at its location, or else to its parent's node; it is desugared when that pair is a known
    /// desugaring, and unmapped otherwise. The tree is indexed once by span, so the first pass is linear in
    /// the size of the two trees.</summary>
    internal static AstSyntaxMap Build(ModuleDecl module, SyntaxTree tree)
    {
        var map = new AstSyntaxMap();
        var index = new SpanIndex(tree);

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
            if (node.End is not { } end || !index.Exact.TryGetValue((node.Location, end), out var exact))
                continue;
            var region = RegionOf(node);
            var match = exact.FirstOrDefault(c => map.Free(node, c) && index.Within(c, region));
            if (match is not null)
                map.Add(node, match);
        }

        foreach (var (node, _) in order)
        {
            if (map._nodes.ContainsKey(node))
                continue;
            var region = RegionOf(node);
            var match = index.Starts.TryGetValue(node.Location, out var starting)
                ? starting.FirstOrDefault(c => map.Free(node, c) && index.Within(c, region))
                : null;
            index.Tokens.TryGetValue(node.Location, out var token);
            if (match is null && token is not null)
                match = Holders(token, region).LastOrDefault(c => map.Free(node, c));
            if (match is not null)
            {
                map.Add(node, match);
                continue;
            }
            var origin = (node.End is { } end && index.Exact.TryGetValue((node.Location, end), out var exact)
                    ? exact.FirstOrDefault(c => index.Within(c, region))
                    : null)
                ?? (token is not null ? Holders(token, region).First() : ParentNode(node) ?? region);
            if (!AstSyntaxKinds.IsKnownDesugaring(node, origin.Kind))
                continue;
            map._nodes[node] = origin;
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

    /// <summary>The start and end of each node of a tree, computed in one walk, with the nodes that start at
    /// each place and the nodes with each exact span, outer nodes first.</summary>
    private sealed class SpanIndex
    {
        private readonly SyntaxTree _tree;
        private readonly Dictionary<SyntaxNode, (int Pre, int Last)> _order = new();
        private int _next;

        public SpanIndex(SyntaxTree tree)
        {
            _tree = tree;
            Visit(tree.Root);
            foreach (var nodes in Starts.Values)
                nodes.Reverse();
            foreach (var nodes in Exact.Values)
                nodes.Reverse();
        }

        public Dictionary<SourceLocation, List<SyntaxNode>> Starts { get; } = new();

        public Dictionary<(SourceLocation Start, SourceLocation End), List<SyntaxNode>> Exact { get; } = new();

        public Dictionary<SourceLocation, SyntaxToken> Tokens { get; } = new();

        public bool Within(SyntaxNode node, SyntaxNode region)
        {
            var (pre, _) = _order[node];
            var (first, last) = _order[region];
            return pre >= first && pre <= last;
        }

        // Adds each node after its children, so the lists hold inner nodes first until the constructor
        // reverses them.
        private (SourceLocation Start, SourceLocation End)? Visit(SyntaxNode node)
        {
            var pre = _next++;
            SourceLocation? start = null;
            SourceLocation? end = null;
            foreach (var child in node.Children)
            {
                var span = child is SyntaxNode inner ? Visit(inner) : Token((SyntaxToken)child);
                if (span is { } s)
                {
                    start ??= s.Start;
                    end = s.End;
                }
            }
            _order[node] = (pre, _next - 1);
            if (start is null || end is null)
                return null;
            Add(Starts, start, node);
            Add(Exact, (start, end), node);
            return (start, end);
        }

        private (SourceLocation Start, SourceLocation End) Token(SyntaxToken token)
        {
            var span = token.Span;
            var start = _tree.GetLocation(span.Start);
            Tokens[start] = token;
            return (start, _tree.GetLocation(span.End));
        }

        private static void Add<TKey>(Dictionary<TKey, List<SyntaxNode>> lists, TKey key, SyntaxNode node)
        {
            if (!lists.TryGetValue(key, out var list))
                lists[key] = list = [];
            list.Add(node);
        }
    }
}
