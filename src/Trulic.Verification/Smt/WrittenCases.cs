using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Hir;

namespace Trulic.Verification.Smt;

/// <summary>
/// The union case a written pattern tests or a written name spells, read from the typed IR: a bare <c>Active</c>, a
/// qualified <c>Status.Active</c>, a payload case <c>Rejected(reason)</c>, a record-shaped case <c>Rect { W: w }</c>, or
/// a type case <c>Card { Number: n }</c>. A case the engine builds itself is spelled <c>Union.Variants.Case</c> and is
/// read from that spelling.
/// </summary>
internal static class WrittenCases
{
    /// <summary>The name of the union a case of <paramref name="owner"/> belongs to, through any alias of it.</summary>
    internal static string? UnionName(BoundType? owner, BoundModule hir)
    {
        if (owner is null) return null;
        var union = hir.Analysis.ResolveBaseType(owner)?.Base ?? owner;
        return union.Identity switch
        {
            BoundTypeIdentity.Declared declared => declared.Name,
            BoundTypeIdentity.BuiltIn builtIn => builtIn.Name,
            BoundTypeIdentity.Case @case => @case.UnionName,
            _ => null,
        };
    }

    /// <summary>The union and case <paramref name="pattern"/> tests, when it names a case of the union of the value it
    /// meets.</summary>
    internal static (string Union, string Case)? OfPattern(
        BoundPattern pattern, BoundModule hir, Func<string, IReadOnlyList<EffectiveVariant>?> variantsOf)
    {
        if (pattern.WrittenPath is [.., var builtUnion, "Variants", var builtCase])
            return (builtUnion, builtCase);
        var bound = hir.PatternAt(pattern) ?? (pattern.Synthesized ? pattern : null);
        (string, string)? NamedCase(BoundPattern written, string name) =>
            UnionName(written.Slot, hir) is { } met
            && (BoundModule.SymbolOf(written) is BoundVariantSymbol symbol
                ? UnionName(symbol.Owner, hir) == met
                : variantsOf(met)?.Any(v => string.Equals(v.Name, name, StringComparison.Ordinal)) == true)
                ? (met, name)
                : null;

        return bound switch
        {
            BoundVariantPattern variant => NamedCase(variant, variant.Variant),
            BoundEnumPattern member => NamedCase(member, member.Member),
            BoundRecordPattern { Head.Type.Identity: BoundTypeIdentity.Case declared } => (declared.UnionName, declared.CaseName),
            BoundRecordPattern { Head: { } head } typeCase
                when UnionName(typeCase.Slot, hir) is { } slotUnion
                && head.CaseName is { Length: > 0 } caseName
                && variantsOf(slotUnion)?.Any(v => string.Equals(v.Name, caseName, StringComparison.Ordinal)) == true
                => (slotUnion, caseName),
            _ => null,
        };
    }

    /// <summary>The union and case a name spells as a value, such as <c>Active</c> or <c>Status.Active</c>.</summary>
    internal static (string Union, string Case)? OfValue(BoundExpr node, BoundModule hir) =>
        node.WrittenPath is [.., var builtUnion, "Variants", var builtCase]
            ? (builtUnion, builtCase)
            : hir.SymbolAt(node) is BoundVariantSymbol { Owner: var owner } symbol && UnionName(owner, hir) is { } union
                ? (union, symbol.Name)
                : null;
}
