using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis.Binding;

/// <summary>Whether the results of a branch no slot types join, and at what
/// type (#1216), as the typing pass records it
/// (<see cref="TypedModule.JoinAt"/>): <see cref="Agrees"/> when they do, with
/// <see cref="Type"/> the type the emitter lands every result at, or null
/// where the host joins them itself (one type, or plain numbers).
/// <see cref="Unknown"/> when a result types as nothing and is no builder, so
/// nothing here judges it.</summary>
internal sealed record BranchJoin(
    bool Agrees, BoundType? Type, bool Unknown, IReadOnlyList<(AstNode Leaf, BoundType Type)> Results)
{
    public bool RefusedSiblings { get; init; }

    /// <summary>The traits every result declares, where the results do not
    /// join: two or more, and nothing picks one.</summary>
    public IReadOnlyList<BoundType> Traits { get; init; } = [];

    /// <summary>The unions whose type cases hold every result, where the
    /// results do not join because a trait or another union holds them
    /// too (#1241, D4).</summary>
    public IReadOnlyList<BoundType> Unions { get; init; } = [];
}

/// <summary>A branch whose result <paramref name="Result"/> has no common
/// type with an earlier result of type <paramref name="Earlier"/>, as the
/// typing pass records it (<see cref="TypedModule.DisagreementsBelow"/>).</summary>
internal sealed record BranchDisagreement(
    AstNode Branch, AstNode Result, BoundType Earlier, BoundType Other, ConversionLattice.Mismatch? Mismatch,
    string? BuiltInReason = null)
{
    /// <summary>The traits both results declare, when two or more do and so
    /// none is the join (#1241, D4).</summary>
    public IReadOnlyList<BoundType> Traits { get; init; } = [];

    /// <summary>The unions whose type cases hold both results, when they and
    /// the shared traits are two or more candidates and so none is the join
    /// (#1241, D4).</summary>
    public IReadOnlyList<BoundType> Unions { get; init; } = [];
}

/// <summary>
/// The join of the results of a branch that no slot types (#1216, #1241 AC4).
/// A slot gives each result of an <c>if</c>, <c>match</c> or <c>table</c> its
/// type, so the emitter lands each one there; where nothing does, the host
/// reads the branch's type from its results alone, and two results of
/// different declarations, or of two instantiations of one generic shape or
/// entity, have none (CS0173, CS8506). The typing pass judges the whole set as
/// a value at a slot is judged (<see cref="ConversionLattice.Judge"/>): the
/// results agree when one of them is a type every result fills, so two shapes
/// beside a trait result they declare agree, and an alias and its base, the
/// variants of one union, <c>None</c> beside <c>Some(x)</c>, an empty list
/// beside a full one and two numeric types agree. It records the join, and
/// where there is none the first result that disagrees, so the rule that
/// refuses it and the emitter that lands each result read one answer.
/// </summary>
internal sealed partial class Typer
{
    private static (AstNode Earlier, AstNode Other, ConversionLattice.SiblingPair Pair)? SiblingJoin(
        List<(AstNode Leaf, BoundType Type)> results, ModuleAnalysis analysis)
    {
        return ConversionLattice.SiblingsAmong(results.Select(result => result.Type).ToList(), analysis) is { } refusal
            ? (results[refusal.Earlier].Leaf, results[refusal.Other].Leaf, refusal.Pair)
            : null;
    }

    private static string SiblingJoinMessage(ConversionLattice.SiblingPair pair)
    {
        var (value, slot) = TypeProse.Spellings(pair.Value, pair.Slot);
        return $"sibling aliases `{value}` and `{slot}` have no common type; "
            + "widen each source with a base-annotated `let` before joining them";
    }

