using System.Collections.Immutable;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;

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
        TransitionOwnership.Governor Governor,
        TransitionsBlock Block,
        bool Refused,
        ImmutableArray<LentTransition> Transitions)
    {
        /// <summary>The union's <c>transitions</c> block that this block decorates.</summary>
        public TransitionsBlock UnionBlock => Governor.Union.Transitions!;

        /// <summary>The union's <c>init</c> state, or null when the union states none.</summary>
        public string? InitState => Refused ? null : UnionBlock.InitState;

        /// <summary>The capabilities of the union's block followed by any new capabilities of this block.</summary>
        public ImmutableArray<string> CapabilitiesInForce { get; init; } = [];

        /// <summary>Whether the union's block declares any rejection channel.</summary>
        public bool HasLentError { get; init; }

        /// <summary>The name of the error union the union's block rejects with, or empty string when unresolved, or null when none.</summary>
        public string? LentErrorUnion { get; init; }

        /// <summary>The declaring module of <see cref="LentErrorUnion"/>, if resolved.</summary>
        public string? LentErrorModule { get; init; }

        /// <summary>The name of <paramref name="lent"/> among the transitions the block takes over, as
        /// <see cref="TransitionChains.OverloadName"/> spells the name of an overload.</summary>
        public string NameOf(LentTransition lent) =>
            Transitions.Count(other => other.Declared.Name == lent.Declared.Name) > 1
                ? $"{lent.Declared.Name}_{lent.Index}"
                : lent.Declared.Name;

        /// <summary>The lent transition called by <paramref name="call"/> in a verify or forall row.</summary>
        public LentTransition? EntryCalledBy(CallExpr call)
        {
            if (call.Target is not IdentifierExpr target)
                return null;
            var positional = 0;
            foreach (var argument in call.Arguments)
                if (argument is not FieldAssignment)
                    positional++;
            return EntryCalledBy(target.Name, positional);
        }

        /// <summary>The lent transition named <paramref name="name"/> taking <paramref name="positional"/> positional arguments.</summary>
        public LentTransition? EntryCalledBy(string name, int positional)
        {
            var named = new List<LentTransition>();
            foreach (var lent in Transitions)
                if (string.Equals(lent.Declared.Name, name, StringComparison.Ordinal))
                    named.Add(lent);
            if (named.Count <= 1)
                return named.Count == 1 ? named[0] : null;

            static int Least(LentTransition lent) => 1 + lent.Parameters.Length;
            var exact = named.FindAll(lent => Least(lent) == positional);
            if (exact.Count > 0)
                return exact.Count == 1 ? exact[0] : null;
            var withCapabilities = named.FindAll(lent =>
                positional > Least(lent) && positional <= Least(lent) + CapabilitiesInForce.Length);
            return withCapabilities.Count == 1 ? withCapabilities[0] : null;
        }
    }

    /// <summary>A transition of the union's block that is not a creation: its index in that block, its index among the
    /// transitions the decorating block takes over, and the entry the decorating block writes for it, if any.</summary>
    public sealed record LentTransition(int At, int Index, TransitionEntry Declared, TransitionEntry? Decoration)
    {
        /// <summary>The union's parameters (with the host field's type arguments substituted) followed by the decorating entry's own.</summary>
        public ImmutableArray<ParamDecl> Parameters { get; init; } = [];

        /// <summary>How many leading entries of <see cref="Parameters"/> come from the union's transition.</summary>
        public int LentParameters => Declared.Params.Count;

        /// <summary>Whether the union's transition has at least one arrow.</summary>
        public bool Moves => Declared.Arrows.Count > 0;

        /// <summary>The doc comment from the decorating entry, else the union's transition.</summary>
        public DocComment? Doc => Decoration?.Doc ?? Declared.Doc;

        /// <summary>The stated rationale of the union's transition.</summary>
        public string? Rationale => Declared.StatedRationale;

        /// <summary>The location of the decorating entry, else the union's transition.</summary>
        public SourceLocation Location => Decoration?.Location ?? Declared.Location;

        /// <summary>The end location of the decorating entry, else the union's transition.</summary>
        public SourceLocation? End => Decoration?.End ?? Declared.End;
    }

    /// <summary>A union whose block one or more shapes or entities decorate, read from CST views.</summary>
    public sealed record SyntaxUnion(Syntax.Views.UnionDeclarationSyntax Decl, ImmutableArray<SyntaxDecoration> Decorations);

    /// <summary>A decorating block, read from CST views. A refused block takes over no transition, and the fold drops it.</summary>
    public sealed record SyntaxDecoration(
        TransitionOwnership.SyntaxGovernor Governor,
        Syntax.Views.TransitionsBlockSyntax Block,
        bool Refused,
        ImmutableArray<SyntaxLentTransition> Transitions)
    {
        /// <summary>The name of <paramref name="lent"/> among the transitions the block takes over, as
        /// <see cref="TransitionChains.OverloadName"/> spells the name of an overload.</summary>
        public string NameOf(SyntaxLentTransition lent) =>
            Transitions.Count(other => other.Declared.Name == lent.Declared.Name) > 1
                ? $"{lent.Declared.Name}_{lent.Index}"
                : lent.Declared.Name ?? "";
    }

    /// <summary>A transition of the union's block that is not a creation, read from CST views.</summary>
    public sealed record SyntaxLentTransition(
        int At, int Index, Syntax.Views.TransitionSyntax Declared, Syntax.Views.TransitionSyntax? Decoration);

    internal static readonly TransitionFold Empty = new([]);

    internal static readonly TransitionFold WithoutFold = new([]);

    private readonly Dictionary<AstNode, Decoration> _byHost;
    private readonly Dictionary<TransitionsBlock, Decoration> _byBlock;
    private readonly HashSet<UnionDecl> _decoratedUnions;
    private readonly HashSet<TransitionsBlock> _decoratedBlocks;
    private readonly Dictionary<Syntax.Views.DeclarationSyntax, SyntaxDecoration> _bySyntaxHost;

    internal TransitionFold(ImmutableArray<Union> unions) : this(unions, []) { }

    private TransitionFold(ImmutableArray<Union> unions, ImmutableArray<SyntaxUnion> syntaxUnions)
    {
        Unions = unions;
        SyntaxUnions = syntaxUnions;
        _byHost = new Dictionary<AstNode, Decoration>(ReferenceComparer.Instance);
        _byBlock = new Dictionary<TransitionsBlock, Decoration>(ReferenceComparer.Instance);
        _decoratedUnions = new HashSet<UnionDecl>(ReferenceComparer.Instance);
        _decoratedBlocks = new HashSet<TransitionsBlock>(ReferenceComparer.Instance);
        foreach (var union in unions)
        {
            _decoratedUnions.Add(union.Decl);
            if (union.Decl.Transitions is { } unionBlock)
                _decoratedBlocks.Add(unionBlock);
            foreach (var decoration in union.Decorations)
            {
                _byHost[decoration.Governor.Host] = decoration;
                _byBlock[decoration.Block] = decoration;
            }
        }
        _bySyntaxHost = new Dictionary<Syntax.Views.DeclarationSyntax, SyntaxDecoration>();
        foreach (var decoration in syntaxUnions.SelectMany(union => union.Decorations))
            _bySyntaxHost[decoration.Governor.Host] = decoration;
    }

    internal static TransitionFold FromSyntax(ImmutableArray<SyntaxUnion> unions) => new([], unions);

    public ImmutableArray<Union> Unions { get; }

    public ImmutableArray<SyntaxUnion> SyntaxUnions { get; }

    public bool HasDecorations => !Unions.IsEmpty;

    /// <summary>Whether <paramref name="union"/> is decorated by at least one shape or entity.</summary>
    public bool IsDecorated(UnionDecl union) => _decoratedUnions.Contains(union);

    /// <summary>Whether <paramref name="block"/> is the <c>transitions</c> block of a decorated union.</summary>
    public bool IsDecorated(TransitionsBlock block) => _decoratedBlocks.Contains(block);

    /// <summary>The decorating block of <paramref name="host"/>, a shape or an entity of the modules, if it folds.</summary>
    public Decoration? Of(AstNode host) => _byHost.TryGetValue(host, out var decoration) ? decoration : null;

    /// <summary>The decoration record for <paramref name="block"/>, if it is a decorating block.</summary>
    public Decoration? OfBlock(TransitionsBlock block) => _byBlock.TryGetValue(block, out var decoration) ? decoration : null;

    /// <summary>The decorating block of <paramref name="host"/>, a shape or an entity of the modules, if it folds.</summary>
    public SyntaxDecoration? Of(Syntax.Views.DeclarationSyntax host) =>
        _bySyntaxHost.TryGetValue(host, out var decoration) ? decoration : null;

    internal static ImmutableArray<LentTransition> LentTransitions(
        TransitionsBlock graph,
        TransitionsBlock block,
        IReadOnlyDictionary<string, TypeRef>? instance = null)
    {
        var lent = ImmutableArray.CreateBuilder<LentTransition>();
        for (var at = 0; at < graph.Entries.Count; at++)
        {
            var declared = graph.Entries[at];
            if (declared.IsCreation)
                continue;
            var decoration = block.Entries.FirstOrDefault(e => e.Name == declared.Name && e.Clauses is not null);
            var parameters = ImmutableArray.CreateBuilder<ParamDecl>(declared.Params.Count + (decoration?.Params.Count ?? 0));
            foreach (var p in declared.Params)
            {
                var substituted = instance is { Count: > 0 } ? Substitute(p.Type, instance) : p.Type;
                parameters.Add(ReferenceEquals(substituted, p.Type) ? p : p with { Type = substituted });
            }
            if (decoration is not null)
                parameters.AddRange(decoration.Params);
            lent.Add(new LentTransition(at, lent.Count, declared, decoration)
            {
                Parameters = parameters.MoveToImmutable(),
            });
        }
        return lent.ToImmutable();
    }

    private static TypeRef Substitute(TypeRef type, IReadOnlyDictionary<string, TypeRef> instance)
    {
        if (instance.Count == 0)
            return type;
        if (type.TypeArgs.Count == 0 && instance.TryGetValue(type.Name, out var argument))
            return argument with { Location = type.Location };
        if (type.TypeArgs.Count == 0)
            return type;
        return type with { TypeArgs = [.. type.TypeArgs.Select(t => Substitute(t, instance))] };
    }

    internal static ImmutableArray<SyntaxLentTransition> LentTransitions(
        Syntax.Views.TransitionsBlockSyntax graph, Syntax.Views.TransitionsBlockSyntax block)
    {
        var lent = ImmutableArray.CreateBuilder<SyntaxLentTransition>();
        for (var at = 0; at < graph.Entries.Count; at++)
        {
            var declared = graph.Entries[at];
            if (!declared.IsCreation)
                lent.Add(new SyntaxLentTransition(at, lent.Count, declared,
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
