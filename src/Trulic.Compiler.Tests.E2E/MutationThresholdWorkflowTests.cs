using System.Text.Json;
using System.Text.RegularExpressions;
using YamlDotNet.RepresentationModel;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// The holder for one decision recorded in
/// <c>docs/testing/unfalsifiable-surface-taxonomy.md</c>: the weekly mutation
/// run may fail, the published score may not, and there is no threshold.
///
/// <para><b>Why the decision is held rather than only written.</b> A policy
/// stated beside a config that contradicts it is the defect that document
/// names. A threshold can arrive from either of two surfaces — the config, and
/// the weekly run's own command line, which beats it — so both are read.</para>
///
/// <para><b>Why this class is not in the taxonomy's own gate.</b> Its name
/// carries <c>Workflow</c>, which is what <c>workflow-gates</c> selects on, and
/// that job is the only one in <c>dotnet-tests.yml</c> with no draft guard. A
/// claim about a workflow file belongs in the job that runs on every push, and
/// #873 set the precedent by naming <see cref="MutationWorkflowHonestyTests"/>
/// into the same convention. <see cref="ThisGate_IsSelectedByTheJobThatRunsOnADraft"/>
/// holds the membership against the committed filter rather than trusting the
/// name, because a rename would otherwise drop this out of the required check
/// in silence — a member leaving a population without failing, which is the
/// shape the taxonomy is about.</para>
/// </summary>
public class MutationThresholdWorkflowTests
{
    private const string MutationWorkflowPath = ".github/workflows/mutation.yml";

    private const string TestWorkflowPath = ".github/workflows/dotnet-tests.yml";

    /// <summary>
    /// The Stryker arguments the weekly run is allowed to pass. An allowlist,
    /// not a list of forbidden flags: a threshold spelled in a way nobody
    /// predicted fails the same way <c>--break-at</c> does.
    /// </summary>
    private static readonly string[] PermittedStrykerFlags = ["--mutate"];

    /// <summary>
    /// The membership pin. <c>workflow-gates</c> carries no draft guard and is
    /// the only pre-merge check that reports a real result on a draft, so this
    /// class being inside its filter is load-bearing. The filter is read out of
    /// the committed workflow rather than repeated here.
    ///
    /// <para>It is a SUBSTRING over the fully qualified name, not a class-name
    /// prefix, so a test can also be selected by its method name alone —
    /// measured, and true of three tests in this assembly today. That is
    /// membership by accident, which is exactly what this pin refuses for this
    /// class: rename the type and the assertion fails naming the job it left.</para>
    /// </summary>
    [Fact]
    public void ThisGate_IsSelectedByTheJobThatRunsOnADraft()
    {
        var workflow = File.ReadAllText(TestingDocuments.PathOf(TestWorkflowPath));
        var filter = Regex.Match(workflow, @"--filter\s+'FullyQualifiedName~(?<term>[A-Za-z0-9_]+)'");

        Assert.True(
            filter.Success,
            TestWorkflowPath + " no longer carries a FullyQualifiedName filter this gate can read. "
            + "Find the job that runs without a draft guard and pin this class against its filter.");

        Assert.True(
            typeof(MutationThresholdWorkflowTests).FullName!.Contains(
                filter.Groups["term"].Value, StringComparison.Ordinal),
            $"This class is named '{typeof(MutationThresholdWorkflowTests).Name}', which the draft-proof "
            + $"job's filter '~{filter.Groups["term"].Value}' does not select. The mutation-threshold "
            + "decision would then be held only by jobs a draft skips. Rename the class back into the "
            + "convention, or move the decision to a job that runs.");
    }

    /// <summary>
    /// The config half.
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
}
