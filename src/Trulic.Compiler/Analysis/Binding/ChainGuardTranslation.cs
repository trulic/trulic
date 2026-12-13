using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Analysis.Binding;

internal static class ChainGuardTranslation
{
    public const string FactRoot = "\u0001fact";

    public const string StateRoot = "\u0001state";

    public static AstNode? Translate(
        AstNode guard, IReadOnlyDictionary<string, string?> from, IReadOnlyDictionary<string, string?> to)
    {
        var heads = new HashSet<string>(System.StringComparer.Ordinal);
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
        return reader.Read(guard);
    }

    private sealed class Reader(IReadOnlyDictionary<string, string?> from, IReadOnlyDictionary<string, string?> to)
    {
        public AstNode? Read(AstNode node)
        {
            var heads = new HashSet<string>(System.StringComparer.Ordinal);
            FreeIdentifiers.CollectHeads(node, heads);
            if (!heads.Any(name => from.ContainsKey(name) || to.ContainsKey(name)))
                return node;
            if (PathOf(node) is { } path)
                return path.Length == 0 ? null : Spell(path, node.Location);
            switch (node)
            {
                case BinaryExpr b:
                    return Read(b.Left) is { } left && Read(b.Right) is { } right
                        ? b with { Left = left, Right = right }
                        : null;
                case UnaryExpr u:
                    return Read(u.Operand) is { } operand ? u with { Operand = operand } : null;
                case SomeExpr some:
                    return Read(some.Value) is { } value ? some with { Value = value } : null;
                case IndexExpr index:
                    return Read(index.Collection) is { } collection && Read(index.Index) is { } at
                        ? index with { Collection = collection, Index = at }
                        : null;
                case MemberAccessExpr member:
                    return Read(member.Object) is { } receiver ? member with { Object = receiver } : null;
                case CallExpr call:
                {
                    if (Read(call.Target) is not { } target)
                        return null;
                    var arguments = new List<AstNode>(call.Arguments.Count);
                    foreach (var argument in call.Arguments)
                    {
                        if (Read(argument) is not { } read)
                            return null;
                        arguments.Add(read);
                    }
                    return call with { Target = target, Arguments = arguments };
                }
                default:
                    return null;
            }
        }

        private string? PathOf(AstNode node)
        {
            var members = new List<string>();
            var current = node;
            while (current is MemberAccessExpr member)
            {
                members.Insert(0, member.MemberName);
                current = member.Object;
            }
            string head;
            switch (current)
            {
                case IdentifierExpr id:
                    head = id.Name;
                    break;
                case QualifiedIdentifierExpr q when q.Parts.Count > 0:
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

        private AstNode? Spell(string path, SourceLocation location)
        {
            string? best = null;
            string? bestPath = null;
            foreach (var pair in to)
            {
                var (name, candidate) = (pair.Key, pair.Value);
                if (candidate is null)
                    continue;
                if ((path == candidate || path.StartsWith(candidate + ".", System.StringComparison.Ordinal))
                    && (bestPath is null || candidate.Length > bestPath.Length))
                {
                    best = name;
                    bestPath = candidate;
                }
            }
            if (best is null)
                return null;
            AstNode spelled = new IdentifierExpr(best, location);
            if (path.Length > bestPath!.Length)
                foreach (var member in path.Substring(bestPath.Length + 1).Split('.'))
                    spelled = new MemberAccessExpr(spelled, member, location);
            return spelled;
        }
    }
}
