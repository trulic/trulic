using System.Diagnostics;
using YamlDotNet.RepresentationModel;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// The weekly Stryker run is the one scheduled job that writes to <c>main</c>:
/// it rewrites the README badge and the per-shard table from whatever the
/// shards reported. An incomplete run is therefore not a smaller measurement
/// but a false one — the badge goes on asserting a number for a tree that run
/// never measured (#864).
///
/// <para><b>The run is gated, not the score.</b> Nothing here reads the
/// percentage and no threshold enters this class; <c>thresholds.break</c> stays
/// where <c>stryker-config.json</c> puts it. What is held is that a run which
/// lost a shard — to a failed job, to a cancellation, or to a missing report —
/// fails and leaves the badge at its previous value.</para>
///
/// <para><b>It runs the decision rather than reading it.</b> The aggregate's
/// pass/fail logic is a Python heredoc inside the workflow, so the grid below
/// extracts that script and executes it over synthetic shard reports. A claim
/// about what a script would do is not a claim the script has to keep, and this
/// gate exists because a workflow comment said "fails when no shard reported"
/// while the script also published a badge from three of six.</para>
///
/// <para><b>What it does not hold.</b> Three facts belong to GitHub and no
/// offline test can take them: that a job whose <c>if</c> is <c>always()</c>
/// runs after a cancellation, that <c>needs.&lt;job&gt;.result</c> is
/// <c>failure</c> when one matrix leg fails, and that a leg marked
/// <c>continue-on-error</c> reports <c>success</c> to its dependants. The
/// structural tests hold the workflow's side of each — that the aggregate
/// declares that condition, that it is handed that result, and that no job
/// hides a failure behind <c>continue-on-error</c> — and the grid holds what
/// the script does with the result once it has it.</para>
/// </summary>
public class MutationWorkflowHonestyTests
{
    private const string WorkflowPath = ".github/workflows/mutation.yml";
    private const string ShardJob = "mutation-baseline";
    private const string AggregateJob = "mutation-aggregate";

    /// <summary>The env var the aggregate reads the shard matrix's verdict from.</summary>
    private const string ResultVariable = "BASELINE_RESULT";

    private const string ShardResultExpression = "needs." + ShardJob + ".result";

    /// <summary>The heredoc the aggregate step feeds to Python.</summary>
    private const string HeredocOpen = "python3 <<'PY'";
    private const string HeredocClose = "PY";

    /// <summary>
    /// A README with both blocks the aggregate rewrites, and nothing else. The
    /// grid asserts the blocks moved or did not, so the payload around them is
    /// irrelevant — but the markers must be exactly the ones the script looks
    /// for, or every case would report "not published" for the wrong reason.
    /// </summary>
    private const string ReadmeFixture = """
        # Fixture

        <!-- mutation-score:start -->
        (no badge yet)
        <!-- mutation-score:end -->

        <!-- mutation-shards:start -->
        (no table yet)
        <!-- mutation-shards:end -->
        """;

    // ---- The workflow hands the script the truth -----------------------------

    /// <summary>
    /// A job that continues on error reports success to its dependants, so the
    /// aggregate would be told the matrix passed while a shard's mutants were
    /// never counted. That is the silent-pass this item removes.
    /// </summary>
    [Fact]
    public void NoJobInTheWeeklyRun_ContinuesOnError()
    {
        var continuing = Jobs()
            .Where(job => Child(job.Node, "continue-on-error") is not null)
            .Select(job => job.Name)
            .ToList();

        Assert.True(
            continuing.Count == 0,
            "These jobs of " + WorkflowPath + " declare continue-on-error: "
                + string.Join(", ", continuing)
                + ". A job that continues on error reports success to `needs`, so a shard that "
                + "died is indistinguishable from one that measured its subtree.");
    }

