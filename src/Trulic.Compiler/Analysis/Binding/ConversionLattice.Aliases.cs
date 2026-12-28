using System.Collections.Generic;

namespace Trulic.Compiler.Analysis.Binding;

internal static partial class ConversionLattice
{
    internal sealed record SiblingPair(BoundType Value, BoundType Slot);

    internal static (int Earlier, int Other, SiblingPair Pair)? SiblingsAmong(
        IReadOnlyList<BoundType> results, ModuleAnalysis analysis)
    {
        for (var i = 1; i < results.Count; i++)
            for (var j = 0; j < i; j++)
                if (Siblings(results[j], results[i], analysis) is { } pair)
                    return (j, i, pair);
        return null;
    }

    internal static SiblingPair? Siblings(BoundType value, BoundType slot, ModuleAnalysis analysis) =>
        Siblings(value, slot, analysis, new HashSet<string>(System.StringComparer.Ordinal));

    internal static IReadOnlyList<SiblingPair> AllSiblings(BoundType value, BoundType slot, ModuleAnalysis analysis)
    {
        var found = new List<SiblingPair>();
        Siblings(value, slot, analysis, new HashSet<string>(System.StringComparer.Ordinal), found);
        return found;
    }

    private static SiblingPair? Siblings(BoundType value, BoundType slot, ModuleAnalysis analysis, HashSet<string> seen,
        List<SiblingPair>? all = null)
    {
        if (ModuleAnalysis.SameType(value, slot) || !seen.Add(Key(value) + " at " + Key(slot)))
            return null;
        if (analysis.DeclarationOf(value)?.Kind == TypeDeclarationKind.Alias
            && analysis.DeclarationOf(slot)?.Kind == TypeDeclarationKind.Alias
            && analysis.ResolveBaseType(value)?.Base is { } valueBase
            && analysis.ResolveBaseType(slot)?.Base is { } slotBase
            && ModuleAnalysis.SameType(valueBase, slotBase)
            && !analysis.AliasChainContains(value, slot) && !analysis.AliasChainContains(slot, value))
        {
            var pair = new SiblingPair(value, slot);
            all?.Add(pair);
            return pair;
        }
        if (analysis.ResolveBaseType(value)?.Base is not { } left
            || analysis.ResolveBaseType(slot)?.Base is not { } right
            || !IsStoredContainerPair(left, right) && !IsGenericInstancePair(left, right, analysis))
            return null;
        for (var i = 0; i < left.TypeArguments.Count; i++)
            if (Siblings(left.TypeArguments[i], right.TypeArguments[i], analysis, seen, all) is { } pair && all is null)
                return pair;
        return null;
    }

    private static bool IsStoredContainerPair(BoundType left, BoundType right) =>
        left.Identity is BoundTypeIdentity.BuiltIn { Name: "List" or "Option" or "Map" or "Result" }
        && left.Identity == right.Identity && left.TypeArguments.Count == right.TypeArguments.Count;
}
