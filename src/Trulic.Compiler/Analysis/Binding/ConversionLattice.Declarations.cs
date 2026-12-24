using System;
using System.Collections.Generic;
using System.Linq;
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
        public bool ValueIsATrait => Value.Kind == TypeDeclarationKind.Trait;

        public bool IsTraitBesideAShape => ValueIsATrait && Slot.Kind == TypeDeclarationKind.Shape;

        public bool ValueHasVariants => Value.Kind is TypeDeclarationKind.Union or TypeDeclarationKind.Enum or TypeDeclarationKind.Error;

        public bool SlotHasVariants => Slot.Kind is TypeDeclarationKind.Union or TypeDeclarationKind.Enum or TypeDeclarationKind.Error;

        public (string Value, string Slot) Names()
        {
            var value = Value.Name;
            var slot = Slot.Name;
            return string.Equals(value, slot, StringComparison.Ordinal)
                ? ($"{Value.ModuleName}.{value}", $"{Slot.ModuleName}.{slot}")
                : (value, slot);
        }
    }

    public static Mismatch? Judge(BoundType value, BoundType slot, ModuleAnalysis analysis, bool resultArms = false) =>
        Siblings(value, slot, analysis) is { } siblings
            ? new Mismatch(Misfit.SiblingAliases, analysis.DeclarationOf(siblings.Value)!, analysis.DeclarationOf(siblings.Slot)!)
            : FillsATypeCase(value, slot, analysis)
            ? null
            : Judge(analysis.AtItsUnion(value), slot, analysis, new HashSet<string>(System.StringComparer.Ordinal), resultArms);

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
        if (analysis.DeclarationOf(valueBase) is not { Kind: TypeDeclarationKind.Shape or TypeDeclarationKind.Entity or TypeDeclarationKind.Union or TypeDeclarationKind.Enum or TypeDeclarationKind.Error or TypeDeclarationKind.Trait } valueDeclaration
            || analysis.DeclarationOf(slotBase) is not { Kind: TypeDeclarationKind.Shape or TypeDeclarationKind.Entity or TypeDeclarationKind.Union or TypeDeclarationKind.Enum or TypeDeclarationKind.Error } slotDeclaration)
        {
            return null;
        }
        if (!Equals(valueDeclaration.Declaration, slotDeclaration.Declaration))
            return ElementCase(value, slot, analysis) is null
                ? new Mismatch(Misfit.Declaration, valueDeclaration, slotDeclaration)
                : null;
        return SurfaceRulesAnalyzer.InstantiationsDisagree(valueBase, slotBase, analysis)
            ? new Mismatch(Misfit.TypeArguments, valueDeclaration, slotDeclaration)
            : null;
    }

    /// <summary>The type parameter that one of two types has where the other has another type; null when there is none.
    /// Each use of a generic declaration names its own type for the parameter, so no other type converts to it. The
    /// depth ends the search in an alias that holds itself.</summary>
    internal static BoundType? ParameterClash(BoundType left, BoundType right, ModuleAnalysis analysis, int depth = 0)
    {
        if (depth > 8 || ModuleAnalysis.SameType(left, right)) return null;
        if (left.Identity is BoundTypeIdentity.TypeParameter) return left;
        if (right.Identity is BoundTypeIdentity.TypeParameter) return right;
        if (analysis.ResolveBaseType(left)?.Base is not { TypeArguments.Count: > 0 } leftBase
            || analysis.ResolveBaseType(right)?.Base is not { } rightBase
            || leftBase.Identity != rightBase.Identity || leftBase.TypeArguments.Count != rightBase.TypeArguments.Count)
            return null;
        for (var i = 0; i < leftBase.TypeArguments.Count; i++)
            if (ParameterClash(leftBase.TypeArguments[i], rightBase.TypeArguments[i], analysis, depth + 1) is { } clash)
                return clash;
        return null;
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

        /// <summary>A case of a built-in error, such as <c>DaylightSavingFault.SkippedByDaylightSaving</c>, at a slot
        /// of any other type.</summary>
        BuiltInError,

        NotAnOption,
    }

    public static Clash? KindClash(BoundType value, BoundType slot, ModuleAnalysis analysis)
    {
        value = analysis.UnionOfCase(value) ?? value;
        if (FillsATypeCase(value, slot, analysis)
            || analysis.ResolveBaseType(value)?.Base is not { } valueBase
            || analysis.ResolveBaseType(slot)?.Base is not { } slotBase)
        {
            return null;
        }
        if (valueBase.Identity is BoundTypeIdentity.BuiltIn { Name: var name } && VariantDomains.IsBuiltInErrorName(name)
            && !ModuleAnalysis.SameType(valueBase, slotBase))
            return Clash.BuiltInError;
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
        ElementClash(analysis.AtItsUnion(value), slot, analysis, 0, new HashSet<string>(System.StringComparer.Ordinal));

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
        return MapEntry.Is(valueBase) && IsJudgedBuiltIn(slotBase) && !MapEntry.Is(slotBase)
            || IsDeclaredKind(valueBase, analysis) && IsJudgedBuiltIn(slotBase)
            || IsJudgedBuiltIn(valueBase) && IsDeclaredKind(slotBase, analysis)
            ? (value, slot, TypeCaseFit(value, slot, analysis) is not null)
            : null;
    }

    public static bool IsDeclaredKind(BoundType type, ModuleAnalysis analysis) =>
        type.Identity is BoundTypeIdentity.Declared { Name: var name }
        && !SymbolTable.IsBuiltInTypeName(name, includeErrorTypes: true)
        && analysis.DeclarationOf(type)?.Kind is TypeDeclarationKind.Shape or TypeDeclarationKind.Entity or TypeDeclarationKind.Union or TypeDeclarationKind.Enum or TypeDeclarationKind.Error or TypeDeclarationKind.Trait;

    public static bool IsJudgedBuiltIn(BoundType type) =>
        type.Identity is BoundTypeIdentity.BuiltIn { Name: var name }
        && (Governs(name, name) || name is "List" or "Option" or "Map" or "Set" or "Result" or "ExternFault" or MapEntry.TypeName);

    internal static string Key(BoundType type) =>
        type.TypeArguments.Count == 0
            ? type.Identity.ToString()
            : $"{type.Identity}<{string.Join(", ", type.TypeArguments.Select(Key))}>";
}
