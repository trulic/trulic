using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using YamlDotNet.RepresentationModel;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// What the coverage gate must be able to say about its own number: which tool
/// counted it, that the tool is pinned, that the merge gives the same answer
/// twice, and where each threshold comes from.
/// </summary>
/// <remarks>
/// <b>The defect.</b> The gate merged every suite's report with
/// <c>dotnet-coverage merge</c>, which unions conflicting per-line
/// <c>&lt;conditions&gt;</c> sets in an order it does not fix, so the branch
/// total was a function of the commit AND of the merge and a red result stopped
/// being evidence (#925 carries the measurement).
/// <para>
/// <b>What this holds and what it cannot.</b> Determinism itself is measured by
/// the job, not here: the <c>test</c> job merges twice and compares the two
/// answers, so a tool that moves fails the gate that reads it. This class holds
/// the shape that measurement needs — one pinned tool, a gate that reads what
/// that tool wrote, two merges over one input, and a threshold that names the
/// measurement it comes from. A tool that is deterministic today and moves
/// tomorrow is caught by the job; a workflow that stops asking is caught here.
/// </para>
/// <para>
/// <b>Where the readings are bounded.</b> A threshold is found in the workflow's
/// own environment, so a threshold moved to job or step scope leaves this reading
/// with nothing and fails by name rather than passing over a value it cannot
/// see. The merge tool's own option spelling — <c>-reports:</c>,
/// <c>-targetdir:</c> — is read directly, which is admissible because the job
/// pins that tool by version: a swap makes these fail by name, which is the
/// point of reading them.
/// </para>
/// </remarks>
public class WorkflowCoverageMergeTests
{
    private const string WorkflowPath = ".github/workflows/dotnet-tests.yml";

    [Fact]
    public void SuiteLanes_RunCompleteProjectsWithOriginalCoverage()
    {
        var jobs = WorkflowYaml.Child(WorkflowYaml.Root(WorkflowPath), "jobs")!;
        var e2e = WorkflowYaml.Child(jobs, "e2e");
        Assert.NotNull(e2e);
        var suites = WorkflowYaml.Child(jobs, "suites")!;
        Assert.Equal("source .github/ci/measure.sh\ndotnet restore src/Trulic.sln", WorkflowYaml.Scalar(
            Assert.Single(Steps(e2e!), step => WorkflowYaml.Scalar(step, "name") == "Restore dependencies"), "run")!.Trim());
        Assert.Equal("source .github/ci/measure.sh\ndotnet build src/Trulic.sln --no-restore -c Release $CI_PERF_BUILD_ARGS", WorkflowYaml.Scalar(
            Assert.Single(Steps(e2e!), step => WorkflowYaml.Scalar(step, "name") == "Build"), "run")!.Trim());
        foreach (var lane in new[] { suites, e2e })
        {
            Assert.Equal("github.event.pull_request.draft == false", WorkflowYaml.Scalar(lane, "if"));
            Assert.Null(WorkflowYaml.Child(lane, "needs"));
            var environment = Assert.IsType<YamlMappingNode>(WorkflowYaml.Child(lane, "env"));
            Assert.Equal(new[] { "CI_PERF_BUILD_ARGS", "CI_PERF_DISABLED", "CI_PERF_PR_HEAD", "CI_PERF_TEST_ARGS" },
                environment.Children.Keys.Cast<YamlScalarNode>().Select(key => key.Value).Order(StringComparer.Ordinal));
            Assert.Equal("", WorkflowYaml.Scalar(environment, "CI_PERF_BUILD_ARGS"));
            Assert.Equal("", WorkflowYaml.Scalar(environment, "CI_PERF_TEST_ARGS"));
            Assert.Equal("${{ vars.CI_PERF_DISABLED || '0' }}", WorkflowYaml.Scalar(environment, "CI_PERF_DISABLED"));
            Assert.Equal("${{ github.event.pull_request.head.sha }}", WorkflowYaml.Scalar(environment, "CI_PERF_PR_HEAD"));
            var upload = Assert.Single(Steps(lane), step => WorkflowYaml.Scalar(step, "name") == "Upload temporary performance evidence");
            Assert.Equal(lane == e2e
                ? "always() && (steps.changes.outputs.run == 'true' || steps.changes.outputs.docs == 'true')"
                : "always() && steps.changes.outputs.run == 'true'", WorkflowYaml.Scalar(upload, "if"));
            Assert.Equal("true", WorkflowYaml.Scalar(upload, "continue-on-error"));
            Assert.Equal("7", WorkflowYaml.Scalar(WorkflowYaml.Child(upload, "with"), "retention-days"));
        }
        Assert.Null(WorkflowYaml.Child(suites, "strategy"));
        Assert.Equal(new[] { "Trulic.Compiler.Tests", "Trulic.Lsp.Tests", "Trulic.Cli.Tests", "Trulic.Testing.Tests" }
            .Select(project => $"source .github/ci/measure.sh\ndotnet build src/{project}/{project}.csproj -c Release $CI_PERF_BUILD_ARGS"),
            Steps(suites).Select(step => WorkflowYaml.Scalar(step, "run"))
                .Where(script => script?.Contains("dotnet build ", StringComparison.Ordinal) == true).Select(script => script!.Trim()));
        var helperStep = Assert.Single(Steps(WorkflowYaml.Child(jobs, "workflow-gates")!),
            step => WorkflowYaml.Scalar(step, "name") == "Telemetry helper contracts");
        Assert.Null(WorkflowYaml.Child(helperStep, "if"));
        Assert.Null(WorkflowYaml.Child(helperStep, "continue-on-error"));
        Assert.Equal("python .github/ci/test-select-changes.py\nbash .github/ci/test-measure.sh\nbash .github/ci/test-sample-resources.sh\nbash .github/ci/test-summary-cap.sh\nbash .github/ci/test-trace-host.sh\nbash .github/ci/test-deep-active.sh\npwsh -File .github/ci/test-workflow-telemetry.ps1\ndotnet run --project eng/ci-telemetry/Summary.csproj -c Release -- --self-test\npwsh -File .github/ci/test-summary.ps1\npwsh -File .github/ci/test-resource-summary.ps1\nbash .github/ci/test-coverage-pair.sh\nbash .github/ci/test-compare.sh\nbash .github/ci/test-resources.sh\nbash .github/ci/test-abba.sh",
            WorkflowYaml.Scalar(helperStep, "run")!.Trim());

        var budgetStep = Assert.Single(Steps(WorkflowYaml.Child(jobs, "workflow-gates")!),
            step => WorkflowYaml.Scalar(step, "name") == "Recorder budget contracts");
        Assert.Equal("pwsh -File .github/ci/test-recorder-budget.ps1", WorkflowYaml.Scalar(budgetStep, "run")!.Trim());
        Assert.Null(WorkflowYaml.Child(budgetStep, "if"));
        Assert.Null(WorkflowYaml.Child(budgetStep, "continue-on-error"));

        var e2eStep = Assert.Single(Steps(e2e!), step => WorkflowYaml.Scalar(step, "name") == "E2E Tests");
        Assert.Equal("UTC", WorkflowYaml.Scalar(WorkflowYaml.Child(e2eStep, "env"), "TZ"));
        Assert.Equal(
            "source .github/ci/measure.sh\ndotnet-coverage collect -f cobertura -o \"coverage/e2e-${{ matrix.name }}.xml\" \\\n  \"dotnet test src/Trulic.Compiler.Tests.E2E/Trulic.Compiler.Tests.E2E.csproj --no-build -c Release --filter \\\"${{ matrix.filter }}\\\" $CI_PERF_TEST_ARGS -- RunConfiguration.TreatNoTestsAsError=true\"",
            WorkflowYaml.Scalar(e2eStep, "run")!.Trim());
        var commands = Steps(suites).Select(step => WorkflowYaml.Scalar(step, "run"))
            .Where(script => script?.Contains("dotnet test ", StringComparison.Ordinal) == true)
            .Select(script => script!.Trim()).ToArray();
        Assert.Equal(new[]
        {
            "source .github/ci/measure.sh\ndotnet-coverage collect -f cobertura -o coverage/unit.xml \\\n  \"dotnet test src/Trulic.Compiler.Tests/Trulic.Compiler.Tests.csproj --no-build -c Release $CI_PERF_TEST_ARGS\"",
            "source .github/ci/measure.sh\ndotnet-coverage collect -f cobertura -o coverage/lsp.xml \\\n  \"dotnet test src/Trulic.Lsp.Tests/Trulic.Lsp.Tests.csproj --no-build -c Release $CI_PERF_TEST_ARGS\"",
            "source .github/ci/measure.sh\ndotnet test src/Trulic.Cli.Tests/Trulic.Cli.Tests.csproj --no-build -c Release $CI_PERF_TEST_ARGS",
            "source .github/ci/measure.sh\ndotnet test src/Trulic.Testing.Tests/Trulic.Testing.Tests.csproj --no-build -c Release $CI_PERF_TEST_ARGS",
        }, commands);
        var gate = WorkflowYaml.Child(jobs, "test")!;
        var needs = Assert.IsType<YamlSequenceNode>(WorkflowYaml.Child(gate, "needs"));
        Assert.Equal(new[] { "e2e", "no-solver-probe", "suites", "trulic", "verification", "windows-collation", "workflow-gates" },
            needs.Children.Select(node => ((YamlScalarNode)node).Value!).Order(StringComparer.Ordinal));
        Assert.Equal("${{ !cancelled() && github.event.pull_request.draft == false }}", WorkflowYaml.Scalar(gate, "if"));
        Assert.Equal("contains(needs.*.result, 'failure') || contains(needs.*.result, 'cancelled') || contains(needs.*.result, 'skipped')",
            WorkflowYaml.Scalar(Steps(gate).First(), "if"));
        Assert.Equal("echo \"::error::a job this gate waits on did not succeed\"\nprintf '%s\\n' \"$NEEDS\"\nexit 1",
            WorkflowYaml.Scalar(Steps(gate).First(), "run")!.Trim());
    }

