using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Trulic.Runtime;
using Trulic.Runtime.Internal;

namespace Trulic.Compiler.Tests.Runtime;

/// <summary>
/// How every built-in union renders under <c>.Text</c>
/// (<c>docs/language-reference.md</c> §3.1.2, #795, ADR-0029).
/// <para>
/// §3.1.2's principle is that a rendering must be a DECISION rather than a host
/// default, and its own examples of what must not happen are <c>"True"</c> and
/// <c>"System.Byte[]"</c>. A record's default is that shape: <c>Sunday { }</c>.
/// </para>
/// <para>
/// The axis is DERIVED from the <c>IBuiltInVariant</c> marker, not listed. A
/// list covered two of the three built-in unions and nothing noticed the third
/// — the same class of defect this tier fixed for the <c>DayOfWeek</c> domain,
/// one layer down. A fourth built-in union is covered here on the day it is
/// declared.
/// </para>
/// </summary>
public class BuiltInVariantRenderingTests
{
    private static readonly Assembly Runtime = typeof(Locale).Assembly;

    /// <summary>Every variant of every built-in union, found through the
    /// marker.</summary>
    public static TheoryData<string, string> BuiltInVariants()
    {
        var data = new TheoryData<string, string>();
        foreach (var union in BuiltInUnions())
            foreach (var variant in VariantsOf(union))
                data.Add(union.Name, variant.Name);
        return data;
    }

    [Theory]
    [MemberData(nameof(BuiltInVariants))]
    public void EveryBuiltInVariant_RendersAsItsVariantName(string unionName, string variantName)
    {
        var union = BuiltInUnions().Single(t => t.Name == unionName);
        var value = VariantsOf(union).Single(v => v.Name == variantName);

        Assert.Equal(variantName, TrulicText.Of(Value(union, variantName) ?? Instantiate(value)));
    }

    /// <summary>
    /// The derivation reaches every union the runtime declares. Without this
    /// the sweep could pass over an empty or partial axis.
    /// </summary>
    [Fact]
    public void TheMarker_ReachesEveryBuiltInUnion()
    {
        Assert.Equal(
            ["CalendarShiftFault", "DayOfWeek", "DaylightSavingFault", "Locale"],
            BuiltInUnions().Select(t => t.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray());
    }

    /// <summary>
    /// Every built-in union is laid out as an emitted one, so the marker is the
    /// only thing that tells it from a declared union. Stating that keeps the
    /// derivation honest about what it rests on.
    /// </summary>
    [Fact]
    public void EveryBuiltInUnion_CarriesTheEmittedLayout()
    {
        foreach (var union in BuiltInUnions())
        {
            Assert.True(union.IsAbstract, $"{union.Name} is not abstract");
            Assert.NotNull(union.GetNestedType("Variants"));
            Assert.NotEmpty(VariantsOf(union));
        }
    }

    /// <summary>
    /// A record that carries neither this marker nor <c>IDeclaredVariant</c>
    /// keeps the host default. A declared union's rendering is pinned by
    /// executing one (<c>UnionTextRenderingE2ETests</c>).
    /// </summary>
    [Fact]
    public void ARecordWithoutTheMarker_KeepsTheHostDefault()
    {
        Assert.Equal("Active { }", TrulicText.Of(new Active()));
    }

    private sealed record Active;

    /// <summary>
    /// <c>ExternFault</c> is a built-in error union whose one kind carries a
    /// payload, so it renders as a declared variant does (§3.1.2) rather than
    /// by its name alone: two faults of different externs must not read the
    /// same.
    /// </summary>
    [Fact]
    public void ExternFault_RendersAsItIsConstructed()
    {
        Assert.Equal(
            "Unexpected { Extern: \"Lookup\", ExceptionType: \"System.IO.IOException\", Detail: \"disk \\\"full\\\"\" }",
            TrulicText.Of(ExternFault.Unexpected("Lookup", "System.IO.IOException", "disk \"full\"")));
    }

    private static IEnumerable<Type> BuiltInUnions() =>
        Runtime.GetTypes()
            .Where(t => t.IsAbstract
                && t.GetInterface("IBuiltInVariant") is not null
                && t.GetNestedType("Variants") is not null);

    private static Type[] VariantsOf(Type union) =>
        union.GetNestedType("Variants")!
            .GetNestedTypes()
            .Where(v => union.IsAssignableFrom(v))
            .ToArray();

    /// <summary>The static member that names this variant, when the union
    /// offers one. Reading the VALUE surface where it exists keeps the test on
    /// the spelling a module writes.</summary>
    private static object? Value(Type union, string variantName) =>
        union.GetProperty(variantName, BindingFlags.Public | BindingFlags.Static)?.GetValue(null)
        ?? union.GetField(variantName, BindingFlags.Public | BindingFlags.Static)?.GetValue(null);

    private static object Instantiate(Type variant) => Activator.CreateInstance(variant)!;
}
