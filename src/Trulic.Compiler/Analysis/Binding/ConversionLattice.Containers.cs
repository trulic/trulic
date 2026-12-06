using System;
using System.Linq;
using Trulic.Compiler.Ast;
using Policy = Trulic.Compiler.Analysis.ConversionLatticePolicy;

namespace Trulic.Compiler.Analysis.Binding;

// Stored values: whether a value the host already holds lands at a type,
// layer by layer, as the emitter converts it (#1216, #1241 AC4).
internal static partial class ConversionLattice
{
    /// <summary>Constructed leaves enter their slots as whole values at every depth.</summary>
    internal static bool ConstructedLands(BoundType type, BoundType join, ModuleAnalysis analysis) =>
        StoredLands(type, join, analysis, 0, new HashSet<string>(StringComparer.Ordinal), element: false, converts: true, instances: true, constructed: true);

    /// <summary>
    /// Whether a stored value of <paramref name="type"/> lands at
    /// <paramref name="join"/>: the same type; one the host maps to the same
    /// type (<c>TypeMappingPolicy</c>); a <c>List</c>, an <c>Option</c>, a
    /// <c>Map</c> or a <c>Result</c> on both sides, through aliases, whose
    /// element, key and value, or arms land; and at the innermost
    /// layer a value that converts (<see cref="Between"/>): as a whole value,
    /// by any step; inside a stored container, element by element, through
    /// aliases over one type, to a trait the element declares, by a widening
    /// of the scalar lattice, or into the case of a union the element enters
    /// (<see cref="ElementCase"/>). An instance of a generic shape, entity or
    /// union lands at another instance of its declaration when each type
    /// argument does, by the stricter steps of <see cref="ArgumentLands"/>.
    /// The emitter's <c>ConvertContainerValue</c> is the other side.
    /// </summary>
    internal static bool StoredLands(BoundType type, BoundType join, ModuleAnalysis analysis) =>
        StoredLands(type, join, analysis, 0, new HashSet<string>(StringComparer.Ordinal), element: false, converts: true,
            instances: true);

    /// <summary>
    /// Whether a type argument of a stored generic instance lands at the slot
    /// instance's argument (§3.9): the same type, or one it reaches down its
    /// alias chain, by a widening of a number or into the case of a union it
    /// is the type of, as the policy's <c>WidensAsATypeArgument</c> decides,
    /// layer by layer through the containers and instances it holds. Nothing
    /// narrows: an argument enters no alias, not even one over its own type,
    /// and no trait.
    /// </summary>
    internal static bool ArgumentLands(BoundType argument, BoundType slotArgument, ModuleAnalysis analysis) =>
        StoredLands(argument, slotArgument, analysis, 1, new HashSet<string>(StringComparer.Ordinal), element: true,
            converts: true, instances: true, argument: true);

    /// <summary>Whether an operand an equality builds at the other
    /// operand's type lands there (<see cref="StoredLands"/>), with no
    /// instance at another instance of its declaration: two instances of
    /// one declaration compare only at the same type arguments, so the
    /// equality judges such a pair (<see cref="Judge"/>) and converts
    /// neither.</summary>
    internal static bool BuiltLands(BoundType type, BoundType join, ModuleAnalysis analysis) =>
        StoredLands(type, join, analysis, 0, new HashSet<string>(StringComparer.Ordinal), element: false, converts: true);

    /// <summary>Whether two stored containers compare element by element
    /// (<see cref="StoredLands"/>), the payload of an <c>Option</c> of a
    /// scalar included: an equality converts neither operand, so a payload
    /// enters a case only as an element does, and an
    /// <c>Option&lt;Integer&gt;</c> compares with no option of a union it
    /// reaches only by a widening or a step into an alias, as an
    /// <c>Integer</c> compares with no such union.</summary>
    internal static bool StoredCompares(BoundType type, BoundType join, ModuleAnalysis analysis) =>
        StoredLands(type, join, analysis, 0, new HashSet<string>(StringComparer.Ordinal), element: false, converts: true, wholePayload: false);

    internal static bool IsStoredTraitBesideItsShape(BoundType trait, BoundType shape, ModuleAnalysis analysis) =>
        ExpressionTypes.IsStoredContainer(trait, analysis)
        && ExpressionTypes.IsStoredContainer(shape, analysis)
        && Judge(trait, shape, analysis, resultArms: true) is { ValueIsATrait: true, Slot.Declaration: ShapeDecl }
        && StoredCompares(shape, trait, analysis);