    [Fact]
    public void CoverageInputs_RequireEveryProducerReportAndRejectExtras()
    {
        var jobs = Assert.IsType<YamlMappingNode>(WorkflowYaml.Child(WorkflowYaml.Root(WorkflowPath), "jobs"));
        var expected = new List<string>();
        foreach (var (_, job) in jobs.Children)
        foreach (var step in Steps(job))
        {
            if (WorkflowYaml.Scalar(step, "uses") != "actions/upload-artifact@v4") continue;
            var options = WorkflowYaml.Child(step, "with");
            if (WorkflowYaml.Scalar(options, "name")?.StartsWith("coverage-", StringComparison.Ordinal) != true) continue;
            var path = WorkflowYaml.Scalar(options, "path")!;
            Assert.DoesNotContain('*', path);
            if (path.Contains("${{ matrix.name }}", StringComparison.Ordinal))
            {
                var matrix = WorkflowYaml.Child(WorkflowYaml.Child(job, "strategy"), "matrix");
                foreach (var row in Assert.IsType<YamlSequenceNode>(WorkflowYaml.Child(matrix, "include")).Children)
                    expected.Add(path.Replace("${{ matrix.name }}", WorkflowYaml.Scalar(row, "name"), StringComparison.Ordinal));
            }
            else expected.AddRange(path.Split('\n', StringSplitOptions.RemoveEmptyEntries));
        }
        Assert.Equal(7, expected.Count);
        var gate = WorkflowYaml.Child(jobs, "test")!;
        var steps = Steps(gate).ToList();
        var check = Assert.Single(steps, step => WorkflowYaml.Scalar(step, "name") == "Require complete coverage inputs");
        Assert.Equal("steps.changes.outputs.run == 'true'", WorkflowYaml.Scalar(check, "if"));
        Assert.True(steps.IndexOf(check) > steps.FindIndex(step => WorkflowYaml.Scalar(step, "uses") == "actions/download-artifact@v4"));
        Assert.True(steps.IndexOf(check) < steps.FindIndex(step => WorkflowYaml.Scalar(step, "name") == "Merge coverage reports twice"));
        Assert.Equal(0, RunComparison(Gate(), check, expected, _ => "report").Exit);
        foreach (var missing in expected)
        {
            var run = RunComparison(Gate(), check, expected.Where(path => path != missing), _ => "report");
            Assert.NotEqual(0, run.Exit);
            Assert.Contains("coverage inputs differ", run.Output);
        }
        var extra = RunComparison(Gate(), check, expected.Append("coverage/unexpected.xml"), _ => "report");
        Assert.NotEqual(0, extra.Exit);
        Assert.Contains("coverage inputs differ", extra.Output);
        var empty = RunComparison(Gate(), check, expected, _ => "");
        Assert.NotEqual(0, empty.Exit);
        Assert.Contains("empty coverage input", empty.Output);
    }

    /// <summary>
    /// The <c>e2e</c> shards run every test of this assembly once. The
    /// population is every test method this assembly declares, read by
    /// reflection, not the shard filters; each filter is evaluated as the test
    /// platform does (a case-insensitive substring of the fully-qualified
    /// name). A term both named shards hold runs a test twice; a letter
    /// <c>rest</c> leaves out runs it in no shard.
    /// </summary>
    [Fact]
    public void E2EShards_AreDisjointAndComplete()
    {
        var e2e = WorkflowYaml.Child(WorkflowYaml.Child(WorkflowYaml.Root(WorkflowPath), "jobs"), "e2e");
        var matrix = WorkflowYaml.Child(WorkflowYaml.Child(e2e, "strategy"), "matrix");
        Assert.Equal("false", WorkflowYaml.Scalar(WorkflowYaml.Child(e2e, "strategy"), "fail-fast"));
        Assert.Equal(new[] { "include" }, Assert.IsType<YamlMappingNode>(matrix).Children.Keys.Select(key => ((YamlScalarNode)key).Value));
        var shards = Assert.IsType<YamlSequenceNode>(WorkflowYaml.Child(matrix, "include")).Children
            .Select(row => (Name: WorkflowYaml.Scalar(row, "name")!, Filter: WorkflowYaml.Scalar(row, "filter")!)).ToList();
        Assert.Equal("rest", shards[^1].Name);
        Assert.True(shards.Count >= 2, "the e2e job holds no named shard");
        Assert.Equal(shards.Count, shards.Select(shard => shard.Name).Distinct(StringComparer.Ordinal).Count());

        // The rest shard is the complement of the named shards' terms, spelled in full.
        var named = shards.SkipLast(1).SelectMany(shard => Clauses(shard.Filter, '|', "~")).ToList();
        Assert.Equal(named.Order(StringComparer.Ordinal), Clauses(shards[^1].Filter, '&', "!~").Order(StringComparer.Ordinal));

        var tests = typeof(WorkflowCoverageMergeTests).Assembly.GetTypes()
            .Where(type => type.IsClass && !type.IsAbstract)
            .SelectMany(type => type.GetMethods()
                .Where(method => method.IsDefined(typeof(FactAttribute), inherit: true))
                .Select(method => type.FullName + "." + method.Name))
            .Distinct(StringComparer.Ordinal).ToList();
        Assert.Contains(typeof(WorkflowCoverageMergeTests).FullName + "." + nameof(E2EShards_AreDisjointAndComplete), tests);
        var unshardedTests = tests.Where(test => shards.Count(shard => Selects(shard.Filter, test)) != 1)
            .Select(test => test + ": " + string.Join(", ", shards.Where(shard => Selects(shard.Filter, test)).Select(shard => shard.Name)))
            .ToList();
        Assert.True(unshardedTests.Count == 0, "each test must run in exactly one e2e shard:\n" + string.Join("\n", unshardedTests));
        foreach (var shard in shards)
            Assert.True(tests.Any(test => Selects(shard.Filter, test)), $"e2e shard {shard.Name} selects no test");

        static IEnumerable<string> Clauses(string filter, char separator, string operation) =>
            filter.Split(separator).Select(clause =>
            {
                var match = Regex.Match(clause, "^FullyQualifiedName" + Regex.Escape(operation) + @"(Trulic\.Compiler\.Tests\.E2E\.[A-Z])$");
                Assert.True(match.Success, $"`{clause}` is not a `FullyQualifiedName{operation}` term one letter after the namespace");
                return match.Groups[1].Value;
            });

        static bool Selects(string filter, string test) =>
            filter.Contains('&', StringComparison.Ordinal)
                ? Clauses(filter, '&', "!~").All(term => !test.Contains(term, StringComparison.OrdinalIgnoreCase))
                : Clauses(filter, '|', "~").Any(term => test.Contains(term, StringComparison.OrdinalIgnoreCase));
    }

