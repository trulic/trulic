using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Analysis;

/// <summary>How each decorating <c>transitions on</c> block of a set of modules folds into the block of the union it
/// decorates, read from the blocks as written. A union whose block is already folded has no entry.</summary>
public sealed class TransitionFold
{
    /// <summary>A union whose block one or more shapes or entities decorate, with each decorating block in the order
    /// the modules declare them.</summary>
    public sealed record Union(UnionDeclarationSyntax Decl, ImmutableArray<Decoration> Decorations);

    /// <summary>A decorating block. A refused block takes over no transition, and the fold drops it.</summary>
    public sealed record Decoration(
        TransitionOwnership.Governor Governor,
        TransitionsBlockSyntax Block,
        bool Refused,
        ImmutableArray<LentTransition> Transitions)
    {
        /// <summary>The union's <c>transitions</c> block that this block decorates.</summary>
        public TransitionsBlockSyntax UnionBlock => Governor.Union.Transitions!;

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
                ? TransitionChains.OverloadName(lent.Declared.Name ?? "", lent.Index)
                : lent.Declared.Name ?? "";

        /// <summary>The lent transition called by <paramref name="call"/> in a verify or forall row.</summary>
        public LentTransition? EntryCalledBy(CallExpressionSyntax call)
        {
            if (call.Target is not NameExpressionSyntax { Name: { } targetName })
                return null;
            var positional = 0;
            foreach (var argument in call.Arguments)
                if (argument is not FieldAssignmentSyntax)
                    positional++;
            return EntryCalledBy(targetName, positional);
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

    /// <summary>A parameter of a <see cref="LentTransition"/>, carrying its effective (substituted) type.</summary>
    internal sealed record LentParameter(
        string Name,
        WrittenType Type,
        IReadOnlyList<TagApplicationSyntax> Tags,
        SourceLocation Location,
        ParameterSyntax Syntax);

    /// <summary>A transition of the union's block that is not a creation: its index in that block, its index among the
    /// transitions the decorating block takes over, and the entry the decorating block writes for it, if any.</summary>
    public sealed record LentTransition(int At, int Index, TransitionSyntax Declared, TransitionSyntax? Decoration)
    {
        /// <summary>The union's parameters (with the host field's type arguments substituted) followed by the decorating entry's own.</summary>
        internal ImmutableArray<LentParameter> Parameters { get; init; } = [];

        /// <summary>How many leading entries of <see cref="Parameters"/> come from the union's transition.</summary>
        public int LentParameters => Declared.Params.Count;

        /// <summary>Whether the union's transition has at least one arrow.</summary>
        public bool Moves => Declared.Arrows.Count > 0;

        /// <summary>The doc comment from the decorating entry, else the union's transition.</summary>
        public DocCommentSyntax? Doc => Decoration?.Doc ?? Declared.Doc;

        /// <summary>The stated rationale of the union's transition.</summary>
        public string? Rationale => Declared.StatedRationale;

        /// <summary>The location of the decorating entry, else the union's transition.</summary>
        public SourceLocation Location => Decoration?.Location ?? Declared.Location;

        /// <summary>The end location of the decorating entry, else the union's transition.</summary>
        public SourceLocation? End => Decoration?.End ?? Declared.End;
    }

    internal static readonly TransitionFold Empty = new([]);

    internal static readonly TransitionFold WithoutFold = new([]);

    private readonly Dictionary<DeclarationSyntax, Decoration> _byHost;
    private readonly Dictionary<TransitionsBlockSyntax, Decoration> _byBlock;
    private readonly HashSet<UnionDeclarationSyntax> _decoratedUnions;
    private readonly HashSet<TransitionsBlockSyntax> _decoratedBlocks;

    internal TransitionFold(ImmutableArray<Union> unions)
    {
        Unions = unions;
        _byHost = new Dictionary<DeclarationSyntax, Decoration>();
        _byBlock = new Dictionary<TransitionsBlockSyntax, Decoration>();
        _decoratedUnions = new HashSet<UnionDeclarationSyntax>();
        _decoratedBlocks = new HashSet<TransitionsBlockSyntax>();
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
    }

    public ImmutableArray<Union> Unions { get; }

    public bool HasDecorations => !Unions.IsEmpty;

    /// <summary>Whether <paramref name="union"/> is decorated by at least one shape or entity.</summary>
    public bool IsDecorated(UnionDeclarationSyntax union) => _decoratedUnions.Contains(union);

    /// <summary>Whether <paramref name="block"/> is the <c>transitions</c> block of a decorated union.</summary>
    public bool IsDecorated(TransitionsBlockSyntax block) => _decoratedBlocks.Contains(block);

    /// <summary>The decorating block of <paramref name="host"/>, a shape or an entity of the modules, if it folds.</summary>
    public Decoration? Of(DeclarationSyntax host) => _byHost.TryGetValue(host, out var decoration) ? decoration : null;

    /// <summary>The decorating block of <paramref name="host"/>, a shape or an entity of the modules, if it folds.</summary>
    public Decoration? Of(SyntaxNode host) => SyntaxView.Of(host) is DeclarationSyntax decl ? Of(decl) : null;

    /// <summary>The decoration record for <paramref name="block"/>, if it is a decorating block.</summary>
    public Decoration? OfBlock(TransitionsBlockSyntax block) => _byBlock.TryGetValue(block, out var decoration) ? decoration : null;

    internal static ImmutableArray<LentTransition> LentTransitions(
        TransitionsBlockSyntax graph,
        TransitionsBlockSyntax block,
        IReadOnlyDictionary<string, WrittenType>? instance = null)
    {
        var lent = ImmutableArray.CreateBuilder<LentTransition>();
        for (var at = 0; at < graph.Entries.Count; at++)
        {
            var declared = graph.Entries[at];
            if (declared.IsCreation)
                continue;
            var decoration = block.Entries.FirstOrDefault(e =>
                string.Equals(e.Name, declared.Name, StringComparison.Ordinal) && e.Clauses is not null);
            var parameters = ImmutableArray.CreateBuilder<LentParameter>(declared.Params.Count + (decoration?.Params.Count ?? 0));
            foreach (var p in declared.Params)
            {
                var written = p.Type is { } t ? WrittenType.Of(t) : WrittenType.Simple("", p.Location);
                var effective = instance is { Count: > 0 } ? Substitute(written, instance) : written;
                parameters.Add(new LentParameter(p.Name ?? "", effective, p.Tags, p.Location, p));
            }
            if (decoration is not null)
            {
                foreach (var p in decoration.Params)
                {
                    var written = p.Type is { } t ? WrittenType.Of(t) : WrittenType.Simple("", p.Location);
                    parameters.Add(new LentParameter(p.Name ?? "", written, p.Tags, p.Location, p));
                }
            }
            lent.Add(new LentTransition(at, lent.Count, declared, decoration)
            {
                Parameters = parameters.MoveToImmutable(),
            });
        }
        return lent.ToImmutable();
    }

    private static WrittenType Substitute(WrittenType type, IReadOnlyDictionary<string, WrittenType> instance)
    {
        if (instance.Count == 0)
            return type;
        if (type.Name.Arguments.Count == 0 && instance.TryGetValue(type.Head, out var argument))
            return argument with { Location = type.Location };
        if (type.Name.Arguments.Count == 0)
            return type;
        var substituted = SubstituteName(type.Name, instance);
        return substituted.Equals(type.Name) ? type : WrittenType.Of(substituted, type.Location);
    }

    private static TypeName SubstituteName(TypeName name, IReadOnlyDictionary<string, WrittenType> instance)
    {
        if (name.Arguments.Count == 0)
            return instance.TryGetValue(name.Head, out var argument) ? argument.Name : name;
        var changed = false;
        var args = new TypeName[name.Arguments.Count];
        for (var i = 0; i < name.Arguments.Count; i++)
        {
            args[i] = SubstituteName(name.Arguments[i], instance);
            if (!ReferenceEquals(args[i], name.Arguments[i]))
                changed = true;
        }
        return changed ? new TypeName(name.Head, args) : name;
    }
}