    /// <summary>The first incompatible container kind at a slot, including
    /// inside matching List, Map or Option layers.</summary>
    internal static (BoundType Value, BoundType Slot)? ContainerKindClash(
        BoundType value, BoundType slot, ModuleAnalysis analysis)
    {
        var clash = Find(value, slot, 0);
        return clash is not null && Between(value, slot, analysis) is null && !StoredLands(value, slot, analysis)
            ? clash
            : null;

        (BoundType Value, BoundType Slot)? Find(BoundType from, BoundType to, int depth)
        {
            if (depth > 16 || ModuleAnalysis.SameType(from, to)
                || analysis.ResolveBaseType(from)?.Base is not { Identity: BoundTypeIdentity.BuiltIn fromKind } fromBase
                || analysis.ResolveBaseType(to)?.Base is not { Identity: BoundTypeIdentity.BuiltIn toKind } toBase)
                return null;
            var fromContainer = IsStoredContainer(fromBase) && fromKind.Name != "Result";
            var toContainer = IsStoredContainer(toBase) && toKind.Name != "Result";
            if (fromContainer && toContainer)
            {
                if (fromKind != toKind)
                    return (from, to);
                for (var i = 0; i < fromBase.TypeArguments.Count; i++)
                    if (Find(fromBase.TypeArguments[i], toBase.TypeArguments[i], depth + 1) is { } part)
                        return part;
            }
            else if (depth > 0 && fromContainer && toBase.TypeArguments.Count == 0 && Governs(toKind.Name, toKind.Name)
                     || toContainer && fromBase.TypeArguments.Count == 0 && Governs(fromKind.Name, fromKind.Name))
                return (from, to);
            return null;
        }
    }

    /// <summary>Whether a stored container lands at <paramref name="join"/>
    /// with no element that widens or enters a case (<see cref="StoredLands"/>):
    /// through aliases and traits alone, which only a conversion of the whole
    /// value reads through. <paramref name="resultArms"/> selects the carriers
    /// in <see cref="Policy.ConversionLatticePolicyFunctions.StoredCarrier"/>.</summary>
    internal static bool StoredLandsThroughAliases(BoundType type, BoundType join, ModuleAnalysis analysis, bool resultArms = true) =>
        StoredLands(type, join, analysis, 0, new HashSet<string>(StringComparer.Ordinal), element: false, converts: false, resultArms: resultArms);

