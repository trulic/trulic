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

    private static SiblingPair? Siblings(BoundType value, BoundType slot, ModuleAnalysis analysis, HashSet<string> seen)
    {
        if (ModuleAnalysis.SameType(value, slot) || !seen.Add(Key(value) + " at " + Key(slot)))
            return null;
        if (analysis.DeclarationOf(value)?.Declaration is TypeAliasDecl
            && analysis.DeclarationOf(slot)?.Declaration is TypeAliasDecl
            && analysis.ResolveBaseType(value)?.Base is { } valueBase
            && analysis.ResolveBaseType(slot)?.Base is { } slotBase
            && ModuleAnalysis.SameType(valueBase, slotBase)
            && !analysis.AliasChainContains(value, slot) && !analysis.AliasChainContains(slot, value))
            return new SiblingPair(value, slot);
        if (analysis.ResolveBaseType(value)?.Base is not
                { Identity: BoundTypeIdentity.BuiltIn { Name: "List" or "Option" or "Map" or "Result" } } left
            || analysis.ResolveBaseType(slot)?.Base is not { } right
            || left.Identity != right.Identity || left.TypeArguments.Count != right.TypeArguments.Count)
            return null;
        for (var i = 0; i < left.TypeArguments.Count; i++)
            if (Siblings(left.TypeArguments[i], right.TypeArguments[i], analysis, seen) is { } pair)
                return pair;
        return null;
    }
}