    private static IEnumerable<YamlMappingNode> Steps(YamlNode job) =>
        Assert.IsType<YamlSequenceNode>(WorkflowYaml.Child(job, "steps")).Children.Cast<YamlMappingNode>();

    private const string ContributorGuidePath = "CONTRIBUTING.md";

    /// <summary>The report file the merge tool writes for <c>-reporttypes:Cobertura</c>.</summary>
    private const string CoberturaFileName = "Cobertura.xml";

    /// <summary>The shell the runner gives a <c>run:</c> script that names none.</summary>
    private const string Shell = "bash";

    /// <summary>
    /// The option that shell carries: a step aborts on the first command that
    /// fails outside a condition.
    /// </summary>
    private const string ShellOption = "-e";

    private static readonly TimeSpan ScriptTimeout = TimeSpan.FromMinutes(1);

    private static readonly Regex Measurement = new(
        @"Measured\s+(?<percent>\d+(?:\.\d+)?)%", RegexOptions.Compiled);

    private static readonly Regex Headroom = new(
        @"keeps\s+(?<points>\d+(?:\.\d+)?)\s+points?\s+of\s+headroom", RegexOptions.Compiled);

    /// <summary>A coverage percentage the contributor guide states in bold.</summary>
    private static readonly Regex StatedCoverage = new(
        @"\*\*(?<percent>\d+(?:\.\d+)?)%[^*]*coverage[^*]*\*\*", RegexOptions.Compiled);

    /// <summary>
    /// One whole version, anchored at both ends: three numbers with the
    /// pre-release and build parts a package may carry.
    /// </summary>
    /// <remarks>
    /// The end anchor is the half that does the work: without it the pattern
    /// accepts <c>5.5.11*</c>, which names a range rather than a version, and
    /// the assertion then reads as "an exact version" while admitting a tool
    /// the author did not choose. A pre-release such as <c>5.5.11-preview.2</c>
    /// passes deliberately, because it names one version.
    /// </remarks>
    private static readonly Regex ExactVersion = new(
        @"^\d+\.\d+\.\d+(?:-[0-9A-Za-z.-]+)?(?:\+[0-9A-Za-z.-]+)?$", RegexOptions.Compiled);

    /// <summary>
    /// The membership pin every class the draft-reachable job selects carries,
    /// for the reason <see cref="WorkflowDraftGateTests.EverySelectedClass_PinsItsOwnMembership"/>
    /// gives.
    /// </summary>
    [Fact]
    public void ThisGate_IsSelectedByTheJobThatRunsOnADraft() =>
        DraftProofJob.AssertSelects(typeof(WorkflowCoverageMergeTests));

    /// <summary>
    /// The merge tool is installed with an exact version.
    /// </summary>
    /// <remarks>
    /// The merged total is a property of the tool as much as of the reports:
    /// this tool keeps every condition record the per-suite reports carry, and
    /// another version may count a different population. A floating install
    /// makes the threshold below a threshold on a number nobody chose.
    /// </remarks>
    [Fact]
    public void TheMergeTool_IsInstalledWithAnExactVersion()
    {
        var installed = Installations(Gate().Scripts);

        Assert.True(
            installed.Count == 1,
            $"The coverage gate installs {installed.Count} dotnet tools: "
            + string.Join(", ", installed.Select(tool => tool.Package))
            + ". One tool merges the reports, and a second one leaves which tool counted the "
            + "number an open question.");

        var version = installed[0].Version;

        Assert.True(
            version is not null && ExactVersion.IsMatch(version),
            $"'{installed[0].Package}' is installed as '{version ?? "no version"}'. The merged total "
            + "is a property of the tool, so the gate reads a number the tool version chose. Pin one "
            + "version at the install, and pin the whole of it: a floating suffix is a floating "
            + "tool.");
    }

    /// <summary>
    /// The gate reads the report the pinned tool wrote, and reads nothing else.
    /// </summary>
    /// <remarks>
    /// The tool writes <c>&lt;targetdir&gt;/Cobertura.xml</c> rather than a path
    /// the command gives it, so the reading step names a path the merge step
    /// never spells. A gate reading a file the merge did not write finds no
    /// rate, and the threshold then fails on an empty string rather than on the
    /// code.
    /// </remarks>
    [Fact]
    public void TheGateReads_TheReportsThePinnedToolWrites()
    {
        var gate = Gate();
        var written = MergedReports(gate);
        var read = gate.Scripts.SelectMany(XmlPaths).Distinct(StringComparer.Ordinal).ToList();

        Assert.NotEmpty(read);

        var unwritten = read.Where(path => !written.Contains(path, StringComparer.Ordinal)).ToList();

        Assert.True(
            unwritten.Count == 0,
            "The coverage gate reads reports the merge does not write: "
            + string.Join(", ", unwritten) + ". The merge writes "
            + string.Join(", ", written) + ".");

        Assert.Contains(XmlPaths(ThresholdScript(gate)), path => written.Contains(path, StringComparer.Ordinal));
    }

    /// <summary>
    /// The merge is taken twice over one set of reports, and one step reads both
    /// answers.
    /// </summary>
    /// <remarks>
    /// This is the shape the claim CI re-takes needs: two merges of one input,
    /// and a step that reads both. A reading of shell text does not know what
    /// the shell DECIDES, so this half cannot say the step compares. The other
    /// half runs it — <see cref="TheComparison_FailsWhenTheTwoAnswersDiffer"/>
    /// executes the committed script against reports that differ.
    /// </remarks>
    [Fact]
    public void TheMerge_IsTakenTwiceOverTheSameReports()
    {
        var gate = Gate();
        var merges = Merges(gate);

        Assert.True(
            merges.Count >= 2,
            $"The coverage gate merges {merges.Count} time(s). One merge cannot report that the tool "
            + "gave a different answer for the same reports, which is the defect #925 measured.");

        var inputs = merges.Select(words => Option(words, "-reports")).Distinct(StringComparer.Ordinal).ToList();

        Assert.True(
            inputs.Count == 1 && inputs[0] is not null,
            "The merges read different reports: " + string.Join(", ", inputs)
            + ". Two answers over two inputs say nothing about the tool.");

        var written = MergedReports(gate);

        Assert.True(
            written.Count == merges.Count,
            $"{merges.Count} merges write {written.Count} distinct reports. A merge overwriting "
            + "another's report leaves one answer, and the comparison then holds a file against "
            + "itself.");

        Assert.NotEmpty(ComparisonScript(gate));
    }