    /// <summary>
    /// Whether the results of <paramref name="branch"/> join, and at what
    /// type: the one type a candidate is, among the results' own common type
    /// (<see cref="ExpressionTypes.CommonType"/>), each result's type and each
    /// read through its aliases, that every result fills (<see cref="Fills"/>)
    /// and lands at, layer by layer (<see cref="Lands"/>). Plain built-in
    /// numbers are joined by the host as whole values.
    /// </summary>
    private static BranchJoin Join(AstNode branch, Func<AstNode, BoundType?> typeOf, ModuleAnalysis analysis)
    {
        var leaves = ResultFlow.Leaves(branch).Select(Unwrap).ToList();
        var typed = new List<BoundType>();
        var read = new List<(AstNode Leaf, BoundType Type)>();
        var (needsSlot, unknown) = (false, false);
        foreach (var leaf in leaves)
        {
            if (typeOf(leaf) is { } type)
            {
                typed.Add(type);
                read.Add((leaf, type));
                continue;
            }
            if (leaf is ListExpr or SomeExpr || IsNone(leaf))
            {
                // A builder that types as nothing on its own, as `Some(1)`
                // or `[]`, lands at the others' type; a `Some` of a payload
                // that types takes part as an option of it.
                needsSlot = true;
                if (BuilderType(leaf, typeOf, analysis, 0) is { } built)
                {
                    typed.Add(built);
                    read.Add((leaf, built));
                }
                continue;
            }
            unknown = true;
        }
        if (SiblingJoin(read, analysis) is not null)
            return new BranchJoin(false, null, unknown, read);
        if (typed.Count == 0
            || !needsSlot && typed.All(type => ModuleAnalysis.SameType(type, typed[0]))
            || !needsSlot && HostJoins(typed))
        {
            return new BranchJoin(true, null, unknown, read);
        }
        var candidates = new List<BoundType>();
        if (ExpressionTypes.CommonType(typed, analysis) is { } common)
            candidates.Add(common);
        // An alias and its base join at the base (§3.7.5), so the bases are
        // tried before the results' own types.
        candidates.AddRange(typed.Select(type => ExpressionTypes.UnaliasedType(type, analysis)).OfType<BoundType>());
        candidates.AddRange(typed);
        // Containers whose numbers widen in different directions join at
        // the wider number at each layer: a `Map<Integer, Decimal>` beside
        // a `Map<Decimal, Integer>` at `Map<Decimal, Decimal>`.
        if (LayerJoin(typed, analysis) is { } layered)
            candidates.Add(layered);
        // Shapes and entities with no common type join at the one trait they
        // all declare, or at the one union that lists each of their types as
        // a case (#1241, D4), after every type above. A trait and a union,
        // or two of either, leave nothing to pick.
        var traits = SharedTraits(typed, analysis);
        var unions = UnionsListing(typed, analysis);
        if (ConversionLattice.JoinPicksOne(traits.Count + unions.Count))
            candidates.Add(traits.Count == 1 ? traits[0] : unions[0]);
        foreach (var candidate in candidates)
        {
            if (typed.All(type => Fills(type, candidate, analysis))
                && leaves.All(leaf => Lands(leaf, candidate, typeOf, analysis, 0)))
            {
                return new BranchJoin(
                    true,
                    needsSlot || typed.Any(type => !ModuleAnalysis.SameType(type, candidate)) ? candidate : null,
                    unknown,
                    read);
            }
        }
        return new BranchJoin(false, null, unknown, read) { Traits = traits, Unions = unions };
    }