    private static bool StoredLands(
        BoundType type, BoundType join, ModuleAnalysis analysis, int depth, HashSet<string> visiting, bool element, bool converts,
        bool wholePayload = true, bool instances = false, bool argument = false, bool resultArms = true, bool constructed = false)
    {
        if (Siblings(type, join, analysis) is not null)
            return false;
        if (ModuleAnalysis.SameType(type, join) || HostIdentical(type, join))
            return true;
        // A pair met again below itself is two recursive aliases over one
        // container (`type A: List<A>` at `type B: List<B>`): it lands if
        // the rest does, and the emitter's conversion calls itself there.
        if (!visiting.Add((argument ? "argument " : "") + Key(type) + " at " + Key(join)))
            return true;
        if (depth > 16
            || analysis.ResolveBaseType(type) is not { Base: var typeBase }
            || analysis.ResolveBaseType(join) is not { Base: var joinBase } joinResolution)
        {
            return false;
        }
        // A type argument enters no alias, though the alias's base would
        // take it (`Box<Integer>` at `Box<UserId>`).
        if (argument && joinResolution.AliasHops > 0 && !analysis.AliasChainContains(type, join))
            return false;
        // An instance at another instance of its declaration: each type
        // argument lands as an argument does, whatever holds the instance.
        if (instances && IsGenericInstancePair(typeBase, joinBase, analysis))
        {
            return typeBase.TypeArguments.Zip(joinBase.TypeArguments, (argumentType, joined) =>
                    StoredLands(argumentType, joined, analysis, depth + 1, visiting, element: true, converts, wholePayload,
                        instances, argument: true, resultArms: resultArms))
                .All(lands => lands);
        }
        // An element at a union enters the case it fills as a whole, a
        // container case included (`List<Card>` at `Hand(List<Card>, …)`).
        // An option's scalar payload, met at depth 0, converts as a whole
        // value does, so it enters the case any one step fills
        // (`PayloadCase`). An element that fills no case, such as an alias
        // over the union, is read as any other element below.
        if (converts && element && TypeCaseFit(type, join, analysis) is { } fit)
        {
            if (depth == 0)
                return PayloadCase(type, join, analysis) is not null || AliasPathsMeet(type, join, analysis);
            if (fit.Fit is not Policy.CaseFit.Variants.NoCase)
                return ElementCase(type, join, analysis) is not null;
        }
        if (Traverses(typeBase, resultArms) || Traverses(joinBase, resultArms))
        {
            // A stored option of a scalar converts its payload as a whole
            // value, by `Map`; anything deeper converts element by element.
            var payloadAsWhole = wholePayload && depth == 0 && ContainerName(typeBase) == "Option"
                && PayloadConvertsWhole(typeBase.TypeArguments[0], analysis);
            return Traverses(typeBase, resultArms) && Traverses(joinBase, resultArms)
                && string.Equals(ContainerName(typeBase), ContainerName(joinBase), StringComparison.Ordinal)
                && typeBase.TypeArguments.Zip(joinBase.TypeArguments, (held, joined) =>
                        StoredLands(held, joined, analysis, constructed || payloadAsWhole ? 0 : depth + 1, visiting, element: true, converts, wholePayload,
                            instances, argument, resultArms, constructed))
                    .All(lands => lands);
        }
        if (type.Identity is BoundTypeIdentity.TypeParameter || join.Identity is BoundTypeIdentity.TypeParameter)
            return true;
        if (argument)
        {
            return analysis.AliasChainContains(type, join)
                || WidensAsATypeArgument(Between(type, join, analysis))
                || WidensAsATypeArgument(Between(typeBase, join, analysis));
        }
        // An alias and a type on its path, an instantiation among them
        // (`type IB: Box<Integer>`), meet: the value reads through its hops.
        if (AliasPathsMeet(type, join, analysis))
            return true;
        // A value converts as itself, or as its alias's base: a `Count`
        // widens to a `Decimal` through its `Integer`.
        if (Between(type, join, analysis) is null && Between(typeBase, join, analysis) is null)
            return false;
        // A shape that declares a trait converts to it element by element
        // too: the emitter casts each one to the trait's interface (#1220).
        return depth == 0
            || TraitConformance.Declares(type, join, analysis)
            || converts && Widens(Between(type, join, analysis))
            || ExpressionTypes.UnaliasedType(type, analysis) is { } plain
               && ExpressionTypes.UnaliasedType(join, analysis) is { } plainJoin
               && ModuleAnalysis.SameType(plain, plainJoin);
    }

    /// <summary>Whether a value's type and a slot's are two instances of one
    /// generic shape, entity or union, each read through its aliases. A
    /// union that lists types as its cases is one too: the case it holds
    /// converts as a field does.</summary>
    internal static bool IsGenericInstancePair(BoundType value, BoundType slot, ModuleAnalysis analysis) =>
        value.TypeArguments.Count > 0
        && value.Identity is BoundTypeIdentity.Declared
        && Equals(value.Identity, slot.Identity)
        && value.TypeArguments.Count == slot.TypeArguments.Count
        && analysis.DeclarationOf(value)?.Declaration is ShapeDecl or EntityDecl or UnionDecl;

    /// <summary>Whether a conversion takes only steps a type argument may
    /// take (the policy's <c>WidensAsATypeArgument</c>), each step of a
    /// path among them.</summary>
    private static bool WidensAsATypeArgument(Conversion? conversion) => conversion switch
    {
        null => false,
        Conversion.Path(var first, var second) => WidensAsATypeArgument(first) && WidensAsATypeArgument(second),
        _ => Policy.ConversionLatticePolicyFunctions.WidensAsATypeArgument(StepOf(conversion)),
    };

    private static bool Traverses(BoundType type, bool resultArms) =>
        IsStoredContainer(type)
        && Policy.ConversionLatticePolicyFunctions.StoredCarrier(ContainerName(type)!, resultArms);

    /// <summary>A step of the scalar lattice that widens a number, alone or
    /// beside an alias's read or link (<see cref="Between"/>).</summary>
    private static bool Widens(Conversion? conversion) =>
        conversion is Conversion.Widen or Conversion.Path(Conversion.Widen, _) or Conversion.Path(_, Conversion.Widen);

