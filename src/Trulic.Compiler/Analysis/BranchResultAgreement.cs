using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// The results of a branch that no slot types must share a type (#1216). A
/// slot gives each result of an <c>if</c>, <c>match</c> or <c>table</c> its
/// type, so the emitter lands each one there; where nothing does — the value
/// of an unannotated <c>let</c>, an operand of <c>==</c> beside one that
/// types as nothing, the receiver of an intrinsic member, and a
/// <c>Some</c> payload, a list literal element, a <c>List.Repeat</c> item,
/// an added item or a <c>map</c> callback body inside one of them — the host
/// reads the branch's type from its results alone, and two results of
/// different declarations, or of two instantiations of one generic shape or
/// entity, have none (CS0173, CS8506). The results are read in their own
/// scopes (<see cref="ResultSites.Of"/>) and judged as a value at a slot is
/// (<see cref="Binding.ConversionLattice.Judge"/>) over the whole set: the results agree
/// when one of them is a type every result fills, so two shapes beside a
/// trait result they declare agree, and an alias and its base (which the binder joins at the
/// base, <see cref="ExpressionTypes.BranchJoin"/>), the variants of one union, a
/// shape beside a trait it declares, <c>None</c> beside <c>Some(x)</c>, an
/// empty list beside a full one and two numeric types agree.
/// </summary>
internal static class BranchResultAgreement
{
    /// <summary>A branch whose result <paramref name="Result"/> has no
    /// common type with an earlier result of type <paramref name="Earlier"/>.</summary>
    internal sealed record Disagreement(
        AstNode Branch, AstNode Result, BoundType Earlier, BoundType Other, ConversionLattice.Mismatch? Mismatch,
        string? BuiltInReason = null)
    {
        /// <summary>The traits both results declare, when two or more do and
        /// so none is the join (#1241, D4).</summary>
        public IReadOnlyList<BoundType> Traits { get; init; } = [];
    }

    /// <summary>
    /// Each branch below <paramref name="value"/> (the value itself, or one
    /// inside a <c>Some</c>, a list builder or a <c>map</c> callback) whose
    /// results have no common type, with the first result that disagrees
    /// with an earlier one. A value no slot types is passed here.
    /// </summary>
    public static IReadOnlyList<Disagreement> Of(
        AstNode value,
        IReadOnlyDictionary<string, string> scope,
        IReadOnlyDictionary<string, TypeRef> types,
        IReadOnlyDictionary<string, BoundType>? boundTypes,
        ModuleAnalysis analysis)
    {
        var found = new List<Disagreement>();
        var branches = new List<AstNode>();
        var results = new Dictionary<AstNode, List<ResultSites.OwnResult>>(ByReference.Instance);
        foreach (var result in ResultSites.Of(value, scope, types, boundTypes, analysis, typeSomeByPayload: true))
        {
            if (result.Branch is not { } branch)
                continue;
            if (!results.TryGetValue(branch, out var list))
            {
                results[branch] = list = [];
                branches.Add(branch);
            }
            list.Add(result);
        }
        Func<AstNode, BoundType?>? typeOf = null;
        foreach (var branch in branches)
        {
            var group = results[branch];
            var landed = group.Select(result => result.InBranch(analysis)).ToList();
            typeOf ??= TypesUnder(value, scope, types, boundTypes, analysis);
            // The whole set is judged by the one owner the emitter also
            // reads: results that clash pairwise still agree when one of them
            // is a type every result fills and lands at.
            var join = JoinOf(branch, typeOf, analysis);
            if (join.Agrees)
                continue;
            var reported = false;
            for (var i = 1; i < landed.Count && !reported; i++)
            {
                if (Enumerable.Range(0, i)
                        .Select(j => (Earlier: landed[j], Mismatch: Clash(landed[j], landed[i], analysis)))
                        .FirstOrDefault(pair => pair.Mismatch is not null) is { Mismatch: { } mismatch } clash)
                {
                    found.Add(new Disagreement(branch, group[i].Node, clash.Earlier, landed[i], mismatch)
                    {
                        Traits = join.Traits.Count > 1 ? join.Traits : [],
                    });
                    reported = true;
                    break;
                }
                // A list or an option of a shape beside one of a trait it
                // declares: the declarations agree, but the host converts no
                // container to one of another element.
                if (Enumerable.Range(0, i)
                        .Where(j => !Fills(landed[i], landed[j], analysis) && !Fills(landed[j], landed[i], analysis))
                        .Select(j => (Earlier: landed[j], Mismatch: ElementMismatch(landed[j], landed[i], analysis)))
                        .FirstOrDefault(pair => pair.Mismatch is not null) is { Mismatch: { } element } inside)
                {
                    found.Add(new Disagreement(branch, group[i].Node, inside.Earlier, landed[i], element));
                    reported = true;
                    break;
                }
            }
            // Built-in types, or containers, that land at no one type: the
            // first pair neither of which lands at the other, else the first
            // result that differs from the first. An empty list among the
            // results is TRULIC2121's, which names what it lacks.
            reported |= ResultFlow.Leaves(branch).Any(leaf => Unwrap(leaf) is ListExpr { Elements.Count: 0 });
            for (var i = 1; i < landed.Count && !reported; i++)
            {
                for (var j = 0; j < i && !reported; j++)
                {
                    if (!StoredLands(landed[i], landed[j], analysis) && !StoredLands(landed[j], landed[i], analysis))
                    {
                        found.Add(new Disagreement(branch, group[i].Node, landed[j], landed[i], null,
                            BuiltInReason(landed[j], landed[i], analysis)));
                        reported = true;
                    }
                }
            }
            // Else the first result, as the join read it, that differs from
            // the first: a builder that types only by its syntax among them.
            for (var i = 1; i < join.Results.Count && !reported; i++)
            {
                var (first, other) = (join.Results[0].Type, join.Results[i].Type);
                if (!ModuleAnalysis.SameType(first, other))
                {
                    found.Add(new Disagreement(branch, join.Results[i].Leaf, first, other, null,
                        BuiltInReason(first, other, analysis)));
                    reported = true;
                }
            }
        }
        return found;
    }

