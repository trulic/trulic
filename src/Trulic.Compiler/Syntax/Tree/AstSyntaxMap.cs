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
    /// holds the token there. A node starts where the Ast puts its location: after its leading doc comment
    /// and tags, and inside the parentheses on its left edge. Each pass looks only below the syntax of the
    /// nearest written ancestor, and an outer node before an inner one. An Ast node that neither pass
    /// matches maps to the node with its exact span, or else to the innermost node that holds the token at
    /// its location, or else to its parent's node; it is desugared when that pair is a known desugaring,
    /// and unmapped otherwise. The tree is indexed once and each pass hands the nearest written ancestor
    /// down, so a match is a lookup and the build is linear in the size of the two trees.</summary>
    internal static AstSyntaxMap Build(ModuleDecl module, SyntaxTree tree)
    {
        var map = new AstSyntaxMap();
        var index = new SpanIndex(tree);

        var order = new List<(AstNode Node, AstNode? Parent)>();
        Collect(module, order);

        // The syntax of the nearest written ancestor, for each node of the pass so far.
        var regions = new Dictionary<AstNode, SyntaxNode>(RejectionSites.ReferenceComparer<AstNode>.Instance);
        SyntaxNode Region(AstNode node, AstNode? parent)
        {
            var region = parent is null
                ? tree.Root
                : !map._desugared.Contains(parent) && map._nodes.TryGetValue(parent, out var syntax) ? syntax : regions[parent];
            regions[node] = region;
            return region;
        }

        foreach (var (node, parent) in order)
        {
            var region = Region(node, parent);
            if (node.End is { } end && index.Exact.TryGetValue((node.Location, end), out var exact)
                && map.FirstFree(exact, node, region, index) is { } match)
                map.Add(node, match);
        }

        regions.Clear();
        foreach (var (node, parent) in order)
        {
            var region = Region(node, parent);
            if (map._nodes.ContainsKey(node))
                continue;
            var match = index.Starts.TryGetValue(node.Location, out var starting)
                ? map.FirstFree(starting, node, region, index)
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
                    ? exact.Nodes.FirstOrDefault(c => index.Within(c, region))
                    : null)
                ?? (token is not null
                    ? Holders(token, region).First()
                    : parent is not null && map._nodes.TryGetValue(parent, out var parentNode) ? parentNode : region);
            if (!AstSyntaxKinds.IsKnownDesugaring(node, origin.Kind))
                continue;
            map._nodes[node] = origin;
            map._desugared.Add(node);
        }

        return map;
    }

    private bool Free(AstNode node, SyntaxNode candidate) =>
        !_asts.ContainsKey(candidate) && AstSyntaxKinds.Allows(node, candidate.Kind);

    /// <summary>The first free node of <paramref name="candidates"/> inside <paramref name="region"/>. A taken
    /// node stays taken, so the candidates skip the ones taken at their front once.</summary>
    private SyntaxNode? FirstFree(Candidates candidates, AstNode node, SyntaxNode region, SpanIndex index)
    {
        var nodes = candidates.Nodes;
        while (candidates.Taken < nodes.Count && _asts.ContainsKey(nodes[candidates.Taken]))
            candidates.Taken++;
        for (var i = candidates.Taken; i < nodes.Count; i++)
            if (Free(node, nodes[i]) && index.Within(nodes[i], region))
                return nodes[i];
        return null;
    }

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

    // Iterative, so a long chain cannot overflow the stack; a node shared by two parents counts under the
    // first, as a recursive walk would.
    private static void Collect(AstNode root, List<(AstNode, AstNode?)> order)
    {
        var seen = new HashSet<AstNode>(RejectionSites.ReferenceComparer<AstNode>.Instance);
        var stack = new Stack<(AstNode Node, AstNode? Parent)>();
        stack.Push((root, null));
        while (stack.Count > 0)
        {
            var (node, parent) = stack.Pop();
            if (!seen.Add(node))
                continue;
            order.Add((node, parent));
            var children = Children(node);
            for (var i = children.Count - 1; i >= 0; i--)
                stack.Push((children[i], node));
        }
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

    /// <summary>Syntax nodes at one place, outer nodes first.</summary>
    private sealed class Candidates
    {
        public List<SyntaxNode> Nodes { get; } = [];

        /// <summary>How many nodes at the front an Ast node has taken.</summary>
        public int Taken { get; set; }
    }

    /// <summary>The start and end of each node of a tree, computed in one walk, with the nodes that start at
    /// each place and the nodes with each exact span. A node is indexed at its first token and, when the
    /// Ast puts its location elsewhere, at that place too.</summary>
    private sealed class SpanIndex
    {
        private readonly SyntaxTree _tree;
        private readonly Dictionary<SyntaxNode, (int Pre, int Last)> _order = new();
        private int _next;

        public SpanIndex(SyntaxTree tree)
        {
            _tree = tree;
            Visit(tree.Root);
            foreach (var candidates in Starts.Values)
                candidates.Nodes.Reverse();
            foreach (var candidates in Exact.Values)
                candidates.Nodes.Reverse();
        }

        public Dictionary<SourceLocation, Candidates> Starts { get; } = new();

        public Dictionary<(SourceLocation Start, SourceLocation End), Candidates> Exact { get; } = new();

        public Dictionary<SourceLocation, SyntaxToken> Tokens { get; } = new();

        public bool Within(SyntaxNode node, SyntaxNode region)
        {
            var (pre, _) = _order[node];
            var (first, last) = _order[region];
            return pre >= first && pre <= last;
        }

        // Walks with a stack of its own, so a long chain cannot overflow the thread's stack. Adds each node
        // after its children, so the lists hold inner nodes first until the constructor reverses them.
        private void Visit(SyntaxNode root)
        {
            var stack = new Stack<Frame>();
            stack.Push(new Frame(root, _next++));
            while (stack.Count > 0)
            {
                var frame = stack.Peek();
                if (frame.Next < frame.Children.Count)
                {
                    var element = frame.Children[frame.Next];
                    if (element is SyntaxNode child)
                    {
                        stack.Push(new Frame(child, _next++));
                        continue;
                    }
                    frame.Spans[frame.Next++] = Token((SyntaxToken)element);
                    continue;
                }
                stack.Pop();
                var span = Finish(frame);
                if (stack.Count > 0)
                {
                    var parent = stack.Peek();
                    parent.Spans[parent.Next++] = span;
                }
            }
        }

        // `Left` is the start of the node's left edge with the parentheses on it removed.
        private Span? Finish(Frame frame)
        {
            var (node, children, spans) = (frame.Node, frame.Children, frame.Spans);
            _order[node] = (frame.Pre, _next - 1);

            var first = 0;
            while (first < spans.Length && spans[first] is null)
                first++;
            if (first == spans.Length)
                return null;
            var last = spans.Length - 1;
            while (spans[last] is null)
                last--;
            var start = spans[first]!.Value.Start;
            var end = spans[last]!.Value.End;
            var left = node.Kind == SyntaxKind.ParenthesizedExpression && first + 1 < spans.Length && spans[first + 1] is { } inside
                ? inside.Left
                : spans[first]!.Value.Left;

            var written = first;
            while (written < children.Count && children[written] is SyntaxNode { Kind: SyntaxKind.DocComment or SyntaxKind.TagApplication })
            {
                written++;
                while (written < children.Count && children[written] is SyntaxToken { Kind: TokenKind.Newline })
                    written++;
            }
            var located = written < spans.Length && spans[written] is { } at ? at.Left : start;

            Add(Starts, start, node);
            Add(Exact, (start, end), node);
            if (!Equals(located, start))
            {
                Add(Starts, located, node);
                Add(Exact, (located, end), node);
            }
            return new Span(start, end, left);
        }

        private Span Token(SyntaxToken token)
        {
            var span = token.Span;
            var start = _tree.GetLocation(span.Start);
            Tokens[start] = token;
            return new Span(start, _tree.GetLocation(span.End), start);
        }

        private static void Add<TKey>(Dictionary<TKey, Candidates> lists, TKey key, SyntaxNode node)
        {
            if (!lists.TryGetValue(key, out var list))
                lists[key] = list = new Candidates();
            list.Nodes.Add(node);
        }

        private readonly record struct Span(SourceLocation Start, SourceLocation End, SourceLocation Left);

        private sealed class Frame(SyntaxNode node, int pre)
        {
            public SyntaxNode Node { get; } = node;

            public int Pre { get; } = pre;

            public IReadOnlyList<SyntaxElement> Children { get; } = node.Children;

            public Span?[] Spans { get; } = new Span?[node.Children.Count];

            public int Next { get; set; }
        }
    }
}
