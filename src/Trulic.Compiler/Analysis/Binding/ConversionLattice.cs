using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Naming;
using Policy = Trulic.Compiler.Analysis.ConversionLatticePolicy;

namespace Trulic.Compiler.Analysis.Binding;

internal static partial class ConversionLattice
{
    public static Conversion? Between(BoundType value, BoundType slot, ModuleAnalysis analysis) =>
        Between(value, slot, analysis, inCaseFit: false);

    /// <summary>Whether C# converts a <paramref name="value"/> to <paramref name="slot"/> without a cast. The operator into
    /// an alias is explicit. C# applies one declared operator, so an alias does not reach <c>Rational</c>. It converts to a
    /// union by one type case also where Trulic finds two that fit.</summary>
    internal static bool IsImplicit(BoundType value, BoundType slot, ModuleAnalysis analysis) =>
        !ModuleAnalysis.SameType(value, slot) && TypeCaseFit(value, slot, analysis) is { } fit
            ? fit.Cases.Any(@case => @case.Step is Conversion.None or Conversion.Widen { To: not "Rational" })
            : Between(value, slot, analysis) switch
            {
                null or Conversion.ToAlias => false,
                Conversion.Path(Conversion.ToBase, Conversion.Widen { To: not "Rational" }) => true,
                Conversion.Path => false,
                _ => true,
            };

    private static Conversion? Between(BoundType value, BoundType slot, ModuleAnalysis analysis, bool inCaseFit)
    {
        if (Siblings(value, slot, analysis) is not null)
            return null;
        if (!inCaseFit && !ModuleAnalysis.SameType(value, slot) && TypeCaseFit(value, slot, analysis) is { } fit)
        {
            switch (fit.Fit)
            {
                case Policy.CaseFit.Variants.OwnType:
                    return new Conversion.ToCase(slot, fit.Cases.First(c => c.Step is Conversion.None).Case);
                case Policy.CaseFit.Variants.Converted:
                    var (name, _, converts) = fit.Cases.Single(c => c.Step is not Conversion.None);
                    return new Conversion.Path(converts, new Conversion.ToCase(slot, name));
                case Policy.CaseFit.Variants.Ambiguous:
                    return null;
            }
        }
        var (relation, hops) = Relate(value, slot, analysis);
        if (relation is null)
            return ThroughBases(value, slot, analysis);
        var step = Policy.ConversionLatticePolicyFunctions.StepOf(relation);
        if (!Policy.ConversionLatticePolicyFunctions.Fills(step))
            return null;
        return step switch
        {
            Policy.Step.Variants.Identity => Conversion.None.Instance,
            Policy.Step.Variants.Widen => new Conversion.Widen(BaseName(value, analysis), BaseName(slot, analysis)),
            Policy.Step.Variants.ToBase => new Conversion.ToBase(hops),
            Policy.Step.Variants.ToAlias => new Conversion.ToAlias(hops),
            Policy.Step.Variants.ToTrait => new Conversion.ToTrait(slot),
            Policy.Step.Variants.ToCase => new Conversion.ToCase(slot, CaseNameOf(value)),
            _ => null,
        };
    }

    internal static BoundTypeConversion? Spelling(
        Conversion? conversion, BoundType source, BoundType target, ModuleAnalysis analysis)
    {
        if (conversion is null
            || analysis.ResolveBaseType(source) is not { } sourceResolution
            || analysis.ResolveBaseType(target) is not { } targetResolution)
        {
            return null;
        }
        var (reads, links) = conversion switch
        {
            Conversion.ToBase(var hops) => (hops, 0),
            Conversion.ToAlias(var hops) => (0, hops),
            Conversion.Path(Conversion.ToBase(var hops), _) => (hops, 0),
            Conversion.Path(_, Conversion.ToAlias(var hops)) => (0, hops),
            Conversion.ToTrait => (sourceResolution.AliasHops, 0),
            _ => (0, 0),
        };
        var landings = new List<BoundType>(links);
        for (var i = links - 1; i >= 0; i--)
            landings.Add(targetResolution.AliasPath[i]);
        return new BoundTypeConversion(source, target, sourceResolution, targetResolution, reads, landings);
    }