    /// <summary>The first result of <paramref name="branch"/> that disagrees
    /// with an earlier one, where its results do not join; null where they
    /// do. Each result below the branch, through nested branches and the
    /// builders below them, is read as the value it is inside the containers
    /// it sits in below the branch.</summary>
    private static BranchDisagreement? Disagreement(
        AstNode branch, BranchJoin join, Func<AstNode, BoundType?> typeOf, ModuleAnalysis analysis)
    {
        if (join.Agrees)
            return null;
        var group = new List<(AstNode Node, BoundType Landed)>();
        foreach (var result in ResultFlow.Results(branch))
        {
            var node = Unwrap(result.Node);
            var type = typeOf(node);
            // A `Some` that types as nothing on its own, as `Some(1)`, is an
            // option of its payload's type when that types.
            if (type is null && node is SomeExpr { Value: var payload } && typeOf(payload) is { } held)
                type = analysis.BuiltInType("Option", [held], held.Type.Location);
            if (type is not null)
                group.Add((result.Node, result.InBranch(type, analysis)));
        }
        var landed = group.Select(result => result.Landed).ToList();
        for (var i = 1; i < landed.Count; i++)
        {
            if (Enumerable.Range(0, i)
                    .Select(j => (Earlier: landed[j], Mismatch: Clash(landed[j], landed[i], analysis)))
                    .FirstOrDefault(pair => pair.Mismatch is not null) is { Mismatch: { } mismatch } clash)
            {
                return new BranchDisagreement(branch, group[i].Node, clash.Earlier, landed[i], mismatch)
                {
                    Traits = join.Traits.Count + join.Unions.Count > 1 ? join.Traits : [],
                    Unions = join.Traits.Count + join.Unions.Count > 1 ? join.Unions : [],
                };
            }
            // A list or an option of a shape beside one of a trait it
            // declares: the declarations agree, but the host converts no
            // container to one of another element.
            if (Enumerable.Range(0, i)
                    .Where(j => !Fills(landed[i], landed[j], analysis) && !Fills(landed[j], landed[i], analysis))
                    .Select(j => (Earlier: landed[j], Mismatch: ElementMismatch(landed[j], landed[i], analysis)))
                    .FirstOrDefault(pair => pair.Mismatch is not null) is { Mismatch: { } element } inside)
            {
                return new BranchDisagreement(branch, group[i].Node, inside.Earlier, landed[i], element);
            }
        }
        // Built-in types, or containers, that land at no one type: the first
        // pair neither of which lands at the other, else the first result that
        // differs from the first. An empty list among the results is
        // TRULIC2121's, which names what it lacks.
        if (ResultFlow.Leaves(branch).Any(leaf => Unwrap(leaf) is ListExpr { Elements.Count: 0 }))
            return null;
        for (var i = 1; i < landed.Count; i++)
            for (var j = 0; j < i; j++)
                if (!ConversionLattice.StoredLands(landed[i], landed[j], analysis)
                    && !ConversionLattice.StoredLands(landed[j], landed[i], analysis))
                {
                    return new BranchDisagreement(branch, group[i].Node, landed[j], landed[i], null,
                        BuiltInReason(landed[j], landed[i], analysis));
                }
        // Else the first result, as the join read it, that differs from the
        // first: a builder that types only by its syntax among them.
        for (var i = 1; i < join.Results.Count; i++)
        {
            var (first, other) = (join.Results[0].Type, join.Results[i].Type);
            if (!ModuleAnalysis.SameType(first, other))
                return new BranchDisagreement(branch, join.Results[i].Leaf, first, other, null,
                    BuiltInReason(first, other, analysis));
        }
        return null;
    }

    /// <summary>The traits every result's shape or entity declares, in the
    /// order the first declares them. Empty when a result is no shape or
    /// entity.</summary>
    private static List<BoundType> SharedTraits(IReadOnlyList<BoundType> types, ModuleAnalysis analysis)
    {
        List<BoundType>? shared = null;
        foreach (var type in types)
        {
            var declared = analysis.ResolvedDeclarationOf(type)?.Declaration switch
            {
                ShapeDecl shape => shape.TraitImpls,
                EntityDecl entity => entity.TraitImpls,
                _ => null,
            };
            if (declared is null)
                return [];
            var bound = declared.Select(analysis.BindType).OfType<BoundType>().ToList();
            shared = shared is null
                ? bound
                : shared.Where(trait => bound.Any(other => ReferenceEquals(
                    analysis.ResolvedDeclarationOf(other)?.Declaration,
                    analysis.ResolvedDeclarationOf(trait)?.Declaration))).ToList();
        }
        return shared ?? [];
    }

    /// <summary>The visible unions that list the type of every result as a
    /// case of its own (#1241, D4): <c>union Pay(Card, Invoice)</c> for a
    /// <c>Card</c> and an <c>Invoice</c>. A generic union is none: nothing
    /// here gives its type arguments.</summary>
    private static List<BoundType> UnionsListing(IReadOnlyList<BoundType> types, ModuleAnalysis analysis)
    {
        var unions = new List<BoundType>();
        var seen = new HashSet<BoundTypeIdentity>();
        foreach (var visible in analysis.VisibleModules)
            foreach (var union in visible.Declarations.OfType<UnionDecl>())
            {
                if (union.TypeCases.Count == 0 || union.TypeParams.Count > 0
                    || analysis.BindType(TypeRef.Simple(union.Name)) is not { } bound
                    || !seen.Add(bound.Identity))
                    continue;
                if (types.All(type => ConversionLattice.TypeCaseFit(type, bound, analysis) is
                        { Fit: ConversionLatticePolicy.CaseFit.Variants.OwnType }))
                    unions.Add(bound);
            }
        return unions;
    }

