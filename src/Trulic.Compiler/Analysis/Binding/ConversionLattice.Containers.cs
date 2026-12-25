using System;
using System.Collections.Generic;
using System.Linq;
using Policy = Trulic.Compiler.Analysis.ConversionLatticePolicy;

namespace Trulic.Compiler.Analysis.Binding;

internal static partial class ConversionLattice
{
    internal static bool ConstructedLands(BoundType type, BoundType join, ModuleAnalysis analysis) =>
        StoredLands(type, join, analysis, 0, new HashSet<string>(StringComparer.Ordinal), element: false, converts: true, instances: true, constructed: true);

    internal static bool StoredLands(BoundType type, BoundType join, ModuleAnalysis analysis) =>
        StoredLands(type, join, analysis, 0, new HashSet<string>(StringComparer.Ordinal), element: false, converts: true,
            instances: true);

    internal static bool ArgumentLands(BoundType argument, BoundType slotArgument, ModuleAnalysis analysis) =>
        StoredLands(argument, slotArgument, analysis, 1, new HashSet<string>(StringComparer.Ordinal), element: true,
            converts: true, instances: true, argument: true);

    internal static bool BuiltLands(BoundType type, BoundType join, ModuleAnalysis analysis) =>
        StoredLands(type, join, analysis, 0, new HashSet<string>(StringComparer.Ordinal), element: false, converts: true);

    internal static bool StoredCompares(BoundType type, BoundType join, ModuleAnalysis analysis) =>
        StoredLands(type, join, analysis, 0, new HashSet<string>(StringComparer.Ordinal), element: false, converts: true, wholePayload: false);

    internal static bool IsStoredTraitBesideItsShape(BoundType trait, BoundType shape, ModuleAnalysis analysis) =>
        ConversionLattice.IsStoredContainer(trait, analysis)
        && ConversionLattice.IsStoredContainer(shape, analysis)
        && Judge(trait, shape, analysis, resultArms: true) is { IsTraitBesideAShape: true }
        && StoredCompares(shape, trait, analysis);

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
            else if (fromContainer && toKind.Name == "Result"
                     || depth > 0 && fromContainer && toBase.TypeArguments.Count == 0 && Governs(toKind.Name, toKind.Name)
                     || toContainer && fromBase.TypeArguments.Count == 0 && Governs(fromKind.Name, fromKind.Name))
                return (from, to);
            return null;
        }
    }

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
        if (!visiting.Add((argument ? "argument " : "") + Key(type) + " at " + Key(join)))
            return true;
        if (depth > 16
            || analysis.ResolveBaseType(type) is not { Base: var typeBase }
            || analysis.ResolveBaseType(join) is not { Base: var joinBase } joinResolution)
        {
            return false;
        }
        if (argument && joinResolution.AliasHops > 0 && !analysis.AliasChainContains(type, join))
            return false;
        if (instances && IsGenericInstancePair(typeBase, joinBase, analysis))
        {
            return typeBase.TypeArguments.Zip(joinBase.TypeArguments, (argumentType, joined) =>
                    StoredLands(argumentType, joined, analysis, depth + 1, visiting, element: true, converts, wholePayload,
                        instances, argument: true, resultArms: resultArms))
                .All(lands => lands);
        }
        if (converts && element && TypeCaseFit(type, join, analysis) is { } fit)
        {
            if (depth == 0)
                return PayloadCase(type, join, analysis) is not null || AliasPathsMeet(type, join, analysis);
            if (fit.Fit is not Policy.CaseFit.Variants.NoCase)
                return ElementCase(type, join, analysis) is not null;
        }
        if (Traverses(typeBase, resultArms) || Traverses(joinBase, resultArms))
        {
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
        if (AliasPathsMeet(type, join, analysis))
            return true;
        var whole = Between(type, join, analysis);
        if (whole is null && Between(typeBase, join, analysis) is null)
            return false;
        // An alias converts to its base, and never to an alias over another scalar.
        if (whole is null && joinResolution.AliasHops > 0 && joinBase is { Identity: BoundTypeIdentity.BuiltIn })
            return false;
        return depth == 0
            || TraitConformance.Declares(type, join, analysis)
            || converts && Widens(Between(type, join, analysis))
            || ConversionLattice.UnaliasedType(type, analysis) is { } plain
               && ConversionLattice.UnaliasedType(join, analysis) is { } plainJoin
               && ModuleAnalysis.SameType(plain, plainJoin);
    }

    /// <summary>True when a value of <paramref name="value"/> fills <paramref name="slot"/> by a rebuild of what it
    /// holds: both are stored containers, or two instances of one generic declaration.</summary>
    internal static bool ConvertsContents(BoundType value, BoundType slot, ModuleAnalysis analysis) =>
        IsStoredContainer(value, analysis) && IsStoredContainer(slot, analysis)
        || analysis.ResolveBaseType(analysis.UnionOfCase(value) ?? value)?.Base is { } valueBase
            && analysis.ResolveBaseType(slot)?.Base is { } slotBase
            && IsGenericInstancePair(valueBase, slotBase, analysis);

    internal static bool IsGenericInstancePair(BoundType value, BoundType slot, ModuleAnalysis analysis) =>
        value.TypeArguments.Count > 0
        && value.Identity is BoundTypeIdentity.Declared
        && Equals(value.Identity, slot.Identity)
        && value.TypeArguments.Count == slot.TypeArguments.Count
        && analysis.DeclarationOf(value)?.Kind is TypeDeclarationKind.Shape or TypeDeclarationKind.Entity or TypeDeclarationKind.Union;

    private static bool WidensAsATypeArgument(Conversion? conversion) => conversion switch
    {
        null => false,
        Conversion.Path(var first, var second) => WidensAsATypeArgument(first) && WidensAsATypeArgument(second),
        _ => Policy.ConversionLatticePolicyFunctions.WidensAsATypeArgument(StepOf(conversion)),
    };

    private static bool Traverses(BoundType type, bool resultArms) =>
        IsStoredContainer(type)
        && Policy.ConversionLatticePolicyFunctions.StoredCarrier(ContainerName(type)!, resultArms);

    private static bool Widens(Conversion? conversion) =>
        conversion is Conversion.Widen or Conversion.Path(Conversion.Widen, _) or Conversion.Path(_, Conversion.Widen);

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

    internal static bool PayloadConvertsWhole(BoundType payload, ModuleAnalysis analysis) =>
        !IsContainerOrAlias(payload, analysis);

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

    private static bool AliasPathsMeet(BoundType type, BoundType join, ModuleAnalysis analysis) =>
        analysis.AliasChainContains(type, join) || analysis.AliasChainContains(join, type);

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
            Naming.TypeMappingPolicy.TypeMappingPolicyFunctions.CsType(leftName),
            Naming.TypeMappingPolicy.TypeMappingPolicyFunctions.CsType(rightName),
            StringComparison.Ordinal);
    }

    private static string? ContainerName(BoundType type) =>
        type.Identity is BoundTypeIdentity.BuiltIn { Name: var name } ? name : null;

    internal static bool IsStoredContainer(BoundType type) =>
        type is { Identity: BoundTypeIdentity.BuiltIn { Name: "List" or "Option" }, TypeArguments.Count: 1 }
            or { Identity: BoundTypeIdentity.BuiltIn { Name: "Map" or "Result" }, TypeArguments.Count: 2 };
}
