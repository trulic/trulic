using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis.Binding;

internal sealed record BranchJoin(
    bool Agrees, BoundType? Type, bool Unknown, IReadOnlyList<(AstNode Leaf, BoundType Type)> Results)
{
    public bool RefusedSiblings { get; init; }

    public IReadOnlyList<BoundType> Traits { get; init; } = [];

    public IReadOnlyList<BoundType> Unions { get; init; } = [];
}

internal sealed record BranchDisagreement(
    AstNode Branch, AstNode Result, BoundType Earlier, BoundType Other, ConversionLattice.Mismatch? Mismatch,
    string? BuiltInReason = null)
{
    public IReadOnlyList<BoundType> Traits { get; init; } = [];

    public IReadOnlyList<BoundType> Unions { get; init; } = [];
}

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
        if (ConversionLattice.CommonType(typed, analysis) is { } common)
            candidates.Add(common);
        candidates.AddRange(typed.Select(type => ConversionLattice.UnaliasedType(type, analysis)).OfType<BoundType>());
        candidates.AddRange(typed);
        if (LayerJoin(typed, analysis) is { } layered)
            candidates.Add(layered);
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
            if (Enumerable.Range(0, i)
                    .Where(j => !Fills(landed[i], landed[j], analysis) && !Fills(landed[j], landed[i], analysis))
                    .Select(j => (Earlier: landed[j], Mismatch: ElementMismatch(landed[j], landed[i], analysis)))
                    .FirstOrDefault(pair => pair.Mismatch is not null) is { Mismatch: { } element } inside)
            {
                return new BranchDisagreement(branch, group[i].Node, inside.Earlier, landed[i], element);
            }
        }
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
        for (var i = 1; i < join.Results.Count; i++)
        {
            var (first, other) = (join.Results[0].Type, join.Results[i].Type);
            if (!ModuleAnalysis.SameType(first, other))
                return new BranchDisagreement(branch, join.Results[i].Leaf, first, other, null,
                    BuiltInReason(first, other, analysis));
        }
        return null;
    }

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

    private static BoundType? BuilderType(AstNode result, Func<AstNode, BoundType?> typeOf, ModuleAnalysis analysis, int depth)
    {
        var node = Unwrap(result);
        if (depth > 16 || ResultFlow.Branches(node))
            return null;
        if (node is LiteralExpr { Kind: var kind } literal
            && LiteralShapes.DefaultLiteralTypeName(kind) is { } name)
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
        var others = parts.Where(part => !openParts.Contains(part) && types[part] is not null).Select(part => types[part]!).ToList();
        var landing = others is [var first, ..] && others.All(other => ModuleAnalysis.SameType(other, first)) ? first : null;
        foreach (var part in openParts)
            types[part] = landing;
        openParts.UnionWith(refusedWithin);
        return types;
    }

    private static bool OpenWithin(BoundType type, ModuleAnalysis analysis) =>
        type.TypeArguments.Count == 0
            ? analysis.GenericUnionOf(type) is not null
              || analysis.ResolveBaseType(type)?.Base is { TypeArguments.Count: 0 } resolved
                 && analysis.DeclarationOf(resolved) is { Arity: > 0, Declaration: Ast.ShapeDecl or Ast.EntityDecl }
            : type.TypeArguments.Any(argument => OpenWithin(argument, analysis));

    private static bool Empty(AstNode part) => part is ListExpr list ? list.Elements.All(element => Empty(Unwrap(element))) : IsNone(part);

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

    internal static IEnumerable<AstNode> BranchResults(AstNode branch) => Unwrap(branch) switch
    {
        IfExpr conditional => [Unwrap(conditional.ThenBranch), Unwrap(conditional.ElseBranch)],
        MatchExpr match => match.Arms.Select(arm => Unwrap(arm.Body)),
        TableExpr table => table.Rows.Select(row => Unwrap(row.Result)),
        Block { TrailingExpr: { } trailing } => [Unwrap(trailing)],
        _ => [],
    };

    private static BoundType? Agreed(Dictionary<AstNode, BoundType?>? parts) =>
        parts is { Count: > 0 } && parts.Values.First() is { } first
        && parts.Values.All(other => other is not null && ModuleAnalysis.SameType(other, first))
            ? first
            : null;

    private static List<BoundType> Inner(IReadOnlyList<BoundType> peers, string holder) =>
        [.. peers.Where(peer => peer.Identity is BoundTypeIdentity.BuiltIn { Name: var name } && name == holder
                && peer.TypeArguments.Count == 1)
            .Select(peer => peer.TypeArguments[0])];

    private static bool IsNone(AstNode node) =>
        node is NoneExpr or IdentifierExpr { Name: "None" } or LiteralExpr { Kind: LiteralKind.None };

    private static bool HostJoins(IReadOnlyList<BoundType> types) =>
        types.All(type => type is { Identity: BoundTypeIdentity.BuiltIn { Name: var name }, TypeArguments.Count: 0 }
                          && ConversionLattice.IsNumeric(name));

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

    private static BoundType? LayerJoin(IReadOnlyList<BoundType> types, ModuleAnalysis analysis)
    {
        BoundType? joined = null;
        foreach (var type in types)
        {
            if (!ConversionLattice.IsStoredContainer(type, analysis)
                || ConversionLattice.UnaliasedType(type, analysis) is not { } plain)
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

    private static string? BuiltInReason(BoundType earlier, BoundType other, ModuleAnalysis analysis)
    {
        if (ConversionLattice.UnaliasedType(earlier, analysis) is not { } left
            || ConversionLattice.UnaliasedType(other, analysis) is not { } right)
        {
            return null;
        }
        while (ConversionLattice.IsStoredContainer(left) && ConversionLattice.IsStoredContainer(right)
               && string.Equals(ContainerName(left), ContainerName(right), StringComparison.Ordinal))
        {
            var at = left.TypeArguments.Count == 2
                && ConversionLattice.ComparisonJoin(left.TypeArguments[0], right.TypeArguments[0], analysis) is null ? 0
                : left.TypeArguments.Count - 1;
            (left, right) = (left.TypeArguments[at], right.TypeArguments[at]);
        }
        var (leftText, rightText) = (left.Type.Format(), right.Type.Format());
        var numbers = ConversionLattice.IsNumeric(left.Type.Name) && ConversionLattice.IsNumeric(right.Type.Name);
        if (numbers && (Aliased(earlier, analysis) ?? Aliased(other, analysis)) is { } alias)
            return $"`{alias.Type.Format()}` lands only at its base `{ConversionLattice.UnaliasedType(alias, analysis)!.Type.Format()}` where no slot widens it";
        if ((left.Type.Name, right.Type.Name) is ("LocalDateTime", "Instant") or ("Instant", "LocalDateTime"))
            return "the conversion lattice has no step between a `LocalDateTime` and an `Instant` (§3.15.1): "
                + TypeProse.Remedy("LocalDateTime", "Instant");
        return $"`{leftText}` and `{rightText}` are different types, and neither converts to the other";
    }

    private static BoundType? Aliased(BoundType type, ModuleAnalysis analysis) =>
        type.Identity is BoundTypeIdentity.Declared && ConversionLattice.UnaliasedType(type, analysis) is { Identity: BoundTypeIdentity.BuiltIn }
            ? type
            : null;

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

    private static BoundType? Element(BoundType type, ModuleAnalysis analysis) =>
        analysis.ResolveBaseType(type)?.Base switch
        {
            { Identity: BoundTypeIdentity.BuiltIn { Name: "List" or "Option" }, TypeArguments: [var argument] } => argument,
            { Identity: BoundTypeIdentity.BuiltIn { Name: "Map" }, TypeArguments: [_, var value] } => value,
            _ => null,
        };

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

    private static ConversionLattice.Mismatch? ElementMismatch(BoundType earlier, BoundType other, ModuleAnalysis analysis) =>
        analysis.DeclarationOf(Innermost(earlier, analysis)) is { } earlierDeclaration
        && analysis.DeclarationOf(Innermost(other, analysis)) is { } otherDeclaration
        && !ReferenceEquals(earlierDeclaration.Declaration, otherDeclaration.Declaration)
            ? new ConversionLattice.Mismatch(ConversionLattice.Misfit.Declaration, earlierDeclaration, otherDeclaration)
            : null;

    private static ConversionLattice.Mismatch? Clash(BoundType earlier, BoundType other, ModuleAnalysis analysis) =>
        ConversionLattice.Judge(earlier, other, analysis) is { } mismatch
        && ConversionLattice.Judge(other, earlier, analysis) is not null
            ? mismatch
            : null;
}
