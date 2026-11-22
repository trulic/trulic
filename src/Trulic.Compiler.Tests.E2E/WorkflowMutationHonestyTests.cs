using System.Diagnostics;
using System.Text;
using System.Text.Json;
using YamlDotNet.RepresentationModel;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// The manually dispatched Stryker run is the one job that writes to <c>main</c>:
/// it rewrites the README badge and the per-shard table from whatever the
/// shards reported. An incomplete run is therefore not a smaller measurement
/// but a false one — the badge goes on asserting a number for a tree that run
/// never measured (#864).
///
/// <para><b>The whole run owns the score.</b> Hosted shards disable Stryker's
/// per-process break threshold; the aggregate applies the compiler config's
/// floor only after every shard measured its subtree. A run which
/// lost something the badge's claim rests on — a shard, to a failed job or a
/// cancellation; a subtree, to a report that scored nothing; or the surface it
/// writes to — fails and leaves the badge at its previous value. The grid's
/// axes are what "something" ranges over.</para>
///
/// <para><b>It runs the decision rather than reading it.</b> The aggregate's
/// pass/fail logic uses the same adapter as the workflow command. The grid
/// executes it over synthetic shard reports. A claim
/// about what a script would do is not a claim the script has to keep.</para>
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
public class WorkflowMutationHonestyTests : IClassFixture<WorkflowMutationHonestyTests.ShardLayoutFixture>
{
    private readonly ShardLayoutFixture _layouts;

    public WorkflowMutationHonestyTests(ShardLayoutFixture layouts) => _layouts = layouts;

    public sealed class ShardLayoutFixture : IDisposable
    {
        private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("trulic-mutation-aggregate-layouts");
        private readonly Dictionary<(ShardReports Reports, MutationScore Score), string> _dirs = new();
        private readonly object _gate = new();

        internal string GetDirectory(ShardReports reports, MutationScore score, List<string> shards)
        {
            lock (_gate)
            {
                if (_dirs.TryGetValue((reports, score), out var existing)) return existing;
                var dir = Path.Combine(_root.FullName, $"{reports}_{score}");
                Directory.CreateDirectory(dir);
                PopulateShardLayout(dir, reports, shards, score);
                _dirs[(reports, score)] = dir;
                return dir;
            }
        }

        public void Dispose()
        {
            try { _root.Delete(recursive: true); }
            catch (IOException) { /* best-effort */ }
            catch (UnauthorizedAccessException) { /* best-effort */ }
        }
    }
    private const string WorkflowPath = ".github/workflows/mutation.yml";
    private const string ShardJob = "mutation-baseline";
    private const string AggregateJob = "mutation-aggregate";
    private const string RuntimeJob = "runtime-mutation-baseline";
    private const string RuntimeConfig = "stryker-runtime-config.json";
    private const string SelectedCommit = "${{ github.sha }}";
    private const string MainPublicationGuard = "${{ github.ref == 'refs/heads/main' }}";

    /// <summary>The env var the aggregate reads the shard matrix's verdict from.</summary>
    private const string ResultVariable = "BASELINE_RESULT";

    private const string ShardResultExpression = "needs." + ShardJob + ".result";

    private const string RuntimeCommand = "dotnet src/Trulic.BuildTools/bin/Release/net10.0/Trulic.BuildTools.dll mutation-runtime";
    private const string AggregateCommand = "dotnet src/Trulic.BuildTools/bin/Release/net10.0/Trulic.BuildTools.dll mutation-aggregate";

    /// <summary>
    /// A script that hangs would wedge the one job that runs with no draft
    /// guard, rather than failing it. Generous, because the bound exists to turn
    /// a hang into a failure and not to measure anything.
    /// </summary>
    private static readonly TimeSpan ScriptTimeout = TimeSpan.FromMinutes(2);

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

    /// <summary>
    /// The same two pairs, threaded through one another. Every marker is present
    /// and every pair is well ordered; only their spans overlap.
    /// </summary>
    private const string InterleavedFixture = """
        # Fixture

        <!-- mutation-score:start -->
        (no badge yet)
        <!-- mutation-shards:start -->
        (no table yet)
        <!-- mutation-score:end -->
        <!-- mutation-shards:end -->
        """;

    /// <summary>
    /// One pair copied whole, so the file carries two blocks of one marker. Both
    /// are well ordered and neither runs through the other, so every question the
    /// cases above ask is answered yes.
    /// </summary>
    private const string DuplicatedFixture = """
        # Fixture

        <!-- mutation-score:start -->
        (no badge yet)
        <!-- mutation-score:end -->

        <!-- mutation-score:start -->
        (no badge yet)
        <!-- mutation-score:end -->

        <!-- mutation-shards:start -->
        (no table yet)
        <!-- mutation-shards:end -->
        """;

    /// <summary>
    /// Both pairs untouched, with a third pair added that the aggregate does not
    /// write. Its name extends one the aggregate does write, which is the closest
    /// a bystander gets to a marker of its own without being one.
    /// </summary>
    private const string AppendedFixture = """
        # Fixture

        <!-- mutation-score:start -->
        (no badge yet)
        <!-- mutation-score:end -->

        <!-- mutation-shards:start -->
        (no table yet)
        <!-- mutation-shards:end -->

        <!-- mutation-score-history:start -->
        (no history yet)
        <!-- mutation-score-history:end -->
        """;

    /// <summary>
    /// The same four delimiters as the copy above, arranged one inside the
    /// other. The rewrite's pattern is non-greedy, so it spans the outer start to
    /// the INNER end and leaves the payload before the outer end behind — which
    /// is why a question about how many times the pattern MATCHES cannot see this
    /// and a question about how many delimiters there are can.
    /// </summary>
    private const string NestedFixture = """
        # Fixture

        <!-- mutation-score:start -->
        <!-- mutation-score:start -->
        (no badge yet)
        <!-- mutation-score:end -->
        (a badge from some earlier run)
        <!-- mutation-score:end -->

        <!-- mutation-shards:start -->
        (no table yet)
        <!-- mutation-shards:end -->
        """;

    /// <summary>
    /// A pair the aggregate does not write, nested inside one it does. The
    /// enclosing block is the aggregate's to overwrite, so this costs the run
    /// nothing — it is the silence case for the delimiter count, and the shape
    /// the count must not mistake for a marker's own halves twice over.
    /// </summary>
    private const string NestedForeignFixture = """
        # Fixture

        <!-- mutation-score:start -->
        <!-- mutation-score-history:start -->
        (no history yet)
        <!-- mutation-score-history:end -->
        <!-- mutation-score:end -->

        <!-- mutation-shards:start -->
        (no table yet)
        <!-- mutation-shards:end -->
        """;

    [Fact]
    public void AggregateOutput_EntireContractTuples()
    {
        using var data = JsonDocument.Parse(File.ReadAllText(TestingDocuments.PathOf("src/Trulic.Compiler.Tests.E2E/MutationReportGoldens/aggregate.json")));
        Assert.Equal(3, data.RootElement.GetArrayLength());
        foreach (var row in data.RootElement.EnumerateArray()) AssertTuple(row);
    }

    private void AssertTuple(JsonElement row)
    {
        static string Platform(string text) => text.Replace("\r\n", Environment.NewLine, StringComparison.Ordinal);
        var expected = row.GetProperty("oracle");
        var actual = RunAggregate(row.GetProperty("matrixResult").GetString()!, (ShardReports)row.GetProperty("reports").GetInt32(), ShardNames(), Platform(row.GetProperty("fixture").GetString()!), (MutationScore)row.GetProperty("score").GetInt32());
        Assert.Equal(new AggregateRun(expected.GetProperty("ExitCode").GetInt32(), Platform(expected.GetProperty("Output").GetString()!), Platform(expected.GetProperty("Readme").GetString()!), Platform(expected.GetProperty("Summary").GetString()!)), actual);
    }

