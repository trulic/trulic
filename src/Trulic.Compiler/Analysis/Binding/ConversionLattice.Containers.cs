using System;
using System.Linq;

namespace Trulic.Compiler.Analysis.Binding;

// Stored values: whether a value the host already holds lands at a type,
// layer by layer, as the emitter converts it (#1216, #1241 AC4).
internal static partial class ConversionLattice
{
    /// <summary>
    /// Whether a stored value of <paramref name="type"/> lands at
    /// <paramref name="join"/>: the same type; one the host maps to the same
    /// type (<c>TypeMappingPolicy</c>); a <c>List</c>, an <c>Option</c>, a
    /// <c>Map</c> or a <c>Result</c> on both sides, through aliases, whose
    /// element, key and value, or arms land; and at the innermost
    /// layer a value that converts (<see cref="Between"/>): as a whole value,
    /// by widening or through aliases or a trait; inside a stored container,
    /// only through aliases over one type or to a trait the element declares,
    /// since the emitter converts a stored container element by element and
    /// widens no number there. The emitter's <c>ConvertContainerValue</c> is
    /// the other side.
    /// </summary>
    internal static bool StoredLands(BoundType type, BoundType join, ModuleAnalysis analysis) =>
        StoredLands(type, join, analysis, 0, new HashSet<string>(StringComparer.Ordinal));

    private static bool StoredLands(BoundType type, BoundType join, ModuleAnalysis analysis, int depth, HashSet<string> visiting)
    {
        if (Siblings(type, join, analysis) is not null)
            return false;
        if (ModuleAnalysis.SameType(type, join) || HostIdentical(type, join))
            return true;
        // A pair met again below itself is two recursive aliases over one
        // container (`type A: List<A>` at `type B: List<B>`): it lands if
        // the rest does, and the emitter's conversion calls itself there.
        if (!visiting.Add(Key(type) + " at " + Key(join)))
            return true;
        if (depth > 16
            || analysis.ResolveBaseType(type)?.Base is not { } typeBase
            || analysis.ResolveBaseType(join)?.Base is not { } joinBase)
        {
            return false;
        }
        if (IsStoredContainer(typeBase) || IsStoredContainer(joinBase))
        {
            // A stored option of a scalar converts its payload as a whole
            // value, by `Map`; anything deeper converts only through aliases.
            var payloadAsWhole = depth == 0 && ContainerName(typeBase) == "Option"
                && !IsContainerOrAlias(typeBase.TypeArguments[0], analysis);
            return IsStoredContainer(typeBase) && IsStoredContainer(joinBase)
                && string.Equals(ContainerName(typeBase), ContainerName(joinBase), StringComparison.Ordinal)
                && typeBase.TypeArguments.Zip(joinBase.TypeArguments, (argument, joined) =>
                        StoredLands(argument, joined, analysis, payloadAsWhole ? 0 : depth + 1, visiting))
                    .All(lands => lands);
        }
        if (type.Identity is BoundTypeIdentity.TypeParameter || join.Identity is BoundTypeIdentity.TypeParameter)
            return true;
        // An alias and a type on its path, an instantiation among them
        // (`type IB: Box<Integer>`), meet: the value reads through its hops.
        if (AliasPathsMeet(type, join, analysis))
            return true;
        // A value converts as itself, or as its alias's base: a `Count`
        // widens to a `Decimal` through its `Integer`.
        if (Between(type, join, analysis) is null && Between(typeBase, join, analysis) is null)
            return false;
        // A shape that declares a trait converts to it element by element
        // too: the emitter casts each one to the trait's interface (#1220).
        return depth == 0
            || TraitConformance.Declares(type, join, analysis)
            || ExpressionTypes.UnaliasedType(type, analysis) is { } plain
               && ExpressionTypes.UnaliasedType(join, analysis) is { } plainJoin
               && ModuleAnalysis.SameType(plain, plainJoin);
    }

    private static bool IsContainerOrAlias(BoundType type, ModuleAnalysis analysis) =>
        analysis.ResolveBaseType(type) is not { Base: var resolved } || IsStoredContainer(resolved);

    /// <summary>Whether either type occurs on the other's alias chain.</summary>
    private static bool AliasPathsMeet(BoundType type, BoundType join, ModuleAnalysis analysis) =>
        analysis.AliasChainContains(type, join) || analysis.AliasChainContains(join, type);

    /// <summary>Two built-in types the host maps to one type, at every
    /// layer (<c>TypeMappingPolicy</c>).</summary>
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
            CodeGen.TypeMappingPolicy.TypeMappingPolicyFunctions.CsType(leftName),
            CodeGen.TypeMappingPolicy.TypeMappingPolicyFunctions.CsType(rightName),
            StringComparison.Ordinal);
    }

    private static string? ContainerName(BoundType type) =>
        type.Identity is BoundTypeIdentity.BuiltIn { Name: var name } ? name : null;

    internal static bool IsStoredContainer(BoundType type) =>
        type is { Identity: BoundTypeIdentity.BuiltIn { Name: "List" or "Option" }, TypeArguments.Count: 1 }
            or { Identity: BoundTypeIdentity.BuiltIn { Name: "Map" or "Result" }, TypeArguments.Count: 2 };
}