    /// <summary>
    /// The one exemption, pinned from both sides. The artifact download tolerates
    /// a run where nothing was uploaded — <c>download-artifact</c> errors on an
    /// empty match — and cannot mask a shard, because the aggregate then finds no
    /// report and fails. Any other step earning the same exemption fails here.
    /// </summary>
    [Fact]
    public void TheOnlyStepThatContinuesOnError_IsTheArtifactDownload()
    {
        var continuing = Jobs()
            .SelectMany(job => Steps(job.Node).Select(step => (job.Name, Step: step)))
            .Where(entry => Child(entry.Step, "continue-on-error") is not null)
            .ToList();

        Assert.True(
            continuing.Count == 1,
            "Exactly one step of " + WorkflowPath + " may continue on error, and "
                + continuing.Count + " do: "
                + string.Join(", ", continuing.Select(entry => entry.Name + " / " + StepLabel(entry.Step)))
                + ".");

        var uses = Scalar(continuing[0].Step, "uses") ?? "";
        Assert.True(
            uses.StartsWith("actions/download-artifact", StringComparison.Ordinal),
            "The step of " + WorkflowPath + " that continues on error is "
                + StepLabel(continuing[0].Step) + ", which runs '" + uses
                + "'. Only the artifact download may swallow its own failure: it tolerates a run "
                + "that uploaded nothing, and the aggregate still fails on the reports it does not find.");
    }

    /// <summary>
    /// A dependant job's default condition is <c>success()</c>, so the aggregate
    /// would be SKIPPED by exactly the runs it exists to report — and a skipped
    /// job writes no annotation and no summary.
    /// </summary>
    [Fact]
    public void TheAggregate_RunsWhenTheShardsDoNot()
    {
        var condition = (Scalar(Job(AggregateJob), "if") ?? "").Replace("${{", "", StringComparison.Ordinal)
            .Replace("}}", "", StringComparison.Ordinal)
            .Trim();

        Assert.True(
            condition == "always()",
            "The " + AggregateJob + " job's condition is '" + condition
                + "'. It must be always(): a failed, errored or cancelled matrix otherwise skips the one "
                + "job that reports the run, and `!cancelled()` skips it on the cancellation case #864 names.");
    }

    /// <summary>
    /// The script can only judge the matrix if it is handed the matrix's verdict.
    /// </summary>
    [Fact]
    public void TheAggregate_ReadsTheShardMatrixResult()
    {
        var step = AggregateStep();
        var value = Scalar(Child(step, "env"), ResultVariable);

        Assert.True(
            value is not null && value.Contains(ShardResultExpression, StringComparison.Ordinal),
            "The aggregate step must take " + ResultVariable + " from ${{ " + ShardResultExpression
                + " }}; it reads '" + (value ?? "<nothing>")
                + "'. Without it the script cannot tell a complete run from a run whose shards died.");
    }

    /// <summary>
    /// The partial-run check compares against a constant, and a constant that
    /// drifts below the matrix length turns the check off silently: six shards
    /// against an expectation of five passes with a fifth of the tree unmeasured.
    /// One side comes from the script, the other from the matrix.
    /// </summary>
    [Fact]
    public void TheExpectedShardCount_IsTheMatrixLength()
    {
        var expected = ExpectedShardsInScript();
        var matrix = ShardNames().Count;

        Assert.True(
            expected == matrix,
            "The aggregate script expects " + expected + " shards and the matrix declares "
                + matrix + " (" + string.Join(", ", ShardNames())
                + "). The partial-run check is only as strong as that number.");
    }

    // ---- What the script does with it ----------------------------------------

    /// <summary>
    /// The published badge is a claim about the whole mutable tree, so it is
    /// published only by a run that measured the whole mutable tree. Clean is
    /// the default and one cell carries it; every other cell lost something.
    /// </summary>
    /// <remarks>
    /// <c>missing</c> counts the shards that uploaded no loadable report.
    /// Both the failure and the badge are asserted per cell: a script that
    /// failed but rewrote the README first would still push the partial badge,
    /// because the commit step reads the working tree rather than the exit code.
    /// </remarks>
    [Theory]
    [InlineData("success", 0, true)]
    [InlineData("success", 3, false)]
    [InlineData("success", int.MaxValue, false)]
    [InlineData("failure", 0, false)]
    [InlineData("failure", 3, false)]
    [InlineData("cancelled", 0, false)]
    [InlineData("cancelled", int.MaxValue, false)]
    [InlineData("skipped", 0, false)]
    [InlineData("", 0, false)]
    public void ARun_PublishesOnlyWhenEveryShardMeasured(string matrixResult, int missing, bool publishes)
    {
        var shards = ShardNames();
        Assert.True(
            shards.Count > 3,
            "The grid's partial cell drops three shards, which is only a partial run while the "
                + "matrix has more than three.");

        var reporting = shards.Take(Math.Max(0, missing == int.MaxValue ? 0 : shards.Count - missing)).ToList();
        var run = RunAggregate(matrixResult, reporting);

        Assert.True(
            publishes == (run.ExitCode == 0),
            "The aggregate exited " + run.ExitCode + " for a '" + matrixResult + "' matrix with "
                + reporting.Count + "/" + shards.Count + " shards reporting.\n" + run.Output);

        Assert.True(
            publishes == (run.Readme != ReadmeFixture),
            "The README "
                + (run.Readme == ReadmeFixture ? "was left alone" : "was rewritten")
                + " by a '" + matrixResult + "' matrix with " + reporting.Count + "/" + shards.Count
                + " shards reporting. A rewritten README is pushed to main by the commit step, "
                + "whatever this step's exit code was.\n" + run.Output);

        if (publishes)
        {
            Assert.Contains("img.shields.io/badge/mutation-", run.Readme, StringComparison.Ordinal);
            Assert.All(shards, shard => Assert.Contains("`" + shard + "`", run.Readme, StringComparison.Ordinal));
            Assert.DoesNotContain(
                "—",
                run.Readme.Split("<!-- mutation-shards:start -->")[1],
                StringComparison.Ordinal);
        }
        else
        {
            Assert.Contains("::error::", run.Output, StringComparison.Ordinal);
        }
    }