    /// <summary>The type a builder that types as nothing on its own gives,
    /// read from its syntax the same way wherever it is asked: a literal's
    /// own type, a <c>Some</c> as an option of its payload's, and a list
    /// literal as a list of its first element that types.</summary>
    private static BoundType? BuilderType(AstNode result, Func<AstNode, BoundType?> typeOf, ModuleAnalysis analysis, int depth)
    {
        var node = Unwrap(result);
        if (depth > 16 || ResultFlow.Branches(node))
            return null;
        if (node is LiteralExpr { Kind: var kind } literal
            && ExpressionTypes.DefaultLiteralTypeName(kind) is { } name)
            return analysis.BuiltInType(name, literal.Location);
        if (typeOf(node) is { } type)
            return type;
        if (node is SomeExpr some && BuilderType(some.Value, typeOf, analysis, depth + 1) is { } payload)
            return analysis.BuiltInType("Option", [payload], payload.Type.Location);
        if (node is ListExpr list
            && list.Elements.Select(element => BuilderType(element, typeOf, analysis, depth + 1)).FirstOrDefault(element => element is not null) is { } item)
        {
            return analysis.BuiltInType("List", [item], item.Type.Location);
        }
        return null;
    }

    private static AstNode Unwrap(AstNode node) => node is ExprStatement { Expression: var inner } ? inner : node;

    /// <summary>
    /// The type each of <paramref name="results"/> takes part in the join of
    /// a merge with no slot as (§3.3.1, #1473), where one of them is a
    /// construction refused for a sibling pair (<see cref="TypedModule.RefusedInstance"/>),
    /// or a list or a <c>Some</c> of one: that construction joins at the
    /// instance its own fields agree on, and a parameter with a sibling pair
    /// matches any type, so it takes the argument of the first other result
    /// that agrees with that instance everywhere else, and else its first
    /// evidence. Inside a list or a <c>Some</c> result, the other results'
    /// element or payload types count as such results too
    /// (passed down as peers), so the parameter matches any type at every
    /// depth. Every other result is its own type, except an open one: a
    /// <c>[]</c>, a <c>None</c>, or a result whose type is still open
    /// (<c>List&lt;Quad&gt;</c>, read from refused syntax). It takes the
    /// others' type where all of them that have one agree, and else none.
    /// Null where no result holds such a construction.
    /// </summary>
    /// <remarks>An open result that takes no type is in the answer as null,
    /// and so is a list, a <c>Some</c> or a branch whose own join is refused
    /// (<c>[R, RF]</c>): it gives the join no type, as in the control, and
    /// the others type it. Any other result with no type is left out, so its
    /// own reading stands.</remarks>
    internal static Dictionary<AstNode, BoundType?>? JoinTypes(
        IEnumerable<AstNode> results, Func<AstNode, BoundType?> typeOf, TypedModule typed, ModuleAnalysis analysis)
    {
        if (JoinTypes(results, typeOf, typed, analysis, null, out var untyped) is not { } types) return null;
        foreach (var part in types.Keys.Where(part => types[part] is null && !untyped.Contains(part)).ToList())
            types.Remove(part);
        return types;
    }

    private static Dictionary<AstNode, BoundType?>? JoinTypes(
        IEnumerable<AstNode> results, Func<AstNode, BoundType?> typeOf, TypedModule typed, ModuleAnalysis analysis,
        IReadOnlyList<BoundType>? outer, out HashSet<AstNode> untyped)
    {
        var parts = results.Select(Unwrap).ToList();
        var openParts = new HashSet<AstNode>(ByReference.Instance);
        untyped = openParts;
        if (!parts.Any(part => HoldsARefusal(part, typeOf, typed))) return null;
        var types = new Dictionary<AstNode, BoundType?>(ByReference.Instance);
        foreach (var part in parts.Where(part => !HoldsARefusal(part, typeOf, typed)))
        {
            types[part] = typeOf(part);
            if (types[part] is { } own ? OpenWithin(own, analysis) : Empty(part))
                openParts.Add(part);
        }
        foreach (var part in parts.Where(part => HoldsARefusal(part, typeOf, typed)))
            types[part] = JoinTypeOf(part,
                [.. parts.Where(peer => types.ContainsKey(peer) && !openParts.Contains(peer)).Select(peer => types[peer]).OfType<BoundType>(), .. outer ?? []],
                typeOf, typed, analysis);
        var refusedWithin = parts.Where(part => types[part] is null
            && (part is ListExpr or SomeExpr || part is ConstructExpr map && Walker.OpenMap(map) || ResultFlow.Branches(part))
            && HoldsARefusal(part, typeOf, typed)).ToList();
        // An open result lands at the others' type, not at one read from a
        // refused construction's syntax, where the others agree on one.
        var others = parts.Where(part => !openParts.Contains(part) && types[part] is not null).Select(part => types[part]!).ToList();
        var landing = others is [var first, ..] && others.All(other => ModuleAnalysis.SameType(other, first)) ? first : null;
        foreach (var part in openParts)
            types[part] = landing;
        openParts.UnionWith(refusedWithin);
        return types;
    }