    [Theory]
    [InlineData(ShardReports.ExtraMalformedReport, 20, 20, 280, 400, "70.00", "| Killed | 280 |\n| Survived | 120 |")]
    [InlineData(ShardReports.ExtraMalformedJson, 20, 20, 280, 400, "70.00", "| Killed | 280 |\n| Survived | 120 |")]
    [InlineData(ShardReports.ExtraPendingReport, 20, 21, 281, 401, "70.07", "| Killed | 281 |\n| Pending | 1 |\n| Survived | 120 |")]
    [InlineData(ShardReports.ExtraUnfamiliarReport, 20, 21, 281, 401, "70.07", "| Future | 1 |\n| Killed | 281 |\n| Survived | 120 |")]
    [InlineData(ShardReports.ExtraUnscoredReport, 20, 21, 280, 400, "70.00", "| CompileError | 1 |\n| Killed | 280 |\n| Survived | 120 |")]
    [InlineData(ShardReports.ExtraCompleteReport, 21, 21, 281, 401, "70.07", "| Killed | 281 |\n| Survived | 120 |")]
    [InlineData(ShardReports.DuplicateCompleteReport, 20, 21, 281, 401, "70.07", "| Killed | 281 |\n| Survived | 120 |")]
    [InlineData(ShardReports.DuplicateMalformedReport, 19, 20, 280, 400, "70.00", "| Killed | 280 |\n| Survived | 120 |")]
    public void ExtraReports_RefuseWithTheEntireOutputContract(ShardReports reports, int complete, int files, int detected, int scored, string score, string statuses)
    {
        var detail = complete < 20 ? "only 19/20 shards produced a scored report" : "21 reports were found for 20 expected shards";
        var summary = string.Join(Environment.NewLine, new[]
        {
            "# Mutation baseline (aggregated, unit suite)", "",
            $"**Score: {score}%**  ({detected} detected / {scored} scored mutants, {files} files, {complete}/20 shards)", "",
            "**Incomplete run — not published:** " + detail + ".", "", "| Status | Count |", "|---|---|",
            statuses.Replace("\n", Environment.NewLine, StringComparison.Ordinal), "",
        });
        var annotation = "::error::The mutation baseline is incomplete [shard-reports]: " + detail + ". The README badge still shows the last accepted score. Check runner/billing status and the shard logs.";
        var expected = new AggregateRun(1, summary + Environment.NewLine + annotation + Environment.NewLine, ReadmeFixture, summary);
        Assert.Equal(expected, RunAggregate("success", reports, ShardNames(), ReadmeFixture, MutationScore.Above));
    }

    [Theory]
    [InlineData(ShardReports.ReplacedByUnexpected)]
    [InlineData(ShardReports.ReplacedByWrongCase)]
    [InlineData(ShardReports.ReplacedByMissingPrefix)]
    public void ReplacementReports_RefuseWithTheEntireOutputContract(ShardReports reports)
    {
        const string detail = "artifact names do not match the expected shard population";
        var summary = string.Join(Environment.NewLine, new[]
        {
            "# Mutation baseline (aggregated, unit suite)", "",
            "**Score: 70.00%**  (280 detected / 400 scored mutants, 20 files, 20/20 shards)", "",
            "**Incomplete run — not published:** " + detail + ".", "", "| Status | Count |", "|---|---|",
            "| Killed | 280 |", "| Survived | 120 |", "",
        });
        var annotation = "::error::The mutation baseline is incomplete [shard-reports]: " + detail + ". The README badge still shows the last accepted score. Check runner/billing status and the shard logs.";
        Assert.Equal(new AggregateRun(1, summary + Environment.NewLine + annotation + Environment.NewLine, ReadmeFixture, summary),
            RunAggregate("success", reports, ShardNames(), ReadmeFixture, MutationScore.Above));
    }

    [Fact]
    public void ReportStatusVocabulary_MapsEveryStateAndExactCounts()
    {
        var rows = new[] { ("Killed", true, true, true), ("Timeout", true, true, true), ("Survived", true, false, true), ("NoCoverage", true, false, true), ("CompileError", true, false, false), ("Ignored", true, false, false), ("Pending", false, false, false), ("Future", false, false, false), ("", false, false, false) };
        var complete = 0; var detected = 0; var scored = 0;
        foreach (var (status, expectedComplete, expectedDetected, expectedScored) in rows)
        {
            var actualComplete = Trulic.BuildTools.MutationReportPolicy.MutationReportPolicyFunctions.Complete(status);
            var actualDetected = Trulic.BuildTools.MutationReportPolicy.MutationReportPolicyFunctions.Detected(status);
            var actualScored = Trulic.BuildTools.MutationReportPolicy.MutationReportPolicyFunctions.Scored(status);
            Assert.Equal((expectedComplete, expectedDetected, expectedScored), (actualComplete, actualDetected, actualScored));
            if (actualComplete) complete++;
            if (actualDetected) detected++;
            if (actualScored) scored++;
        }
        Assert.Equal((9, 6, 2, 4), (rows.Length, complete, detected, scored));
    }

    [Theory]
    [InlineData("66.6666666666667", 1)]
    [InlineData("66.6666666666666", 0)]
    [InlineData("66.66666666666665", 0)]
    public void AggregateFloor_UsesExactCountRatio(string floor, int expectedExit)
    {
        var work = Directory.CreateTempSubdirectory("exact-mutation-score");
        try
        {
            var config = new Dictionary<string, object>
            {
                ["stryker-config"] = new { thresholds = new { @break = decimal.Parse(floor, System.Globalization.CultureInfo.InvariantCulture) } },
            };
            File.WriteAllText(Path.Combine(work.FullName, "stryker-config.json"), JsonSerializer.Serialize(config));
            File.WriteAllText(Path.Combine(work.FullName, "README.md"), ReadmeFixture);
            foreach (var shard in ShardNames())
            {
                WriteShardReport(work.FullName, shard, true, MutationScore.At);
                var path = Directory.GetFiles(Path.Combine(work.FullName, "shards", "mutation-report-" + shard), "mutation-report.json", SearchOption.AllDirectories).Single();
                File.WriteAllText(path, "{\"files\":{\"rule.cs\":{\"mutants\":[{\"status\":\"Killed\"},{\"status\":\"Killed\"},{\"status\":\"Survived\"}]}}}");
            }
            using var output = new StringWriter();
            Assert.Equal(expectedExit, Trulic.BuildTools.MutationReportAdapter.Run(work.FullName, "success", "trulic/trulic", null, output));
            var faults = output.ToString().Split(Environment.NewLine).Where(line => line.StartsWith("::error::", StringComparison.Ordinal)).ToArray();
            Assert.Equal(expectedExit, faults.Length);
            if (expectedExit == 1) Assert.Equal(ReadmeFixture, File.ReadAllText(Path.Combine(work.FullName, "README.md")));
        }
        finally { work.Delete(recursive: true); }
    }

    [Theory]
    [InlineData("65.45", "65.4")]
    [InlineData("65.55", "65.6")]
    [InlineData("66.45", "66.4")]
    [InlineData("66.95", "67")]
    [InlineData("100.0", "100")]
    public void BadgePercentage_RoundsTheExactValue(string score, string expected) =>
        Assert.Equal(expected, Trulic.BuildTools.MutationReportAdapter.BadgePercentage(Trulic.Runtime.Rational.ParseExact(score)));

    private static async Task<(int Exit, string Output, string Error)> RunCommand(string root, params string[] args)
    {
        var configuration = new DirectoryInfo(AppContext.BaseDirectory).Parent!.Name;
        var dll = TestingDocuments.PathOf("src/Trulic.BuildTools/bin/" + configuration + "/net10.0/Trulic.BuildTools.dll");
        var start = new ProcessStartInfo("dotnet")
        {
            WorkingDirectory = root,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            UseShellExecute = false,
        };
        start.ArgumentList.Add(dll);
        foreach (var arg in args) start.ArgumentList.Add(arg);
        start.Environment["BASELINE_RESULT"] = "success";
        start.Environment["GITHUB_REPOSITORY"] = "trulic/trulic";
        start.Environment["GITHUB_STEP_SUMMARY"] = Path.Combine(root, "summary.md");
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync().WaitAsync(ScriptTimeout);
        return (process.ExitCode, await output, await error);
    }