    internal static BoundTypeConversion? Spelled(BoundType source, BoundType target, ModuleAnalysis analysis) =>
        Spelling(Between(source, target, analysis), source, target, analysis);

    public static bool JoinPicksOne(int candidates) =>
        Policy.ConversionLatticePolicyFunctions.JoinOf(candidates) is Policy.JoinOutcome.Variants.Joined;

    public static string? NumericJoin(string left, string right) =>
        Policy.ConversionLatticePolicyFunctions.NumericJoin(left, right) is { Length: > 0 } join ? join : null;

    /// <summary>The built-in number a list of <paramref name="elements"/> widens each element to when they are built-in
    /// numbers of more than one kind: <c>Rational</c> over any rational, else <c>Decimal</c> over any decimal, else
    /// <c>Integer</c>. Null when the elements share one type or one is not a built-in number.</summary>
    internal static string? MixedNumericListElement(IReadOnlyList<BoundType> elements)
    {
        if (elements.Count == 0 || elements.Skip(1).All(candidate => ModuleAnalysis.SameType(elements[0], candidate))
            || !elements.All(type => type.Identity is BoundTypeIdentity.BuiltIn { Name: "Integer" or "Decimal" or "Rational" }))
            return null;
        return elements.Any(type => type.Identity is BoundTypeIdentity.BuiltIn { Name: "Rational" }) ? "Rational"
            : elements.Any(type => type.Identity is BoundTypeIdentity.BuiltIn { Name: "Decimal" }) ? "Decimal"
            : "Integer";
    }

    private static (Policy.Relation? Relation, int Hops) Relate(
        BoundType value, BoundType slot, ModuleAnalysis analysis)
    {
        if (ModuleAnalysis.SameType(value, slot))
            return (Policy.Relation.SameType, 0);
        // A case a pattern narrowed fills its own union (#1241, D16).
        if (analysis.UnionOfCase(value) is { } union && ModuleAnalysis.SameType(union, slot))
            return (Policy.Relation.CaseOfUnion, 0);
        if (TraitConformance.TraitOf(slot, analysis) is { } trait
            && analysis.ResolvedDeclarationOf(value) is { IsRecord: true }
            && TraitConformance.UndeclaredBy(value, trait, analysis) is null)
            return (Policy.Relation.DeclaredTrait, 0);
        var valueResolution = analysis.ResolveBaseType(value);
        var slotResolution = analysis.ResolveBaseType(slot);
        if (valueResolution is null || slotResolution is null)
            return (Policy.Relation.Unrelated, 0);
        for (var hop = 1; hop < valueResolution.AliasPath.Count; hop++)
            if (ModuleAnalysis.SameType(valueResolution.AliasPath[hop], slot))
                return (Policy.Relation.AlongAliasChain, hop);
        for (var hop = 1; hop < slotResolution.AliasPath.Count; hop++)
            if (ModuleAnalysis.SameType(slotResolution.AliasPath[hop], value))
                return (Policy.Relation.IntoAliasChain, hop);
        if (value.Identity is BoundTypeIdentity.BuiltIn { Name: var valueName } && value.TypeArguments.Count == 0
            && slot.Identity is BoundTypeIdentity.BuiltIn { Name: var slotName } && slot.TypeArguments.Count == 0)
            return (Policy.Relation.Scalars(valueName, slotName), 0);
        return (null, 0);
    }

