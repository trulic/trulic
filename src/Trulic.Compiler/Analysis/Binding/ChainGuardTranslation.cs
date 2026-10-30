using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis.Binding;

/// <summary>
/// Reads a guard of one transition arrow on another arrow of its chain (#744;
/// Codex 4397704914 on d6450973). An arrow runs only where the earlier arrows'
/// guards failed, so its roots are analysed under their negations. But each
/// arrow, and each member of a fact group, binds its own names from its own
/// patterns: <c>Reading { First: a, Second: b }</c> above
/// <c>Reading { First: b, Second: a }</c> calls one field <c>a</c> in the
/// first and <c>b</c> in the second. A name is mapped to the path into the
/// fact or the state it reads, then to the name the later arrow gives that
/// path (or a name and the members past it). A guard that reads a name the
/// later arrow has no path for, a field or parameter a later binder hides,
/// or a form this reader does not map is left out: dropping a guard narrows
/// less, which can only report more.
/// </summary>
internal static class ChainGuardTranslation
{
    /// <summary>The root of a path into the fact a member takes.</summary>
    public const string FactRoot = "\u0001fact";

    /// <summary>The root of a path into the state an arrow leaves; a source
    /// pattern's case follows it, so two cases' same-named fields differ.</summary>
    public const string StateRoot = "\u0001state";

    /// <summary>
    /// <paramref name="guard"/>, written where <paramref name="from"/> gives
    /// the path each pattern-bound name reads, as it reads where
    /// <paramref name="to"/> does; null where it cannot be said there.
    /// </summary>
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
                    // A name bound here, or one that binds names (a lambda, a
                    // `match`), or any form this reader does not map.
                    return null;
            }
        }

        /// <summary>The path <paramref name="node"/> reads when it is a name
        /// the earlier arrow bound, or a member path off one; empty when it
        /// starts at a name with no path there or one the later arrow binds
        /// alone; null when it is no such path.</summary>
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
                // Not bound by the earlier arrow: a field, a parameter or a
                // function name. Kept unless the later arrow hides it.
                return to.ContainsKey(head) ? "" : null;
            }
            if (root is null)
                return "";
            return members.Count == 0 ? root : root + "." + string.Join(".", members);
        }

        /// <summary>The later arrow's spelling of <paramref name="path"/>: the
        /// name bound to its longest prefix, then the members past it.</summary>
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
