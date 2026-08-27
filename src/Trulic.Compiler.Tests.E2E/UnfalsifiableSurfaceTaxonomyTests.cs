using System.Text.Json;
using System.Text.RegularExpressions;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// The gate under <c>docs/testing/unfalsifiable-surface-taxonomy.md</c>.
///
/// <para>The taxonomy names a defect — a surface that reads as verification and
/// cannot report a failure — and a taxonomy nothing holds is an instance of it.
/// What can be held is the POPULATION, not the judgement: the five axes are a
/// reading of the evidence and nothing derives that there are five, but which
/// documents are their homes is a set with an owner, and that owner is the
/// <c>docs/testing/</c> directory.</para>
///
/// <para>So the axis table is compared against that directory in BOTH
/// directions. A sixth instance that lands as a new file beside the three
/// audits fails here until an axis claims it, which is the acceptance the
/// taxonomy exists to buy; and an axis naming a home that no longer exists
/// fails too. Every home resolves, every decision comes from the stated
/// vocabulary, and the mutation-baseline answer is held against
/// <c>stryker-config.json</c> rather than stated and left.</para>
///
/// <para><b>What it does not hold.</b> The axes themselves, their cuts, and
/// every reason a section gives. The taxonomy says so under its own
/// § "What holds this file". Existence of the test types it cites belongs to
/// <see cref="CitationIntegrityTests.EveryCitedTestTypeExists"/>, which reads
/// every authored Markdown file, and is not re-derived here.</para>
/// </summary>
public class UnfalsifiableSurfaceTaxonomyTests
{
    private const string AxisHeading = "## The axes";

    /// <summary>
    /// The decisions the taxonomy admits. A row outside this set has no
    /// decision recorded while reading as though it does, which is the shape
    /// the file is about.
    /// </summary>
    private static readonly string[] Decisions = ["mechanism", "audit table", "accepted limit"];

    /// <summary>
    /// A floor under the extractor. A table reader that stops matching would
    /// otherwise compare an empty axis set against an empty home set and pass.
    /// </summary>
    private const int LeastAxes = 5;

    [Fact]
    public void EveryTestingDocument_IsTheHomeOfExactlyOneAxis()
    {
        var homed = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var row in Axes())
        {
            foreach (Match link in TestingDocuments.RelativeLink.Matches(row.Home))
            {
                var target = TestingDocuments.Folder + "/" + link.Groups[1].Value;
                Assert.False(
                    homed.ContainsKey(target),
                    $"'{target}' is the home of both the '{homed.GetValueOrDefault(target)}' and '{row.Axis}' axes. "
                    + "A document answers to one axis, so a second row is a stale claim rather than an addition.");
                homed[target] = row.Axis;
            }
        }

        var documents = TestingDocuments.All()
            .Where(path => path != TestingDocuments.Taxonomy)
            .ToList();

        Assert.Equal(
            documents.OrderBy(path => path, StringComparer.Ordinal),
            homed.Keys.OrderBy(path => path, StringComparer.Ordinal));
    }

    [Fact]
    public void EveryAxis_NamesOneHomeThatResolves()
    {
        foreach (var row in Axes())
        {
            var links = TestingDocuments.RelativeLink.Matches(row.Home)
                .Select(match => match.Groups[1].Value)
                .ToList();
            var mechanisms = TestingDocuments.BacktickToken.Matches(row.Home)
                .Select(match => match.Groups[1].Value)
                .ToList();

            Assert.True(
                links.Count + mechanisms.Count == 1,
                $"The '{row.Axis}' axis names {links.Count + mechanisms.Count} homes. An axis whose decision "
                + "lives in two places has no home, because the next instance has nowhere to land.");

            foreach (var link in links)
            {
                Assert.True(
                    File.Exists(TestingDocuments.PathOf(TestingDocuments.Folder + "/" + link)),
                    $"The '{row.Axis}' axis is homed at '{link}', which no file answers to.");
            }

            foreach (var mechanism in mechanisms)
            {
                Assert.True(
                    mechanism.EndsWith("Tests", StringComparison.Ordinal),
                    $"The '{row.Axis}' axis names '{mechanism}' as its home. A mechanism's home is the test "
                    + "class that holds it, so that its existence is gated with every other citation.");
            }
        }
    }

    [Fact]
    public void EveryAxis_RecordsADecision()
    {
        foreach (var row in Axes())
        {
            Assert.True(
                Decisions.Contains(row.Decision, StringComparer.Ordinal),
                $"The '{row.Axis}' axis records '{row.Decision}', which is not one of "
                + string.Join(", ", Decisions) + ". Every axis takes one of those three, and "
                + "an accepted limit carries the reason beside it.");
        }
    }

    /// <summary>
    /// The taxonomy's answer to "may the mutation baseline fail" is *the run
    /// may, the score may not, and there is no threshold*. That is a policy,
    /// and a policy stated beside a config that contradicts it is the defect
    /// the file names.
    ///
    /// <para>The value itself is re-taken by
    /// <see cref="MutationBlindSpotMapTests.MapsStrykerScope_IsExactlyTheConfiguredScope"/>,
    /// so a moved threshold reddens there as a stale number. What that cannot
    /// see is the DECISION going false while its number is faithfully updated,
    /// which is what this holds.</para>
    /// </summary>
    [Fact]
    public void TheScoreDoesNotGate_IsStillTrueOfTheConfig()
    {
        using var config = JsonDocument.Parse(File.ReadAllText(TestingDocuments.PathOf("stryker-config.json")));

        var thresholds = config.RootElement
            .GetProperty("stryker-config")
            .GetProperty("thresholds");

        Assert.True(
            thresholds.GetProperty("break").GetInt32() == 0,
            "stryker-config.json sets a break threshold, so the published score now gates the build. "
            + TestingDocuments.Taxonomy + " § 'May the mutation baseline fail' records the opposite "
            + "decision and the reason for it. Move the decision first, or move the config back.");
    }

    private static List<(string Axis, string Decision, string Home)> Axes()
    {
        var rows = TestingDocuments.RowsUnder(TestingDocuments.Taxonomy, AxisHeading)
            .Select(cells =>
            {
                Assert.True(
                    cells.Length == 4,
                    "An axis row carries an axis, the reason it cannot fail, a decision and a home. "
                    + "Offending row: " + string.Join(" | ", cells));
                return (Axis: cells[0].Trim('*'), Decision: cells[2], Home: cells[3]);
            })
            .ToList();

        Assert.True(
            rows.Count >= LeastAxes,
            $"Read {rows.Count} axes, below the floor of {LeastAxes}. The table reader has stopped "
            + "matching, so this gate compares nothing. Repair it before you lower the floor.");

        return rows;
    }
}
