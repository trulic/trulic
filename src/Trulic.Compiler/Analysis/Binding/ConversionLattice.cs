using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;
using Policy = Trulic.Compiler.Analysis.ConversionLatticePolicy;

namespace Trulic.Compiler.Analysis.Binding;

/// <summary>
/// The C# adapter of <c>ConversionLatticePolicy.trulic</c>: it relates a
/// value's bound type to a slot's bound type in the policy's vocabulary and
/// maps the policy's step to the <see cref="Conversion"/> the typed table
/// records. The rule itself lives in the policy module.
/// </summary>
internal static partial class ConversionLattice
{
    /// <summary>
    /// The conversion a value of <paramref name="value"/> takes to fill a
    /// slot of <paramref name="slot"/>, or null where the lattice refuses it.
    /// The alias chains are read first, whatever the types' arguments, so an
    /// alias over a container reaches its base and back. A number at a wider
    /// number takes the scalar step between their bases, read through the
    /// chain of at most one alias: <c>Integer</c> at <c>type Money:
    /// Decimal</c> widens and then enters the alias (a
    /// <see cref="Conversion.Path"/>). Two aliases convert only along one
    /// chain.
    /// </summary>
    public static Conversion? Between(BoundType value, BoundType slot, ModuleAnalysis analysis)
    {
        if (Siblings(value, slot, analysis) is not null)
            return null;
        // A value at a union that lists types as its cases fills the case
        // D8b picks: its own type, else the one it converts to (#1241).
        if (!ModuleAnalysis.SameType(value, slot) && TypeCaseFit(value, slot, analysis) is { } fit)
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

    /// <summary>
    /// The alias reads and links that spell <paramref name="conversion"/> of a
    /// <paramref name="source"/> value at a <paramref name="target"/> slot:
    /// the <c>.Value</c> reads down the value's chain (<see cref="Conversion.ToBase"/>,
    /// or an alias over a shape at a trait), and the links up the slot's chain
    /// from the base (<see cref="Conversion.ToAlias"/>), innermost first. A
    /// <see cref="Conversion.Path"/> spells both of its steps; a widening is
    /// the host's. Null where the lattice refuses the pair.
    /// </summary>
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

    /// <summary>The spelling of the lattice's conversion between two types
    /// at a position the typed table does not hold, such as an element of a
    /// stored container (<see cref="Spelling"/>).</summary>
    internal static BoundTypeConversion? Spelled(BoundType source, BoundType target, ModuleAnalysis analysis) =>
        Spelling(Between(source, target, analysis), source, target, analysis);

    /// <summary>Whether a join over <paramref name="candidates"/> types that
    /// each hold every value picks one (D4): the policy's
    /// <c>JoinOf</c>. None and two or more are each an error.</summary>
    public static bool JoinPicksOne(int candidates) =>
        Policy.ConversionLatticePolicyFunctions.JoinOf(candidates) is Policy.JoinOutcome.Variants.Joined;

    /// <summary>The numeric scalar two operands of an arithmetic or ordering
    /// operator meet at (#1120): the higher rank of the two, in either
    /// order. Null where either is not a built-in number.</summary>
    public static string? NumericJoin(string left, string right) =>
        Policy.ConversionLatticePolicyFunctions.NumericJoin(left, right) is { Length: > 0 } join ? join : null;

    /// <summary>How the two types relate in the policy's vocabulary, or a
    /// null relation where only their bases relate (<see cref="ThroughBases"/>).</summary>
    private static (Policy.Relation? Relation, int Hops) Relate(
        BoundType value, BoundType slot, ModuleAnalysis analysis)
    {
        if (ModuleAnalysis.SameType(value, slot))
            return (Policy.Relation.SameType, 0);
        // A case a pattern narrowed fills its own union (#1241, D16).
        if (analysis.UnionOfCase(value) is { } union && ModuleAnalysis.SameType(union, slot))
            return (Policy.Relation.CaseOfUnion, 0);
        if (TraitConformance.TraitOf(slot, analysis) is { } trait
            && analysis.ResolvedDeclarationOf(value)?.Declaration is ShapeDecl or EntityDecl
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

    /// <summary>
    /// The path through the bases of two types that do not relate as
    /// written: an alias read down its chain to a scalar that widens to the
    /// slot, or a scalar that widens to the base of the slot's alias and
    /// enters it. Null where both are aliases, where a base is no scalar, or
    /// where the bases' scalar step is not a widening.
    /// </summary>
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

    /// <summary>
    /// Which type case of <paramref name="slot"/>'s union a value of
    /// <paramref name="value"/> fills (#1241, D8b), with every case it fills:
    /// a case whose type is the value's own type takes no step, and any other
    /// takes the one step it converts by. One step means one lattice step
    /// (review N1): a widening, an alias chain walked down to a base or up to
    /// an alias (<c>ToBase</c> and <c>ToAlias</c> count their hops as one
    /// step), or a trait. A path of two steps is no case, so an alias over
    /// <c>Integer</c> does not fill a <c>Decimal</c> case. A step that enters
    /// a union is no step here either: a <c>Card</c> fills a
    /// <c>Payment</c>, never a union that lists <c>Payment</c>. Null where the
    /// slot is no union with type cases.
    /// </summary>
    internal static (Policy.CaseFit Fit, IReadOnlyList<(string Case, BoundType Type, Conversion Step)> Cases)? TypeCaseFit(
        BoundType value, BoundType slot, ModuleAnalysis analysis)
    {
        if (_inCaseFit
            || analysis.ResolveBaseType(slot) is not { AliasHops: 0, Base: var union }
            || analysis.VariantDomainOf(union, analysis.VariantInjectionScope()) is not { HasTypeCases: true } domain)
        {
            return null;
        }
        var cases = new List<(string Case, BoundType Type, Conversion Step)>();
        _inCaseFit = true;
        try
        {
            foreach (var typeCase in domain.EffectiveVariants.Where(variant => UnionCases.TypeOf(variant) is not null))
            {
                if (analysis.CaseTypeOf(union, typeCase.Name, analysis.VariantInjectionScope()) is not { } caseType)
                    continue;
                if (ModuleAnalysis.SameType(value, caseType))
                    cases.Add((typeCase.Name, caseType, Conversion.None.Instance));
                else if (Between(value, caseType, analysis) is { } step && IsOneStep(step))
                    cases.Add((typeCase.Name, caseType, step));
            }
        }
        finally
        {
            _inCaseFit = false;
        }
        var own = cases.Count(c => c.Step is Conversion.None);
        var fit = Policy.ConversionLatticePolicyFunctions.CaseFitOf(own, cases.Count - own);
        return (fit, cases);
    }

    [ThreadStatic]
    private static bool _inCaseFit;

    private static bool IsOneStep(Conversion step) => step is not (Conversion.Path or Conversion.ToCase);

    /// <summary>The case a value fills its union as: the case a pattern
    /// narrowed it to.</summary>
    private static string CaseNameOf(BoundType value) =>
        value.Identity is BoundTypeIdentity.Case @case ? @case.CaseName : value.Type.Name;

    private static string BaseName(BoundType type, ModuleAnalysis analysis) =>
        analysis.ResolveBaseType(type)?.Base.Type.Name ?? type.Type.Name;

    /// <summary>
    /// The built-in scalars whose fit at a slot this lattice decides: the
    /// names the scalar ABI maps to a different host type, read from the
    /// emitter's own table. A name with no ABI row lowers to itself and is
    /// no scalar here; a shape, a union, a type parameter and a collection
    /// are not here at all (#835).
    /// </summary>
    private static readonly HashSet<string> Scalars =
        new(CodeGen.CommonEmitter.HostMappedScalarNames, StringComparer.Ordinal);

    /// <summary>The scalar names above, for a gate that needs the whole set.</summary>
    public static IReadOnlyCollection<string> ScalarNames => Scalars;

    /// <summary>
    /// Whether the pair is two scalars of the lattice. Both sides must
    /// positively resolve to one; an unresolved type declines, because
    /// over-fire is the expensive failure for a refusal no configuration can
    /// suppress.
    /// </summary>
    public static bool Governs(string? valueBase, string? slotBase) =>
        valueBase is not null && slotBase is not null
        && Scalars.Contains(valueBase) && Scalars.Contains(slotBase);

    /// <summary>
    /// Whether a value of scalar <paramref name="valueBase"/> fills a slot of
    /// scalar <paramref name="slotBase"/>: the policy's scalar step is not
    /// refused (identity, or an <c>Integer</c> widened to a <c>Decimal</c>).
    /// Ask <see cref="Governs"/> first; false for a pair it does not govern is
    /// no refusal.
    /// </summary>
    public static bool Accepts(string valueBase, string slotBase) =>
        Policy.ConversionLatticePolicyFunctions.Fills(Policy.ConversionLatticePolicyFunctions.ScalarStep(valueBase, slotBase));

    /// <summary>
    /// Whether two scalars may meet at <c>==</c> / <c>!=</c> (#789): one name
    /// only, after the aliases. The widening applies at a slot, not at an
    /// equality, so <c>Integer</c> beside <c>Decimal</c> is refused. Ask
    /// <see cref="Governs"/> first.
    /// </summary>
    public static bool EqualityAccepts(string leftBase, string rightBase) =>
        Policy.ConversionLatticePolicyFunctions.EqualityAccepts(leftBase, rightBase);

    /// <summary>Whether the name is one of the numeric scalars, as
    /// <c>ScalarArithmeticPolicy.IsNumeric</c> decides.</summary>
    public static bool IsNumeric(string baseType) =>
        ScalarArithmeticPolicy.ScalarArithmeticPolicyFunctions.IsNumeric(baseType);

    /// <summary>Every scalar pair <see cref="Accepts"/> admits, for a gate
    /// that needs the whole relation.</summary>
    public static IEnumerable<(string Value, string Slot)> AcceptedPairs() =>
        from value in Scalars
        from slot in Scalars
        where Accepts(value, slot)
        select (value, slot);

    /// <summary>Every pair <see cref="EqualityAccepts"/> admits.</summary>
    public static IEnumerable<(string Left, string Right)> EqualityAcceptedPairs() =>
        from left in Scalars
        from right in Scalars
        where EqualityAccepts(left, right)
        select (left, right);
}
