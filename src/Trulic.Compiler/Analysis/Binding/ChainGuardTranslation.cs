using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Analysis.Binding;

internal static class ChainGuardTranslation
{
    public const string FactRoot = "\u0001fact";

    public const string StateRoot = "\u0001state";

    public static SyntaxView? Translate(
        SyntaxView guard, IReadOnlyDictionary<string, string?> from, IReadOnlyDictionary<string, string?> to)
    {
        var heads = new HashSet<string>(StringComparer.Ordinal);
        FreeIdentifiers.CollectHeads(guard, heads);
        bool Relevant(string name) => from.ContainsKey(name) || to.ContainsKey(name);
        if (!heads.Any(Relevant))
            return guard;
        // Every name it reads means the same on both arrows: nothing to map.
        if (heads.Where(Relevant).All(name =>
                from.TryGetValue(name, out var before) && before is not null
                && to.TryGetValue(name, out var after) && after == before))
            return guard;
        var reader = new Reader(from, to);
        var rewritten = reader.Read(guard.Node);
        if (rewritten is null)
            return null;
        return ReferenceEquals(rewritten, guard.Node.Green) ? guard : Wrap(rewritten);
    }

    private sealed class Reader(IReadOnlyDictionary<string, string?> from, IReadOnlyDictionary<string, string?> to)
    {
        public GreenNode? Read(SyntaxNode node)
        {
            if (node.Kind == SyntaxKind.ArgumentList)
                return RewriteChildren(node);
            var view = SyntaxView.Of(node);
            if (view is not null)
            {
                var heads = new HashSet<string>(StringComparer.Ordinal);
                FreeIdentifiers.CollectHeads(view, heads);
                if (!heads.Any(name => from.ContainsKey(name) || to.ContainsKey(name)))
                    return node.Green;
                if (node.Kind != SyntaxKind.ParenthesizedExpression && PathOf(view) is { } path)
                    return path.Length == 0
                        ? null
                        : SpellGreen(path, node.FirstToken()?.Green.Leading, node.LastToken()?.Green.Trailing);
            }
            switch (node.Kind)
            {
                case SyntaxKind.ParenthesizedExpression:
                case SyntaxKind.BinaryExpression:
                case SyntaxKind.UnaryExpression:
                case SyntaxKind.SomeExpression:
                case SyntaxKind.IndexExpression:
                case SyntaxKind.MemberAccessExpression:
                case SyntaxKind.CallExpression:
                    return RewriteChildren(node);
                default:
                    return null;
            }
        }

        private GreenNode? RewriteChildren(SyntaxNode node)
        {
            var children = node.ChildrenArray;
            GreenElement[]? updated = null;
            for (var i = 0; i < children.Length; i++)
            {
                if (children[i] is not SyntaxNode childNode)
                    continue;
                var rewritten = Read(childNode);
                if (rewritten is null)
                    return null;
                if (ReferenceEquals(rewritten, childNode.Green))
                    continue;
                if (updated is null)
                {
                    updated = new GreenElement[children.Length];
                    for (var j = 0; j < children.Length; j++)
                        updated[j] = children[j].GreenElement;
                }
                updated[i] = rewritten;
            }
            return updated is null ? node.Green : new GreenNode(node.Kind, updated);
        }

        private string? PathOf(SyntaxView node)
        {
            var members = new List<string>();
            var current = Unwrap(node);
            while (current is MemberAccessExpressionSyntax { Object: { } obj, MemberName: { } memberName })
            {
                members.Insert(0, memberName);
                current = Unwrap(obj);
            }
            string head;
            switch (current)
            {
                case NameExpressionSyntax { Name: { } id }:
                    head = id;
                    break;
                case QualifiedNameExpressionSyntax q when q.Parts.Count > 0:
                    head = q.Parts[0];
                    members.InsertRange(0, q.Parts.Skip(1));
                    break;
                default:
                    return null;
            }
            if (!from.TryGetValue(head, out var root))
            {
                return to.ContainsKey(head) ? "" : null;
            }
            if (root is null)
                return "";
            return members.Count == 0 ? root : root + "." + string.Join(".", members);
        }

        private static SyntaxView? Unwrap(SyntaxView? node)
        {
            while (node is ParenthesizedExpressionSyntax paren)
                node = paren.Expression;
            return node;
        }

        private GreenNode? SpellGreen(string path, GreenTrivia[]? leading, GreenTrivia[]? trailing)
        {
            string? best = null;
            string? bestPath = null;
            foreach (var pair in to)
            {
                var (name, candidate) = (pair.Key, pair.Value);
                if (candidate is null)
                    continue;
                if ((path == candidate || path.StartsWith(candidate + ".", StringComparison.Ordinal))
                    && (bestPath is null || candidate.Length > bestPath.Length))
                {
                    best = name;
                    bestPath = candidate;
                }
            }
            if (best is null)
                return null;
            if (path.Length == bestPath!.Length)
                return new GreenNode(SyntaxKind.NameExpression, [MakeIdentToken(best, leading, trailing)]);
            var members = path.Substring(bestPath.Length + 1).Split('.');
            GreenNode current = new(SyntaxKind.NameExpression, [MakeIdentToken(best, leading, null)]);
            for (var i = 0; i < members.Length; i++)
            {
                var isLast = i == members.Length - 1;
                var dot = new GreenToken(TokenKind.Dot, ".", ".", null, null);
                current = new GreenNode(
                    SyntaxKind.MemberAccessExpression,
                    [current, dot, MakeIdentToken(members[i], null, isLast ? trailing : null)]);
            }
            return current;
        }
    }

    private static GreenToken MakeIdentToken(string name, GreenTrivia[]? leading, GreenTrivia[]? trailing) =>
        new(name.Length > 0 && char.IsUpper(name[0]) ? TokenKind.TypeIdentifier : TokenKind.Identifier, name, name, leading, trailing);

    private static SyntaxView Wrap(GreenNode green)
    {
        var sb = new StringBuilder(green.FullWidth);
        green.WriteTo(sb, leading: true, trailing: true);
        var tree = new SyntaxTree(sb.ToString(), green, []);
        return SyntaxView.Of(tree.Root)!;
    }
}