    /// <summary>Whether <paramref name="type"/> holds a generic declaration
    /// with no type arguments (<c>Quad</c> in <c>List&lt;Quad&gt;</c>).</summary>
    private static bool OpenWithin(BoundType type, ModuleAnalysis analysis) =>
        type.TypeArguments.Count == 0
            ? analysis.GenericUnionOf(type) is not null
              || analysis.ResolveBaseType(type)?.Base is { TypeArguments.Count: 0 } resolved
                 && analysis.DeclarationOf(resolved) is { Arity: > 0, Declaration: Ast.ShapeDecl or Ast.EntityDecl }
            : type.TypeArguments.Any(argument => OpenWithin(argument, analysis));

    /// <summary>Whether <paramref name="part"/> is an empty result: a
    /// <c>[]</c>, a <c>None</c>, or a list of them (<c>[[]]</c>).</summary>
    private static bool Empty(AstNode part) => part is ListExpr list ? list.Elements.All(element => Empty(Unwrap(element))) : IsNone(part);

    /// <summary>Whether <paramref name="node"/> is a refused construction
    /// with no type, or a list, a <c>Some</c>, a branch or an open map
    /// literal that holds one, whose type the syntax or its parts alone give
    /// at most (<c>List&lt;Quad&gt;</c>).</summary>
    private static bool HoldsARefusal(AstNode node, Func<AstNode, BoundType?> typeOf, TypedModule typed) =>
        node switch
        {
            ListExpr list => list.Elements.Any(element => HoldsARefusal(Unwrap(element), typeOf, typed)),
            SomeExpr some => HoldsARefusal(Unwrap(some.Value), typeOf, typed),
            ConstructExpr map when Walker.OpenMap(map) => map.Assignments.Any(entry =>
                HoldsARefusal(Unwrap(entry.Key!), typeOf, typed) || HoldsARefusal(Unwrap(entry.Value), typeOf, typed)),
            _ when ResultFlow.Branches(node) => BranchResults(node).Any(result => HoldsARefusal(result, typeOf, typed)),
            _ => typeOf(node) is null && typed.RefusedInstance(node) is not null,
        };

    private static BoundType? JoinTypeOf(
        AstNode node, IReadOnlyList<BoundType> peers, Func<AstNode, BoundType?> typeOf, TypedModule typed, ModuleAnalysis analysis)
    {
        if (typed.RefusedInstance(node) is var (agreeing, firstEvidence))
        {
            var joined = peers.FirstOrDefault(peer => peer.Identity == agreeing.Identity
                && peer.TypeArguments.Count == agreeing.TypeArguments.Count
                && agreeing.TypeArguments.Select((argument, index) => argument.Identity is BoundTypeIdentity.TypeParameter
                    || ModuleAnalysis.SameType(argument, peer.TypeArguments[index])).All(agrees => agrees)) ?? firstEvidence;
            return Walker.MentionsAParameter(joined) ? null : joined;
        }
        if (ResultFlow.Branches(node))
            return Agreed(JoinTypes(BranchResults(node), typeOf, typed, analysis, peers, out _));
        if (node is SomeExpr some)
            return JoinTypeOf(Unwrap(some.Value), Inner(peers, "Option"), typeOf, typed, analysis) is { } payload
                ? analysis.BuiltInType("Option", [payload], payload.Type.Location)
                : null;
        if (node is ConstructExpr map && Walker.OpenMap(map))
        {
            var mapPeers = peers.Where(peer => peer.Identity is BoundTypeIdentity.BuiltIn { Name: "Map" } && peer.TypeArguments.Count == 2).ToList();
            BoundType? Side(IReadOnlyList<AstNode> parts, int argument)
            {
                if (JoinTypes(parts, typeOf, typed, analysis, [.. mapPeers.Select(peer => peer.TypeArguments[argument])], out _) is { } joined)
                    return Agreed(joined);
                var own = parts.Select(part => typeOf(Unwrap(part))).ToList();
                return own is [{ } first, ..] && own.All(type => type is not null && ModuleAnalysis.SameType(type, first)) ? first : null;
            }
            return Side([.. map.Assignments.Select(entry => (AstNode)entry.Key!)], 0) is { } key
                && Side([.. map.Assignments.Select(entry => entry.Value)], 1) is { } value
                ? analysis.BuiltInType("Map", [key, value], map.Location)
                : null;
        }
        return node is ListExpr list
            && Agreed(JoinTypes(list.Elements, typeOf, typed, analysis, Inner(peers, "List"), out _)) is { } item
            ? analysis.BuiltInType("List", [item], item.Type.Location)
            : null;
    }