    // ---- Running the committed script ----------------------------------------

    private sealed record AggregateRun(int ExitCode, string Output, string Readme);

    /// <summary>
    /// Runs the aggregate script the workflow commits, in a tree holding the
    /// README it rewrites and the shard reports it sums.
    /// </summary>
    private static AggregateRun RunAggregate(string matrixResult, IEnumerable<string> reporting)
    {
        var work = Directory.CreateTempSubdirectory("trulic-mutation-aggregate");
        try
        {
            var readme = Path.Combine(work.FullName, "README.md");
            File.WriteAllText(Path.Combine(work.FullName, "aggregate.py"), AggregateScript());
            File.WriteAllText(readme, ReadmeFixture);
            foreach (var shard in reporting)
            {
                WriteShardReport(work.FullName, shard);
            }

            var start = new ProcessStartInfo(PythonExecutable(), "aggregate.py")
            {
                WorkingDirectory = work.FullName,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            };
            start.Environment[ResultVariable] = matrixResult;
            start.Environment["GITHUB_REPOSITORY"] = "trulic/trulic";
            start.Environment["GITHUB_STEP_SUMMARY"] = Path.Combine(work.FullName, "summary.md");

            using var process = Process.Start(start)
                ?? throw new InvalidOperationException("could not start " + PythonExecutable());

            var output = process.StandardOutput.ReadToEndAsync();
            var errors = process.StandardError.ReadToEndAsync();
            Task.WaitAll(output, errors);
            process.WaitForExit();

            return new AggregateRun(
                process.ExitCode,
                output.Result + errors.Result,
                File.ReadAllText(readme));
        }
        finally
        {
            work.Delete(recursive: true);
        }
    }

    /// <summary>
    /// One shard's artifact, at the path <c>download-artifact</c> produces:
    /// <c>shards/&lt;artifact&gt;/StrykerOutput/&lt;run&gt;/reports/</c>. The
    /// statuses are arbitrary and the score they produce is never asserted —
    /// what matters is that the report loads and is attributed to its shard.
    /// </summary>
    private static void WriteShardReport(string root, string shard)
    {
        var reports = Path.Combine(
            root, "shards", "mutation-report-" + shard, "StrykerOutput", "20240101T000000", "reports");
        Directory.CreateDirectory(reports);
        File.WriteAllText(
            Path.Combine(reports, "mutation-report.json"),
            """
            {"files": {"Some/File.cs": {"mutants": [
              {"status": "Killed"}, {"status": "Killed"},
              {"status": "Killed"}, {"status": "Survived"}]}}}
            """);
    }

    /// <summary>
    /// The Python the aggregate step runs, taken from the step's own script.
    /// Reading a copy would let the workflow and this gate disagree, which is
    /// the failure the gate is about.
    /// </summary>
    private static string AggregateScript()
    {
        var script = Scalar(AggregateStep(), "run") ?? "";
        var lines = script.Split('\n');
        var open = Array.FindIndex(lines, line => line.Trim() == HeredocOpen);
        Assert.True(
            open >= 0,
            "The aggregate step of " + WorkflowPath + " no longer opens a `" + HeredocOpen
                + "` heredoc, so this gate cannot run the decision it is meant to hold. "
                + "Point it at wherever the script moved to.");

        var close = Array.FindIndex(lines, open + 1, line => line.Trim() == HeredocClose);
        Assert.True(close > open, "The aggregate step's heredoc is never closed.");

        return string.Join("\n", lines[(open + 1)..close]) + "\n";
    }

