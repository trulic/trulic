using Trulic.Testing;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>Cells selects context, holder and let, six fixture forms and three checks, including mixed expected failures. The hand-kept forms do not exhaust receivers.</summary>
public class MapReceiverExecutionTests
{
    public static IEnumerable<object[]> Cells =>
        from route in new[] { "context", "holder", "let" }
        from form in MapReceiverFixture.Forms
        from checks in ListLandingFixture.Checks
        select new object[] { route, form, checks };
    [Theory]
    [MemberData(nameof(Cells))]
    public void CompletedSet_PreservesValuesAndRejectionChannels(string route, string form, string checks)
    {
        var rows = ListSlotElementGridTests.RunRows([MapReceiverFixture.Source(route, form, checks, "carried")], withActual: true,
            config: checks == "outer" ? null : ListSlotElementGridTests.DeadMembersAsWarnings);
        var expected = Enumerable.Repeat("Pass", checks == "both" ? 7 : checks == "outer" ? 5 : 4).ToArray();
        if (checks != "outer") expected[checks == "both" ? 3 : 2] = "Unverified";
        if (form == "mixed" && checks != "element")
        {
            expected[0] = expected[1] = "Fail";
            Assert.Equal("result: Fail rejects Bad", rows[0]);
            Assert.Equal("result: Fail rejects Bad", rows[1]);
        }
        Assert.True(expected.SequenceEqual(rows.Select(line => line[(line.IndexOf(": ", StringComparison.Ordinal) + 2)..].Split(' ')[0])), string.Join("\n", rows));
        if (checks != "outer") Assert.Contains("not a valid BA", rows[checks == "both" ? 3 : 2], StringComparison.Ordinal);
    }
}
