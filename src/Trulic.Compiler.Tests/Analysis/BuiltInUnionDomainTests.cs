using System;
using System.Linq;
using System.Reflection;
using Trulic.Compiler.Analysis;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// The built-in unions and the three places each one has to agree with (#795,
/// ADR-0029).
/// <para>
/// A built-in union has no AST declaration, so <c>VariantDomains</c> supplies
/// its domain and match exhaustiveness is checked against that. The domain used
/// to be hand-written, and it diverged in both directions with nothing to
/// notice: an extra name failed no test, and a MISSING name let a `match`
/// lacking that arm pass exhaustiveness, compile, and throw at run time on the
/// day it named.
/// </para>
/// <para>
/// The domain is now READ from the runtime type. What remains to tie is the
/// VALUE surface — the static members a module names — and, for a weekday, the
/// host mapping. Each is asserted against the same runtime type, from a
/// different member family, so no two can drift.
/// </para>
/// </summary>
public class BuiltInUnionDomainTests
{
    public static TheoryData<string> BuiltInUnions()
    {
        var data = new TheoryData<string>();
        foreach (var domain in VariantDomains.BuiltInUnionDomainNames) data.Add(domain);
        return data;
    }

    [Fact]
    public void TheBuiltInUnions_AreTheOnesTheRuntimeDeclares()
    {
        Assert.Equal(
            ["DayOfWeek", "Locale"],
            VariantDomains.BuiltInUnionDomainNames.OrderBy(n => n, StringComparer.Ordinal).ToArray());
    }

    /// <summary>
    /// The domain's variants are exactly the runtime type's nested backing
    /// records — the subject the emitted switch matches. Read here from the
    /// static VALUE members instead, so the two sides come from different
    /// member families of the same type.
    /// </summary>
    [Theory]
    [MemberData(nameof(BuiltInUnions))]
    public void TheDomain_MatchesTheValuesAModuleCanName(string unionName)
    {
        var type = RuntimeType(unionName);

        var values = type
            .GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(f => f.FieldType == type)
            .Select(f => f.Name)
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToArray();

        Assert.NotEmpty(values);
        Assert.Equal(values, DomainVariants(unionName));
    }

    /// <summary>
    /// Every value is an instance of the variant record that shares its name,
    /// so `DayOfWeek.Sunday` matches the `Sunday` arm rather than another.
    /// </summary>
    [Theory]
    [MemberData(nameof(BuiltInUnions))]
    public void EveryValue_IsTheVariantOfItsOwnName(string unionName)
    {
        var type = RuntimeType(unionName);

        foreach (var field in type.GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(f => f.FieldType == type))
        {
            Assert.Equal(field.Name, field.GetValue(null)!.GetType().Name);
        }
    }

    /// <summary>
    /// The domain's order is the runtime type's declaration order, so a
    /// diagnostic listing missing variants reads as an author wrote them.
    /// </summary>
    [Fact]
    public void AWeekdayDomain_ReadsInCalendarOrder()
    {
        Assert.Equal(
            ["Monday", "Tuesday", "Wednesday", "Thursday", "Friday", "Saturday", "Sunday"],
            VariantDomains.DayOfWeekDomain().EffectiveVariants.Select(v => v.Name).ToArray());
    }

    /// <summary>
    /// The host mapping is the third surface, and it is a full N-to-M mapping:
    /// seven numbers, seven variants, no number sharing a variant and none
    /// left over.
    /// </summary>
    [Fact]
    public void EveryHostWeekdayNumber_ReachesOneVariant_AndTheyCoverTheDomain()
    {
        var reached = Enumerable.Range(0, 7)
            .Select(n => Trulic.Runtime.TrulicCivil.DayOfWeekOf(n).GetType().Name)
            .ToArray();

        Assert.Equal(7, reached.Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(
            DomainVariants("DayOfWeek"),
            reached.OrderBy(n => n, StringComparer.Ordinal).ToArray());
    }

    private static string[] DomainVariants(string unionName) =>
        VariantDomains.BuiltInUnionDomains
            .Single(d => d.Name == unionName)
            .EffectiveVariants
            .Select(v => v.Name)
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToArray();

    private static Type RuntimeType(string unionName) =>
        typeof(Trulic.Runtime.Locale).Assembly.GetType("Trulic.Runtime." + unionName)
        ?? throw new InvalidOperationException($"no runtime type for the {unionName} built-in");
}
