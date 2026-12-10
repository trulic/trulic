using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Hir;

namespace Trulic.Compiler.Analysis.Binding;

internal static partial class ConversionLattice
{
    internal enum Misfit
    {
        TypeArguments,

        Declaration,

        SiblingAliases,
    }

    internal sealed record Mismatch(Misfit Kind, BoundTypeDeclaration Value, BoundTypeDeclaration Slot)
    {
        public bool ValueIsATrait => Value.Declaration is TraitDecl;

        public bool IsTraitBesideAShape => ValueIsATrait && Slot.Declaration is ShapeDecl;

        public bool ValueHasVariants => Value.Declaration is UnionDecl or EnumDecl or ErrorDecl;

        public bool SlotHasVariants => Slot.Declaration is UnionDecl or EnumDecl or ErrorDecl;

        public (string Value, string Slot) Names()
        {
            var value = NameOf(Value.Declaration);
            var slot = NameOf(Slot.Declaration);
            return string.Equals(value, slot, System.StringComparison.Ordinal)
                ? ($"{Value.Module.Name}.{value}", $"{Slot.Module.Name}.{slot}")
                : (value, slot);
        }
    }

    public static Mismatch? Judge(BoundType value, BoundType slot, ModuleAnalysis analysis, bool resultArms = false) =>
        Siblings(value, slot, analysis) is { } siblings
            ? new Mismatch(Misfit.SiblingAliases, analysis.DeclarationOf(siblings.Value)!, analysis.DeclarationOf(siblings.Slot)!)
            : FillsATypeCase(value, slot, analysis)
            ? null
            : Judge(value, slot, analysis, new HashSet<string>(System.StringComparer.Ordinal), resultArms);

    private static bool FillsATypeCase(BoundType value, BoundType slot, ModuleAnalysis analysis) =>
        !ModuleAnalysis.SameType(value, slot)
        && TypeCaseFit(value, slot, analysis) is { Fit: not ConversionLatticePolicy.CaseFit.Variants.NoCase };

    private static Mismatch? Judge(BoundType value, BoundType slot, ModuleAnalysis analysis, HashSet<string> seen, bool resultArms)
    {
        if (analysis.ResolveBaseType(value)?.Base is not { } valueBase
            || analysis.ResolveBaseType(slot)?.Base is not { } slotBase
            || !seen.Add(Key(valueBase) + " at " + Key(slotBase)))
        {
            return null;
        }
        if (valueBase is { Identity: BoundTypeIdentity.BuiltIn { Name: "Option" or "List" } container, TypeArguments: [var valueArgument] }
            && slotBase is { Identity: BoundTypeIdentity.BuiltIn { Name: var slotContainer }, TypeArguments: [var slotArgument] }
            && string.Equals(container.Name, slotContainer, System.StringComparison.Ordinal))
        {
            return Judge(valueArgument, slotArgument, analysis, seen, resultArms);
        }
        if (valueBase is { Identity: BoundTypeIdentity.BuiltIn { Name: "Map" or "Result" } pair, TypeArguments: [var valueFirst, var valueSecond] }
            && slotBase is { Identity: BoundTypeIdentity.BuiltIn { Name: var slotPair }, TypeArguments: [var slotFirst, var slotSecond] }
            && string.Equals(pair.Name, slotPair, System.StringComparison.Ordinal)
            && (resultArms || pair.Name == "Map"))
        {
            var first = Judge(valueFirst, slotFirst, analysis, seen, resultArms);
            if (first is not null && (!resultArms || first.IsTraitBesideAShape))
                return first;
            var second = Judge(valueSecond, slotSecond, analysis, seen, resultArms);
            return first is null || second is { IsTraitBesideAShape: true } ? second : first;
        }
        if (analysis.DeclarationOf(valueBase) is not { Declaration: ShapeDecl or EntityDecl or UnionDecl or EnumDecl or ErrorDecl or TraitDecl } valueDeclaration
            || analysis.DeclarationOf(slotBase) is not { Declaration: ShapeDecl or EntityDecl or UnionDecl or EnumDecl or ErrorDecl } slotDeclaration)
        {
            return null;
        }
        if (!ReferenceEquals(valueDeclaration.Declaration, slotDeclaration.Declaration))
            return ElementCase(value, slot, analysis) is null
                ? new Mismatch(Misfit.Declaration, valueDeclaration, slotDeclaration)
                : null;
        return SurfaceRulesAnalyzer.InstantiationsDisagree(valueBase, slotBase, analysis)
            ? new Mismatch(Misfit.TypeArguments, valueDeclaration, slotDeclaration)
            : null;
    }

    internal static (BoundType Instance, BoundType Argument, BoundType SlotArgument)? ArgumentMisfit(
        BoundType value, BoundType slot, ModuleAnalysis analysis) =>
        ArgumentMisfit(value, slot, analysis, 0, instancesOnly: false);

