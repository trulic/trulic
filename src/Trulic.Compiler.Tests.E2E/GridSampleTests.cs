namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// The grids <see cref="GridSample"/> samples on a pull request keep every pair of axis
/// values the full grid holds, and CI samples on a pull request only.
/// </summary>
public class GridSampleTests
{
    /// <summary>Each sampled grid: its full rows, its axes, and the size of its sample.</summary>
    private static readonly Dictionary<string, (Func<IEnumerable<object[]>> Rows, GridSample.Axes Axes, int Size)> Grids =
        new(StringComparer.Ordinal)
        {
            ["IntrinsicReceiverGridTests.AnAliasIntrinsic_RunsLikeItsBase"] =
                (IntrinsicReceiverGridTests.AliasLoweringCells, IntrinsicReceiverGridTests.AliasLoweringAxes, 330),
            ["ListSlotElementGridTests.ACell_PassesAndItsCounterpartFails"] =
                (ListSlotElementGridTests.Cells, ListSlotElementGridTests.Axes, 448),
            ["OperandTypeGridTests.Cell_MatchesItsExpectedClassification"] =
                (OperandTypeGridTests.Cells, OperandTypeGridTests.Axes, 2304),
        };

    public static TheoryData<string> SampledGrids() => [.. Grids.Keys];

    /// <summary>
    /// Every <see cref="GridSample.Axes"/> the built assembly declares belongs to a grid in
    /// the table above, so a grid that starts sampling is checked here too.
    /// </summary>
    [Fact]
    public void TheSampledGrids_AreExactlyThese()
    {
        var declared = typeof(GridSample).Assembly.GetTypes()
            .SelectMany(type => type.GetFields(System.Reflection.BindingFlags.Static
                | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic))
            .Where(field => field.FieldType == typeof(GridSample.Axes))
            .Select(field => (GridSample.Axes)field.GetValue(null)!)
            .ToList();

        Assert.Equal(Grids.Count, declared.Count);
        Assert.All(declared, axes => Assert.Contains(Grids.Values, grid => ReferenceEquals(grid.Axes, axes)));
    }

    /// <summary>
    /// The sample holds every pair the full grid holds: every core value with every value
    /// of each context, and every pair of context values.
    /// </summary>
    [Theory]
    [MemberData(nameof(SampledGrids))]
    public void TheSample_KeepsEveryPairTheGridHolds(string grid)
    {
        var (rows, axes, _) = Grids[grid];
        var full = rows().ToList();
        var sample = GridSample.Cover(full, axes);

        var expected = full.SelectMany(row => GridSample.Pairs(row, axes)).ToHashSet(StringComparer.Ordinal);
        var kept = sample.SelectMany(row => GridSample.Pairs(row, axes)).ToHashSet(StringComparer.Ordinal);

        Assert.Empty(expected.Except(kept, StringComparer.Ordinal));
        Assert.All(sample, row => Assert.Contains(row, full));
    }

    /// <summary>
    /// The sizes are pinned, so a change to a grid or to the sampler that moves a sample is
    /// a visible edit here, and the sample of one population is always the same rows.
    /// </summary>
    [Theory]
    [MemberData(nameof(SampledGrids))]
    public void TheSample_HasItsPinnedSize_AndIsTheSameEachTime(string grid)
    {
        var (rows, axes, size) = Grids[grid];
        var full = rows().ToList();
        var first = GridSample.Cover(full, axes);
        var second = GridSample.Cover(full, axes);

        Assert.Equal(size, first.Count);
        Assert.True(first.Count < full.Count, $"{grid}: a sample of {first.Count} rows from {full.Count} samples nothing.");
        Assert.Equal(first.Select(Describe), second.Select(Describe));
    }

    /// <summary>The axes name every column once, so no column drops out of a sample.</summary>
    [Fact]
    public void TheAxes_NameEveryColumnOnce()
    {
        Assert.Throws<ArgumentException>(() => new GridSample.Axes([0, 1], 1, 2));
        Assert.Throws<ArgumentException>(() => new GridSample.Axes([0], 2));
        Assert.Throws<ArgumentException>(() => new GridSample.Axes([0, 1]));
        Assert.Equal(3, new GridSample.Axes([0, 2], 1).Width);
    }

    /// <summary>A row narrower or wider than its axes is refused, not sampled.</summary>
    [Fact]
    public void ARow_OfTheWrongWidth_IsRefused() =>
        Assert.Throws<ArgumentException>(() => GridSample.Pairs(["a", "b"], new GridSample.Axes([0], 1, 2)));

    /// <summary>
    /// CI samples on a pull request and runs every row on main: the workflow sets the mode
    /// for every job from the event, so a run on main never samples.
    /// </summary>
    [Fact]
    public void TheWorkflow_SamplesOnAPullRequestOnly()
    {
        var workflow = File.ReadAllText(Path.Combine(GoldenFile.RepoRoot(), ".github", "workflows", "dotnet-tests.yml"));

        Assert.Contains(
            $"  {GridSample.Variable}: ${{{{ github.event_name == 'pull_request' && '{GridSample.SampledMode}' || 'full' }}}}",
            workflow.Split('\n').Select(line => line.TrimEnd('\r')));
    }

    private static string Describe(object[] row) => string.Join("\u001f", row);
}