    [Fact]
    public async Task ReportCommand_RejectsMissingOrUnknownCommand()
    {
        Assert.Equal((2, "", ""), await RunCommand(Path.GetTempPath()));
        Assert.Equal((2, "", ""), await RunCommand(Path.GetTempPath(), "unknown"));
    }

    [Theory]
    [InlineData("mutation-aggregate")]
    [InlineData("mutation-runtime")]
    [InlineData("unknown")]
    public async Task ReportCommand_RejectsExtraArguments(string command)
    {
        Assert.Equal((2, "", ""), await RunCommand(Path.GetTempPath(), command, "unexpected"));
    }

    [Theory]
    [InlineData(true, "\n", false)]
    [InlineData(false, "\n", false)]
    [InlineData(true, "\r\n", false)]
    [InlineData(false, "\r\n", false)]
    [InlineData(true, "\r", false)]
    [InlineData(false, "\r", false)]
    [InlineData(true, "\r\n", true)]
    public async Task AggregateCommand_MatchesAdapterWithSummaryAppendAndRefusal(bool complete, string newline, bool bom)
    {
        Assert.Equal(AggregateCommand, Scalar(AggregateStep(), "run")!.Trim());
        var work = Directory.CreateTempSubdirectory("mutation-command");
        try
        {
            var root = work.FullName;
            var fixture = (bom ? "\uFEFF" : "") + ReadmeFixture.Replace("\r\n", "\n", StringComparison.Ordinal).Replace("\n", newline, StringComparison.Ordinal);
            File.Copy(TestingDocuments.PathOf("stryker-config.json"), Path.Combine(root, "stryker-config.json"));
            File.WriteAllText(Path.Combine(root, "README.md"), fixture);
            File.WriteAllText(Path.Combine(root, "summary.md"), "prior" + Environment.NewLine);
            if (complete)
                foreach (var shard in ShardNames()) WriteShardReport(root, shard, true, MutationScore.Above);
            using var output = new StringWriter();
            var code = Trulic.BuildTools.MutationReportAdapter.Run(root, "success", "trulic/trulic", Path.Combine(root, "summary.md"), output);
            var readme = File.ReadAllBytes(Path.Combine(root, "README.md"));
            var summary = File.ReadAllBytes(Path.Combine(root, "summary.md"));
            File.WriteAllText(Path.Combine(root, "README.md"), fixture);
            File.WriteAllText(Path.Combine(root, "summary.md"), "prior" + Environment.NewLine);
            var actual = await RunCommand(root, "mutation-aggregate");
            Assert.Equal(complete ? 0 : 1, actual.Exit);
            Assert.Equal(output.ToString(), actual.Output);
            Assert.Equal("", actual.Error);
            Assert.Equal(code, actual.Exit);
            Assert.Equal(readme, File.ReadAllBytes(Path.Combine(root, "README.md")));
            Assert.Equal(summary, File.ReadAllBytes(Path.Combine(root, "summary.md")));
            if (!complete) Assert.Equal(System.Text.Encoding.UTF8.GetBytes(fixture), File.ReadAllBytes(Path.Combine(root, "README.md")));
        }
        finally { work.Delete(true); }
    }

    // ---- The workflow hands the script the truth -----------------------------

    /// <summary>
    /// The membership pin. This class holds a claim about a workflow file, so
    /// it belongs in the one job a draft pull request runs — and it says so
    /// against the committed filter rather than trusting its own name, because
    /// a rename would otherwise drop it out of that job in silence.
    /// </summary>
    [Fact]
    public void ThisGate_IsSelectedByTheJobThatRunsOnADraft() =>
        DraftProofJob.AssertSelects(typeof(WorkflowMutationHonestyTests));

    [Fact]
    public void RuntimeMutationJob_UsesItsOwnHonestReportPath()
    {
        var jobs = Child(WorkflowRoot(), "jobs");
        var runtime = Child(jobs, RuntimeJob);
        Assert.NotNull(runtime);
        AssertRuntimePublicationContract(Assert.IsType<YamlMappingNode>(runtime));

        var aggregate = Child(jobs, AggregateJob);
        Assert.Equal(ShardJob, Scalar(aggregate, "needs"));
    }

    [Fact]
    public void EveryMutationJob_ChecksOutTheSelectedCommit()
    {
        foreach (var jobName in new[] { RuntimeJob, ShardJob, AggregateJob })
        {
            var checkout = Assert.Single(
                Steps(Job(jobName)),
                step => Scalar(step, "uses")?.StartsWith("actions/checkout@", StringComparison.Ordinal) == true);
            Assert.Equal(SelectedCommit, Scalar(Child(checkout, "with"), "ref"));
        }
    }

    [Theory]
    [InlineData("refs/heads/main", true)]
    [InlineData("refs/heads/feature/mutation-work", false)]
    [InlineData("refs/tags/v1.2.3", false)]
    [InlineData("", false)]
    public void ReadmePublication_IsRestrictedToMain(string githubRef, bool publishes)
    {
        var step = ReadmePublicationStep();
        var guard = Scalar(step, "if");

        Assert.Equal(MainPublicationGuard, guard);
        Assert.Equal(publishes, githubRef == "refs/heads/main");
    }

    [Fact]
    public void ReadmePublication_PushesTheSelectedCommitWithoutForce()
    {
        var script = Scalar(ReadmePublicationStep(), "run") ?? "";
        var pushes = script.Split('\n')
            .Select(line => line.Trim())
            .Where(line => line.StartsWith("git push ", StringComparison.Ordinal))
            .ToList();

        Assert.Equal(["git push origin HEAD:main"], pushes);
    }