    /// <summary>The results of a branch, one level down: a nested branch is
    /// one result, and joins through its own results.</summary>
    internal static IEnumerable<AstNode> BranchResults(AstNode branch) => Unwrap(branch) switch
    {
        IfExpr conditional => [Unwrap(conditional.ThenBranch), Unwrap(conditional.ElseBranch)],
        MatchExpr match => match.Arms.Select(arm => Unwrap(arm.Body)),
        TableExpr table => table.Rows.Select(row => Unwrap(row.Result)),
        Block { TrailingExpr: { } trailing } => [Unwrap(trailing)],
        _ => [],
    };

    /// <summary>The one type all of <paramref name="parts"/> join at, or null
    /// where one has none or two disagree: that join is refused.</summary>
    private static BoundType? Agreed(Dictionary<AstNode, BoundType?>? parts) =>
        parts is { Count: > 0 } && parts.Values.First() is { } first
        && parts.Values.All(other => other is not null && ModuleAnalysis.SameType(other, first))
            ? first
            : null;

    /// <summary>The element or payload types of the <paramref name="holder"/>
    /// types among <paramref name="peers"/>.</summary>
    private static List<BoundType> Inner(IReadOnlyList<BoundType> peers, string holder) =>
        [.. peers.Where(peer => peer.Identity is BoundTypeIdentity.BuiltIn { Name: var name } && name == holder
                && peer.TypeArguments.Count == 1)
            .Select(peer => peer.TypeArguments[0])];

    private static bool IsNone(AstNode node) =>
        node is NoneExpr or IdentifierExpr { Name: "None" } or LiteralExpr { Kind: LiteralKind.None };

    /// <summary>Results the host joins as whole values with no slot: plain
    /// built-in numbers. A <c>LocalDateTime</c> beside an <c>Instant</c> is
    /// not one: the conversion lattice has no step between them (§3.15.1),
    /// and the host's would read the machine's zone (#835).</summary>
    private static bool HostJoins(IReadOnlyList<BoundType> types) =>
        types.All(type => type is { Identity: BoundTypeIdentity.BuiltIn { Name: var name }, TypeArguments.Count: 0 }
                          && ConversionLattice.IsNumeric(name));

