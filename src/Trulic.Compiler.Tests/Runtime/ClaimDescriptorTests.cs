using System.Reflection;
using Trulic.Runtime.Internal.Verification;

namespace Trulic.Compiler.Tests.Runtime;

/// <summary>
/// Pins the shape and the value semantics of <see cref="ClaimDescriptor"/>,
/// the manifest row for an undischarged claim (ADR-0024). The component axis
/// is read from the record itself, so an eighth component fails this class
/// until it is crossed.
/// </summary>
public class ClaimDescriptorTests
{
    private static readonly ClaimDescriptor Baseline = new(
        Name: "forall_Money_NeverNegative",
        SourceFile: "Money.trulic",
        Line: 12,
        Column: 3,
        Block: "Never negative",
        Kind: ClaimKind.Forall,
        TargetFunction: "Money.Add");

    private static string[] ComponentNames() =>
        typeof(ClaimDescriptor)
            .GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Select(p => p.Name)
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToArray();

    [Fact]
    public void Construction_KeepsEveryComponent()
    {
        Assert.Equal("forall_Money_NeverNegative", Baseline.Name);
        Assert.Equal("Money.trulic", Baseline.SourceFile);
        Assert.Equal(12, Baseline.Line);
        Assert.Equal(3, Baseline.Column);
        Assert.Equal("Never negative", Baseline.Block);
        Assert.Equal(ClaimKind.Forall, Baseline.Kind);
        Assert.Equal("Money.Add", Baseline.TargetFunction);
    }

    [Fact]
    public void SevenComponents_NamedByAdr0024() =>
        Assert.Equal(
            new[] { "Block", "Column", "Kind", "Line", "Name", "SourceFile", "TargetFunction" },
            ComponentNames());

    [Fact]
    public void SameComponents_AreEqual_AndHashEqual()
    {
        var copy = new ClaimDescriptor(
            "forall_Money_NeverNegative",
            "Money.trulic",
            12,
            3,
            "Never negative",
            ClaimKind.Forall,
            "Money.Add");

        Assert.False(ReferenceEquals(Baseline, copy));
        Assert.Equal(Baseline, copy);
        Assert.True(Baseline == copy);
        Assert.False(Baseline != copy);
        Assert.Equal(Baseline.GetHashCode(), copy.GetHashCode());
    }

    [Fact]
    public void ChangingAnyOneComponent_BreaksEquality()
    {
        var mutated = new Dictionary<string, ClaimDescriptor>(StringComparer.Ordinal)
        {
            [nameof(ClaimDescriptor.Name)] = Baseline with { Name = "forall_Money_Other" },
            [nameof(ClaimDescriptor.SourceFile)] = Baseline with { SourceFile = "Other.trulic" },
            [nameof(ClaimDescriptor.Line)] = Baseline with { Line = 13 },
            [nameof(ClaimDescriptor.Column)] = Baseline with { Column = 4 },
            [nameof(ClaimDescriptor.Block)] = Baseline with { Block = "Other block" },
            [nameof(ClaimDescriptor.Kind)] = Baseline with { Kind = ClaimKind.Verify },
            [nameof(ClaimDescriptor.TargetFunction)] = Baseline with { TargetFunction = "Money.Subtract" },
        };

        Assert.Equal(
            ComponentNames(),
            mutated.Keys.OrderBy(n => n, StringComparer.Ordinal).ToArray());

        foreach (var (component, other) in mutated)
        {
            Assert.False(Baseline.Equals(other), component);
            Assert.True(Baseline != other, component);
        }
    }

    [Fact]
    public void UnchangedComponent_KeepsEquality() =>
        Assert.Equal(Baseline, Baseline with { Line = 12 });

    [Fact]
    public void CarriesNoRunDelegate() =>
        Assert.DoesNotContain(
            typeof(ClaimDescriptor).GetProperties(BindingFlags.Public | BindingFlags.Instance),
            p => typeof(Delegate).IsAssignableFrom(p.PropertyType));

    [Fact]
    public void ClaimKind_DeclaresTheThreeClaimKinds() =>
        Assert.Equal(
            new[] { "Forall", "ModuleVc", "Verify" },
            Enum.GetNames<ClaimKind>().OrderBy(n => n, StringComparer.Ordinal).ToArray());
}
