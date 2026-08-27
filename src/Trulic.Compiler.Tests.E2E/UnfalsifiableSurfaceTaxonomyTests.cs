using System.Text.Json;
using System.Text.RegularExpressions;
using YamlDotNet.RepresentationModel;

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
/// vocabulary, and the mutation-baseline answer is held against both places a
/// break threshold can come from — the config and the weekly run's own command
/// line — rather than stated and left.</para>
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
    /// How many axes there are. Three surfaces say "five" in prose — this file
    /// and the taxonomy's opening and closing paragraphs — and a count that only
    /// describes goes stale in silence. Asserted, so a sixth axis fails here and
    /// the three sentences move with it.
    /// </summary>
    private const int AxisCount = 5;

    private const string MutationWorkflowPath = ".github/workflows/mutation.yml";

    /// <summary>
    /// The Stryker arguments the weekly run is allowed to pass. An allowlist,
    /// not a list of forbidden flags: a threshold spelled in a way nobody
    /// predicted fails the same way <c>--break-at</c> does.
    /// </summary>
    private static readonly string[] PermittedStrykerFlags = ["--mutate"];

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

    /// <summary>
    /// The config is one of two places the threshold can come from. A command
    /// line beats it, so a decision held against the file alone is held against
    /// half of its own subject.
    ///
    /// <para>The check is an allowlist over the arguments the workflow actually
    /// passes, not a search for <c>--break-at</c>. A denylist of flag spellings
    /// cannot be total, and the flag that gates the score next is the one
    /// nobody wrote down.</para>
    /// </summary>
    [Fact]
    public void TheScoreDoesNotGate_IsStillTrueOfTheWorkflow()
    {
        var arguments = StrykerArguments();

        Assert.NotEmpty(arguments);

        var unpermitted = arguments
            .Where(argument => argument.StartsWith('-'))
            .Where(argument => !PermittedStrykerFlags.Contains(argument, StringComparer.Ordinal))
            .Distinct(StringComparer.Ordinal)
            .OrderBy(argument => argument, StringComparer.Ordinal)
            .ToList();

        Assert.True(
            unpermitted.Count == 0,
            "The weekly run passes Stryker arguments this decision has not read: "
            + string.Join(", ", unpermitted) + ".\n"
            + TestingDocuments.Taxonomy + " § 'May the mutation baseline fail' records that the run may "
            + "fail and the score may not. A command line can gate the score whatever the config says, so "
            + "read the new argument and either permit it here or move the decision.");
    }

    /// <summary>
    /// Every token the weekly workflow hands <c>dotnet stryker</c>: the words
    /// on the run line, with a matrix reference replaced by every value the
    /// matrix supplies for it.
    /// </summary>
    private static List<string> StrykerArguments()
    {
        var yaml = new YamlStream();
        using (var reader = new StreamReader(TestingDocuments.PathOf(MutationWorkflowPath)))
        {
            yaml.Load(reader);
        }

        var text = File.ReadAllText(TestingDocuments.PathOf(MutationWorkflowPath));
        var arguments = new List<string>();

        foreach (Match run in Regex.Matches(text, @"run:\s*dotnet stryker(?<rest>[^\n]*)"))
        {
            foreach (var token in Tokens(run.Groups["rest"].Value))
            {
                if (Regex.IsMatch(token, @"^\$\{\{\s*matrix\.shard\.(?<key>\w+)\s*\}\}$"))
                {
                    var key = Regex.Match(token, @"matrix\.shard\.(?<key>\w+)").Groups["key"].Value;
                    arguments.AddRange(MatrixValues(yaml, key).SelectMany(Tokens));
                }
                else
                {
                    arguments.Add(token);
                }
            }
        }

        return arguments;
    }

    private static IEnumerable<string> MatrixValues(YamlStream yaml, string key)
    {
        foreach (var node in ((YamlMappingNode)yaml.Documents[0].RootNode).AllNodes.OfType<YamlMappingNode>())
        {
            if (node.Children.TryGetValue(new YamlScalarNode(key), out var value)
                && value is YamlScalarNode { Value: not null } scalar)
            {
                yield return scalar.Value;
            }
        }
    }

    /// <summary>Shell words: quoted runs stay whole and lose their quotes.</summary>
    private static IEnumerable<string> Tokens(string line) =>
        Regex.Matches(line, @"""[^""]*""|'[^']*'|\S+")
            .Select(match => match.Value.Trim('"', '\''))
            .Where(token => token.Length > 0);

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
            rows.Count == AxisCount,
            $"Read {rows.Count} axes where {AxisCount} are stated. Either the table reader has stopped "
            + "matching, or an axis arrived and the three sentences that say \"five\" — here, and the "
            + "taxonomy's opening and closing paragraphs — are now false.");

        return rows;
    }
}