    /// <summary>
    /// Whether a result lands at <paramref name="join"/> as the emitter lands
    /// it there: a branch through each of its results; a <c>Some</c>, a list
    /// literal, a <c>List.Repeat</c> or an added item through each part, at
    /// the element, and a map literal through each key and value (a builder
    /// lands its parts, so a stored part starts its own layers there);
    /// <c>None</c> at any option; a whole-number constant at a number it
    /// fits, a fractional one at <c>Decimal</c>; and any other value as it is
    /// stored (<see cref="ConversionLattice.StoredLands"/>). A part that types
    /// as nothing is not judged here.
    /// </summary>
    private static bool Lands(AstNode result, BoundType join, Func<AstNode, BoundType?> typeOf, ModuleAnalysis analysis, int depth)
    {
        var node = Unwrap(result);
        if (depth > 16)
            return false;
        if (ResultFlow.Branches(node))
            return ResultFlow.Leaves(node).All(leaf => Lands(leaf, join, typeOf, analysis, depth + 1));
        var element = join is { Identity: BoundTypeIdentity.BuiltIn { Name: var container }, TypeArguments: [var argument] }
            ? (Container: container, Argument: argument)
            : (Container: (string?)null, Argument: (BoundType?)null);
        if (node is SomeExpr some)
            return element is ("Option", { } payload) && Lands(some.Value, payload, typeOf, analysis, depth + 1);
        if (IsNone(node))
            return element.Container == "Option" || typeOf(node) is { } none && ConversionLattice.StoredLands(none, join, analysis);
        if (node is ListExpr list)
            return element is ("List", { } item) && list.Elements.All(part => Lands(part, item, typeOf, analysis, depth + 1));
        if (node is ConstructExpr { Type: { Name: "Map", TypeArgs.Count: 0 } } map
            && map.Assignments.All(entry => entry.IsMapEntry))
        {
            return join is { Identity: BoundTypeIdentity.BuiltIn { Name: "Map" }, TypeArguments: [var key, var value] }
                && map.Assignments.All(entry => Lands(entry.Key!, key, typeOf, analysis, depth + 1)
                    && Lands(entry.Value, value, typeOf, analysis, depth + 1));
        }
        if (node is CallExpr { Arguments: [var repeated, _] } && ListBuilders.IsRepeat(node))
            return element is ("List", { } item) && Lands(repeated, item, typeOf, analysis, depth + 1);
        if (ListBuilders.AddedTo(node) is var (receiver, added))
        {
            return element is ("List", { } item)
                && Lands(receiver, join, typeOf, analysis, depth + 1)
                && Lands(added, item, typeOf, analysis, depth + 1);
        }
        if (WholeNumberConstants.Fold(node) is not null && NumberName(join) is not null)
            return true;
        if (node is LiteralExpr { Kind: LiteralKind.Decimal } && NumberName(join) is { } fractional)
            return fractional is "Decimal" or "Rational";
        return typeOf(node) is not { } type || ConversionLattice.StoredLands(type, join, analysis);
    }

    /// <summary>The stored containers' join taken layer by layer, each
    /// layer at the wider number (<see cref="ConversionLattice.ComparisonJoin"/>);
    /// null where a result is no stored container or a layer has no
    /// join.</summary>
    private static BoundType? LayerJoin(IReadOnlyList<BoundType> types, ModuleAnalysis analysis)
    {
        BoundType? joined = null;
        foreach (var type in types)
        {
            if (!ExpressionTypes.IsStoredContainer(type, analysis)
                || ExpressionTypes.UnaliasedType(type, analysis) is not { } plain)
                return null;
            joined = joined is null ? plain : ConversionLattice.ComparisonJoin(joined, plain, analysis);
            if (joined is null)
                return null;
        }
        return joined;
    }

    private static string? NumberName(BoundType type) =>
        type is { Identity: BoundTypeIdentity.BuiltIn { Name: var name }, TypeArguments.Count: 0 }
        && ConversionLattice.IsNumeric(name)
            ? name
            : null;

    private static string? ContainerName(BoundType type) =>
        type.Identity is BoundTypeIdentity.BuiltIn { Name: var name } ? name : null;

    /// <summary>Why two built-in results have no common type, naming the
    /// layer where they part; null where either holds a declaration there.</summary>
    private static string? BuiltInReason(BoundType earlier, BoundType other, ModuleAnalysis analysis)
    {
        if (ExpressionTypes.UnaliasedType(earlier, analysis) is not { } left
            || ExpressionTypes.UnaliasedType(other, analysis) is not { } right)
        {
            return null;
        }
        while (ConversionLattice.IsStoredContainer(left) && ConversionLattice.IsStoredContainer(right)
               && string.Equals(ContainerName(left), ContainerName(right), StringComparison.Ordinal))
        {
            // A map parts at its key where the keys have no join, else at
            // its value.
            var at = left.TypeArguments.Count == 2
                && ConversionLattice.ComparisonJoin(left.TypeArguments[0], right.TypeArguments[0], analysis) is null ? 0
                : left.TypeArguments.Count - 1;
            (left, right) = (left.TypeArguments[at], right.TypeArguments[at]);
        }
        var (leftText, rightText) = (left.Type.Format(), right.Type.Format());
        var numbers = ConversionLattice.IsNumeric(left.Type.Name) && ConversionLattice.IsNumeric(right.Type.Name);
        // Two numbers as whole values are refused only where an alias keeps
        // them apart: it lands at its own base, and widens only at a slot.
        if (numbers && (Aliased(earlier, analysis) ?? Aliased(other, analysis)) is { } alias)
            return $"`{alias.Type.Format()}` lands only at its base `{ExpressionTypes.UnaliasedType(alias, analysis)!.Type.Format()}` where no slot widens it";
        if ((left.Type.Name, right.Type.Name) is ("LocalDateTime", "Instant") or ("Instant", "LocalDateTime"))
            return "the conversion lattice has no step between a `LocalDateTime` and an `Instant` (§3.15.1): "
                + TypeProse.Remedy("LocalDateTime", "Instant");
        return $"`{leftText}` and `{rightText}` are different types, and neither converts to the other";
    }