    /// <summary>
    /// The type of the case of <paramref name="slot"/>'s union that a stored
    /// element of <paramref name="value"/> enters (§3.5.3): the case of its
    /// own type, or the one case it reaches down its alias chain, as the
    /// policy's <c>EntersACaseAsAnElement</c> decides. Null where the slot is
    /// no union with type cases or the element enters no case.
    /// </summary>
    internal static BoundType? ElementCase(BoundType value, BoundType slot, ModuleAnalysis analysis)
    {
        if (ModuleAnalysis.SameType(value, slot) || TypeCaseFit(value, slot, analysis) is not { } fit)
            return null;
        var (_, type, step) = fit.Fit switch
        {
            Policy.CaseFit.Variants.OwnType => fit.Cases.First(c => c.Step is Conversion.None),
            Policy.CaseFit.Variants.Converted => fit.Cases.Single(),
            _ => default,
        };
        return type is not null && Policy.ConversionLatticePolicyFunctions.EntersACaseAsAnElement(StepOf(step))
            ? type
            : null;
    }

    /// <summary>
    /// The type of the case of <paramref name="slot"/>'s union that the
    /// scalar payload of a stored <c>Option</c> of <paramref name="value"/>
    /// enters, as a whole value fills it: the case of its own type, or the
    /// one case it reaches by one step (§3.5.3), or, for an alias that fills
    /// no case, the one its base reaches (a <c>Count</c> widens into a
    /// <c>Decimal</c> case through its <c>Integer</c>). Null where the slot
    /// is no union with type cases, or the payload fills no one case.
    /// </summary>
    internal static BoundType? PayloadCase(BoundType value, BoundType slot, ModuleAnalysis analysis)
    {
        if (ModuleAnalysis.SameType(value, slot) || TypeCaseFit(value, slot, analysis) is not { } fit)
            return null;
        if (fit.Fit is Policy.CaseFit.Variants.NoCase)
        {
            return analysis.ResolveBaseType(value) is { AliasHops: > 0, Base: var plain }
                && !ModuleAnalysis.SameType(plain, value)
                && TypeCaseFit(plain, slot, analysis) is { Fit: not Policy.CaseFit.Variants.NoCase }
                ? PayloadCase(plain, slot, analysis)
                : null;
        }
        return fit.Fit switch
        {
            Policy.CaseFit.Variants.OwnType => fit.Cases.First(c => c.Step is Conversion.None).Type,
            Policy.CaseFit.Variants.Converted => fit.Cases.Single().Type,
            _ => null,
        };
    }

    /// <summary>Whether a stored option's payload of this type converts as a
    /// whole value (<see cref="PayloadCase"/>): a scalar, not a container
    /// or an alias over one.</summary>
    internal static bool PayloadConvertsWhole(BoundType payload, ModuleAnalysis analysis) =>
        !IsContainerOrAlias(payload, analysis);

    /// <summary>The policy's step for one step of a conversion; a path of
    /// two is no one step.</summary>
    private static Policy.Step StepOf(Conversion conversion) => conversion switch
    {
        Conversion.None => Policy.Step.Identity,
        Conversion.Widen => Policy.Step.Widen,
        Conversion.ToBase => Policy.Step.ToBase,
        Conversion.ToAlias => Policy.Step.ToAlias,
        Conversion.ToTrait => Policy.Step.ToTrait,
        Conversion.ToCase => Policy.Step.ToCase,
        _ => Policy.Step.Refused,
    };

    private static bool IsContainerOrAlias(BoundType type, ModuleAnalysis analysis) =>
        analysis.ResolveBaseType(type) is not { Base: var resolved } || IsStoredContainer(resolved);

    /// <summary>Whether either type occurs on the other's alias chain.</summary>
    private static bool AliasPathsMeet(BoundType type, BoundType join, ModuleAnalysis analysis) =>
        analysis.AliasChainContains(type, join) || analysis.AliasChainContains(join, type);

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
            return string.Equals(leftName, rightName, StringComparison.Ordinal)
                && left.TypeArguments.Zip(right.TypeArguments, (l, r) => ModuleAnalysis.SameType(l, r) || HostIdentical(l, r)).All(same => same);
        }
        return string.Equals(
            CodeGen.TypeMappingPolicy.TypeMappingPolicyFunctions.CsType(leftName),
            CodeGen.TypeMappingPolicy.TypeMappingPolicyFunctions.CsType(rightName),
            StringComparison.Ordinal);
    }

    private static string? ContainerName(BoundType type) =>
        type.Identity is BoundTypeIdentity.BuiltIn { Name: var name } ? name : null;

    internal static bool IsStoredContainer(BoundType type) =>
        type is { Identity: BoundTypeIdentity.BuiltIn { Name: "List" or "Option" }, TypeArguments.Count: 1 }
            or { Identity: BoundTypeIdentity.BuiltIn { Name: "Map" or "Result" }, TypeArguments.Count: 2 };
}