    private static (BoundType Instance, BoundType Argument, BoundType SlotArgument)? ArgumentMisfit(
        BoundType value, BoundType slot, ModuleAnalysis analysis, int depth, bool instancesOnly)
    {
        if (depth > 16
            || analysis.ResolveBaseType(value)?.Base is not { } valueBase
            || analysis.ResolveBaseType(slot)?.Base is not { } slotBase)
        {
            return null;
        }
        if (IsGenericInstancePair(valueBase, slotBase, analysis))
        {
            for (var i = 0; i < valueBase.TypeArguments.Count; i++)
            {
                var (argument, slotArgument) = (valueBase.TypeArguments[i], slotBase.TypeArguments[i]);
                if (!ArgumentLands(argument, slotArgument, analysis))
                    return ArgumentMisfit(argument, slotArgument, analysis, depth + 1, instancesOnly: true)
                        ?? (valueBase, argument, slotArgument);
            }
            return null;
        }
        if (instancesOnly || !IsStoredContainer(valueBase) || !IsStoredContainer(slotBase)
            || valueBase.Identity != slotBase.Identity || valueBase.TypeArguments.Count != slotBase.TypeArguments.Count)
        {
            return null;
        }
        for (var i = 0; i < valueBase.TypeArguments.Count; i++)
            if (ArgumentMisfit(valueBase.TypeArguments[i], slotBase.TypeArguments[i], analysis, depth + 1, instancesOnly: false)
                is { } found)
                return found;
        return null;
    }

    internal enum Clash
    {
        DeclaredBesideBuiltIn,

        NotAnOption,
    }

    public static Clash? KindClash(BoundType value, BoundType slot, ModuleAnalysis analysis)
    {
        if (FillsATypeCase(value, slot, analysis)
            || analysis.ResolveBaseType(value)?.Base is not { } valueBase
            || analysis.ResolveBaseType(slot)?.Base is not { } slotBase)
        {
            return null;
        }
        var valueDeclared = IsDeclaredKind(valueBase, analysis);
        var slotDeclared = IsDeclaredKind(slotBase, analysis);
        var valueBuiltIn = IsJudgedBuiltIn(valueBase);
        var slotBuiltIn = IsJudgedBuiltIn(slotBase);
        if (slotBase is { Identity: BoundTypeIdentity.BuiltIn { Name: "Option" }, TypeArguments: [var payload] }
            && (valueDeclared || valueBuiltIn)
            && valueBase.Identity is not BoundTypeIdentity.BuiltIn { Name: "Option" }
            && analysis.ValueFitsSlot(value, payload))
        {
            return Clash.NotAnOption;
        }
        return valueDeclared && slotBuiltIn || valueBuiltIn && slotDeclared
            ? Clash.DeclaredBesideBuiltIn
            : null;
    }

    internal static (BoundType Value, BoundType Slot, bool Union)? ElementClash(
        BoundType value, BoundType slot, ModuleAnalysis analysis) =>
        ElementClash(value, slot, analysis, 0, new HashSet<string>(System.StringComparer.Ordinal));

    private static (BoundType Value, BoundType Slot, bool Union)? ElementClash(
        BoundType value, BoundType slot, ModuleAnalysis analysis, int depth, HashSet<string> seen)
    {
        if (ModuleAnalysis.SameType(value, slot) || depth > 16
            || !seen.Add(Key(value) + " at " + Key(slot))
            || analysis.ResolveBaseType(value)?.Base is not { } valueBase
            || analysis.ResolveBaseType(slot)?.Base is not { } slotBase)
        {
            return null;
        }
        if (IsStoredContainer(valueBase) && IsStoredContainer(slotBase))
        {
            if (valueBase.Identity != slotBase.Identity || valueBase.TypeArguments.Count != slotBase.TypeArguments.Count)
                return null;
            for (var i = 0; i < valueBase.TypeArguments.Count; i++)
                if (ElementClash(valueBase.TypeArguments[i], slotBase.TypeArguments[i], analysis, depth + 1, seen) is { } clash)
                    return clash;
            return null;
        }
        if (depth == 0 || ElementCase(value, slot, analysis) is not null
            || HirReader.OpenContainer(valueBase))
            return null;
        return IsDeclaredKind(valueBase, analysis) && IsJudgedBuiltIn(slotBase)
            || IsJudgedBuiltIn(valueBase) && IsDeclaredKind(slotBase, analysis)
            ? (value, slot, TypeCaseFit(value, slot, analysis) is not null)
            : null;
    }

    public static bool IsDeclaredKind(BoundType type, ModuleAnalysis analysis) =>
        type.Identity is BoundTypeIdentity.Declared { Name: var name }
        && !SymbolTable.IsBuiltInTypeName(name, includeErrorTypes: true)
        && analysis.DeclarationOf(type)?.Declaration is ShapeDecl or EntityDecl or UnionDecl or EnumDecl or ErrorDecl or TraitDecl;

    public static bool IsJudgedBuiltIn(BoundType type) =>
        type.Identity is BoundTypeIdentity.BuiltIn { Name: var name }
        && (Governs(name, name) || name is "List" or "Option" or "Map" or "Set");

    internal static string Key(BoundType type) =>
        type.TypeArguments.Count == 0
            ? type.Identity.ToString()
            : $"{type.Identity}<{string.Join(", ", type.TypeArguments.Select(Key))}>";

    private static string NameOf(AstNode declaration) => declaration switch
    {
        TypeAliasDecl alias => alias.Name,
        ShapeDecl shape => shape.Name,
        EntityDecl entity => entity.Name,
        UnionDecl union => union.Name,
        EnumDecl e => e.Name,
        ErrorDecl error => error.Name,
        TraitDecl trait => trait.Name,
        _ => string.Empty,
    };
}