    private static BoundType? Aliased(BoundType type, ModuleAnalysis analysis) =>
        type.Identity is BoundTypeIdentity.Declared && ExpressionTypes.UnaliasedType(type, analysis) is { Identity: BoundTypeIdentity.BuiltIn }
            ? type
            : null;

    /// <summary>Whether a result of type <paramref name="type"/> lands at
    /// <paramref name="candidate"/>: the declarations agree
    /// (<see cref="ConversionLattice.Judge"/>), and a trait is one the
    /// result's declaration declares. Inside a <c>List</c>, an
    /// <c>Option</c> or a <c>Map</c> a trait is filled only by itself, since the host converts
    /// no container to one of another element.</summary>
    private static bool Fills(BoundType type, BoundType candidate, ModuleAnalysis analysis)
    {
        if (ConversionLattice.Judge(type, candidate, analysis) is not null)
            return false;
        if (TraitConformance.TraitOf(candidate, analysis) is not null)
            return analysis.ValueFitsSlot(type, candidate);
        var (typeElement, candidateElement) = (Element(type, analysis), Element(candidate, analysis));
        return typeElement is null
            || candidateElement is null
            || TraitConformance.TraitOf(Innermost(candidateElement, analysis), analysis) is null
            || ModuleAnalysis.SameType(Innermost(typeElement, analysis), Innermost(candidateElement, analysis));
    }

    /// <summary>The element of a <c>List</c>, the payload of an
    /// <c>Option</c> or the value of a <c>Map</c>, through aliases; null for
    /// any other type. A map's key holds no trait and no container
    /// (TRULIC2125), so its value is the layer a trait can be in.</summary>
    private static BoundType? Element(BoundType type, ModuleAnalysis analysis) =>
        analysis.ResolveBaseType(type)?.Base switch
        {
            { Identity: BoundTypeIdentity.BuiltIn { Name: "List" or "Option" }, TypeArguments: [var argument] } => argument,
            { Identity: BoundTypeIdentity.BuiltIn { Name: "Map" }, TypeArguments: [_, var value] } => value,
            _ => null,
        };

    /// <summary>The type inside every <c>Option</c>, <c>List</c> and
    /// <c>Map</c> value layer, through aliases. An alias that names itself through a container
    /// (<c>type A: List&lt;A&gt;</c>) has no innermost type, so the walk
    /// stops at the layer it repeats and gives that layer.</summary>
    private static BoundType Innermost(BoundType type, ModuleAnalysis analysis)
    {
        var seen = new List<BoundType>();
        while (Element(type, analysis) is { } element)
        {
            if (seen.Any(earlier => ModuleAnalysis.SameType(earlier, type)) || seen.Count > 16)
                return type;
            seen.Add(type);
            type = element;
        }
        return analysis.ResolveBaseType(type)?.Base ?? type;
    }

    /// <summary>The two declarations inside the containers of two results
    /// that do not fill each other, as a mismatch of declarations; null when
    /// either holds no declaration.</summary>
    private static ConversionLattice.Mismatch? ElementMismatch(BoundType earlier, BoundType other, ModuleAnalysis analysis) =>
        analysis.DeclarationOf(Innermost(earlier, analysis)) is { } earlierDeclaration
        && analysis.DeclarationOf(Innermost(other, analysis)) is { } otherDeclaration
        && !ReferenceEquals(earlierDeclaration.Declaration, otherDeclaration.Declaration)
            ? new ConversionLattice.Mismatch(ConversionLattice.Misfit.Declaration, earlierDeclaration, otherDeclaration)
            : null;

    /// <summary>Why two results have no common type: neither fills the
    /// other's type. Null where either does.</summary>
    private static ConversionLattice.Mismatch? Clash(BoundType earlier, BoundType other, ModuleAnalysis analysis) =>
        ConversionLattice.Judge(earlier, other, analysis) is { } mismatch
        && ConversionLattice.Judge(other, earlier, analysis) is not null
            ? mismatch
            : null;
}