    /// <summary>
    /// The comparison step exits non-zero when the two merges disagree, and zero
    /// when they agree.
    /// </summary>
    /// <remarks>
    /// The committed script is RUN, against reports this test writes. A reading
    /// of the shell can say the step names both reports; only a run can say it
    /// decides on them. A step that read both files and compared nothing would
    /// satisfy every other property here, and #925 would then pass the gate that
    /// exists to catch it.
    /// <para>
    /// Five cases, and each closes a way the step can be green over nothing.
    /// Two answers that differ only in <c>timestamp</c> AGREE, which is what
    /// keeps the comparison from failing on every run. Two answers that differ
    /// in a count FAIL. The last three are about answers that agree and say
    /// nothing, which a comparison alone passes because equal is equal: two
    /// EMPTY answers, two carrying one total each, and two that repeat one
    /// total and omit another — the last of which a count of records credits
    /// and a count of names refuses.
    /// </para>
    /// <para>
    /// <b>Every incomplete case gives BOTH reports the same content.</b> An
    /// emptied first report and a full second one differ, so the comparison
    /// decides it and the completeness guard never runs — the fixture then
    /// cannot express the state it is named for, which is AGENTS.md
    /// § Testing guidelines, "A fixture that cannot express the state is an
    /// axis that cannot fail". Measured: with one report emptied, deleting the
    /// guard from the step left every test here green.
    /// </para>
    /// <para>
    /// The shell is the runner's: <c>bash -e</c>, which is what GitHub gives a
    /// <c>run:</c> script that names no shell.
    /// <see cref="TheComparison_RunsUnderTheShellThisHarnessUses"/> holds that
    /// nothing in the job names one. A machine without that shell cannot run
    /// the workflow either, so this fails rather than skips — the reason
    /// <c>WorkflowMutationHonestyTests</c> gives for running the aggregate
    /// step's interpreter.
    /// </para>
    /// </remarks>
    [Fact]
    public void TheComparison_FailsWhenTheTwoAnswersDiffer()
    {
        var gate = Gate();
        var step = ComparisonStep(gate);
        var reports = MergedReports(gate);

        Assert.True(reports.Count >= 2, "The comparison needs two reports to hold against each other.");

        var agreeing = RunComparison(gate, step, reports, report => report == reports[0]
            ? CoberturaHeader(44253, 48584, timestamp: 1)
            : CoberturaHeader(44253, 48584, timestamp: 2));

        Assert.True(
            agreeing.Exit == 0,
            "The comparison step fails on two answers that differ only in their timestamp, so it "
            + "fails on every run and says nothing about the merge:\n" + agreeing.Output);

        var differing = RunComparison(gate, step, reports, report => report == reports[0]
            ? CoberturaHeader(44253, 48584, timestamp: 1)
            : CoberturaHeader(44252, 48584, timestamp: 1));

        Assert.True(
            differing.Exit != 0,
            "The comparison step exits 0 on two merges that report different branch totals. That is "
            + "the defect #925 records, and this step is what CI has to catch it with:\n"
            + differing.Output);

        var empty = RunComparison(gate, step, reports, _ => "");

        Assert.True(
            empty.Exit != 0,
            "The comparison step exits 0 on two merged reports that carry no totals at all. Two "
            + "empty answers are equal, so the comparison passes them and the thresholds then "
            + "decide on nothing:\n" + empty.Output);

        var partial = RunComparison(gate, step, reports, _ => PartialCoberturaHeader());

        Assert.True(
            partial.Exit != 0,
            "The comparison step exits 0 on two merged reports that carry one total each. Two "
            + "incomplete answers are equal, so the comparison passes them and the thresholds then "
            + "read an empty rate for every total the report is missing:\n" + partial.Output);

        var repeated = RunComparison(gate, step, reports, _ => RepeatedCoberturaHeader());

        Assert.True(
            repeated.Exit != 0,
            "The comparison step exits 0 on two merged reports that repeat one total and omit "
            + "another. The repeat brings the count back up, so a reading that counts records "
            + "rather than names credits a report that is missing a figure the thresholds read:\n"
            + repeated.Output);
    }

    /// <summary>
    /// Nothing that reaches the coverage gate names a shell, so the shell this
    /// harness runs is the one the runner gives it.
    /// </summary>
    /// <remarks>
    /// <see cref="TheComparison_FailsWhenTheTwoAnswersDiffer"/> runs the step
    /// under <c>bash -e</c>. That is GitHub's default for a <c>run:</c> script
    /// on Linux, and it is a default rather than a fact about the file. Even
    /// <c>shell: bash</c> replaces it, with
    /// <c>bash --noprofile --norc -eo pipefail</c>: under <c>pipefail</c> the
    /// extraction's pipeline fails when its <c>grep</c> matches nothing, so the
    /// harness would measure one shell while the runner ran another.
    /// <para>
    /// <b>The key is searched for, not looked up.</b> A path is a spelling, and
    /// the spellings the schema has are not this reader's to enumerate: a
    /// reader that asks for one credits every file written in another. So the
    /// whole subtree is walked and ANY mapping carrying a <c>shell</c> key
    /// fails, wherever the schema puts it and wherever it puts one next.
    /// </para>
    /// </remarks>
    [Fact]
    public void TheComparison_RunsUnderTheShellThisHarnessUses()
    {
        var gate = Gate();

        var named = ShellKeysUnder(WorkflowYaml.Child(WorkflowYaml.Root(WorkflowPath), "defaults"))
            .Select(_ => "the workflow's defaults")
            .Concat(ShellKeysUnder(gate.Node).Select(_ => $"the '{gate.Name}' job"))
            .ToList();

        Assert.True(
            named.Count == 0,
            "These name a shell for the coverage gate: " + string.Join(", ", named.Distinct(StringComparer.Ordinal))
            + $". The harness runs the comparison step under '{Shell} {ShellOption}', which is what "
            + "the runner gives a script that names none. Teach the harness the new shell, or the "
            + "two measure different things.");
    }

    /// <summary>
    /// Every <c>shell</c> key a subtree carries, at any depth.
    /// </summary>
    /// <remarks>
    /// A search rather than a path, because a path is an enumeration of the
    /// spellings the author knew. The subtree of a job holds its defaults and
    /// its steps, so one walk answers for every scope inside it.
    /// </remarks>
    private static IEnumerable<YamlNode> ShellKeysUnder(YamlNode? subtree) =>
        subtree is null
            ? []
            : subtree.AllNodes
                .OfType<YamlMappingNode>()
                .Where(node => WorkflowYaml.Child(node, "shell") is not null)
                .Select(node => (YamlNode)node);

