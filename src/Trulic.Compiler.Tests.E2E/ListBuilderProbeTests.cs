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
    [InlineData("1517-r6-result-success")]
    [InlineData("1517-r6-result-error")]
    [InlineData("1517-r6-result-nested")]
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
    [Theory]
    [InlineData("1517-r2-written-map", "map", "both", "direct")]
    [InlineData("1517-r2-written-map-branch", "map", "outer", "branch")]
    [InlineData("1517-r2-written-map-nested", "map", "outer", "nested")]
    [InlineData("1517-r2-written-empty-map", "empty-map", "both", "direct")]
    [InlineData("1517-r2-written-empty-list", "empty-list", "both", "direct")]
    public void WrittenConstructorPrograms_AreCaptured(string probe, string form, string checks, string flow)
    {
        var formatted = Formatter.Format(TypedContainerFixture.Source("context", form, checks, flow: flow));
        Assert.NotNull(formatted.Output);
        Assert.Equal(formatted.Output, Formatter.Format(formatted.Output).Output);
        GoldenFile.AssertMatches(PathOf(probe), formatted.Output, "The written-constructor capture differs from its fixture.");
    }
    [Fact]
    public void ExactElementBuilderProgram_IsCaptured()
    {
        var source = ListLandingFixture.Source("holder", "chain", "outer", "carried").Replace("b: B, c: B", "b: BA, c: BA", StringComparison.Ordinal);
        var formatted = Formatter.Format(source);
        Assert.NotNull(formatted.Output);
        GoldenFile.AssertMatches(PathOf("1517-r2-exact-builder"), formatted.Output, "The exact-element builder capture differs from its fixture.");
    }

    [Theory]
    [InlineData("guard")]
    [InlineData("single")]
    [InlineData("both")]
    [InlineData("carried")]
    [InlineData("chain-carried")]
    public void SavedMapReceiverPrograms_AreFormatted(string name)
    {
        var path = PathOf("1517-r3-map-set-" + name);
        var formatted = Formatter.Format(File.ReadAllText(path));
        Assert.NotNull(formatted.Output);
        Assert.Equal(formatted.Output, Formatter.Format(formatted.Output).Output);
        GoldenFile.AssertMatches(path, formatted.Output, "The saved receiver program is not formatted.");
    }
    [Theory]
    [InlineData("if", "both")]
    [InlineData("mixed", "outer")]
    public void MapReceiverFlows_AreCaptured(string form, string checks)
    {
        var source = MapReceiverFixture.Source("let", form, checks, "carried").ReplaceLineEndings("\n");
        if (form == "if")
        {
            // A stored map element throws before the outer landing can return a rejection.
            source = source.Replace("\n  rejects E\n", "\n  rejects E.Bad\n", StringComparison.Ordinal)
                .Replace("\nverify \"element failure\" { (B { N: -1 }, B { N: 7 }, [B { N: -1 }, B { N: 7 }], true) rejects E.Element }",
                    "", StringComparison.Ordinal);
        }
        if (form == "mixed")
            source = source.Replace("Map { \"a\": c }", "Map { \"a\": BA(c) }", StringComparison.Ordinal)
                .Replace(".set(\"b\", c)", ".set(\"b\", BA(c))", StringComparison.Ordinal);
        var formatted = Formatter.Format(source);
        Assert.NotNull(formatted.Output);
        GoldenFile.AssertMatches(PathOf("1517-r3-map-set-" + form), formatted.Output, "The receiver-flow program differs from its fixture.");
    }
}