    [Theory]
    [InlineData(null, null, "", null)]
    [InlineData("false", null, "", "always()")]
    [InlineData(null, "mutation-baseline", "", "always()")]
    [InlineData(null, null, "    if: false\n", "always()")]
    [InlineData(null, null, "", "success()")]
    [InlineData(null, null, "", "always()")]
    public void RuntimePublicationContract_RejectsGuardsThatCanHideTheReport(
        string? jobGuard,
        string? jobNeeds,
        string validatorGuard,
        string? uploadGuard)
    {
        var lines = new List<string>
        {
            "steps:",
            "  - name: Run the Runtime mutation baseline",
            "    run: dotnet stryker --config-file stryker-runtime-config.json",
            "  - name: Validate the Runtime mutation report",
        };
        if (jobGuard is not null) lines.Insert(0, "if: " + jobGuard);
        if (jobNeeds is not null) lines.Insert(0, "needs: " + jobNeeds);
        if (validatorGuard.Length > 0) lines.Add(validatorGuard.TrimEnd());
        lines.AddRange([
            "    run: " + RuntimeCommand,
            "  - name: Upload the Runtime mutation report",
        ]);
        if (uploadGuard is not null) lines.Add("    if: " + uploadGuard);
        lines.AddRange([
            "    uses: actions/upload-artifact@v4",
            "    with:",
            "      name: runtime-stryker-report",
            "      path: StrykerOutput/**/reports/",
            "      if-no-files-found: error",
        ]);
        var stream = new YamlStream();
        stream.Load(new StringReader(string.Join("\n", lines)));
        var runtime = (YamlMappingNode)stream.Documents[0].RootNode;

        if (jobGuard is null && jobNeeds is null && validatorGuard.Length == 0 && uploadGuard == "always()")
            AssertRuntimePublicationContract(runtime);
        else
            Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => AssertRuntimePublicationContract(runtime));
    }

    private static void AssertRuntimePublicationContract(YamlMappingNode runtime)
    {
        Assert.Null(Child(runtime, "if"));
        Assert.Null(Child(runtime, "needs"));
        Assert.Null(Child(runtime, "continue-on-error"));

        var steps = (Child(runtime, "steps") as YamlSequenceNode)!.Children
            .OfType<YamlMappingNode>()
            .ToList();
        var run = Assert.Single(
            steps,
            step => Scalar(step, "run")?.Contains("dotnet stryker", StringComparison.Ordinal) == true);
        Assert.Equal("dotnet stryker --config-file " + RuntimeConfig, Scalar(run, "run"));
        Assert.Null(Child(run, "if"));
        Assert.Null(Child(run, "continue-on-error"));

        var validator = Assert.Single(
            steps,
            step => Scalar(step, "name") == "Validate the Runtime mutation report");
        Assert.Null(Child(validator, "if"));
        Assert.Equal(RuntimeCommand, Scalar(validator, "run")!.Trim());

        var upload = Assert.Single(
            steps,
            step => Scalar(step, "uses")?.StartsWith("actions/upload-artifact@", StringComparison.Ordinal) == true);
        var artifact = Scalar(Child(upload, "with"), "name");
        Assert.Equal("runtime-stryker-report", artifact);
        Assert.False(
            artifact!.StartsWith("mutation-report-", StringComparison.Ordinal),
            "The Runtime report must stay outside the compiler aggregate artifact namespace.");
        Assert.Equal("error", Scalar(Child(upload, "with"), "if-no-files-found"));
        Assert.Equal("StrykerOutput/**/reports/", Scalar(Child(upload, "with"), "path"));
        Assert.Equal("always()", Scalar(upload, "if"));
        Assert.True(steps.IndexOf(run) < steps.IndexOf(validator));
        Assert.True(steps.IndexOf(validator) < steps.IndexOf(upload));
    }

    [Fact]
    public void RuntimeMutationConfig_MutatesTheWholeRuntimeWithoutGatingTheScore()
    {
        using var document = JsonDocument.Parse(
            File.ReadAllText(TestingDocuments.PathOf(RuntimeConfig)));
        var config = document.RootElement.GetProperty("stryker-config");

        Assert.Equal("Trulic.Runtime.csproj", config.GetProperty("project").GetString());
        Assert.Equal(
            ["src/Trulic.Compiler.Tests/Trulic.Compiler.Tests.csproj"],
            config.GetProperty("test-projects").EnumerateArray().Select(value => value.GetString()));
        Assert.Equal(0, config.GetProperty("thresholds").GetProperty("break").GetInt32());

        var exclusions = config.GetProperty("mutate").EnumerateArray()
            .Select(value => value.GetString()!)
            .ToList();
        Assert.Equal(
            ["!**/obj/**/*.cs", "!**/bin/**/*.cs", "!**/*.g.cs", "!**/*.Generated.cs"],
            exclusions);

        var runtimeRoot = TestingDocuments.PathOf("src/Trulic.Runtime");
        var sourceFiles = Directory.GetFiles(runtimeRoot, "*.cs", SearchOption.AllDirectories)
            .Where(path => !path.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            .Where(path => !path.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            .Where(path => !path.EndsWith(".g.cs", StringComparison.Ordinal))
            .Where(path => !path.EndsWith(".Generated.cs", StringComparison.Ordinal))
            .ToList();
        Assert.Contains(sourceFiles, path => path.EndsWith("TrulicOrdering.cs", StringComparison.Ordinal));
        Assert.All(sourceFiles, path => Assert.DoesNotContain(exclusions, pattern => ExcludesSource(pattern, path)));
    }

    [Theory]
    [InlineData("valid-low", true)]
    [InlineData("missing", false)]
    [InlineData("malformed", false)]
    [InlineData("malformed-shape", false)]
    [InlineData("report-array", false)]
    [InlineData("files-array", false)]
    [InlineData("file-array", false)]
    [InlineData("mutants-object-plus-valid", false)]
    [InlineData("mutants-string-plus-valid", false)]
    [InlineData("status-list", false)]
    [InlineData("status-object", false)]
    [InlineData("status-null", false)]
    [InlineData("status-number", false)]
    [InlineData("status-boolean", false)]
    [InlineData("empty", false)]
    [InlineData("unscored", false)]
    [InlineData("incomplete", false)]
    [InlineData("unfamiliar", false)]
    [InlineData("mixed-pending", false)]
    [InlineData("mixed-unfamiliar", false)]
    [InlineData("valid-completed", true)]
    public async Task RuntimeReportValidator_RejectsEveryUnmeasuredRun(string reportKind, bool succeeds)
    {
        var work = Directory.CreateTempSubdirectory("trulic-runtime-mutation");
        try
        {
            WriteRuntimeReport(work.FullName, reportKind);
            using var errors = new StringWriter();
            var code = Trulic.BuildTools.MutationReportAdapter.Runtime(work.FullName, errors);
            await Task.CompletedTask;
            var errorText = errors.ToString();
            Assert.Equal(succeeds ? 0 : 1, code);
            var processRun = await RunCommand(work.FullName, "mutation-runtime");
            Assert.Equal((code, "", errorText), processRun);
            if (!succeeds)
            {
                Assert.DoesNotContain("Traceback", errorText, StringComparison.Ordinal);
                Assert.Equal(ExpectedRuntimeError(reportKind) + Environment.NewLine, errorText);
            }
        }
        finally
        {
            work.Delete(recursive: true);
        }
    }

    /// <summary>
    /// A job that continues on error reports success to its dependants, so the
    /// aggregate would be told the matrix passed while a shard's mutants were
    /// never counted.
    /// </summary>
    [Fact]
    public void NoJobInTheHostedRun_ContinuesOnError()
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
    /// A shard may now fail the run, which makes <c>fail-fast: false</c>
    /// load-bearing for the first time: under the default, one dead shard cancels
    /// five sibling jobs of up to four hours each. The gate does not fail open
    /// either way — a cancelled sibling still leaves the matrix result
    /// <c>failure</c> — so this is cost, and nothing else records it.
    /// </summary>
    [Fact]
    public void TheShardMatrix_DoesNotFailFast()
    {
        var failFast = Scalar(Child(Job(ShardJob), "strategy"), "fail-fast");

        Assert.True(
            failFast == "false",
            "The " + ShardJob + " matrix declares fail-fast '" + (failFast ?? "<nothing>")
                + "', so a shard that dies at minute three cancels every sibling still running "
                + "and the run reports one cause for six.");
    }

    [Fact]
    public void TheExpectedShardCount_IsTheMatrixLength()
    {
        var names = ShardNames();
        var targets = Trulic.BuildTools.MutationReportAdapter.Targets.Select(t => t.Shard).ToArray();
        Assert.Equal(20, names.Count);
        Assert.Equal(names.Count, names.Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(names.Count, targets.Length);
        Assert.Equal(names.Order(StringComparer.Ordinal), targets.Order(StringComparer.Ordinal));
        Assert.Equal(names.Count, ExpectedShardsInScript());
    }

    // ---- What the script does with it ----------------------------------------

    /// <summary>
    /// What the shards' uploaded artifacts carry. These are the states the
    /// aggregate can distinguish downstream, which is not what the shard JOBS
    /// did: a shard that dies after uploading looks like one that finished, and
    /// only the matrix verdict separates those.
    /// </summary>
    [AxisWithNoOwner(
        "a fault mode is something somebody thought of, and no owner enumerates the ways a shard's "
        + "artifact can arrive wrong. This is the taxonomy's `cannot generate the input` axis where "
        + "the catalog belongs to this repository, and docs/testing/mutation-blind-spot-map.md is "
        + "where that half is recorded")]
    public enum ShardReports
    {
        /// <summary>Every shard uploaded a report with scored mutants in it.</summary>
        EveryShardScored,

        /// <summary>
        /// One shard's report loads and scores nothing — every mutant came back
        /// <c>CompileError</c>, or Stryker wrote an empty <c>files</c> map. A
        /// report that loads is not a measured subtree, so an artifact alone must
        /// not fill a slot in the expected count.
        /// </summary>
        OneShardScoredNothing,

        /// <summary>Three shards uploaded nothing at all.</summary>
        ThreeShardsMissing,

        /// <summary>No shard uploaded anything — a total outage.</summary>
        NoShardReported,
        OneShardPending,
        OneShardUnfamiliar,
        OneShardMalformed,
        ExtraMalformedReport,
        ExtraMalformedJson,
        ExtraPendingReport,
        ExtraUnfamiliarReport,
        ExtraUnscoredReport,
        ExtraCompleteReport,
        DuplicateCompleteReport,
        DuplicateMalformedReport,
        ReplacedByUnexpected,
        ReplacedByWrongCase,
        ReplacedByMissingPrefix,
    }

    [AxisWithNoOwner(
        "below, at and above are the complete relation states for one numeric floor; the config "
        + "owns the value, while this closed comparison owns its boundary cases")]
    public enum MutationScore
    {
        Below,
        At,
        Above,
    }

    /// <summary>
    /// The values <c>needs.&lt;job&gt;.result</c> takes, plus the empty string
    /// for an expression that resolves to nothing. GitHub owns this domain and
    /// the repo cannot derive it, so it is named here and nowhere else.
    /// </summary>
    private static readonly string[] MatrixVerdicts = ["success", "failure", "cancelled", "skipped", ""];

    /// <summary>
    /// What became of the README's marker pairs. The surface is an axis of its
    /// own — a run can measure the whole tree perfectly and have nowhere to
    /// write the result — and its values are the ways a pair stops being ONE
    /// place to write: a rewrite spans one pair's start to its end and takes the
    /// FIRST match, so a half can go, an order can reverse, two pairs can run
    /// through each other, and a marker's halves can occur twice — beside each
    /// other, or one pair inside the other. The first three kinds leave the
    /// rewrite matching nothing; the last two leave it matching somewhere it
    /// should not stop, which is why the aggregate counts DELIMITERS rather than
    /// matches. All of them are no surface rather than one the aggregate wrote
    /// to, and the aggregate asks its question over both markers in one loop, so
    /// which of the two carries the fault is not an axis.
    ///
    /// <para>Each refusal carries its silence case: a pair the aggregate does not
    /// write, beside the two it does and nested inside one of them. Neither costs
    /// the run anything, and a COUNT that read either as a marker's own halves
    /// twice over would refuse a README nothing is wrong with. It is the count
    /// these two guard. Widening the span PATTERN instead moves no cell here —
    /// measured, not assumed — because the count goes on refusing everything
    /// that must be refused, and what a loosened span leaves behind in the
    /// rewritten text is something nothing below reads: these cells hold that a
    /// run published, not what its output kept.</para>
    /// </summary>
    [AxisWithNoOwner(
        "the same answer as ShardReports beside it: these are arrangements of markers somebody "
        + "thought to try, and the README's own text is not an owner that can be asked which "
        + "arrangements exist. The values that were ADDED after a defect say so in their own docs")]
    public enum ReadmeMarkers
    {
        /// <summary>Both halves of both pairs are where the aggregate expects them.</summary>
        Present,

        /// <summary>The opening halves survive; the closing halves are gone.</summary>
        StartOnly,

        /// <summary>The closing halves survive; the opening halves are gone.</summary>
        EndOnly,

        /// <summary>Neither half survives — both were renamed away.</summary>
        Neither,

        /// <summary>
        /// Both pairs are present and closed before they open. A rewrite spans
        /// start to end, so a reversed pair accepts nothing: the run publishes
        /// no badge while every marker it looks for is in the file.
        /// </summary>
        BothPairsReversed,

        /// <summary>
        /// One pair is reversed and the other is not: the run rewrites the
        /// surviving block, exits 0, and the commit step pushes a refreshed
        /// shard table beside a stale badge.
        /// </summary>
        OnePairReversed,

        /// <summary>
        /// Both pairs are well ordered and run through each other. Each matches
        /// on its own, so a per-pair check passes — but the writes run in
        /// sequence over one text, so rewriting the outer pair swallows the
        /// inner pair's markers and the second substitution then matches
        /// nothing. Same published-half-a-badge outcome, reached by a shape no
        /// per-pair question can see.
        /// </summary>
        PairsInterleaved,

        /// <summary>
        /// One pair occurs twice, both well ordered, clear of each other and of
        /// the other marker. Every question the values above ask is answered yes
        /// and the rewrite still writes to one of the two blocks: the run would
        /// publish a fresh badge above a copy no run ever refreshes, leaving the
        /// README carrying two numbers for one claim.
        /// </summary>
        DuplicatedPair,

        /// <summary>
        /// Both pairs where the aggregate expects them, and a third pair beside
        /// them that it does not write. Nothing is lost, so this publishes; it is
        /// the silence case for the refusals above, named as close to one of the
        /// aggregate's own markers as a bystander can be.
        /// </summary>
        AppendedPair,

        /// <summary>
        /// One pair inside the other: <c>start start end end</c>. The same four
        /// delimiters as <see cref="DuplicatedPair"/> in a different order, and
        /// the one arrangement a pattern over PAIRS reads as well formed — it
        /// returns a single non-overlapping span, the rewrite replaces it, and
        /// the payload before the outer end stands as a second badge. Then the
        /// output carries one start and two ends, which reads as one match again,
        /// so no later run refuses it and none repairs it.
        /// </summary>
        NestedPair,

        /// <summary>
        /// A pair the aggregate does not write, nested inside one it does. The
        /// enclosing block is the aggregate's to overwrite, so nothing is lost
        /// and this publishes.
        ///
        /// <para>Not a second copy of <see cref="AppendedPair"/>. That one sits
        /// OUTSIDE both blocks and is structurally blind to any rule about what
        /// is inside one: a refusal keyed on a marker's span containing a further
        /// <c>:start</c> reddens here and leaves it green. Both report an
        /// over-fire in the DELIMITER COUNT; only this one reports an over-fire
        /// keyed on a block's contents.</para>
        /// </summary>
        NestedForeignPair,
    }

    public static TheoryData<string, ShardReports, ReadmeMarkers, MutationScore> EveryRun()
    {
        var cross = new TheoryData<string, ShardReports, ReadmeMarkers, MutationScore>();
        foreach (var verdict in MatrixVerdicts)
        {
            foreach (var reports in Enum.GetValues<ShardReports>())
            {
                foreach (var markers in Enum.GetValues<ReadmeMarkers>())
                {
                    foreach (var score in Enum.GetValues<MutationScore>())
                    {
                        cross.Add(verdict, reports, markers, score);
                    }
                }
            }
        }

        return cross;
    }

    /// <summary>
    /// The cross's size, stated so that it can fail. A value dropped from an
    /// axis shrinks the grid and leaves it green, because the rule still holds
    /// over whatever remains — the size is the only thing that notices, which is
    /// the third condition AGENTS.md § Testing puts on a derived grid.
    /// </summary>
    /// <remarks>
    /// A count that DESCRIBES a population in prose goes stale silently, and has
    /// been removed from this file twice for it. A count ASSERTED over one fails
    /// loudly. Adding an axis value changes this number, deliberately.
    /// </remarks>
    [Fact]
    public void TheCross_CoversEveryCombinationOfItsAxes()
    {
        const int Cells = 2970;

        Assert.True(
            EveryRun().Count == Cells,
            "The grid crosses " + EveryRun().Count + " cells and this pins " + Cells
                + ". Every axis value crosses every other, so the count moves only when an axis "
                + "gains or loses a value — move it here in the same edit, and say in the pull "
                + "request what the new value is for.");
    }

    /// <summary>
    /// The published badge is a claim about the whole mutable tree, made on a
    /// surface that has to exist, so it is published only by a run that measured
    /// the whole mutable tree AND has somewhere to write the result. The cross is
    /// derived from its axes and the expectation is one rule over them, so a
    /// value added to any of them crosses everything already there with nothing
    /// to list here.
    /// </summary>
    /// <remarks>
    /// Both the failure and the badge are asserted per cell: a script that failed
    /// but rewrote the README first would still push the partial badge, because
    /// the commit step reads the working tree rather than the exit code.
    /// </remarks>
    internal static void ARun_PublishesOnlyWhenItLostNothing(
        ShardLayoutFixture layouts,
        string matrixResult, ShardReports reports, ReadmeMarkers markers, MutationScore score)
    {
        var publishes = matrixResult == "success"
            && reports == ShardReports.EveryShardScored
            && HasASurface(markers)
            && score != MutationScore.Below;
        var shards = ShardNames();
        Assert.True(
            shards.Count > 3,
            "The ThreeShardsMissing cells leave a partial run, which is only partial while the "
                + "matrix has more than three shards.");

        var fixture = ReadmeWith(markers);
        var run = RunAggregate(layouts, matrixResult, reports, shards, fixture, score);

        Assert.True(
            publishes == (run.ExitCode == 0),
            "The aggregate exited " + run.ExitCode + " for a '" + matrixResult + "' matrix with "
                + reports + ", markers " + markers + " and score " + score + ".\n" + run.Output);

        Assert.True(
            publishes == (run.Readme != fixture),
            "The README "
                + (run.Readme == fixture ? "was left alone" : "was rewritten")
                + " by a '" + matrixResult + "' matrix with " + reports + ", markers " + markers
                + " and score " + score
                + ". A rewritten README is pushed to main by the commit step, whatever this "
                + "step's exit code was.\n" + run.Output);

        if (publishes)
        {
            Assert.Contains("img.shields.io/badge/mutation-", run.Readme, StringComparison.Ordinal);
            Assert.All(shards, shard => Assert.Contains("`" + shard + "`", run.Readme, StringComparison.Ordinal));

            // A shard the table cannot score renders an em dash. This catches
            // the same defect as the OneShardScoredNothing cell from the other
            // side, and a matrix renamed out of step with SHARD_TARGETS.
            Assert.DoesNotContain(
                "—",
                run.Readme.Split("<!-- mutation-shards:start -->")[1],
                StringComparison.Ordinal);
        }

        // Every mode the run raised, against every mode this cell loses. "Some
        // annotation appeared" would hold while a mode went missing under the
        // cover of another: only the exact set can tell a run that reported both
        // its losses from a run that reported one of them.
        var expected = ModesLostBy(matrixResult, reports, markers, score);
        var annotated = new SortedSet<string>(
            AnnotatedMode.Matches(run.Output).Select(match => match.Groups["mode"].Value),
            StringComparer.Ordinal);

        Assert.True(
            expected.SetEquals(annotated),
            "A '" + matrixResult + "' matrix with " + reports + ", markers " + markers
                + " and score " + score
                + " must annotate [" + string.Join(", ", expected) + "] and annotated ["
                + string.Join(", ", annotated) + "]. Every reason a run did not publish is "
                + "reported, so a missing mode is a loss nobody is told about.\n" + run.Output);

        var completeMeasurement = matrixResult == "success"
            && reports == ShardReports.EveryShardScored
            && HasASurface(markers);
        if (completeMeasurement && score == MutationScore.Below)
        {
            Assert.Contains("Threshold failure", run.Summary, StringComparison.Ordinal);
            Assert.Contains("detected /", run.Summary, StringComparison.Ordinal);
            Assert.Contains("last accepted score", run.Output, StringComparison.Ordinal);
            Assert.DoesNotContain("Incomplete run", run.Summary, StringComparison.Ordinal);
            Assert.DoesNotContain("runner/billing", run.Output, StringComparison.Ordinal);
        }
        else if (!completeMeasurement)
        {
            Assert.DoesNotContain("[score-floor]", run.Output, StringComparison.Ordinal);
        }
    }

    /// <summary>One <c>::error::</c> line, and the mode it names.</summary>
    private static readonly System.Text.RegularExpressions.Regex AnnotatedMode =
        new(@"::error::[^\n]*\[(?<mode>[a-z-]+)\]", System.Text.RegularExpressions.RegexOptions.Compiled);

    /// <summary>
    /// What a cell loses, as the workflow's own modes. Derived from the axes
    /// rather than listed per cell, so a value added to an axis states its
    /// consequence once — and read from the rule, never from the run, since a
    /// set taken from the output would agree with the output by construction.
    /// </summary>
    private static SortedSet<string> ModesLostBy(
        string matrixResult, ShardReports reports, ReadmeMarkers markers, MutationScore score)
    {
        var lost = new SortedSet<string>(StringComparer.Ordinal);
        if (matrixResult != "success")
        {
            lost.Add("matrix-result");
        }

        if (reports != ShardReports.EveryShardScored)
        {
            lost.Add("shard-reports");
        }

        if (reports == ShardReports.NoShardReported)
        {
            lost.Add("scored-mutants");
        }

        if (!HasASurface(markers))
        {
            lost.Add("readme-markers");
        }

        if (lost.Count == 0 && score == MutationScore.Below)
        {
            lost.Add("score-floor");
        }

        return lost;
    }

    /// <summary>
    /// Whether the aggregate has exactly one place to write each of its two
    /// blocks. Stated once because the grid asks it twice — of what a run
    /// publishes and of what it must annotate — and two spellings of one rule can
    /// disagree while both stay green.
    /// </summary>
    private static bool HasASurface(ReadmeMarkers markers) =>
        markers is ReadmeMarkers.Present
            or ReadmeMarkers.AppendedPair
            or ReadmeMarkers.NestedForeignPair;

    // ---- Running the committed script ----------------------------------------

    private sealed record AggregateRun(int ExitCode, string Output, string Readme, string Summary);

    /// <summary>Run the production adapter against fresh README/summary files and a cached read-only shard layout.</summary>
    private AggregateRun RunAggregate(
        string matrixResult, ShardReports reports, List<string> shards, string fixture, MutationScore score) =>
        RunAggregate(_layouts, matrixResult, reports, shards, fixture, score);

    private static AggregateRun RunAggregate(
        ShardLayoutFixture layouts,
        string matrixResult, ShardReports reports, List<string> shards, string fixture, MutationScore score)
    {
        var workDir = layouts.GetDirectory(reports, score, shards);
        var readme = Path.Combine(workDir, "README.md");
        var summary = Path.Combine(workDir, "summary.md");
        File.WriteAllText(readme, fixture);
        if (File.Exists(summary)) File.Delete(summary);

        using var writer = new StringWriter(System.Globalization.CultureInfo.InvariantCulture);
        var code = Trulic.BuildTools.MutationReportAdapter.Run(workDir, matrixResult, "trulic/trulic", summary, writer);
        return new AggregateRun(code, writer.ToString(), File.ReadAllText(readme), File.ReadAllText(summary));
    }

    private static void PopulateShardLayout(string workDir, ShardReports reports, List<string> shards, MutationScore score)
    {
        foreach (var (shard, scored) in Uploads(reports, shards))
        {
            WriteShardReport(workDir, shard, scored, score);
        }
        if (reports is ShardReports.ReplacedByUnexpected or ShardReports.ReplacedByWrongCase or ShardReports.ReplacedByMissingPrefix)
        {
            var replacement = reports switch
            {
                ShardReports.ReplacedByUnexpected => "mutation-report-extra",
                ShardReports.ReplacedByWrongCase => "mutation-report-SYNTAX",
                _ => "syntax",
            };
            Directory.Move(Path.Combine(workDir, "shards", "mutation-report-syntax"), Path.Combine(workDir, "replacement"));
            Directory.Move(Path.Combine(workDir, "replacement"), Path.Combine(workDir, "shards", replacement));
        }
        if (reports is ShardReports.OneShardPending or ShardReports.OneShardUnfamiliar or ShardReports.OneShardMalformed)
        {
            var path = Directory.GetFiles(Path.Combine(workDir, "shards", "mutation-report-" + shards[0]), "mutation-report.json", SearchOption.AllDirectories).Single();
            var content = File.ReadAllText(path);
            content = reports == ShardReports.OneShardMalformed ? "[]" : content.Replace("[{", "[{\"status\":\"" + (reports == ShardReports.OneShardPending ? "Pending" : "Future") + "\"},{", StringComparison.Ordinal);
            File.WriteAllText(path, content);
        }
        var extra = reports switch
        {
            ShardReports.ExtraMalformedReport or ShardReports.DuplicateMalformedReport => "[]",
            ShardReports.ExtraMalformedJson => "{",
            ShardReports.ExtraPendingReport => "{\"files\":{\"Extra.cs\":{\"mutants\":[{\"status\":\"Killed\"},{\"status\":\"Pending\"}]}}}",
            ShardReports.ExtraUnfamiliarReport => "{\"files\":{\"Extra.cs\":{\"mutants\":[{\"status\":\"Killed\"},{\"status\":\"Future\"}]}}}",
            ShardReports.ExtraUnscoredReport => "{\"files\":{\"Extra.cs\":{\"mutants\":[{\"status\":\"CompileError\"}]}}}",
            ShardReports.ExtraCompleteReport or ShardReports.DuplicateCompleteReport => "{\"files\":{\"Extra.cs\":{\"mutants\":[{\"status\":\"Killed\"}]}}}",
            _ => null,
        };
        if (extra is not null)
        {
            var artifact = reports is ShardReports.DuplicateCompleteReport or ShardReports.DuplicateMalformedReport ? shards[0] : "extra";
            var folder = Path.Combine(workDir, "shards", "mutation-report-" + artifact, "additional", "reports");
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, "mutation-report.json"), extra);
        }
        File.Copy(TestingDocuments.PathOf("stryker-config.json"), Path.Combine(workDir, "stryker-config.json"));
    }

    /// <summary>
    /// The README the run finds. Each shape is what an ordinary edit to that
    /// section leaves behind — a rename takes a half, a moved block reverses a
    /// pair or threads two together, a copy leaves one pair twice, beside or
    /// inside itself — and all but the two bystander pairs are states the run
    /// cannot publish into however well it measured.
    /// </summary>
    private static string ReadmeWith(ReadmeMarkers markers) =>
        markers switch
        {
            ReadmeMarkers.Present => ReadmeFixture,
            ReadmeMarkers.StartOnly => Renamed(ReadmeFixture, ":end"),
            ReadmeMarkers.EndOnly => Renamed(ReadmeFixture, ":start"),
            ReadmeMarkers.Neither => Renamed(Renamed(ReadmeFixture, ":start"), ":end"),
            ReadmeMarkers.BothPairsReversed =>
                Reversed(Reversed(ReadmeFixture, "mutation-score"), "mutation-shards"),
            ReadmeMarkers.OnePairReversed => Reversed(ReadmeFixture, "mutation-score"),
            ReadmeMarkers.PairsInterleaved => InterleavedFixture,
            ReadmeMarkers.DuplicatedPair => DuplicatedFixture,
            ReadmeMarkers.AppendedPair => AppendedFixture,
            ReadmeMarkers.NestedPair => NestedFixture,
            ReadmeMarkers.NestedForeignPair => NestedForeignFixture,
            _ => throw new ArgumentOutOfRangeException(nameof(markers)),
        };

    /// <summary>
    /// One pair's halves swapped, which is what a hand-edit that moves a block
    /// leaves behind. Both markers are still present and still spelled exactly
    /// right; only the order a rewrite depends on is gone.
    /// </summary>
    private static string Reversed(string readme, string marker)
    {
        const string Held = "\u0000held\u0000";

        return readme
            .Replace("<!-- " + marker + ":start -->", Held, StringComparison.Ordinal)
            .Replace("<!-- " + marker + ":end -->", "<!-- " + marker + ":start -->", StringComparison.Ordinal)
            .Replace(Held, "<!-- " + marker + ":end -->", StringComparison.Ordinal);
    }

    /// <summary>
    /// One half of every marker pair, renamed rather than deleted: a rename is
    /// what leaves a half behind, and deleting the line would take the payload
    /// between the two with it.
    /// </summary>
    private static string Renamed(string readme, string half) =>
        readme.Replace(half + " -->", ":was" + half + " -->", StringComparison.Ordinal);

    /// <summary>Which shards upload a report, and whether it scores anything.</summary>
    private static List<(string Shard, bool Scored)> Uploads(ShardReports reports, List<string> shards) =>
        reports switch
        {
            ShardReports.EveryShardScored or ShardReports.OneShardPending or ShardReports.OneShardUnfamiliar or ShardReports.OneShardMalformed
                or ShardReports.ExtraMalformedReport or ShardReports.ExtraMalformedJson or ShardReports.ExtraPendingReport
                or ShardReports.ExtraUnfamiliarReport or ShardReports.ExtraUnscoredReport or ShardReports.ExtraCompleteReport
                or ShardReports.DuplicateCompleteReport or ShardReports.DuplicateMalformedReport
                or ShardReports.ReplacedByUnexpected or ShardReports.ReplacedByWrongCase or ShardReports.ReplacedByMissingPrefix => [.. shards.Select(shard => (shard, true))],
            ShardReports.OneShardScoredNothing => [.. shards.Select((shard, index) => (shard, index > 0))],
            ShardReports.ThreeShardsMissing => [.. shards.Skip(3).Select(shard => (shard, true))],
            ShardReports.NoShardReported => [],
            _ => throw new ArgumentOutOfRangeException(nameof(reports)),
        };

    /// <summary>
    /// One shard's artifact, at the path <c>download-artifact</c> produces:
    /// <c>shards/&lt;artifact&gt;/StrykerOutput/&lt;run&gt;/reports/</c>. An
    /// unscored report is a loadable one whose mutants are all
    /// <c>CompileError</c> — a state Stryker reaches on its own, and one the
    /// score's denominator ignores.
    /// </summary>
    private static void WriteShardReport(string root, string shard, bool scored, MutationScore score)
    {
        var reports = Path.Combine(
            root, "shards", "mutation-report-" + shard, "StrykerOutput", "20240101T000000", "reports");
        Directory.CreateDirectory(reports);

        var detected = score switch
        {
            MutationScore.Below => 12,
            MutationScore.At => 13,
            MutationScore.Above => 14,
            _ => throw new ArgumentOutOfRangeException(nameof(score)),
        };
        var mutants = scored
            ? string.Join(", ", Enumerable.Repeat("""{"status": "Killed"}""", detected)
                .Concat(Enumerable.Repeat("""{"status": "Survived"}""", 20 - detected)))
            : """{"status": "CompileError"}, {"status": "CompileError"}""";

        File.WriteAllText(
            Path.Combine(reports, "mutation-report.json"),
            """{"files": {"Some/File.cs": {"mutants": [""" + mutants + "]}}}");
    }

    private static int ExpectedShardsInScript() => Trulic.BuildTools.MutationReportAdapter.ExpectedShards;

    private static void WriteRuntimeReport(string root, string reportKind)
    {
        if (reportKind == "missing") return;

        var reports = Path.Combine(root, "StrykerOutput", "run", "reports");
        Directory.CreateDirectory(reports);
        var content = reportKind switch
        {
            "malformed" => "{",
            "malformed-shape" => """{"files":{"Runtime.cs":{"mutants":[null]}}}""",
            "report-array" => "[]",
            "files-array" => """{"files":[]}""",
            "file-array" => """{"files":{"Runtime.cs":[]}}""",
            "mutants-object-plus-valid" => """{"files":{"Bad.cs":{"mutants":{}},"Good.cs":{"mutants":[{"status":"Survived"}]}}}""",
            "mutants-string-plus-valid" => """{"files":{"Bad.cs":{"mutants":""},"Good.cs":{"mutants":[{"status":"Survived"}]}}}""",
            "status-list" => """{"files":{"Runtime.cs":{"mutants":[{"status":[]}]}}}""",
            "status-object" => """{"files":{"Runtime.cs":{"mutants":[{"status":{}}]}}}""",
            "status-null" => """{"files":{"Runtime.cs":{"mutants":[{"status":null}]}}}""",
            "status-number" => """{"files":{"Runtime.cs":{"mutants":[{"status":5}]}}}""",
            "status-boolean" => """{"files":{"Runtime.cs":{"mutants":[{"status":true}]}}}""",
            "empty" => """{"files":{"Runtime.cs":{"mutants":[]}}}""",
            "unscored" => """{"files":{"Runtime.cs":{"mutants":[{"status":"CompileError"},{"status":"Ignored"}]}}}""",
            "unfamiliar" => """{"files":{"Runtime.cs":{"mutants":[{"status":"Future"}]}}}""",
            "mixed-pending" => """{"files":{"Runtime.cs":{"mutants":[{"status":"Killed"},{"status":"Pending"}]}}}""",
            "mixed-unfamiliar" => """{"files":{"Runtime.cs":{"mutants":[{"status":"Killed"},{"status":"Future"}]}}}""",
            "incomplete" => """{"files":{"Runtime.cs":{"mutants":[{"status":"Pending"}]}}}""",
            "valid-low" => """{"files":{"Runtime.cs":{"mutants":[{"status":"Survived"}]}}}""",
            "valid-completed" => """{"files":{"Runtime.cs":{"mutants":[{"status":"Killed"},{"status":"Survived"},{"status":"Timeout"},{"status":"NoCoverage"},{"status":"CompileError"},{"status":"Ignored"}]}}}""",
            _ => throw new ArgumentOutOfRangeException(nameof(reportKind)),
        };
        File.WriteAllText(Path.Combine(reports, "mutation-report.json"), content);
    }

    private static string ExpectedRuntimeError(string reportKind) => reportKind switch
    {
        "missing" => "Expected one Runtime mutation report, found 0",
        "empty" => "The Runtime mutation report contains no mutants",
        "unscored" => "The Runtime mutation report contains no scored mutants",
        "unfamiliar" or "mixed-unfamiliar" => "The Runtime mutation report contains incomplete statuses: ['Future']",
        "incomplete" or "mixed-pending" => "The Runtime mutation report contains incomplete statuses: ['Pending']",
        "malformed" => "The Runtime mutation report is malformed: invalid JSON or unreadable file",
        _ => "The Runtime mutation report is malformed: invalid report shape",
    };

    private static bool ExcludesSource(string pattern, string path)
    {
        var normalized = path.Replace('\\', '/');
        return pattern switch
        {
            "!**/obj/**/*.cs" => normalized.Contains("/obj/", StringComparison.Ordinal),
            "!**/bin/**/*.cs" => normalized.Contains("/bin/", StringComparison.Ordinal),
            "!**/*.g.cs" => normalized.EndsWith(".g.cs", StringComparison.Ordinal),
            "!**/*.Generated.cs" => normalized.EndsWith(".Generated.cs", StringComparison.Ordinal),
            _ => true,
        };
    }

    // ---- The workflow --------------------------------------------------------

    private static YamlMappingNode AggregateStep()
    {
        var steps = Steps(Job(AggregateJob))
            .Where(step => (Scalar(step, "run") ?? "").Contains(" mutation-aggregate", StringComparison.Ordinal))
            .ToList();

        Assert.True(
            steps.Count == 1,
            AggregateJob + " has " + steps.Count + " steps running a `" + AggregateCommand
                + "` command; this gate reads the one that decides the run.");

        return steps[0];
    }

    private static YamlMappingNode ReadmePublicationStep() =>
        Assert.Single(
            Steps(Job(AggregateJob)),
            step => Scalar(step, "name") == "Commit refreshed badge and table to main");

    private static readonly Lazy<List<string>> CachedShardNames = new(ReadShardNames);

    /// <summary>The shard names the baseline matrix declares, in order.</summary>
    private static List<string> ShardNames() => CachedShardNames.Value;

    private static List<string> ReadShardNames()
    {
        var matrix = Child(Child(Job(ShardJob), "strategy"), "matrix");
        var rows = Child(matrix, "shard") as YamlSequenceNode;
        Assert.True(rows is not null, WorkflowPath + " has no shard axis in the " + ShardJob + " matrix.");

        var names = rows!.Children.Select(row =>
        {
            var mapping = Assert.IsType<YamlMappingNode>(row);
            var name = Scalar(mapping, "name");
            Assert.False(string.IsNullOrEmpty(name));
            return name!;
        }).ToList();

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

    [GridPart]
    public sealed class ARun_PublishesOnlyWhenItLostNothing_Part0(ShardLayoutFixture layouts) : IClassFixture<ShardLayoutFixture>
    {
        [Fact]
        public void ThisGate_IsSelectedByTheJobThatRunsOnADraft() =>
            DraftProofJob.AssertSelects(typeof(ARun_PublishesOnlyWhenItLostNothing_Part0));

        public static IEnumerable<object[]> Cells() => GridPartition.Of(WorkflowMutationHonestyTests.EveryRun(), 0);
        [Theory, MemberData(nameof(Cells))]
        public void ARun_PublishesOnlyWhenItLostNothing(
            string matrixResult, ShardReports reports, ReadmeMarkers markers, MutationScore score) =>
            WorkflowMutationHonestyTests.ARun_PublishesOnlyWhenItLostNothing(layouts, matrixResult, reports, markers, score);
    }

    [GridPart]
    public sealed class ARun_PublishesOnlyWhenItLostNothing_Part1(ShardLayoutFixture layouts) : IClassFixture<ShardLayoutFixture>
    {
        [Fact]
        public void ThisGate_IsSelectedByTheJobThatRunsOnADraft() =>
            DraftProofJob.AssertSelects(typeof(ARun_PublishesOnlyWhenItLostNothing_Part1));

        public static IEnumerable<object[]> Cells() => GridPartition.Of(WorkflowMutationHonestyTests.EveryRun(), 1);
        [Theory, MemberData(nameof(Cells))]
        public void ARun_PublishesOnlyWhenItLostNothing(
            string matrixResult, ShardReports reports, ReadmeMarkers markers, MutationScore score) =>
            WorkflowMutationHonestyTests.ARun_PublishesOnlyWhenItLostNothing(layouts, matrixResult, reports, markers, score);
    }

    [GridPart]
    public sealed class ARun_PublishesOnlyWhenItLostNothing_Part2(ShardLayoutFixture layouts) : IClassFixture<ShardLayoutFixture>
    {
        [Fact]
        public void ThisGate_IsSelectedByTheJobThatRunsOnADraft() =>
            DraftProofJob.AssertSelects(typeof(ARun_PublishesOnlyWhenItLostNothing_Part2));

        public static IEnumerable<object[]> Cells() => GridPartition.Of(WorkflowMutationHonestyTests.EveryRun(), 2);
        [Theory, MemberData(nameof(Cells))]
        public void ARun_PublishesOnlyWhenItLostNothing(
            string matrixResult, ShardReports reports, ReadmeMarkers markers, MutationScore score) =>
            WorkflowMutationHonestyTests.ARun_PublishesOnlyWhenItLostNothing(layouts, matrixResult, reports, markers, score);
    }

    [GridPart]
    public sealed class ARun_PublishesOnlyWhenItLostNothing_Part3(ShardLayoutFixture layouts) : IClassFixture<ShardLayoutFixture>
    {
        [Fact]
        public void ThisGate_IsSelectedByTheJobThatRunsOnADraft() =>
            DraftProofJob.AssertSelects(typeof(ARun_PublishesOnlyWhenItLostNothing_Part3));

        public static IEnumerable<object[]> Cells() => GridPartition.Of(WorkflowMutationHonestyTests.EveryRun(), 3);
        [Theory, MemberData(nameof(Cells))]
        public void ARun_PublishesOnlyWhenItLostNothing(
            string matrixResult, ShardReports reports, ReadmeMarkers markers, MutationScore score) =>
            WorkflowMutationHonestyTests.ARun_PublishesOnlyWhenItLostNothing(layouts, matrixResult, reports, markers, score);
    }
}