    /// <summary>
    /// The totals the comparison holds complete are the totals the thresholds
    /// read.
    /// </summary>
    /// <remarks>
    /// The comparison step declares the list once, and the threshold step asks
    /// for each name it needs. Nothing crossed the two, so the list was a
    /// hand-kept set with no owner: dropping <c>lines-covered</c> and
    /// <c>lines-valid</c> from it left every test here green while the gate
    /// stopped noticing a report missing them.
    /// <para>
    /// Both sides come from the workflow and neither from this file. The
    /// declared side is the comparison step's <c>env:</c>; the read side is
    /// every argument the threshold step hands the reader it defines for
    /// pulling one attribute out of the report. A seventh total the thresholds
    /// start reading forces the list to gain it, and a name dropped from the
    /// list fails against the step that still reads it.
    /// </para>
    /// </remarks>
    [Fact]
    public void TheTotalsHeldComplete_AreTheTotalsTheThresholdsRead()
    {
        var gate = Gate();

        var declared = DeclaredTotals(gate);
        var read = TotalsTheThresholdsRead(gate);

        Assert.NotEmpty(declared);
        Assert.NotEmpty(read);

        Assert.True(
            declared.SetEquals(read),
            "The comparison step holds these totals complete: "
            + string.Join(", ", declared.OrderBy(name => name, StringComparer.Ordinal))
            + ". The threshold step reads these: "
            + string.Join(", ", read.OrderBy(name => name, StringComparer.Ordinal))
            + ". A total the thresholds read and the comparison does not count is a total a "
            + "merged report can lose without the gate saying so.");
    }

    /// <summary>
    /// Every figure the gate prints names the tool that counted it.
    /// </summary>
    /// <remarks>
    /// This tool counts a larger population than the merge the gate used before
    /// #925, because it keeps every condition record rather than merging the
    /// conflicting sets away. No figure from before that commit compares with
    /// one after it, and a reader who holds two numbers side by side has no
    /// other way to know. The workflow's own environment carries the two
    /// populations, and
    /// <see cref="EveryThreshold_RecordsTheDerivationItComesFrom"/> reads them.
    /// <para>
    /// The population is every step that READS a merged report, rather than the
    /// threshold step alone. The comparison step reports a figure too, and a
    /// reading bounded to one step credited its anonymous failure message in
    /// silence.
    /// </para>
    /// </remarks>
    [Fact]
    public void EveryFigureTheGatePrints_NamesTheToolThatCountedIt()
    {
        var gate = Gate();
        var tool = ToolCommand(gate);
        var written = MergedReports(gate);

        var reporting = gate.Scripts
            .Where(script => XmlPaths(script).Any(path => written.Contains(path, StringComparer.Ordinal)))
            .ToList();

        Assert.NotEmpty(reporting);

        var summary = reporting
            .SelectMany(Lines)
            .Where(line => line.Contains("GITHUB_STEP_SUMMARY", StringComparison.Ordinal))
            .ToList();

        Assert.NotEmpty(summary);

        Assert.True(
            summary.Exists(line => line.Contains(tool, StringComparison.OrdinalIgnoreCase)),
            "The step summary reports a coverage figure and does not say which tool counted it:\n"
            + string.Join('\n', summary)
            + $"\nThe merge is '{tool}', and a figure from another merge is another population.");

        var failures = reporting
            .SelectMany(Lines)
            .Where(line => line.Contains("::error::", StringComparison.Ordinal))
            .ToList();

        Assert.NotEmpty(failures);

        var anonymous = failures
            .Where(line => !line.Contains(tool, StringComparison.OrdinalIgnoreCase))
            .ToList();

        Assert.True(
            anonymous.Count == 0,
            "A step of the coverage gate reads a merged report and fails without saying which tool "
            + "counted it:\n" + string.Join('\n', anonymous)
            + $"\nThe merge is '{tool}', and its population is not the one an earlier gate reported.");
    }

    /// <summary>
    /// The contributor guide states the thresholds the workflow declares.
    /// </summary>
    /// <remarks>
    /// The guide restates two numbers, and a restated count goes stale in
    /// silence — AGENTS.md § "Cite the test that re-takes a measurement". Both
    /// sides are read: the values from the workflow's environment, the
    /// percentages from the sentence the guide writes them in. The next move of
    /// a threshold therefore reddens here instead of leaving a false sentence
    /// standing.
    /// </remarks>
    [Fact]
    public void TheContributorGuide_StatesTheThresholdsTheWorkflowDeclares()
    {
        var declared = Gate().Thresholds.Values.OrderBy(value => value).ToList();

        var stated = StatedCoverage
            .Matches(TestingDocuments.Text(ContributorGuidePath))
            .Select(match => decimal.Parse(
                match.Groups["percent"].Value, NumberStyles.Number, CultureInfo.InvariantCulture))
            .OrderBy(value => value)
            .ToList();

        Assert.True(
            declared.SequenceEqual(stated),
            $"{ContributorGuidePath} states the coverage thresholds "
            + string.Join(", ", stated) + " and " + WorkflowPath + " declares "
            + string.Join(", ", declared)
            + ". A number a document restates and nothing crosses goes stale in silence.");
    }

    /// <summary>
    /// Every threshold records the derivation it comes from: the tool, the
    /// measurement, and the headroom it keeps below that measurement.
    /// </summary>
    /// <remarks>
    /// A threshold above its own measurement fails the commit it was derived
    /// from. A threshold equal to it fails on the first movement in either
    /// direction, which is what 92.5 against a measured 92.54 was.
    /// <para>
    /// <b>The headroom is asserted, not described.</b> "Below the measurement"
    /// alone admits 90.5 and 80 equally, so it says which numbers are legal and
    /// not which number this is. The comment names the distance it keeps, and
    /// this holds that distance equal to the subtraction.
    /// </para>
    /// <para>
    /// <b>That is agreement, not a bound.</b> A threshold of 80 passes this when
    /// the comment beside it says 11.09 points — and that is the property: the
    /// gap becomes a number somebody wrote down rather than a number that
    /// drifted. Nothing here says how large a gap may be, and a gate that tried
    /// to would be choosing the headroom for every future measurement.
    /// </para>
    /// </remarks>
    [Fact]
    public void EveryThreshold_RecordsTheDerivationItComesFrom()
    {
        var gate = Gate();
        var tool = ToolCommand(gate);
        var text = TestingDocuments.Text(WorkflowPath);

        Assert.NotEmpty(gate.Thresholds);

        foreach (var (name, threshold) in gate.Thresholds.OrderBy(entry => entry.Key, StringComparer.Ordinal))
        {
            var derivation = CommentAbove(text, name);

            Assert.True(
                derivation.Contains(tool, StringComparison.OrdinalIgnoreCase),
                $"{name} carries no note of which tool measured it: \"{derivation}\". The threshold "
                + $"is a threshold on what '{tool}' counts, and the same code under another merge is "
                + "another number.");

            var measured = Measurement.Match(derivation);

            Assert.True(
                measured.Success,
                $"{name} carries no measurement it comes from: \"{derivation}\". Write "
                + "\"Measured <percent>%\" beside the value, so a threshold raised past the code "
                + "that produced it fails here.");

            var percent = decimal.Parse(
                measured.Groups["percent"].Value, NumberStyles.Number, CultureInfo.InvariantCulture);

            Assert.True(
                percent > threshold,
                $"{name} is {threshold}% and the measurement beside it is {percent}%. A threshold at "
                + "or above its own measurement fails the commit it was derived from.");

            var kept = Headroom.Match(derivation);

            Assert.True(
                kept.Success,
                $"{name} names no headroom: \"{derivation}\". The measurement alone says which "
                + "thresholds are legal, not which one this is. Write \"keeps <points> points of "
                + "headroom\" beside the value.");

            var points = decimal.Parse(
                kept.Groups["points"].Value, NumberStyles.Number, CultureInfo.InvariantCulture);

            Assert.True(
                Math.Abs(percent - threshold - points) < 0.005m,
                $"{name} claims {points} points of headroom, and {percent}% less {threshold}% is "
                + $"{percent - threshold}. The distance a threshold keeps is the reason it is that "
                + "number, so the two must agree.");
        }
    }

