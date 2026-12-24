using System;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Analysis;

public static class TypeProse
{
    public static string PayloadRemedy(string valueBase, string slotBase) => Remedy(valueBase, slotBase);

    public static string Remedy(string valueBase, string slotBase) => (valueBase, slotBase) switch
    {
        ("LocalDateTime", "Instant") =>
            "a `LocalDateTime` carries no zone, so it names no point on the timeline. The host would "
            + "convert it by reading the machine's zone, which moves the value. Write "
            + "`.at(zone)` with a `Zone` the caller supplies and declare "
            + "`rejects DaylightSavingFault`, which carries the two kinds a gap label and an "
            + "overlap label produce. `.atEarlier(zone)` and `.atLater(zone)` state a policy "
            + "instead and are total",
        ("Instant", "LocalDateTime") =>
            "an `Instant` is a point on the timeline and a `LocalDateTime` is a label with no zone. "
            + "Write `.in(zone)` with a `Zone` the caller supplies",
        ("Instant" or "Date" or "Time" or "LocalDateTime" or "Duration", _)
            or (_, "Instant" or "Date" or "Time" or "LocalDateTime" or "Duration") =>
            $"{Describe(valueBase)} and {Describe(slotBase)} denote different "
            + "things, and this language "
            + "defines no conversion between them",
        _ when ConversionLattice.IsNumeric(valueBase) && ConversionLattice.IsNumeric(slotBase) =>
            $"{Describe(valueBase)} holds values {Describe(slotBase)} cannot. "
            + "Narrowing is never implicit here. Write "
            + $"`.{TypeSpellingPolicy.TypeSpellingPolicyFunctions.ExactRepresentationMember(slotBase)}` "
            + "to check exact representability, or widen the slot",
        _ =>
            $"{Describe(valueBase)} is not {Describe(slotBase)}, and this "
            + "language defines no conversion "
            + "between them",
    };

    public static string EqualityRemedy(string leftBase, string rightBase) =>
        Remedy(leftBase, rightBase);

    public static string? ArticleFor(string name) =>
        TypeSpellingPolicy.TypeSpellingPolicyFunctions.ArticleOf(name) is { Length: > 0 } article ? article : null;

    public static string Describe(string name) =>
        MapEntry.DescribeName(name)
        ?? (ArticleFor(name) is { } article ? $"{article} `{name}`" : $"a value of type `{name}`");

    public static string Operation(string op, string left, string right) =>
        MapEntry.DescribeName(left) is null && MapEntry.DescribeName(right) is null
            ? $"`{left} {op} {right}`"
            : $"`{op}` over {Describe(left)} and {Describe(right)}";

    public static string Negation(string operand) =>
        MapEntry.DescribeName(operand) is { } entry ? $"`-` over {entry}" : $"`-{operand}`";

    public static string DescribeCapitalised(string name) => Capitalised(Describe(name));

    public static string Capitalised(string text) =>
        text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text.Substring(1);

    internal static (string Value, string Slot) Spellings(BoundType value, BoundType slot)
    {
        var (valueName, slotName) = (value.Name.Format(), slot.Name.Format());
        return string.Equals(valueName, slotName, StringComparison.Ordinal) && !ModuleAnalysis.SameType(value, slot)
            ? (Qualified(value), Qualified(slot))
            : (valueName, slotName);
    }

    private static string Qualified(BoundType type)
    {
        var name = type.Identity is BoundTypeIdentity.Declared declared
            ? $"{declared.ModuleName}.{declared.Name}"
            : type.Name.Head;
        return type.TypeArguments.Count == 0
            ? name
            : $"{name}<{string.Join(", ", System.Linq.Enumerable.Select(type.TypeArguments, Qualified))}>";
    }

    internal static string KindClash(ConversionLattice.Clash clash) =>
        clash == ConversionLattice.Clash.BuiltInError
            ? "it is a case of a built-in error, which only a rejection carries. "
            : "one is a declared type and the other is built in, and neither converts to the other. ";

    internal static string ElementReason((BoundType Value, BoundType Slot, bool Union) clash, ModuleAnalysis analysis)
    {
        var (value, slot) = (clash.Value.Name.Format(), clash.Slot.Name.Format());
        if (analysis.ResolveBaseType(clash.Slot) is { AliasHops: > 0, Base: var aliased }
            && ConversionLattice.TypeCaseFit(clash.Value, aliased, analysis) is { Fit: not ConversionLatticePolicy.CaseFit.Variants.NoCase })
        {
            var union = aliased.Name.Format();
            return $"`{slot}` is an alias over the union `{union}`, and takes a `{union}`, not one of its cases";
        }
        if (!clash.Union)
            return "one is a declared type and the other is built in, and neither converts to the other";
        return ConversionLattice.TypeCaseFit(clash.Value, clash.Slot, analysis) switch
        {
            { Fit: ConversionLatticePolicy.CaseFit.Variants.Ambiguous, Cases: var cases } =>
                $"`{value}` converts to {cases.Count} cases of `{slot}`, "
                + $"{string.Join(", ", System.Linq.Enumerable.Select(System.Linq.Enumerable.Take(cases, cases.Count - 1), c => $"`{c.Case}`"))} "
                + $"and `{cases[^1].Case}`, and is the type of none of them, so nothing picks one",
            { Fit: ConversionLatticePolicy.CaseFit.Variants.Converted, Cases: [var only] } =>
                $"`{value}` reaches the `{only.Case}` case of `{slot}` only by {StepPhrase(only.Step)}, "
                + "and an element enters a case only as its own type or down its alias chain",
            _ => $"`{value}` is the type of no case of `{slot}`, nor an alias over one",
        };
    }

    internal static string ArgumentReason(
        ConversionLattice.Mismatch mismatch, BoundType value, BoundType slot, ModuleAnalysis analysis)
    {
        if (ConversionLattice.ArgumentMisfit(value, slot, analysis) is not { } misfit)
            return Reason(mismatch, "its");
        var lead = $"the type argument `{misfit.Argument.Name.Format()}` of `{misfit.Instance.Name.Format()}` "
            + $"does not convert to `{misfit.SlotArgument.Name.Format()}`";
        return analysis.DeclarationOf(misfit.Argument)?.Declaration is TypeAliasDeclarationSyntax
            && analysis.DeclarationOf(misfit.SlotArgument)?.Declaration is TypeAliasDeclarationSyntax
            ? lead + ": an alias converts to its base, never to another alias"
            : lead + ", and a type argument converts only to its base, to a union it is a case of, or to a wider number";
    }

    private static string StepPhrase(Conversion step) => step switch
    {
        Conversion.Widen => "a widening",
        Conversion.ToAlias => "a step into an alias",
        Conversion.ToTrait => "its trait",
        _ => "a conversion",
    };

    internal static string Reason(ConversionLattice.Mismatch mismatch, string owner)
    {
        if (mismatch.Kind == ConversionLattice.Misfit.TypeArguments)
            return owner == "their"
                ? "their type arguments differ, and two instances of one declaration compare only at the same type arguments"
                : $"{owner} type arguments differ, and it converts to no other instance of its declaration";
        var (value, slot) = mismatch.Names();
        return mismatch.ValueIsATrait
            ? $"`{value}` is a trait, and a trait value converts to no type that declares it"
            : $"`{value}` and `{slot}` are different declarations, and a declared type converts to no other";
    }
}
