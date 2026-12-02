using Trulic.Testing;
namespace Trulic.Compiler.Tests.E2E;
/// <summary>Cells selects six routes, three checks and direct, branch and nested flows by hand. Inferred routes are excluded; omitted flows receive no coverage.</summary>
public class TypedContainerExecutionTests
{
    // Argument-inferred cases are outside this grid, which isolates slots known before the payload walk.
    public static IEnumerable<object[]> Cells =>
        from route in ListLandingFixture.Routes.Where(r => r != "inferred")
        from checks in ListLandingFixture.Checks
        from flow in new[] { "direct", "branch", "nested" }
        select new object[] { route, checks, flow };
    [Theory]
    [MemberData(nameof(Cells))]
    public void WrittenMap_PreservesValuesAndOuterRejection(string route, string checks, string flow)
    {
        var rows = ListSlotElementGridTests.RunRows([TypedContainerFixture.Source(route, "map", checks, "carried", flow)], withActual: true,
            config: checks == "outer" ? null : ListSlotElementGridTests.DeadMembersAsWarnings);
        var expected = Enumerable.Repeat("Pass", checks == "both" ? 7 : checks == "outer" ? 5 : 4).ToArray();
        if (checks != "outer") expected[checks == "both" ? 3 : 2] = "Unverified";
        Assert.Equal(expected, rows.Select(line => line[(line.IndexOf(": ", StringComparison.Ordinal) + 2)..].Split(' ')[0]));
    }
    [Theory]
    [InlineData("context", "add")]
    [InlineData("holder", "add")]
    [InlineData("let", "add")]
    [InlineData("context", "chain")]
    [InlineData("holder", "chain")]
    [InlineData("let", "chain")]
    public void ExactBuilder_DoesNotCheckItsShortReceiver(string route, string form)
    {
        var source = ListLandingFixture.Source(route, form, "outer", "carried").Replace("b: B, c: B", "b: BA, c: BA", StringComparison.Ordinal);
        var rows = ListSlotElementGridTests.RunRows([source], withActual: true);
        Assert.Equal(Enumerable.Repeat("Pass", 5), rows.Select(line => line[(line.IndexOf(": ", StringComparison.Ordinal) + 2)..].Split(' ')[0]));
    }
}
