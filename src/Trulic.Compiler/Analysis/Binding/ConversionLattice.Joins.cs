using System.Collections.Generic;

namespace Trulic.Compiler.Analysis.Binding;

internal static partial class ConversionLattice
{
    internal static BoundType? BranchJoin(BoundType first, BoundType other, ModuleAnalysis analysis) =>
        ConversionLattice.Siblings(first, other, analysis) is null
        && DeclarationJoin(first, analysis) is { } joined
        && DeclarationJoin(other, analysis) is { } otherJoined
        && ModuleAnalysis.SameType(joined, otherJoined)
            ? joined
            : null;

    internal static BoundType? CommonType(IReadOnlyList<BoundType> results, ModuleAnalysis analysis)
    {
        if (results.Count == 0 || ConversionLattice.SiblingsAmong(results, analysis) is not null)
            return null;
        if (results.All(result => ModuleAnalysis.SameType(result, results[0])))
            return results[0];
        if (DeclarationJoin(results[0], analysis) is { } joined
            && results.All(result => DeclarationJoin(result, analysis) is { } other && ModuleAnalysis.SameType(other, joined)))
        {
            return joined;
        }
        return results.FirstOrDefault(candidate =>
            TraitConformance.TraitOf(candidate, analysis) is not null
            && results.All(result => analysis.ValueFitsSlot(result, candidate)));
    }

    internal static BoundType? DeclarationJoin(BoundType type, ModuleAnalysis analysis) =>
        Unaliased(type, analysis, 0) is { } unaliased && Innermost(unaliased).Identity is BoundTypeIdentity.Declared
            ? unaliased
            : null;

    internal static BoundType? UnaliasedType(BoundType type, ModuleAnalysis analysis) =>
        Unaliased(type, analysis, 0);

    internal static bool IsStoredContainer(BoundType type, ModuleAnalysis analysis) =>
        analysis.ResolveBaseType(type)?.Base is { } resolved
        && ConversionLattice.IsStoredContainer(resolved);

    private static BoundType Innermost(BoundType type) =>
        type is { Identity: BoundTypeIdentity.BuiltIn { Name: "Option" or "List" }, TypeArguments: [var argument] }
            ? Innermost(argument)
            : type;

    private static BoundType? Unaliased(BoundType type, ModuleAnalysis analysis, int depth)
    {
        if (depth > 16 || analysis.ResolveBaseType(type)?.Base is not { } baseType)
            return null;
        if (baseType is { Identity: BoundTypeIdentity.BuiltIn { Name: "Option" or "List" } container, TypeArguments: [var argument] })
        {
            return Unaliased(argument, analysis, depth + 1) is { } inner
                ? analysis.BuiltInType(container.Name, [inner], baseType.Type.Location)
                : null;
        }
        if (baseType is { Identity: BoundTypeIdentity.BuiltIn { Name: "Map" }, TypeArguments: [var key, var value] })
        {
            return Unaliased(key, analysis, depth + 1) is { } innerKey && Unaliased(value, analysis, depth + 1) is { } innerValue
                ? analysis.BuiltInType("Map", [innerKey, innerValue], baseType.Type.Location)
                : null;
        }
        return baseType;
    }
}