    private static int ExpectedShardsInScript()
    {
        var assignment = AggregateScript()
            .Split('\n')
            .Select(line => line.Trim())
            .FirstOrDefault(line => line.StartsWith("EXPECTED_SHARDS", StringComparison.Ordinal));

        Assert.True(
            assignment is not null,
            "The aggregate script declares no EXPECTED_SHARDS, so nothing in it knows how many "
                + "shards a whole run has.");

        return int.Parse(
            assignment!.Split('=')[1].Trim(),
            System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// The interpreter the workflow itself names. A machine that cannot run it
    /// cannot run the workflow either, so this fails rather than skipping.
    /// </summary>
    private static string PythonExecutable() => HeredocOpen.Split(' ')[0];

    // ---- The workflow --------------------------------------------------------

    private static YamlMappingNode AggregateStep()
    {
        var steps = Steps(Job(AggregateJob))
            .Where(step => (Scalar(step, "run") ?? "").Contains(HeredocOpen, StringComparison.Ordinal))
            .ToList();

        Assert.True(
            steps.Count == 1,
            AggregateJob + " has " + steps.Count + " steps running a `" + HeredocOpen
                + "` heredoc; this gate reads the one that decides the run.");

        return steps[0];
    }

    /// <summary>The shard names the baseline matrix declares, in order.</summary>
    private static List<string> ShardNames()
    {
        var matrix = Child(Child(Job(ShardJob), "strategy"), "matrix");
        var rows = Child(matrix, "shard") as YamlSequenceNode;
        Assert.True(rows is not null, WorkflowPath + " has no shard axis in the " + ShardJob + " matrix.");

        var names = rows!.Children.OfType<YamlMappingNode>().Select(row => Scalar(row, "name")).OfType<string>().ToList();
        Assert.NotEmpty(names);
        return names;
    }

    private static YamlMappingNode Job(string name)
    {
        var job = Jobs().FirstOrDefault(entry => entry.Name == name).Node;
        Assert.True(job is not null, WorkflowPath + " declares no '" + name + "' job.");
        return job!;
    }

    private static List<(string Name, YamlMappingNode Node)> Jobs()
    {
        var jobs = Child(WorkflowRoot(), "jobs") as YamlMappingNode;
        Assert.True(jobs is not null, WorkflowPath + " has no jobs.");

        var entries = jobs!.Children
            .Where(entry => entry.Key is YamlScalarNode && entry.Value is YamlMappingNode)
            .Select(entry => (((YamlScalarNode)entry.Key).Value!, (YamlMappingNode)entry.Value))
            .ToList();

        Assert.NotEmpty(entries);
        return entries;
    }

    private static List<YamlMappingNode> Steps(YamlNode? job) =>
        Child(job, "steps") is YamlSequenceNode steps
            ? [.. steps.Children.OfType<YamlMappingNode>()]
            : [];

    private static string StepLabel(YamlMappingNode step) =>
        Scalar(step, "name") ?? Scalar(step, "uses") ?? (Scalar(step, "run") ?? "").Split('\n')[0];

    private static YamlMappingNode WorkflowRoot()
    {
        var stream = new YamlStream();
        using var reader = new StringReader(File.ReadAllText(
            Path.Combine(GoldenFile.RepoRoot(), WorkflowPath.Replace('/', Path.DirectorySeparatorChar))));
        stream.Load(reader);

        var root = stream.Documents.Count > 0 ? stream.Documents[0].RootNode as YamlMappingNode : null;
        Assert.True(root is not null, WorkflowPath + " is not a YAML mapping.");
        return root!;
    }

    private static YamlNode? Child(YamlNode? node, string key) =>
        node is YamlMappingNode mapping && mapping.Children.TryGetValue(new YamlScalarNode(key), out var child)
            ? child
            : null;

    private static string? Scalar(YamlNode? node, string key) =>
        Child(node, key) is YamlScalarNode scalar ? scalar.Value : null;
}