    /// <summary>
    /// The Trulic source-level report stays a report: the job that writes it
    /// uploads it, and the gate's download leaves it out of the merge (#1275).
    /// </summary>
    /// <remarks>
    /// The C# totals measure the C# sources. Merging the Trulic report into
    /// them made a Trulic line a C# line, and TRULIC3005 now fails the build
    /// that writes the report on any outcome no row takes, so the merge would
    /// only move a number nobody gates on. The report is found by the path
    /// the <c>--report cobertura=</c> option names, not by a job name.
    /// </remarks>
    [Fact]
    public void TheTrulicSourceReport_IsUploaded_AndLeftOutOfTheMerge()
    {
        var written = Jobs().Children.Values
            .SelectMany(job => Scripts(job))
            .SelectMany(script => Regex.Matches(script, @"--report\s+cobertura=(?<path>\S+)").Select(m => m.Groups["path"].Value))
            .Distinct(StringComparer.Ordinal)
            .ToList();
        var report = Assert.Single(written);

        var uploads = Jobs().Children.Values
            .SelectMany(job => WorkflowYaml.Child(job, "steps") is YamlSequenceNode steps ? steps.Children : [])
            .Where(step => WorkflowYaml.Scalar(step, "uses") is { } uses
                && uses.StartsWith("actions/upload-artifact@", StringComparison.Ordinal)
                && WorkflowYaml.Child(step, "with") is { } with
                && WorkflowYaml.Scalar(with, "path") == report)
            .Select(step => WorkflowYaml.Scalar(WorkflowYaml.Child(step, "with")!, "name")!)
            .ToList();
        var artifact = Assert.Single(uploads);

        var patterns = StepsOf(Gate())
            .Where(step => WorkflowYaml.Scalar(step, "uses") is { } uses
                && uses.StartsWith("actions/download-artifact@", StringComparison.Ordinal))
            .Select(step => WorkflowYaml.Child(step, "with") is { } with
                ? WorkflowYaml.Scalar(with, "pattern") ?? WorkflowYaml.Scalar(with, "name") ?? "*"
                : "*")
            .ToList();
        Assert.NotEmpty(patterns);

        static bool Matches(string glob, string name) =>
            Regex.IsMatch(name, "^" + Regex.Escape(glob).Replace("\\*", ".*", StringComparison.Ordinal) + "$");
        var merging = patterns.Where(pattern => Matches(pattern, artifact)).ToList();
        Assert.True(
            merging.Count == 0,
            $"The coverage gate downloads '{artifact}', the Trulic source-level report {report}, "
            + $"through {string.Join(", ", merging)}, so it is merged into the C# totals. "
            + "TRULIC3005 gates that report in the build that writes it (#1275).");
    }

    // ---- the workflow --------------------------------------------------------

    /// <summary>The coverage gate: its scripts and the thresholds it compares against.</summary>
    private sealed record GateJob(
        string Name,
        YamlNode Node,
        IReadOnlyList<string> Scripts,
        IReadOnlyDictionary<string, decimal> Thresholds);

    /// <summary>
    /// The job that decides on coverage, found by what it reads rather than by
    /// its name.
    /// </summary>
    /// <remarks>
    /// A job renamed keeps deciding, and a gate keyed by the old name would then
    /// hold nothing. The job is the one whose commands read a numeric variable
    /// the workflow's environment declares. A second such job fails rather than
    /// letting this pick one.
    /// </remarks>
    private static GateJob Gate()
    {
        var numeric = NumericEnvironment();
        var found = new List<GateJob>();

        foreach (var (key, job) in Jobs().Children)
        {
            var scripts = Scripts(job);
            var read = numeric
                .Where(entry => scripts.Any(script => Reads(script, entry.Key)))
                .ToDictionary(entry => entry.Key, entry => entry.Value, StringComparer.Ordinal);

            if (read.Count > 0)
            {
                found.Add(new GateJob(((YamlScalarNode)key).Value!, job, scripts, read));
            }
        }

        Assert.True(
            found.Count == 1,
            $"{found.Count} jobs of {WorkflowPath} read a numeric variable from the workflow's "
            + "environment: " + string.Join(", ", found.Select(job => job.Name))
            + ". This gate reads the one that decides on coverage, and it cannot choose between two.");

        return found[0];
    }

    private static YamlMappingNode Jobs() =>
        (YamlMappingNode)WorkflowYaml.Child(WorkflowYaml.Root(WorkflowPath), "jobs")!;

    /// <summary>Every <c>run:</c> script a job's steps carry, in order.</summary>
    private static List<string> Scripts(YamlNode job) =>
        WorkflowYaml.Child(job, "steps") is YamlSequenceNode steps
            ? steps.Children.Select(step => WorkflowYaml.Scalar(step, "run")).OfType<string>().ToList()
            : [];

    /// <summary>
    /// Every value the workflow's own environment holds that reads as a number.
    /// </summary>
    /// <remarks>
    /// The population is the environment rather than a list of names, so a
    /// second threshold added beside these two is held to the same rules. A numeric
    /// variable that is not a threshold pays for that by needing a derivation
    /// comment, which is the safe direction: the alternative credits a threshold
    /// nobody wrote down.
    /// </remarks>
    private static Dictionary<string, decimal> NumericEnvironment()
    {
        var values = new Dictionary<string, decimal>(StringComparer.Ordinal);

        if (WorkflowYaml.Child(WorkflowYaml.Root(WorkflowPath), "env") is not YamlMappingNode environment)
        {
            return values;
        }

        foreach (var (key, value) in environment.Children)
        {
            if (key is YamlScalarNode { Value: { } name }
                && value is YamlScalarNode { Value: { } text }
                && decimal.TryParse(text, NumberStyles.Number, CultureInfo.InvariantCulture, out var number))
            {
                values[name] = number;
            }
        }

        return values;
    }

    /// <summary>Whether a script reads a variable, in either spelling the shell has.</summary>
    /// <remarks>
    /// The bare spelling ends at an identifier boundary, which is where the
    /// shell ends a name. Without it <c>$MIN_LINE_COVERAGE_OLD</c> reads as
    /// <c>MIN_LINE_COVERAGE</c>, and a job that reads neither threshold becomes
    /// the coverage gate.
    /// </remarks>
    private static bool Reads(string script, string name) =>
        ShellScript.Commands(script)
            .Any(command => Regex.IsMatch(
                command,
                @"\$(?:\{" + Regex.Escape(name) + @"\}|" + Regex.Escape(name) + @"(?![A-Za-z0-9_]))"));

    /// <summary>
    /// The one step that reads every merged report: the comparison between the
    /// two merges.
    /// </summary>
    private static YamlMappingNode ComparisonStep(GateJob gate)
    {
        var written = MergedReports(gate);

        var steps = StepsOf(gate)
            .Where(step => WorkflowYaml.Scalar(step, "run") is { } run
                && written.All(path => XmlPaths(run).Contains(path, StringComparer.Ordinal)))
            .ToList();

        Assert.True(
            steps.Count == 1,
            $"{steps.Count} steps of the '{gate.Name}' job read every merged report: "
            + string.Join(", ", written) + ". One step holds the two answers against each other, "
            + "and a second one leaves which of them decides an open question.");

        return steps[0];
    }

    private static string ComparisonScript(GateJob gate) =>
        WorkflowYaml.Scalar(ComparisonStep(gate), "run")!;

    private static List<YamlMappingNode> StepsOf(GateJob gate) =>
        WorkflowYaml.Child(gate.Node, "steps") is YamlSequenceNode steps
            ? steps.Children.OfType<YamlMappingNode>().ToList()
            : [];

