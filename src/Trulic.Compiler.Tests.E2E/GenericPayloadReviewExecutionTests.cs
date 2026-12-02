namespace Trulic.Compiler.Tests.E2E;

public class GenericPayloadReviewExecutionTests
{
    [Theory]
    [InlineData("nested-map", 1)]
    [InlineData("outer-named", 4)]
    [InlineData("outer-reordered", 4)]
    [InlineData("outer-holder", 4)]
    [InlineData("outer-and-element", 6)]
    [InlineData("inferred-element", 3)]
    [InlineData("inferred-element-reordered", 3)]
    public void CapturedPrograms_ExecuteEveryAuthoredRow(string probe, int rows)
    {
        var dir = Path.Combine(GoldenFile.RepoRoot(), "src", "Trulic.Compiler.Tests.E2E", "probes", "1517-r1-" + probe);
        var results = ListSlotElementGridTests.RunRows(Directory.GetFiles(dir, "*.trulic").Select(File.ReadAllText).ToArray(), withActual: true);
        Assert.Equal(Enumerable.Repeat("Pass", rows), results.Select(line => line[(line.IndexOf(": ", StringComparison.Ordinal) + 2)..]));
    }
}
