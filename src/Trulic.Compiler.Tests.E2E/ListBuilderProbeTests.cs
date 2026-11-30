using Trulic.Compiler.Formatting;
using Trulic.Testing;

namespace Trulic.Compiler.Tests.E2E;

public class ListBuilderProbeTests
{
    private static string PathOf(string name) => Path.Combine(GoldenFile.RepoRoot(), "src", "Trulic.Compiler.Tests.E2E", "probes", name, "Main.trulic");

    [Theory]
    [InlineData("1517-q1-repeat", "explicit", "repeat", "outer")]
    [InlineData("1517-q1-chained-elements", "named", "chain", "both")]
    [InlineData("1517-q1-mixed-receiver", "qualified", "mixed-receiver", "both")]
    public void CapturedMatrixPrograms_UseTheSameFixture(string probe, string route, string form, string checks)
    {
        var formatted = Formatter.Format(ListLandingFixture.Source(route, form, checks, "carried"));
        Assert.NotNull(formatted.Output);
        GoldenFile.AssertMatches(PathOf(probe), formatted.Output, "The permanent program differs from the executed fixture.");
    }

    [Theory]
    [InlineData("1517-r1-list-builder-box")]
    [InlineData("1517-r1-list-builder-holder")]
    [InlineData("1517-r1-list-literal-box")]
    [InlineData("1517-r1-list-literal-holder")]
    [InlineData("1517-r1-list-parameter-builder-box")]
    [InlineData("1517-r1-list-parameter-builder-holder")]
    [InlineData("1517-r1-list-stored-box")]
    public void CapturedPrograms_AreFormattedAndStable(string probe)
    {
        var formatted = Formatter.Format(File.ReadAllText(PathOf(probe)));
        Assert.NotNull(formatted.Output);
        Assert.Equal(formatted.Output, Formatter.Format(formatted.Output).Output);
        GoldenFile.AssertMatches(PathOf(probe), formatted.Output, "The captured program is not formatted.");
    }
}
