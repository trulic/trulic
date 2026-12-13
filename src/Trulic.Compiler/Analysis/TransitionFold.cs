using System.Collections.Immutable;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis;

/// <summary>How each decorating <c>transitions on</c> block of a set of modules folds into the block of the union it
/// decorates, read from the blocks as written. A union whose block is already folded has no entry.</summary>
public sealed class TransitionFold
{
    /// <summary>A union whose block one or more shapes or entities decorate, with each decorating block in the order
    /// the modules declare them.</summary>
    public sealed record Union(UnionDecl Decl, ImmutableArray<Decoration> Decorations);

    /// <summary>A decorating block. A refused block takes over no transition, and the fold drops it.</summary>
    public sealed record Decoration(
        TransitionOwnership.Governor Governor, TransitionsBlock Block, bool Refused, ImmutableArray<LentTransition> Transitions)
    {
        /// <summary>The name of <paramref name="lent"/> among the transitions the block takes over, as
        /// <see cref="TransitionChains.OverloadName"/> spells the name of an overload.</summary>
        public string NameOf(LentTransition lent) =>
            Transitions.Count(other => other.Declared.Name == lent.Declared.Name) > 1
                ? $"{lent.Declared.Name}_{lent.Index}"
                : lent.Declared.Name;
    }

    /// <summary>A transition of the union's block that is not a creation: its index in that block, its index among the
    /// transitions the decorating block takes over, and the entry the decorating block writes for it, if any.</summary>
    public sealed record LentTransition(int At, int Index, TransitionEntry Declared, TransitionEntry? Decoration);

    private readonly Dictionary<AstNode, Decoration> _byHost;

    internal TransitionFold(ImmutableArray<Union> unions)
    {
        Unions = unions;
        _byHost = new Dictionary<AstNode, Decoration>(ReferenceComparer.Instance);
        foreach (var decoration in unions.SelectMany(union => union.Decorations))
            _byHost[decoration.Governor.Host] = decoration;
    }

    public ImmutableArray<Union> Unions { get; }

    /// <summary>The decorating block of <paramref name="host"/>, a shape or an entity of the modules, if it folds.</summary>
    public Decoration? Of(AstNode host) => _byHost.TryGetValue(host, out var decoration) ? decoration : null;

    internal static ImmutableArray<LentTransition> LentTransitions(TransitionsBlock graph, TransitionsBlock block)
    {
        var lent = ImmutableArray.CreateBuilder<LentTransition>();
        for (var at = 0; at < graph.Entries.Count; at++)
        {
            var declared = graph.Entries[at];
            if (!declared.IsCreation)
                lent.Add(new LentTransition(at, lent.Count, declared,
                    block.Entries.FirstOrDefault(e => e.Name == declared.Name && e.Clauses is not null)));
        }
        return lent.ToImmutable();
    }

    private sealed class ReferenceComparer : IEqualityComparer<AstNode>
    {
        public static readonly ReferenceComparer Instance = new();
        public bool Equals(AstNode? x, AstNode? y) => ReferenceEquals(x, y);
        public int GetHashCode(AstNode obj) => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj);
    }
}
