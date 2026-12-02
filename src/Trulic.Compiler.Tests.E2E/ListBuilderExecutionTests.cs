using Trulic.Testing;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>Cells uses seven routes, nine forms and three checks from hand-kept fixture arrays. The short Repeat test selects three routes; omitted forms receive no coverage.</summary>
public class ListBuilderExecutionTests
{
    public static IEnumerable<object[]> Cells =>
        from route in ListLandingFixture.Routes
        from form in ListLandingFixture.Forms
        from checks in ListLandingFixture.Checks
        select new object[] { route, form, checks };

    [Theory]
    [MemberData(nameof(Cells))]
    public void CarriedListLandings_PreserveValuesAndBothRejectionChannels(string route, string form, string checks)
    {
        var elementThrows = checks != "outer" && form is "stored" or "parameter-add";
        var rows = ListSlotElementGridTests.RunRows([ListLandingFixture.Source(route, form, checks, "carried")], withActual: true,
            config: elementThrows ? ListSlotElementGridTests.DeadMembersAsWarnings : null);
        var expected = Enumerable.Repeat("Pass", checks == "both" ? 7 : checks == "outer" ? 5 : 4).ToArray();
        if (elementThrows) expected[checks == "both" ? 3 : 2] = "Unverified";
        Assert.Equal(expected, rows.Select(line => line[(line.IndexOf(": ", StringComparison.Ordinal) + 2)..].Split(' ')[0]));
        if (expected.Contains("Unverified", StringComparer.Ordinal))
            Assert.Contains("not a valid BA", rows[checks == "both" ? 3 : 2], StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("repeat", "List.Repeat(b, 0)")]
    public void ShortCompletedLists_RejectThroughTheOuterChannel(string form, string expression)
    {
        foreach (var route in new[] { "context", "named", "holder" })
        {
            var source = ListLandingFixture.Source(route, form, "outer", "carried")
                .Replace(ListLandingFixture.Expression(form), expression, StringComparison.Ordinal)
                .Replace("== " + ListLandingFixture.Values(form, true), "rejects E.Bad", StringComparison.Ordinal);
            var rows = ListSlotElementGridTests.RunRows([source], withActual: true);
            Assert.Equal(Enumerable.Repeat("Pass", 5), rows.Select(line => line[(line.IndexOf(": ", StringComparison.Ordinal) + 2)..].Split(' ')[0]));
        }
    }
}
