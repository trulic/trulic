using System.Runtime.CompilerServices;
using System.Linq;

namespace Trulic.Compiler.Analysis;

/// <summary>Documentation provenance kept outside type identity and record equality.</summary>
internal static class BoundTypeOrigins
{
    private sealed record Origin(VariantDomains.TypeOwnership? Binding, Origin? Head, Origin? Via);

    private static readonly ConditionalWeakTable<BoundType, Origin> Origins = new();

    internal static BoundType Record(BoundType fresh, VariantDomains.TypeOwnership binding)
    {
        if (HasDeclaration(fresh)) Origins.Add(fresh, new(binding, null, null));
        return fresh;
    }

    internal static void Copy(BoundType source, BoundType fresh)
    {
        if (HasDeclaration(fresh) && Origins.TryGetValue(source, out var origin))
            Origins.Add(fresh, origin);
    }

    internal static BoundType Derived(BoundType fresh, BoundType source)
    {
        Copy(source, fresh);
        return fresh;
    }

    internal static BoundType Through(BoundType type, BoundType via)
    {
        if (!HasDeclaration(via) || (!HasDeclaration(type) && type.TypeArguments.Count == 0)) return type;
        var arguments = type.TypeArguments.Count == 0 ? type.TypeArguments
            : type.TypeArguments.Select(argument => Through(argument, via)).ToList();
        var fresh = new BoundType(type.Type, type.Identity, arguments);
        if (HasDeclaration(fresh))
        {
            Origins.TryGetValue(type, out var head);
            Origins.TryGetValue(via, out var route);
            Origins.Add(fresh, new(null, head, route));
        }
        return fresh;
    }

    /// <summary>The sole docs predicate; missing provenance never supplies a target.</summary>
    internal static bool IsVisible(BoundType type) => IsVisible(type, out _);

    internal static bool IsVisible(BoundType type, out int visited)
    {
        visited = 0;
        return HasDeclaration(type) && Origins.TryGetValue(type, out var origin)
            && Clean(origin, new(RejectionSites.ReferenceComparer<Origin>.Instance), ref visited);
    }

    private static bool Clean(Origin? origin, Dictionary<Origin, bool> memo, ref int visited)
    {
        if (origin is null) return false;
        if (memo.TryGetValue(origin, out var known)) return known;
        visited++;
        var clean = origin.Binding is { } binding
            ? binding is { Declaring: not null, IsAccessible: true, IsContested: false }
            : Clean(origin.Head, memo, ref visited) && Clean(origin.Via, memo, ref visited);
        memo.Add(origin, clean);
        return clean;
    }

    private static bool HasDeclaration(BoundType type) =>
        type.Identity is BoundTypeIdentity.Declared or BoundTypeIdentity.Case;
}
