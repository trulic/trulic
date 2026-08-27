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

    /// <summary>A <c>${{ matrix.&lt;table&gt;.&lt;key&gt; }}</c> reference.</summary>
    private static readonly Regex MatrixReference = new(
        @"^\$\{\{\s*matrix\.\w+\.(?<key>\w+)\s*\}\}$", RegexOptions.Compiled);

    /// <summary>
    /// The membership pin, and it asks BOTH halves of its own name.
    ///
    /// <para>Which jobs run on a draft pull request is derived from
    /// <c>dotnet-tests.yml</c>: a job runs unless its <c>if</c> excludes drafts
    /// or excludes pull requests altogether. A guard expression this reader does
    /// not recognise is refused by name rather than assumed harmless, so a new
    /// way of skipping a job cannot quietly empty the set
    /// (<see cref="EveryJobGuard_IsOneThisReaderUnderstands"/>).</para>
    ///
    /// <para>Then the filter is read from a step INSIDE one of those jobs, not
    /// from the first one in the file. Both halves were spelled before: the test
    /// named a draft and never asked about one, and a draft guard planted on the
    /// job it meant left it green.</para>
    /// </summary>
    [Fact]
    public void ThisGate_IsSelectedByTheJobThatRunsOnADraft()
    {
        var selecting = JobsThatRunOnADraft()
            .SelectMany(job => TestFilterTerms(job.Value))
            .Distinct(StringComparer.Ordinal)
            .ToList();

        Assert.True(
            selecting.Count > 0,
            "No job in " + TestWorkflowPath + " both runs on a draft pull request and selects tests by "
            + "name. This decision is then held only by jobs a draft skips, whatever this class is "
            + "called.");

        var fullName = typeof(MutationThresholdWorkflowTests).FullName!;

        Assert.True(
            selecting.Any(term => fullName.Contains(term, StringComparison.Ordinal)),
            $"This class is named '{typeof(MutationThresholdWorkflowTests).Name}', which no draft-proof "
            + $"job selects. Those jobs filter on: {string.Join(", ", selecting)}. The mutation-threshold "
            + "decision would then be held only by jobs a draft skips. Rename the class back into the "
            + "convention, or move the decision to a job that runs.");
    }

    /// <summary>
    /// The bound under the reader above. Recognising two guard shapes is a
    /// judgement about the workflows this repository writes today, so a third
    /// shape fails here instead of being read as "runs on a draft" — the
    /// difference between an allowlist over a scan and a list of the guards
    /// somebody happened to think of.
    /// </summary>
    [Fact]
    public void EveryJobGuard_IsOneThisReaderUnderstands()
    {
        var unreadable = Jobs()
            .Select(job => (Name: ((YamlScalarNode)job.Key).Value, Guard: Scalar(job.Value, "if")))
            .Where(job => job.Guard is not null)
            .Where(job => !SkipsDrafts(job.Guard!) && !SkipsPullRequests(job.Guard!))
            .Select(job => $"  {job.Name}: if {job.Guard}")
            .ToList();

        Assert.True(
            unreadable.Count == 0,
            "A job in " + TestWorkflowPath + " carries a condition this reader cannot classify, so it "
            + "counts as running on a draft without that having been checked:\n"
            + string.Join('\n', unreadable)
            + "\nTeach the reader the new guard, or the draft-proof set is a guess.");
    }

    /// <summary>
    /// The pin that keeps the argument reader EXECUTED rather than merely
    /// present. Every Stryker argument the weekly run passes arrives through a
    /// matrix reference, so a reader that never expands one reports on an empty
    /// command line and passes — which it did, silently, until this existed.
    /// </summary>
    [Fact]
    public void TheReader_ExpandsTheMatrixItClaimsToRead()
    {
        var arguments = StrykerArguments();

        Assert.Contains("--mutate", arguments);
        Assert.DoesNotContain(arguments, argument => MatrixReference.IsMatch(argument));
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
        var yaml = Read(MutationWorkflowPath);
        var arguments = new List<string>();
        var invocations = 0;

        // The RUN SCRIPTS, asked of YamlDotNet — not the file's text. A text
        // scan reads the tool's name out of a comment as readily as out of a
        // command: widening this from `run:` lines to any line immediately
        // picked up `dotnet stryker --since:origin/main` from a comment and
        // failed on it. A block scalar is one node here, so nothing is missed
        // by asking the parser instead.
        foreach (var script in RunScripts(yaml))
        {
            foreach (Match invocation in Regex.Matches(script, @"dotnet stryker(?<rest>[^\n]*)"))
            {
                invocations++;
                foreach (var token in Tokens(invocation.Groups["rest"].Value))
                {
                    var reference = MatrixReference.Match(token);
                    if (!reference.Success)
                    {
                        arguments.Add(token);
                        continue;
                    }

                    var expanded = MatrixValues(yaml, reference.Groups["key"].Value)
                        .SelectMany(Tokens)
                        .ToList();

                    Assert.True(
                        expanded.Count > 0,
                        $"The run line hands Stryker '{token}', and the matrix supplies no '"
                        + reference.Groups["key"].Value + "' value. Every argument of the weekly run "
                        + "lives behind that reference, so an unexpanded one leaves this gate reading "
                        + "an empty command line and passing.");

                    arguments.AddRange(expanded);
                }
            }
        }

        Assert.True(
            invocations > 0,
            MutationWorkflowPath + " runs Stryker in no step this reader can see. The decision below "
            + "would then be asserted over nothing.");

        return arguments;
    }

    /// <summary>Every <c>run:</c> script the workflow's steps carry.</summary>
    private static IEnumerable<string> RunScripts(YamlStream yaml)
    {
        foreach (var node in ((YamlMappingNode)yaml.Documents[0].RootNode).AllNodes.OfType<YamlMappingNode>())
        {
            var run = Scalar(node, "run");
            if (run is not null)
            {
                yield return run;
            }
        }
    }

    private static YamlStream Read(string path)
    {
        var yaml = new YamlStream();
        using var reader = new StreamReader(TestingDocuments.PathOf(path));
        yaml.Load(reader);
        return yaml;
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

    /// <summary>
    /// Shell words: quoted runs stay whole and lose their quotes, and a
    /// <c>${{ ... }}</c> expression is ONE word.
    ///
    /// <para>The expression alternative is first and it is load-bearing. A
    /// bare <c>\S+</c> splits <c>${{ matrix.shard.mutate }}</c> at its spaces
    /// into three fragments, none of which is an expression and none of which
    /// starts with <c>-</c> — so the matrix was never expanded, the allowlist
    /// never saw an argument, and the gate passed over a workflow it had not
    /// read. <see cref="TheReader_ExpandsTheMatrixItClaimsToRead"/> is the pin
    /// that keeps this executed rather than merely present.</para>
    /// </summary>
    private static IEnumerable<string> Tokens(string line) =>
        Regex.Matches(line, @"\$\{\{[^}]*\}\}|""[^""]*""|'[^']*'|\S+")
            .Select(match => match.Value.Trim('"', '\''))
            .Where(token => token.Length > 0);

    /// <summary>Every job the test workflow declares.</summary>
    private static IEnumerable<KeyValuePair<YamlNode, YamlNode>> Jobs()
    {
        var jobs = (YamlMappingNode)((YamlMappingNode)Read(TestWorkflowPath).Documents[0].RootNode)
            .Children[new YamlScalarNode("jobs")];

        Assert.NotEmpty(jobs.Children);
        return jobs.Children;
    }

    private static IEnumerable<KeyValuePair<YamlNode, YamlNode>> JobsThatRunOnADraft() =>
        Jobs().Where(job =>
        {
            var guard = Scalar(job.Value, "if");
            return guard is null || (!SkipsDrafts(guard) && !SkipsPullRequests(guard));
        });

    private static bool SkipsDrafts(string guard) =>
        guard.Contains("draft", StringComparison.OrdinalIgnoreCase);

    private static bool SkipsPullRequests(string guard) =>
        guard.Contains("github.event_name", StringComparison.Ordinal)
        && guard.Contains("pull_request", StringComparison.Ordinal);

    /// <summary>
    /// The <c>FullyQualifiedName~</c> terms a job's own steps filter on. Read
    /// from inside the job, because the first filter in the FILE belongs to
    /// whichever job happens to be written first.
    /// </summary>
    private static IEnumerable<string> TestFilterTerms(YamlNode job)
    {
        IEnumerable<YamlNode> steps = job is YamlMappingNode mapping
            && mapping.Children.TryGetValue(new YamlScalarNode("steps"), out var node)
            && node is YamlSequenceNode sequence
                ? sequence.Children
                : [];

        foreach (var step in steps)
        {
            var run = Scalar(step, "run");
            if (run is null)
            {
                continue;
            }

            foreach (Match filter in Regex.Matches(run, @"FullyQualifiedName~(?<term>[A-Za-z0-9_]+)"))
            {
                yield return filter.Groups["term"].Value;
            }
        }
    }

    private static string? Scalar(YamlNode node, string key) =>
        node is YamlMappingNode mapping
        && mapping.Children.TryGetValue(new YamlScalarNode(key), out var value)
        && value is YamlScalarNode scalar
            ? scalar.Value
            : null;
}