    /// <summary>
    /// The environment the runner gives a step's script: the workflow's, then
    /// the job's, then the step's own.
    /// </summary>
    /// <remarks>
    /// A harness that runs the script under one scope runs a different script.
    /// The runner layers all three and the innermost wins, so a threshold this
    /// job takes from the workflow scope is as much part of the script's
    /// environment as the step's own list of totals.
    /// <para>
    /// <b>A value this reader cannot resolve is refused when the script reads
    /// it, and dropped when it does not.</b> The workflow scope carries
    /// <c>${{ github.workspace }}</c>, which the runner substitutes and this
    /// cannot. Passing it through would hand the shell a literal expression;
    /// failing on it would refuse a value no script here touches. So the name
    /// decides: unread, it is not the harness's business.
    /// </para>
    /// </remarks>
    private static Dictionary<string, string> EnvironmentFor(
        GateJob gate, YamlMappingNode step, string script)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);

        var scopes = new (string Where, YamlNode? Node)[]
        {
            ("the workflow", WorkflowYaml.Child(WorkflowYaml.Root(WorkflowPath), "env")),
            ($"the '{gate.Name}' job", WorkflowYaml.Child(gate.Node, "env")),
            ("the comparison step", WorkflowYaml.Child(step, "env")),
        };

        foreach (var (where, node) in scopes)
        {
            if (node is not YamlMappingNode declared) continue;

            foreach (var (key, value) in declared.Children)
            {
                Assert.True(
                    key is YamlScalarNode { Value: not null },
                    $"{where} declares an environment name this reader cannot read.");

                var name = ((YamlScalarNode)key).Value!;
                var text = value is YamlScalarNode { Value: not null } scalar ? scalar.Value : null;

                if (text is null || text.Contains("${{", StringComparison.Ordinal))
                {
                    Assert.False(
                        Reads(script, name),
                        $"{where} declares '{name}' as a value this harness cannot give its shell, "
                        + "and the comparison step reads it. The runner substitutes it and this "
                        + "does not, so the two would run different scripts. Spell it plainly, or "
                        + "teach this reader the expression.");

                    continue;
                }

                values[name] = text;
            }
        }

        return values;
    }

    /// <summary>
    /// The totals the comparison step declares it holds complete: the names in
    /// the alternation its environment carries.
    /// </summary>
    private static HashSet<string> DeclaredTotals(GateJob gate)
    {
        var step = ComparisonStep(gate);
        var script = WorkflowYaml.Scalar(step, "run")!;

        var lists = EnvironmentFor(gate, step, script)
            .Where(entry => Reads(script, entry.Key))
            .Select(entry => entry.Value)
            .Where(value => value.Contains('|', StringComparison.Ordinal))
            .ToList();

        Assert.True(
            lists.Count == 1,
            $"{lists.Count} values the comparison step reads look like a list of totals. This gate "
            + "crosses that list against the totals the thresholds read, and it cannot choose "
            + "between two.");

        return lists[0].Split('|', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal);
    }

    /// <summary>
    /// The totals the threshold step reads: every argument it hands the reader
    /// it defines for pulling one attribute out of the merged report.
    /// </summary>
    /// <remarks>
    /// Read from the step's own text rather than kept here, because a list kept
    /// here is a third copy of the same set and the two that already exist are
    /// what this crossing is for.
    /// </remarks>
    private static HashSet<string> TotalsTheThresholdsRead(GateJob gate)
    {
        var script = ThresholdScript(gate);

        var defined = Regex.Matches(script, @"(?<name>\w+)\s*\(\s*\)\s*\{")
            .Select(match => match.Groups["name"].Value)
            .ToHashSet(StringComparer.Ordinal);

        Assert.True(
            defined.Count == 1,
            $"The threshold step defines {defined.Count} shell functions: "
            + string.Join(", ", defined.OrderBy(name => name, StringComparer.Ordinal))
            + ". This reading takes the totals from the arguments of the one that reads an "
            + "attribute, and it cannot choose between two.");

        return Regex.Matches(script, @"\$\(\s*" + Regex.Escape(defined.Single()) + @"\s+(?<total>[A-Za-z][\w-]*)\s*\)")
            .Select(match => match.Groups["total"].Value)
            .ToHashSet(StringComparer.Ordinal);
    }

    /// <summary>The one script that compares a figure against a threshold.</summary>
    private static string ThresholdScript(GateJob gate)
    {
        var scripts = gate.Scripts
            .Where(script => gate.Thresholds.Keys.Any(name => Reads(script, name)))
            .ToList();

        Assert.True(
            scripts.Count == 1,
            $"{scripts.Count} steps of the '{gate.Name}' job read a coverage threshold. This gate reads "
            + "the one that reports the figure, and it cannot choose between two.");

        return scripts[0];
    }

    // ---- the tool ------------------------------------------------------------

    /// <summary>A tool the job installs, and the version it pins.</summary>
    private sealed record Installed(string Package, string? Version);

    private static List<Installed> Installations(IEnumerable<string> scripts)
    {
        var installs = new List<Installed>();

        foreach (var words in Commands(scripts))
        {
            var at = InstallVerb(words);
            if (at < 0) continue;

            string? package = null;
            string? version = null;

            for (var index = at + 1; index < words.Count; index++)
            {
                var word = words[index];

                if (word.StartsWith("--version=", StringComparison.Ordinal))
                {
                    version = word["--version=".Length..];
                }
                else if (string.Equals(word, "--version", StringComparison.Ordinal))
                {
                    version = index + 1 < words.Count ? words[index + 1] : null;
                    index++;
                }
                else if (!word.StartsWith('-'))
                {
                    package ??= word;
                }
            }

            if (package is not null)
            {
                installs.Add(new Installed(package, version));
            }
        }

        return installs;
    }

    /// <summary>Where <c>dotnet tool install</c> ends in a command's words.</summary>
    private static int InstallVerb(List<string> words)
    {
        for (var index = 0; index + 2 < words.Count; index++)
        {
            if (words[index] == "dotnet" && words[index + 1] == "tool" && words[index + 2] == "install")
            {
                return index + 2;
            }
        }

        return -1;
    }

    /// <summary>
    /// The word that runs the installed tool. A dotnet tool's command is a
    /// segment of its package name, so the name the job installs answers this
    /// rather than a spelling kept here.
    /// </summary>
    private static string ToolCommand(GateJob gate)
    {
        var merges = Merges(gate);
        Assert.NotEmpty(merges);
        return merges[0][0] == "dotnet" ? merges[0][1] : merges[0][0];
    }

    /// <summary>Every command of the job that runs the installed tool.</summary>
    private static List<List<string>> Merges(GateJob gate)
    {
        var installed = Installations(gate.Scripts);
        Assert.NotEmpty(installed);

        var segments = installed
            .SelectMany(tool => tool.Package.Split('-'))
            .Where(segment => segment.Length > 0 && segment != "dotnet")
            .Concat(installed.Select(tool => tool.Package))
            .ToHashSet(StringComparer.Ordinal);

        var invocations = new List<List<string>>();

        foreach (var words in Commands(gate.Scripts))
        {
            if (InstallVerb(words) >= 0) continue;

            var command = words[0] == "dotnet" && words.Count > 1 ? words[1] : words[0];

            if (segments.Contains(command))
            {
                invocations.Add(words);
            }
        }

        return invocations;
    }

    /// <summary>The reports the merges write: one per target directory.</summary>
    private static List<string> MergedReports(GateJob gate)
    {
        var reports = new List<string>();

        foreach (var words in Merges(gate))
        {
            var target = Option(words, "-targetdir");

            Assert.True(
                target is not null,
                "A merge names no target directory: " + string.Join(' ', words)
                + ". The report it writes is then a path this gate cannot follow.");

            var types = Option(words, "-reporttypes");

            Assert.True(
                types is not null && types.Contains("Cobertura", StringComparison.Ordinal),
                "A merge writes '" + (types ?? "no report type") + "'. The gate reads Cobertura "
                + "totals, and no other report type carries them.");

            reports.Add(target + "/" + CoberturaFileName);
        }

        return reports.Distinct(StringComparer.Ordinal).ToList();
    }

    /// <summary>One <c>-name:value</c> option of a command.</summary>
    private static string? Option(IEnumerable<string> words, string name) =>
        words
            .Select(word => word.Trim('"', '\''))
            .Where(word => word.StartsWith(name + ":", StringComparison.Ordinal))
            .Select(word => word[(name.Length + 1)..].Trim('"', '\''))
            .FirstOrDefault();

    // ---- running the committed step ------------------------------------------

    /// <summary>What one run of a workflow script left behind.</summary>
    private sealed record Run(int Exit, string Output);

    /// <summary>
    /// Runs the committed script in a directory holding the reports the caller
    /// writes for it.
    /// </summary>
    /// <remarks>
    /// The script and the environment are the step's own, so this gate and the
    /// job cannot disagree about what runs. The reports are the paths the merges
    /// write, so a renamed target directory moves the fixture with the step.
    /// </remarks>
    private static Run RunComparison(
        GateJob gate, YamlMappingNode step, IEnumerable<string> reports, Func<string, string> content)
    {
        var script = WorkflowYaml.Scalar(step, "run")!;
        var work = Directory.CreateTempSubdirectory("trulic-coverage-merge-");

        try
        {
            foreach (var report in reports)
            {
                var path = Path.Combine(work.FullName, report.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, content(report));
            }

            var start = new ProcessStartInfo(BashExecutable(), ShellOption)
            {
                WorkingDirectory = work.FullName,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            };

            foreach (var (name, value) in EnvironmentFor(gate, step, script))
            {
                start.Environment[name] = value;
            }

            using var process = Process.Start(start)
                ?? throw new InvalidOperationException(
                    $"could not start '{Shell} {ShellOption}'. The workflow runs this step in that "
                    + "shell, so a machine without it cannot run the job either.");

            var output = process.StandardOutput.ReadToEndAsync();
            var errors = process.StandardError.ReadToEndAsync();
            try
            {
                process.StandardInput.Write(script);
                process.StandardInput.Close();
                Assert.True(process.WaitForExit((int)ScriptTimeout.TotalMilliseconds),
                    $"The comparison step did not finish within {ScriptTimeout.TotalSeconds}s.");
                return new Run(process.ExitCode, output.Result + errors.Result);
            }
            finally
            {
                if (!process.HasExited) process.Kill(entireProcessTree: true);
                process.WaitForExit();
                Task.WaitAll(output, errors);
            }
        }
        finally
        {
            work.Delete(recursive: true);
        }
    }

    private static string BashExecutable()
    {
        if (!OperatingSystem.IsWindows()) return Shell;
        foreach (var directory in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
        {
            if (!File.Exists(Path.Combine(directory, "git.exe"))) continue;
            var bash = Path.GetFullPath(Path.Combine(directory, "..", "bin", "bash.exe"));
            if (File.Exists(bash)) return bash;
        }
        throw new InvalidOperationException("The workflow tests require Git for Windows with Bash on PATH.");
    }

    /// <summary>
    /// A Cobertura report carrying only the header the gate reads.
    /// </summary>
    /// <remarks>
    /// The attribute names and the doctype are the merge tool's own, taken from
    /// its output: the doctype is here because the reading must not mistake it
    /// for the element, and <c>timestamp</c> because the comparison must ignore
    /// it.
    /// </remarks>
    private static string CoberturaHeader(int branchesCovered, int branchesValid, int timestamp) =>
        "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n"
        + "<!DOCTYPE coverage SYSTEM \"http://cobertura.sourceforge.net/xml/coverage-04.dtd\">\n"
        + "<coverage line-rate=\"0.9759173261822225\" branch-rate=\"0.9108554256545365\" "
        + "lines-covered=\"149208\" lines-valid=\"152890\" "
        + $"branches-covered=\"{branchesCovered}\" branches-valid=\"{branchesValid}\" "
        + $"complexity=\"53403\" version=\"0\" timestamp=\"{timestamp}\">\n"
        + "  <packages />\n"
        + "</coverage>\n";

    /// <summary>
    /// A Cobertura report carrying one of the totals the gate reads.
    /// </summary>
    /// <remarks>
    /// An answer can be incomplete without being empty, and two incomplete
    /// answers are equal. This is the fixture for that state.
    /// </remarks>
    private static string PartialCoberturaHeader() =>
        "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n"
        + "<coverage line-rate=\"0.9759173261822225\" version=\"0\" timestamp=\"1\">\n"
        + "  <packages />\n"
        + "</coverage>\n";

    /// <summary>
    /// A Cobertura report that repeats one total and omits another, so it
    /// carries as many records as a whole one.
    /// </summary>
    /// <remarks>
    /// This is the state a count of RECORDS cannot see and a count of NAMES
    /// can: <c>branches-valid</c> is missing and <c>line-rate</c> arrives
    /// twice, so the thresholds would divide by an empty denominator while the
    /// answer looked complete.
    /// </remarks>
    private static string RepeatedCoberturaHeader() =>
        "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n"
        + "<coverage line-rate=\"0.9759173261822225\" line-rate=\"0.9759173261822225\" "
        + "branch-rate=\"0.9108554256545365\" lines-covered=\"149208\" lines-valid=\"152890\" "
        + "branches-covered=\"44253\" version=\"0\" timestamp=\"1\">\n"
        + "  <packages />\n"
        + "</coverage>\n";

    // ---- the text ------------------------------------------------------------

    /// <summary>
    /// Every report file a script names. A word carrying an option prefix is
    /// left out: that is the merge naming its own input, not a gate reading a
    /// total.
    /// </summary>
    private static List<string> XmlPaths(string script) =>
        Commands([script])
            .SelectMany(words => words)
            .Where(word => !word.Contains(':', StringComparison.Ordinal))
            .Select(word => word.Contains('=', StringComparison.Ordinal)
                ? word[(word.LastIndexOf('=') + 1)..]
                : word)
            .Select(word => word.Trim('"', '\'', '(', ')', ';'))
            .Where(word => word.EndsWith(".xml", StringComparison.Ordinal))
            .Distinct(StringComparer.Ordinal)
            .ToList();

    private static IEnumerable<List<string>> Commands(IEnumerable<string> scripts) =>
        scripts
            .SelectMany(ShellScript.Commands)
            .Select(ShellScript.Words)
            .Where(words => words.Count > 0);

    private static IEnumerable<string> Lines(string script) =>
        script.Split('\n').Select(line => line.Trim()).Where(line => line.Length > 0);

    /// <summary>
    /// The comment block a value carries: the run of comment lines directly
    /// above it, joined.
    /// </summary>
    /// <remarks>
    /// Read from the file's text rather than from the parsed document, because
    /// a comment is not YAML data. The derivation lives beside the value it
    /// derives, so a value moved without its comment arrives with none.
    /// </remarks>
    private static string CommentAbove(string text, string key)
    {
        var lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        var at = Array.FindIndex(lines, line => Regex.IsMatch(line, @"^\s*" + Regex.Escape(key) + @"\s*:"));

        Assert.True(at >= 0, $"{WorkflowPath} declares no '{key}', and this gate read one from it.");

        var block = new List<string>();

        for (var index = at - 1; index >= 0; index--)
        {
            var line = lines[index].Trim();
            if (!line.StartsWith('#')) break;
            block.Insert(0, line.TrimStart('#').Trim());
        }

        return string.Join(' ', block);
    }
}
