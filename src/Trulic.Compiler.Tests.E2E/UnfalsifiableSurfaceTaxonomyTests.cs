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
/// vocabulary. The mutation-baseline answer this file records is held by
/// <see cref="MutationThresholdWorkflowTests"/>, which lives under the naming
/// convention that puts it in the one CI job a draft still runs.</para>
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
    /// A sentence stating how many axes there are: the number, written out or
    /// in digits, immediately before the plural word. The singular is excluded —
    /// "one axis of the taxonomy" names a member, it does not count the set.
    /// </summary>
    private static readonly Regex StatedAxisCount = new(
        @"\b(?<count>one|two|three|four|five|six|seven|eight|nine|ten|\d+)\s+axes\b",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    /// <summary>
    /// The two surfaces that state the general rule, and so the two that can
    /// count its axes: this taxonomy, and the AGENTS.md bullet that owns the
    /// rule and names this file by path. Each is a constant whose wrongness is
    /// loud — a path that does not resolve throws rather than sweeping nothing.
    ///
    /// <para>What is derived is the part that went wrong twice: WHICH SENTENCES
    /// in them carry a count. A hand-kept list of those is itself a describing
    /// count, and it came up short the second time by omitting a sentence added
    /// in the same commit, inside the paragraph explaining why counts must
    /// assert.</para>
    /// </summary>
    private static readonly string[] CountingSurfaces = [TestingDocuments.Taxonomy, "AGENTS.md"];

    private static readonly string[] Numerals =
        ["zero", "one", "two", "three", "four", "five", "six", "seven", "eight", "nine", "ten"];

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

        // Spelled out where a numeral exists for it, and in digits otherwise —
        // a lookup indexed by the table's own size would throw on the eleventh
        // axis rather than report it.
        var counted = rows.Count < Numerals.Length
            ? Numerals[rows.Count]
            : rows.Count.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var stated = CountingSentences();

        // The surfaces are FOUND, not listed. A hand-kept sweep list is itself a
        // describing count, and this one came up short twice — the second time
        // omitting a sentence added in the same commit, inside the paragraph
        // explaining why the count has to assert.
        Assert.True(
            stated.Count > 0,
            "No sentence in the tracked prose states how many axes there are, so the number this gate "
            + "holds is written down nowhere a reader meets it.");

        var wrong = stated
            .Where(sentence => !string.Equals(sentence.Count, counted, StringComparison.OrdinalIgnoreCase))
            .Select(sentence => $"  {sentence.Where}: \"{sentence.Count} axes\"")
            .ToList();

        Assert.True(
            wrong.Count == 0,
            $"The axis table holds {rows.Count} rows, and these sentences say otherwise:\n"
            + string.Join('\n', wrong)
            + "\nAn axis arriving or leaving moves every sentence that counts them.");

        return rows;
    }

    /// <summary>
    /// Every sentence on those surfaces that states a number of axes, with
    /// where it says so — read out of the prose rather than kept as a list of
    /// the sentences that carry the claim.
    /// </summary>
    private static List<(string Where, string Count)> CountingSentences()
    {
        var stated = new List<(string Where, string Count)>();

        foreach (var relative in CountingSurfaces)
        {
            var path = TestingDocuments.PathOf(relative);
            var line = 0;
            foreach (var text in File.ReadLines(path))
            {
                line++;
                foreach (Match match in StatedAxisCount.Matches(text))
                {
                    stated.Add((relative + ":" + line, match.Groups["count"].Value));
                }
            }
        }

        return stated;
    }
}