    private static Conversion.Path? ThroughBases(BoundType value, BoundType slot, ModuleAnalysis analysis)
    {
        if (analysis.ResolveBaseType(value) is not { } valueResolution
            || analysis.ResolveBaseType(slot) is not { } slotResolution
            || valueResolution.AliasHops > 0 && slotResolution.AliasHops > 0
            || valueResolution.AliasHops == 0 && slotResolution.AliasHops == 0
            || valueResolution.Base is not { Identity: BoundTypeIdentity.BuiltIn { Name: var valueBase }, TypeArguments.Count: 0 }
            || slotResolution.Base is not { Identity: BoundTypeIdentity.BuiltIn { Name: var slotBase }, TypeArguments.Count: 0 }
            || Policy.ConversionLatticePolicyFunctions.StepOf(Policy.Relation.Scalars(valueBase, slotBase))
                is not Policy.Step.Variants.Widen)
        {
            return null;
        }
        var widen = new Conversion.Widen(valueBase, slotBase);
        return valueResolution.AliasHops > 0
            ? new Conversion.Path(new Conversion.ToBase(valueResolution.AliasHops), widen)
            : new Conversion.Path(widen, new Conversion.ToAlias(slotResolution.AliasHops));
    }

    internal static (Policy.CaseFit Fit, IReadOnlyList<(string Case, BoundType Type, Conversion Step)> Cases)? TypeCaseFit(
        BoundType value, BoundType slot, ModuleAnalysis analysis)
    {
        if (analysis.ResolveBaseType(slot) is not { AliasHops: 0, Base: var union }
            || analysis.VariantDomainOf(union, analysis.VariantInjectionScope()) is not { HasTypeCases: true } domain)
        {
            return null;
        }
        var cases = new List<(string Case, BoundType Type, Conversion Step)>();
        foreach (var typeCase in domain.EffectiveVariants.Where(variant => variant.TypeCase is not null))
        {
            if (analysis.CaseTypeOf(union, typeCase.Name, analysis.VariantInjectionScope()) is not { } caseType)
                continue;
            if (ModuleAnalysis.SameType(value, caseType))
                cases.Add((typeCase.Name, caseType, Conversion.None.Instance));
            else if (Between(value, caseType, analysis, inCaseFit: true) is { } step && IsOneStep(step))
                cases.Add((typeCase.Name, caseType, step));
        }
        var own = cases.Count(c => c.Step is Conversion.None);
        var fit = Policy.ConversionLatticePolicyFunctions.CaseFitOf(own, cases.Count - own);
        return (fit, cases);
    }

    private static bool IsOneStep(Conversion step) => step is not (Conversion.Path or Conversion.ToCase);

    private static string CaseNameOf(BoundType value) =>
        value.Identity is BoundTypeIdentity.Case @case ? @case.CaseName : value.Name.Head;

    private static string BaseName(BoundType type, ModuleAnalysis analysis) =>
        analysis.ResolveBaseType(type)?.Base.Name.Head ?? type.Name.Head;

    // `Locale` keeps its name in C#, so the host mapping does not list it.
    private static readonly HashSet<string> Scalars =
        new(HostTypeMapping.HostMappedScalarNames, StringComparer.Ordinal) { "Locale" };

    public static IReadOnlyCollection<string> ScalarNames => Scalars;

    public static bool Governs(string? valueBase, string? slotBase) =>
        valueBase is not null && slotBase is not null
        && Scalars.Contains(valueBase) && Scalars.Contains(slotBase);

    public static bool Accepts(string valueBase, string slotBase) =>
        Policy.ConversionLatticePolicyFunctions.Fills(Policy.ConversionLatticePolicyFunctions.ScalarStep(valueBase, slotBase));

    public static bool EqualityAccepts(string leftBase, string rightBase) =>
        Policy.ConversionLatticePolicyFunctions.EqualityAccepts(leftBase, rightBase);

    public static bool IsNumeric(string baseType) =>
        ScalarArithmeticPolicy.ScalarArithmeticPolicyFunctions.IsNumeric(baseType);

    public static IEnumerable<(string Value, string Slot)> AcceptedPairs() =>
        from value in Scalars
        from slot in Scalars
        where Accepts(value, slot)
        select (value, slot);

    public static IEnumerable<(string Left, string Right)> EqualityAcceptedPairs() =>
        from left in Scalars
        from right in Scalars
        where EqualityAccepts(left, right)
        select (left, right);
}
