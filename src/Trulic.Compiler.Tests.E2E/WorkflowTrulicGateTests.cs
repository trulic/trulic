using System.Text.RegularExpressions;
using YamlDotNet.RepresentationModel;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// The <c>trulic</c> job of each workflow that runs it: the cold build passes
/// <c>--update-baseline</c>, and a later step diffs both <c>docs/generated</c>
/// and <c>mutation-baseline.json</c> against what that build wrote.
/// </summary>
/// <remarks>
/// <b>The defect.</b> The job ran a plain <c>trulic compile</c> and diffed only
/// the docs, so a pull request that changed a declaration's logic or rows and
/// committed no new baseline passed: every later build mutated that declaration
/// again, and a stale acceptance stayed in the file. A build with the flag
/// rewrites the baseline, and the diff fails on it. Either half alone leaves
/// the gap open, so each is read here.
/// </remarks>
public class WorkflowTrulicGateTests
{
    /// <summary>The paths the drift step compares, in its own order.</summary>
    private const string DriftPaths = "-- docs/generated mutation-baseline.json";

    /// <summary>A <c>trulic compile</c> invocation that is not <c>compile fix</c>.</summary>
    private static readonly Regex Build = new(@"-- compile(?! fix)\b(?<args>[^\n]*)", RegexOptions.Compiled);

    [Fact]
    public void ThisGate_IsSelectedByTheJobThatRunsOnADraft() =>
        DraftProofJob.AssertSelects(typeof(WorkflowTrulicGateTests));

    [Theory]
    [InlineData(".github/workflows/dotnet-tests.yml")]
    [InlineData(".github/workflows/release.yml")]
    public void TheTrulicJob_RewritesTheBaseline_ThenDiffsItWithTheDocs(string workflowPath)
    {
        var scripts = TrulicJobScripts(workflowPath);

        var builds = scripts
            .Select((script, index) => (Match: Build.Match(script), Index: index))
            .Where(build => build.Match.Success)
            .ToList();
        var build = Assert.Single(builds);
        Assert.StartsWith(" --update-baseline", build.Match.Groups["args"].Value, StringComparison.Ordinal);

        var drift = scripts.Skip(build.Index + 1).Single(script => script.Contains("git diff", StringComparison.Ordinal));
        Assert.Equal(
            [
                "git add --intent-to-add " + DriftPaths,
                "if ! git diff --exit-code " + DriftPaths + "; then",
            ],
            drift.Split('\n').Where(line => line.StartsWith("git ", StringComparison.Ordinal)
                || line.StartsWith("if ", StringComparison.Ordinal)).ToList());
    }

    /// <summary>Every <c>run:</c> script of the workflow's <c>trulic</c> job, in step order.</summary>
    private static List<string> TrulicJobScripts(string workflowPath)
    {
        var job = WorkflowYaml.Child(WorkflowYaml.Child(WorkflowYaml.Root(workflowPath), "jobs"), "trulic");
        Assert.True(job is not null, workflowPath + " has no trulic job to read.");

        var scripts = (WorkflowYaml.Child(job, "steps") as YamlSequenceNode)?.Children
            .OfType<YamlMappingNode>()
            .Select(step => WorkflowYaml.Scalar(step, "run"))
            .OfType<string>()
            .Select(script => script.ReplaceLineEndings("\n"))
            .ToList() ?? [];

        Assert.NotEmpty(scripts);
        return scripts;
    }
}