    /// <summary>The one answer to whether the results of a branch no slot
    /// types join, and at what type (#1216): <see cref="Agrees"/> when they
    /// do, with <see cref="Type"/> the type the emitter lands every result
    /// at, or null where the host joins them itself (one type, or plain
    /// numbers). <see cref="Unknown"/> when a result types as nothing and is
    /// no builder, so nothing here judges it.</summary>
    internal sealed record BranchJoin(
        bool Agrees, BoundType? Type, bool Unknown, IReadOnlyList<(AstNode Leaf, BoundType Type)> Results)
    {
        /// <summary>The traits every result declares, where the results do
        /// not join: two or more, and nothing picks one.</summary>
        public IReadOnlyList<BoundType> Traits { get; init; } = [];
    }

    /// <summary>
    /// Whether the results of <paramref name="branch"/> join, and at what
    /// type, read by the analysis (which refuses where they do not) and by
    /// the emitter (which lands every result at the type): the one type a
    /// candidate is, among the results' own common type
    /// (<see cref="ExpressionTypes.CommonType"/>), each result's type and
    /// each read through its aliases, that every result fills
    /// (<see cref="Fills"/>) and lands at, layer by layer
    /// (<see cref="Lands"/>). Plain built-in numbers, and a <c>LocalDateTime</c>
    /// beside an <c>Instant</c>, are joined by the host as whole values.
    /// <paramref name="typeOf"/> types a node in its own scope.
    /// </summary>
    internal static BranchJoin JoinOf(AstNode branch, Func<AstNode, BoundType?> typeOf, ModuleAnalysis analysis)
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
        // Shapes and entities with no common type join at the one trait they
        // all declare (#1241, D4), after every type above.
        var traits = SharedTraits(typed, analysis);
        if (ConversionLattice.JoinPicksOne(traits.Count))
            candidates.Add(traits[0]);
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
        return new BranchJoin(false, null, unknown, read) { Traits = traits };
    }

    /// <summary>The traits every result's shape or entity declares, in the
    /// order the first declares them. Empty when a result is no shape or
    /// entity.</summary>
    internal static IReadOnlyList<BoundType> SharedTraits(IReadOnlyList<BoundType> types, ModuleAnalysis analysis)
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

    /// <summary>The type a builder that types as nothing on its own gives,
    /// read from its syntax the same way wherever it is asked: a literal's
    /// own type, a <c>Some</c> as an option of its payload's, and a list
    /// literal as a list of its first element that types.</summary>
    private static BoundType? BuilderType(AstNode result, Func<AstNode, BoundType?> typeOf, ModuleAnalysis analysis, int depth)
    {
        var node = Unwrap(result);
        if (depth > 16 || ResultFlow.Branches(node))
            return null;
        if (node is LiteralExpr { Kind: var kind } literal && LiteralTypeName(kind) is { } name)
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

    private static string? LiteralTypeName(LiteralKind kind) => kind switch
    {
        LiteralKind.Integer => "Integer",
        LiteralKind.Decimal => "Decimal",
        LiteralKind.String => "String",
        LiteralKind.Boolean => "Boolean",
        _ => null,
    };

    private static AstNode Unwrap(AstNode node) => node is ExprStatement { Expression: var inner } ? inner : node;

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
    /// lands its parts, so a stored part starts its own layers there); <c>None</c> at any option; a whole-number constant
    /// at a number it fits, a fractional one at <c>Decimal</c>; and any other
    /// value as it is stored (<see cref="StoredLands"/>). A part that types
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
            return element.Container == "Option" || typeOf(node) is { } none && StoredLands(none, join, analysis);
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
            return fractional == "Decimal";
        return typeOf(node) is not { } type || StoredLands(type, join, analysis);
    }

    private static string? NumberName(BoundType type) =>
        type is { Identity: BoundTypeIdentity.BuiltIn { Name: var name }, TypeArguments.Count: 0 }
        && ConversionLattice.IsNumeric(name)
            ? name
            : null;

    /// <summary>
    /// Whether a stored value of <paramref name="type"/> lands at
    /// <paramref name="join"/>: the same type; one the host maps to the same
    /// type (<c>TypeMappingPolicy</c>); a <c>List</c> or an <c>Option</c> on both
    /// sides, through aliases, whose element lands; and at the innermost
    /// layer a value that converts (<see cref="ConversionLattice.Between"/>):
    /// as a whole value, by widening or through aliases or a trait; inside a
    /// stored container, only through aliases over one type or to a trait
    /// the element declares, since the emitter converts a stored container
    /// element by element and widens no number there. The emitter's ConvertContainerValue is the other side.
    /// </summary>
    internal static bool StoredLands(BoundType type, BoundType join, ModuleAnalysis analysis) =>
        StoredLands(type, join, analysis, 0);

    private static bool StoredLands(BoundType type, BoundType join, ModuleAnalysis analysis, int depth)
    {
        if (ModuleAnalysis.SameType(type, join) || HostIdentical(type, join))
            return true;
        if (depth > 16
            || analysis.ResolveBaseType(type)?.Base is not { } typeBase
            || analysis.ResolveBaseType(join)?.Base is not { } joinBase)
        {
            return false;
        }
        if (IsContainer(typeBase) || IsContainer(joinBase))
        {
            // A stored option of a scalar converts its payload as a whole
            // value, by `Map`; anything deeper converts only through aliases.
            var payloadAsWhole = depth == 0 && ContainerName(typeBase) == "Option"
                && !IsContainerOrAlias(typeBase.TypeArguments[0], analysis);
            return IsContainer(typeBase) && IsContainer(joinBase)
                && string.Equals(ContainerName(typeBase), ContainerName(joinBase), System.StringComparison.Ordinal)
                && StoredLands(typeBase.TypeArguments[0], joinBase.TypeArguments[0], analysis, payloadAsWhole ? 0 : depth + 1);
        }
        if (type.Identity is BoundTypeIdentity.TypeParameter || join.Identity is BoundTypeIdentity.TypeParameter)
            return true;
        // An alias and a type on its path, an instantiation among them
        // (`type IB: Box<Integer>`), meet: the value reads through its hops.
        if (AliasPathsMeet(type, join, analysis))
            return true;
        // A value converts as itself, or as its alias's base: a `Count`
        // widens to a `Decimal` through its `Integer`.
        if (ConversionLattice.Between(type, join, analysis) is null && ConversionLattice.Between(typeBase, join, analysis) is null)
            return false;
        // A shape that declares a trait converts to it element by element
        // too: the emitter casts each one to the trait's interface (#1220).
        return depth == 0
            || TraitConformance.Declares(type, join, analysis)
            || ExpressionTypes.UnaliasedType(type, analysis) is { } plain
               && ExpressionTypes.UnaliasedType(join, analysis) is { } plainJoin
               && ModuleAnalysis.SameType(plain, plainJoin);
    }

    private static bool IsContainerOrAlias(BoundType type, ModuleAnalysis analysis) =>
        analysis.ResolveBaseType(type) is not { Base: var resolved } || IsContainer(resolved);

    /// <summary>Whether two types share a type on their alias paths, so a
    /// value of one reads through its aliases to it and lands back through
    /// the other's.</summary>
    internal static bool AliasPathsMeet(BoundType type, BoundType join, ModuleAnalysis analysis) =>
        analysis.ResolveBaseType(type) is { } source
        && analysis.ResolveBaseType(join) is { } target
        && source.AliasPath.Any(step => target.AliasPath.Any(other => ModuleAnalysis.SameType(step, other)));

    /// <summary>Two built-in types the host maps to one type, at every
    /// layer (<c>TypeMappingPolicy</c>).</summary>
    private static bool HostIdentical(BoundType left, BoundType right)
    {
        if (left.Identity is not BoundTypeIdentity.BuiltIn { Name: var leftName }
            || right.Identity is not BoundTypeIdentity.BuiltIn { Name: var rightName }
            || left.TypeArguments.Count != right.TypeArguments.Count)
        {
            return false;
        }
        if (left.TypeArguments.Count > 0)
        {
            return string.Equals(leftName, rightName, System.StringComparison.Ordinal)
                && left.TypeArguments.Zip(right.TypeArguments, (l, r) => ModuleAnalysis.SameType(l, r) || HostIdentical(l, r)).All(same => same);
        }
        return string.Equals(
            CodeGen.TypeMappingPolicy.TypeMappingPolicyFunctions.CsType(leftName),
            CodeGen.TypeMappingPolicy.TypeMappingPolicyFunctions.CsType(rightName),
            System.StringComparison.Ordinal);
    }

    /// <summary>A node's type in its own scope, for every node below
    /// <paramref name="value"/>.</summary>
    private static Func<AstNode, BoundType?> TypesUnder(
        AstNode value,
        IReadOnlyDictionary<string, string> scope,
        IReadOnlyDictionary<string, TypeRef> types,
        IReadOnlyDictionary<string, BoundType>? boundTypes,
        ModuleAnalysis analysis)
    {
        var sites = new Dictionary<AstNode, BoundSite>(ByReference.Instance);
        foreach (var site in BoundSites.CollectUnder(value, scope, types, boundTypes, analysis, _ => true))
            sites[Unwrap(site.Node)] = site;
        return node => sites.TryGetValue(Unwrap(node), out var site)
            ? ExpressionTypes.Read(Unwrap(node), site.Scope, site.Types, site.BoundTypes, analysis, site.Binders)
            : null;
    }

    private static string? ContainerName(BoundType type) =>
        type.Identity is BoundTypeIdentity.BuiltIn { Name: var name } ? name : null;

    private static bool IsContainer(BoundType type) =>
        type is { Identity: BoundTypeIdentity.BuiltIn { Name: "List" or "Option" }, TypeArguments.Count: 1 };

    /// <summary>Why two built-in results have no common type, naming the
    /// layer where they part; null where either holds a declaration there.</summary>
    private static string? BuiltInReason(BoundType earlier, BoundType other, ModuleAnalysis analysis)
    {
        if (ExpressionTypes.UnaliasedType(earlier, analysis) is not { } left
            || ExpressionTypes.UnaliasedType(other, analysis) is not { } right)
        {
            return null;
        }
        var nested = false;
        while (IsContainer(left) && IsContainer(right)
               && string.Equals(ContainerName(left), ContainerName(right), System.StringComparison.Ordinal))
        {
            (left, right, nested) = (left.TypeArguments[0], right.TypeArguments[0], true);
        }
        var (leftText, rightText) = (left.Type.Format(), right.Type.Format());
        var numbers = ConversionLattice.IsNumeric(left.Type.Name) && ConversionLattice.IsNumeric(right.Type.Name);
        if (nested && numbers)
            return $"a container of `{leftText}` converts to no container of `{rightText}`, though the two numbers widen one at a time";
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
    /// (<see cref="Binding.ConversionLattice.Judge"/>), and a trait is one the result's
    /// declaration declares.
    /// Inside a <c>List</c> or an <c>Option</c> a trait is filled only by
    /// itself, since the host converts no container to one of another
    /// element.</summary>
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

    /// <summary>The element of a <c>List</c> or the payload of an
    /// <c>Option</c>, through aliases; null for any other type.</summary>
    private static BoundType? Element(BoundType type, ModuleAnalysis analysis) =>
        analysis.ResolveBaseType(type)?.Base is
            { Identity: BoundTypeIdentity.BuiltIn { Name: "List" or "Option" }, TypeArguments: [var argument] }
            ? argument
            : null;

    /// <summary>The type inside every <c>Option</c> and <c>List</c> layer,
    /// through aliases. An alias that names itself through a container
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

    /// <summary>Whether a branch below <paramref name="value"/> gives results
    /// with no common type, as <see cref="Of"/> reads it.</summary>
    public static bool Disagrees(
        AstNode value,
        IReadOnlyDictionary<string, string> scope,
        IReadOnlyDictionary<string, TypeRef> types,
        IReadOnlyDictionary<string, BoundType>? boundTypes,
        ModuleAnalysis analysis) =>
        Of(value, scope, types, boundTypes, analysis).Count > 0;

    /// <summary>Why two results have no common type: neither fills the
    /// other's type. Null where either does.</summary>
    private static ConversionLattice.Mismatch? Clash(BoundType earlier, BoundType other, ModuleAnalysis analysis) =>
        ConversionLattice.Judge(earlier, other, analysis) is { } mismatch
        && ConversionLattice.Judge(other, earlier, analysis) is not null
            ? mismatch
            : null;

    /// <summary>The refusal of one disagreement, at the result that
    /// disagrees. Each code is raised by name, so the prose gate reads its
    /// severity.</summary>
    public static Diagnostic Diagnose(Disagreement disagreement)
    {
        var (earlier, other) = (disagreement.Earlier.Type.Format(), disagreement.Other.Type.Format());
        var reason = disagreement.Mismatch switch
        {
            null => disagreement.BuiltInReason ?? "neither converts to the other",
            { Kind: ConversionLattice.Misfit.TypeArguments } =>
                "their type arguments differ, and a generic type converts to no other instantiation of itself",
            _ when disagreement.Traits.Count > 1 =>
                $"they share the traits {string.Join(" and ", disagreement.Traits.Select(trait => $"`{trait.Type.Format()}`"))}, "
                + "and nothing here picks one",
            var mismatch => TypeProse.Reason(mismatch, "their"),
        };
        var message = $"The branches of this {KindOf(disagreement.Branch)} give `{earlier}` and `{other}`, which have no common type: "
            + reason + ". Nothing here states the type the value fills. "
            + "Make every branch give one type, or state the type, as `let v: T = …` does.";
        // Built-in types are the scalar slot rule's; declarations are the
        // declared slot rule's.
        return disagreement.Mismatch switch
        {
            null => new Diagnostic(
                DiagnosticCodes.ScalarSlotTypeMismatch, message, DiagnosticSeverity.Error, disagreement.Result.Location),
            { Kind: ConversionLattice.Misfit.TypeArguments } => new Diagnostic(
                DiagnosticCodes.GenericTypeArgumentMismatch, message, DiagnosticSeverity.Error, disagreement.Result.Location),
            _ => new Diagnostic(
                DiagnosticCodes.DeclaredTypeMismatch, message, DiagnosticSeverity.Error, disagreement.Result.Location),
        };
    }

    private static string KindOf(AstNode branch) => branch switch
    {
        IfExpr => "`if`",
        MatchExpr => "`match`",
        TableExpr => "`table`",
        _ => "block",
    };

    private sealed class ByReference : IEqualityComparer<AstNode>
    {
        public static readonly ByReference Instance = new();
        public bool Equals(AstNode? x, AstNode? y) => ReferenceEquals(x, y);
        public int GetHashCode(AstNode obj) => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj);
    }
}
