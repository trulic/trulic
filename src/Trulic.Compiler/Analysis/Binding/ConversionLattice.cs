using System;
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
internal static class ConversionLattice
{
    /// <summary>The conversion a value of <paramref name="value"/> takes to
    /// fill a slot of <paramref name="slot"/>, or null where the lattice
    /// refuses it. <paramref name="node"/> is the value, read for a known
    /// whole-number constant.</summary>
    public static Conversion? Between(BoundType value, BoundType slot, AstNode? node, ModuleAnalysis analysis)
    {
        var (relation, hops) = Relate(value, slot, node, analysis);
        var step = Policy.ConversionLatticePolicyFunctions.StepOf(relation);
        return step switch
        {
            Policy.Step.Variants.Identity => Conversion.None.Instance,
            Policy.Step.Variants.Widen => new Conversion.Widen(BaseName(value, analysis), BaseName(slot, analysis)),
            Policy.Step.Variants.ToBase => new Conversion.ToBase(hops),
            Policy.Step.Variants.ToAlias => new Conversion.ToAlias(hops),
            Policy.Step.Variants.ToTrait => new Conversion.ToTrait(slot),
            Policy.Step.Variants.Narrow => new Conversion.Narrow(BaseName(slot, analysis)),
            _ => null,
        };
    }

    /// <summary>The numeric scalar two operands of an arithmetic or ordering
    /// operator meet at (#1120): the higher rank of the two, in either
    /// order. Null where either is not a built-in number.</summary>
    public static string? NumericJoin(string left, string right) =>
        Policy.ConversionLatticePolicyFunctions.NumericJoin(left, right) is { Length: > 0 } join ? join : null;

    private static (Policy.Relation Relation, int Hops) Relate(
        BoundType value, BoundType slot, AstNode? node, ModuleAnalysis analysis)
    {
        if (ModuleAnalysis.SameType(value, slot))
            return (Policy.Relation.SameType, 0);
        if (TraitConformance.TraitOf(slot, analysis) is { } trait
            && analysis.ResolvedDeclarationOf(value)?.Declaration is ShapeDecl or EntityDecl
            && TraitConformance.UndeclaredBy(value, trait, analysis) is null)
            return (Policy.Relation.DeclaredTrait, 0);
        if (value.TypeArguments.Count > 0 || slot.TypeArguments.Count > 0)
            return (Policy.Relation.Unrelated, 0);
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
        if (value.Identity is not BoundTypeIdentity.BuiltIn { Name: var valueName }
            || slot.Identity is not BoundTypeIdentity.BuiltIn { Name: var slotName })
            return (Policy.Relation.Unrelated, 0);
        if (node is not null
            && Policy.ConversionLatticePolicyFunctions.RankOf(valueName) > Policy.ConversionLatticePolicyFunctions.RankOf(slotName)
            && WholeNumberConstants.Fold(node) is { } constant
            && ScalarRange(slotName) is { } range)
        {
            return (Policy.Relation.WholeNumberConstant(slotName, constant >= range.Min && constant <= range.Max), 0);
        }
        return (Policy.Relation.Scalars(valueName, slotName), 0);
    }

    private static (System.Numerics.BigInteger Min, System.Numerics.BigInteger Max)? ScalarRange(string name) => name switch
    {
        "Byte" => (byte.MinValue, byte.MaxValue),
        "Int32" => (int.MinValue, int.MaxValue),
        "Int64" or "Integer" => (long.MinValue, long.MaxValue),
        _ => null,
    };

    private static string BaseName(BoundType type, ModuleAnalysis analysis) =>
        analysis.ResolveBaseType(type)?.Base.Type.Name ?? type.Type.Name;
}
