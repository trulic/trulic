using System.Collections.Generic;
using Trulic.Compiler.Ast;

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

    /// <summary>The first sibling pair governed by language reference §3.3.1,
    /// on the original bound types.</summary>
    internal static SiblingPair? Siblings(BoundType value, BoundType slot, ModuleAnalysis analysis) =>
        Siblings(value, slot, analysis, new HashSet<string>(System.StringComparer.Ordinal));

    /// <summary>Every sibling pair <see cref="Siblings(BoundType, BoundType, ModuleAnalysis)"/>
    /// would find, in its order: a map of two pairs (<c>Map&lt;OrderId, RoomId&gt;</c> beside
    /// <c>Map&lt;UserId, FloorId&gt;</c>) gives both.</summary>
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
        if (analysis.DeclarationOf(value)?.Declaration is TypeAliasDecl
            && analysis.DeclarationOf(slot)?.Declaration is TypeAliasDecl
            && analysis.ResolveBaseType(value)?.Base is { } valueBase
            && analysis.ResolveBaseType(slot)?.Base is { } slotBase
            && ModuleAnalysis.SameType(valueBase, slotBase)
            && !analysis.AliasChainContains(value, slot) && !analysis.AliasChainContains(slot, value))
        {
            var pair = new SiblingPair(value, slot);
            all?.Add(pair);
            return pair;
        }
        if (analysis.ResolveBaseType(value)?.Base is not
                { Identity: BoundTypeIdentity.BuiltIn { Name: "List" or "Option" or "Map" or "Result" } } left
            || analysis.ResolveBaseType(slot)?.Base is not { } right
            || left.Identity != right.Identity || left.TypeArguments.Count != right.TypeArguments.Count)
            return null;
        SiblingPair? first = null;
        for (var i = 0; i < left.TypeArguments.Count; i++)
            if (Siblings(left.TypeArguments[i], right.TypeArguments[i], analysis, seen, all) is { } pair)
            {
                if (all is null) return pair;
                first ??= pair;
            }
        return first;
    }
}
