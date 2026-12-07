using System.Globalization;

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
                (IntrinsicReceiverGridTests.AliasLoweringCells, IntrinsicReceiverGridTests.AliasLoweringAxes, 333),
            ["ListSlotElementGridTests.ACell_PassesAndItsCounterpartFails"] =
                (ListSlotElementGridTests.Cells, ListSlotElementGridTests.Axes, 420),
            ["PayloadCaseGridTests.AValidCell_CompilesAndItsRowsRun"] =
                (PayloadCaseGridTests.RunCells, PayloadCaseGridTests.RunAxes, 197),
            ["PayloadCaseGridTests.ARepairedCell_CompilesAndItsRowsRun"] =
                (PayloadCaseGridTests.RepairedCells, PayloadCaseGridTests.RepairAxes, 35),
            ["OperandTypeGridTests.Cell_MatchesItsExpectedClassification"] =
                (OperandTypeGridTests.Cells, OperandTypeGridTests.Axes, 2025),
            ["QualifiedCaseNamesakeGridTests.EveryCell_HasItsOutcome"] =
                (QualifiedCaseNamesakeGridTests.Cells, QualifiedCaseNamesakeGridTests.Axes, 658),
            ["HandlingFormSuccessArmGridTests.EveryCell_HasItsOutcome"] =
                (HandlingFormSuccessArmGridTests.AllCells, HandlingFormSuccessArmGridTests.Axes, 200),
            ["StoredContainerScalarGridTests.ACell_IsRefusedAtTheValueOrRuns"] =
                (StoredContainerScalarGridTests.Cells, StoredContainerScalarGridTests.Axes, 1896),
            ["StoredInstanceGridTests.ACell_IsRefusedAtTheValueOrRuns"] =
                (StoredInstanceGridTests.Cells, StoredInstanceGridTests.Axes, 57),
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
    /// The sample holds every interaction the full grid holds: every core value with every
    /// value of each context, and every pair of context values. The interactions are
    /// projected here from the columns, not through <see cref="GridSample.Pairs"/>, so a
    /// family the sampler stops covering is missing from the sample and not from both sides.
    /// </summary>
    [Theory]
    [MemberData(nameof(SampledGrids))]
    public void TheSample_KeepsEveryInteractionTheGridHolds(string grid)
    {
        var (rows, axes, _) = Grids[grid];
        var full = rows().ToList();
        var sample = GridSample.Cover(full, axes);

        Assert.Empty(Missing(full, sample, axes));
        Assert.All(sample, row => Assert.Contains(row, full));
    }

    /// <summary>
    /// The check above fails when a family is left out: one row per core value keeps every
    /// core value but drops the core-with-context and context-with-context interactions.
    /// </summary>
    [Fact]
    public void TheInteractionCheck_FailsWhenAFamilyIsLeftOut()
    {
        var full = ListSlotElementGridTests.Cells().ToList();
        var axes = ListSlotElementGridTests.Axes;
        var onePerCore = full.GroupBy(row => Core(row, axes), StringComparer.Ordinal).Select(group => group.First()).ToList();

        var missing = Missing(full, onePerCore, axes);

        Assert.Contains(missing, interaction => interaction.StartsWith("core×", StringComparison.Ordinal));
        Assert.Contains(missing, interaction => interaction.StartsWith("context×", StringComparison.Ordinal));
    }

    /// <summary>
    /// The lazy greedy picks the rows a plain greedy picks: the row that covers the most
    /// uncovered pairs, and on a tie the earlier row. A four-axis binary grid with the first
    /// column as its core has many ties, which a lazy queue can break the wrong way.
    /// </summary>
    [Fact]
    public void TheSampler_BreaksATieForTheEarlierRow()
    {
        var full = (
            from a in new[] { "0", "1" }
            from b in new[] { "0", "1" }
            from c in new[] { "0", "1" }
            from d in new[] { "0", "1" }
            select new object[] { a, b, c, d }).ToList();
        var axes = new GridSample.Axes([0], 1, 2, 3);

        Assert.Equal(PlainGreedy(full, axes).Select(Describe), GridSample.Cover(full, axes).Select(Describe));
    }

    /// <summary>
    /// Only <see cref="GridSample.SampledMode"/> samples. No value, <c>full</c>, an empty
    /// value, another spelling or another word runs every row, in order.
    /// </summary>
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("full")]
    [InlineData("Sampled")]
    [InlineData("sample")]
    public void AnyModeButSampled_RunsEveryRow(string? mode)
    {
        var full = ListSlotElementGridTests.Cells().ToList();

        Assert.Equal(
            full.Select(Describe),
            GridSample.Of(full, ListSlotElementGridTests.Axes, mode).Select(Describe));
    }

    [Fact]
    public void TheSampledMode_RunsTheSample()
    {
        var full = ListSlotElementGridTests.Cells().ToList();
        var axes = ListSlotElementGridTests.Axes;

        Assert.Equal(
            GridSample.Cover(full, axes).Select(Describe),
            GridSample.Of(full, axes, GridSample.SampledMode).Select(Describe));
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

    private static string Core(object[] row, GridSample.Axes axes) =>
        string.Join("\u001f", axes.Core.Select(column => Convert.ToString(row[column], CultureInfo.InvariantCulture)));

    private static string Cell(object[] row, int column) =>
        Convert.ToString(row[column], CultureInfo.InvariantCulture)!;

    /// <summary>Every core-with-context and context-with-context interaction a row holds,
    /// projected from its columns.</summary>
    private static IEnumerable<string> Interactions(object[] row, GridSample.Axes axes)
    {
        foreach (var context in axes.Contexts)
            yield return $"core×{context}: {Core(row, axes)} / {Cell(row, context)}";
        foreach (var first in axes.Contexts)
            foreach (var second in axes.Contexts.Where(column => column > first))
                yield return $"context×{first}×{second}: {Cell(row, first)} / {Cell(row, second)}";
    }

    /// <summary>The interactions <paramref name="full"/> holds and <paramref name="sample"/> does not.</summary>
    private static List<string> Missing(List<object[]> full, List<object[]> sample, GridSample.Axes axes) =>
        full.SelectMany(row => Interactions(row, axes)).ToHashSet(StringComparer.Ordinal)
            .Except(sample.SelectMany(row => Interactions(row, axes)), StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToList();

    /// <summary>A plain greedy covering: each round scans every row and takes the first one
    /// that covers the most uncovered interactions.</summary>
    private static List<object[]> PlainGreedy(List<object[]> rows, GridSample.Axes axes)
    {
        var uncovered = rows.SelectMany(row => Interactions(row, axes)).ToHashSet(StringComparer.Ordinal);
        var chosen = new SortedSet<int>();
        while (uncovered.Count > 0)
        {
            var best = Enumerable.Range(0, rows.Count)
                .Select(index => (Index: index, Gain: Interactions(rows[index], axes).Count(uncovered.Contains)))
                .OrderByDescending(candidate => candidate.Gain)
                .ThenBy(candidate => candidate.Index)
                .First();
            chosen.Add(best.Index);
            uncovered.ExceptWith(Interactions(rows[best.Index], axes));
        }
        return chosen.Select(index => rows[index]).ToList();
    }
}
