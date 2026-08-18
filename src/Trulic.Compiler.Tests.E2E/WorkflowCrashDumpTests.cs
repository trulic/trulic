using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// Fails when a job runs <c>dotnet test</c> under an enabled crash-dump setting
/// but cannot write or keep the dump. <c>DOTNET_DbgEnableMiniDump</c> has
/// workflow scope, so a job that misses the mitigation crashes with no stack
/// (#524, #806). The gate derives the job set from the workflow file.
/// A new <c>dotnet test</c> job crosses it with no edit here.
/// </summary>
public class WorkflowCrashDumpTests
{
    private const string CompleteJob = """
        env:
          DOTNET_DbgEnableMiniDump: '1'
          DOTNET_DbgMiniDumpName: '${{ github.workspace }}/dumps/coredump.%p.dmp'

        jobs:
          suites:
            runs-on: ubuntu-latest
            steps:
              - name: Create crash-dump directory
                run: mkdir -p dumps

              - name: Unit Tests
                run: dotnet test src/A/A.csproj --no-build -c Release

              - name: Upload crash dumps
                if: failure()
                uses: actions/upload-artifact@v4
                with:
                  name: crash-dumps
                  path: |
                    dumps/**
                    **/*.dmp
        """;

    private const string NoCreate =
        "ci.yml job 'suites' runs `dotnet test`, but it does not create dumps/ "
        + "unconditionally before the first test step";

    private const string NoUpload =
        "ci.yml job 'suites' runs `dotnet test`, but it does not upload dumps/ "
        + "after the last test step, on failure";

    private static string Report(string yaml) =>
        WorkflowCrashDumps.UncoveredJobReport([("ci.yml", yaml)]);

    private static string CommittedWorkflow() =>
        File.ReadAllText(Path.Combine(GoldenFile.RepoRoot(), ".github", "workflows", "dotnet-tests.yml"));

    /// <summary>
    /// Each member of the reader that matches text or reads a node. Each row
    /// names the tests that pin what it understands and what it refuses.
    /// </summary>
    /// <remarks>
    /// The left side is checked against the reader's source. This table can
    /// therefore neither omit a member nor keep a stale one.
    /// </remarks>
    private static readonly Dictionary<string, string[]> PinnedRows = new(StringComparer.Ordinal)
    {
        ["BeforeTheTest"] =
            ["ACreateInTheTestStepsOwnScript_IsAccepted", "ACreateAfterTheTestInTheSameScript_IsReported"],
        ["Calls"] =
            ["AnUploadThatRunsAfterAFailedStep_IsAccepted", "AnUploadThatSkipsFailedRuns_IsReported"],
        ["CreatesIn"] =
            ["ARootedCreatePathSurvivesAWorkingDirectory", "AnotherCommandThatMakesTheDirectory_IsReported"],
        ["DefaultWorkingDirectory"] =
            ["WorkflowWorkingDirectory_MovesTheCreateAndIsReported",
             "JobWorkingDirectoryBelowSteps_MovesTheCreateAndIsReported"],
        ["DirectoryOf"] =
            ["DumpDirectory_ComesFromTheConfiguredDumpName", "ADumpNameWithNoDirectory_IsReported"],
        ["IsWorkspaceRoot"] =
            ["AWorkingDirectoryThatAscends_MovesTheCreateAndIsReported",
             "AnUnknownWorkingDirectoryExpression_IsReported"],
        ["JoinContinuations"] =
            ["ABackslashContinuationDoesNotHideTheCommand"],
        ["Map"] =
            ["AnUploadPathInAnUnreadableShape_IsReported"],
        ["NamesTheDumpDirectory"] =
            ["AnUploadThatNamesTheDumpDirectory_IsAccepted",
             "AnUploadOfADirectoryThatIsNotTheDumpDirectory_IsReported"],
        ["Negates"] =
            ["AnUploadThatRunsAfterAFailedStep_IsAccepted", "AnUploadThatSkipsFailedRuns_IsReported"],
        ["Normalize"] =
            ["ACreateNamingTheCurrentDirectory_IsAccepted",
             "AWorkingDirectoryThatAscends_MovesTheCreateAndIsReported"],
        ["OneLine"] =
            ["AWorkflowThatIsNotValidYaml_IsReportedByName"],
        ["Parse"] =
            ["CommittedWorkflow_ParsesEveryJobItDeclares", "AWorkflowThatIsNotValidYaml_IsReportedByName"],
        ["ReadSteps"] =
            ["ABareDashListItemIsStillAStep", "AJobWhoseStepsAreNotASequence_IsNotGated"],
        ["RunsAfterAFailedStep"] =
            ["AnUploadWithNoCondition_IsReported", "AnUploadThatSkipsFailedRuns_IsReported"],
        ["RunsDotnetTest"] =
            ["ProseThatNamesTheCommandDoesNotEnterTheJobSet", "AScriptFileHidesTheCommand_AndTheJobIsNotGated"],
        ["Scalar"] =
            ["AnUploadPathWrittenAsASequence_IsRead", "AnUploadPathInAnUnreadableShape_IsReported"],
        ["UploadsDumps"] =
            ["MissingUploadStep_IsReported", "AnUploadOfADirectoryThatIsNotTheDumpDirectory_IsReported"],
        ["WithoutShellComments"] =
            ["AShellCommentDoesNotCreateTheDirectory", "AHashInsideQuotes_DoesNotHideTheCreate"],
    };

    private static string ReaderSource() =>
        File.ReadAllText(Path.Combine(
            GoldenFile.RepoRoot(), "src", "Trulic.Compiler.Tests.E2E", "WorkflowCrashDumps.cs"));

    /// <summary>
    /// The enumeration is derived from the reader, not written beside it. A new
    /// matcher must be pinned, and a row for a matcher that is gone must go.
    /// </summary>
    [Fact]
    public void EveryMatcherInTheReaderHasAPinnedRow()
    {
        var matchers = WorkflowReaderSurface.MatchingMembers(ReaderSource());

        var unpinned = matchers.Where(name => !PinnedRows.ContainsKey(name)).ToList();
        Assert.True(
            unpinned.Count == 0,
            "These members of the reader match text or read a node, and no row pins them: "
                + string.Join(", ", unpinned)
                + ". Add a row to PinnedRows naming the tests that pin what each one "
                + "understands and what it refuses.");

        var stale = PinnedRows.Keys.Where(name => !matchers.Contains(name)).ToList();
        Assert.True(
            stale.Count == 0,
            "These rows name a member the reader no longer has: " + string.Join(", ", stale)
                + ". Remove the row, or restore the member.");
    }

    /// <summary>
    /// A row that names a test which does not exist pins nothing.
    /// </summary>
    [Fact]
    public void EveryPinnedRowNamesTestsThatExist()
    {
        var declared = typeof(WorkflowCrashDumpTests)
            .GetMethods()
            .Select(method => method.Name)
            .ToHashSet(StringComparer.Ordinal);

        var missing = PinnedRows
            .SelectMany(row => row.Value.Select(test => (row.Key, test)))
            .Where(entry => !declared.Contains(entry.test))
            .Select(entry => entry.Key + " -> " + entry.test)
            .ToList();

        Assert.True(
            missing.Count == 0,
            "These rows name a test this class does not declare: " + string.Join(", ", missing));
    }

    // ---- The committed workflows ---------------------------------------------

    [Fact]
    public void CommittedWorkflows_EveryDotnetTestJobCanProduceACrashDump()
    {
        var workflows = WorkflowCrashDumps.ReadWorkflows(GoldenFile.RepoRoot());

        var report = WorkflowCrashDumps.UncoveredJobReport(workflows);

        Assert.True(
            report.Length == 0,
            "A job runs `dotnet test` under an enabled crash-dump setting, but it cannot "
                + "produce a dump. Add the crash-dump directory step and the on-failure "
                + "upload step to each job below.\n" + report);
    }

    [Fact]
    public void CommittedWorkflows_GiveTheGateAtLeastOneJobToCheck()
    {
        var gated = WorkflowCrashDumps.GatedJobs(WorkflowCrashDumps.ReadWorkflows(GoldenFile.RepoRoot()));

        Assert.True(
            gated.Count > 0,
            "No workflow enables crash dumps over a `dotnet test` job, so the gate above "
                + "asserts nothing. Restore the crash-dump env block, or delete both tests.");
    }

    /// <summary>
    /// Pins the parse, not the rule. A job the reader silently drops leaves the
    /// rule green, so the reader must name every job the file declares.
    /// </summary>
    [Fact]
    public void CommittedWorkflow_ParsesEveryJobItDeclares()
    {
        string[] expected =
            ["suites", "timezone", "verification", "test", "benchmark-smoke", "no-solver-probe"];

        var actual = WorkflowCrashDumps.JobNames(CommittedWorkflow());

        Assert.True(
            expected.SequenceEqual(actual, StringComparer.Ordinal),
            "dotnet-tests.yml no longer declares the job list this test pins. Add or remove the "
                + "job name here when you add or remove a job.\n"
                + "pinned: " + string.Join(", ", expected) + "\n"
                + "parsed: " + string.Join(", ", actual));
    }

    /// <summary>
    /// A whole-corpus guard goes coarse as workflows are added: one file alone
    /// keeps it green. This one asks the question of each file.
    /// </summary>
    [Fact]
    public void EveryWorkflowThatNamesTheSwitch_ContributesAGatedJob()
    {
        var workflows = WorkflowCrashDumps.ReadWorkflows(GoldenFile.RepoRoot());
        var naming = workflows.Where(entry => WorkflowCrashDumps.NamesTheCrashDumpSwitch(entry.Yaml)).ToList();

        Assert.NotEmpty(naming);

        foreach (var entry in naming)
        {
            Assert.True(
                WorkflowCrashDumps.GatedJobs([entry]).Count > 0,
                entry.Workflow + " names the crash-dump switch, but the gate reads no `dotnet test` "
                    + "job in it. The gate stopped checking that file.");
        }
    }

    // ---- The dump directory --------------------------------------------------

    [Fact]
    public void CompleteJob_IsNotReported()
    {
        Assert.Equal("", Report(CompleteJob));
    }

    [Fact]
    public void DumpDirectory_ComesFromTheConfiguredDumpName()
    {
        Assert.Equal("dumps", WorkflowCrashDumps.DumpDirectory(CompleteJob));

        var renamed = CompleteJob.Replace(
            "/dumps/coredump.%p.dmp", "/crash/native/coredump.%p.dmp", StringComparison.Ordinal);

        Assert.Equal("crash/native", WorkflowCrashDumps.DumpDirectory(renamed));
    }

    [Fact]
    public void DumpDirectory_IsNull_WhenTheWorkflowKeepsCrashDumpsOff()
    {
        var disabled = CompleteJob.Replace(
            "DOTNET_DbgEnableMiniDump: '1'", "DOTNET_DbgEnableMiniDump: '0'", StringComparison.Ordinal);

        Assert.Null(WorkflowCrashDumps.DumpDirectory(disabled));

        var absent = """
            jobs:
              suites:
                steps:
                  - run: dotnet test src/A/A.csproj
            """;

        Assert.Null(WorkflowCrashDumps.DumpDirectory(absent));
    }

    /// <summary>
    /// The rule that makes the mitigation self-maintaining. A new workflow that
    /// runs tests and omits the env block is caught, not silently skipped.
    /// </summary>
    [Fact]
    public void AWorkflowThatRunsTestsWithoutCrashDumps_IsReported()
    {
        var absent = """
            jobs:
              suites:
                steps:
                  - run: dotnet test src/A/A.csproj
            """;

        Assert.Equal(
            "ci.yml job 'suites' runs `dotnet test`, but the workflow does not enable crash dumps",
            Report(absent));

        var disabled = CompleteJob.Replace(
            "DOTNET_DbgEnableMiniDump: '1'", "DOTNET_DbgEnableMiniDump: '0'", StringComparison.Ordinal);

        Assert.Equal(
            "ci.yml job 'suites' runs `dotnet test`, but the workflow does not enable crash dumps",
            Report(disabled));
    }

    [Fact]
    public void ADumpNameWithNoDirectory_IsReported()
    {
        var yaml = CompleteJob.Replace(
            "'${{ github.workspace }}/dumps/coredump.%p.dmp'", "'coredump.%p.dmp'", StringComparison.Ordinal);

        Assert.Equal(
            "ci.yml job 'suites' runs `dotnet test`, but DOTNET_DbgMiniDumpName "
                + "does not resolve to a directory",
            Report(yaml));
    }

    /// <summary>
    /// GitHub reads defaults at the workflow, the job and the step. A create
    /// moved by any of the three lands outside the dump path.
    /// </summary>
    [Fact]
    public void WorkflowWorkingDirectory_MovesTheCreateAndIsReported()
    {
        var yaml = CompleteJob.Replace(
            "jobs:\n", "defaults:\n  run:\n    working-directory: src\n\njobs:\n", StringComparison.Ordinal);

        Assert.Equal(NoCreate, Report(yaml));
    }

    /// <summary>
    /// YAML key order carries no meaning, so defaults below steps still apply.
    /// </summary>
    [Fact]
    public void JobWorkingDirectoryBelowSteps_MovesTheCreateAndIsReported()
    {
        var yaml = CompleteJob + """

            defaults:
              run:
                working-directory: src
        """;

        Assert.Equal(NoCreate, Report(yaml));
    }

    // ---- Presence is not reachability ----------------------------------------

    [Fact]
    public void CreateAfterTheTestStep_IsReported()
    {
        var yaml = """
            env:
              DOTNET_DbgEnableMiniDump: '1'
              DOTNET_DbgMiniDumpName: '${{ github.workspace }}/dumps/coredump.%p.dmp'

            jobs:
              suites:
                steps:
                  - name: Unit Tests
                    run: dotnet test src/A/A.csproj

                  - name: Create crash-dump directory
                    run: mkdir -p dumps

                  - name: Upload crash dumps
                    if: failure()
                    uses: actions/upload-artifact@v4
                    with:
                      path: dumps/**
            """;

        Assert.Equal(NoCreate, Report(yaml));
    }

    [Fact]
    public void ConditionalCreate_IsReported()
    {
        var yaml = CompleteJob.Replace(
            "      - name: Create crash-dump directory\n        run: mkdir -p dumps",
            "      - name: Create crash-dump directory\n        if: runner.os == 'Windows'\n        run: mkdir -p dumps",
            StringComparison.Ordinal);

        Assert.Equal(NoCreate, Report(yaml));
    }

    [Fact]
    public void JobWorkingDirectory_MovesTheCreateAndIsReported()
    {
        var yaml = CompleteJob.Replace(
            "    runs-on: ubuntu-latest\n",
            "    runs-on: ubuntu-latest\n    defaults:\n      run:\n        working-directory: src\n",
            StringComparison.Ordinal);

        Assert.Equal(NoCreate, Report(yaml));
    }

    [Fact]
    public void StepWorkingDirectory_MovesTheCreateAndIsReported()
    {
        var yaml = CompleteJob.Replace(
            "        run: mkdir -p dumps",
            "        working-directory: src\n        run: mkdir -p dumps",
            StringComparison.Ordinal);

        Assert.Equal(NoCreate, Report(yaml));
    }

    /// <summary>
    /// An ascent is not the workspace root. A create under it lands outside the
    /// workspace, while the dump path still points inside.
    /// </summary>
    [Fact]
    public void AWorkingDirectoryThatAscends_MovesTheCreateAndIsReported()
    {
        var yaml = CompleteJob.Replace(
            "    runs-on: ubuntu-latest\n",
            "    runs-on: ubuntu-latest\n    defaults:\n      run:\n        working-directory: \"..\"\n",
            StringComparison.Ordinal);

        Assert.Equal(NoCreate, Report(yaml));
    }

    /// <summary>
    /// A trailing dot segment names the same directory, so it must be accepted.
    /// </summary>
    [Fact]
    public void ACreateNamingTheCurrentDirectory_IsAccepted()
    {
        var yaml = CompleteJob.Replace(
            "        run: mkdir -p dumps",
            "        run: mkdir -p dumps/.",
            StringComparison.Ordinal);

        Assert.Equal("", Report(yaml));
    }

    [Fact]
    public void ARootedCreatePathSurvivesAWorkingDirectory()
    {
        var yaml = CompleteJob.Replace(
            "        run: mkdir -p dumps",
            "        working-directory: src\n        run: mkdir -p \"${{ github.workspace }}/dumps\"",
            StringComparison.Ordinal);

        Assert.Equal("", Report(yaml));
    }

    /// <summary>
    /// Only the workspace expression is the workspace. Any other expression is
    /// a path the gate cannot resolve, so it must refuse rather than guess.
    /// </summary>
    [Fact]
    public void AnUnknownWorkingDirectoryExpression_IsReported()
    {
        var yaml = CompleteJob.Replace(
            "    runs-on: ubuntu-latest\n",
            "    runs-on: ubuntu-latest\n    defaults:\n      run:\n"
                + "        working-directory: ${{ matrix.workdir }}\n",
            StringComparison.Ordinal);

        Assert.Equal(NoCreate, Report(yaml));
    }

    [Fact]
    public void ACreatePathBuiltFromAnUnknownExpression_IsReported()
    {
        var yaml = CompleteJob.Replace(
            "        run: mkdir -p dumps",
            "        working-directory: src\n        run: mkdir -p \"${{ matrix.dir }}/dumps\"",
            StringComparison.Ordinal);

        Assert.Equal(NoCreate, Report(yaml));
    }

    /// <summary>
    /// An expression carrying a brace is still an expression. The gate cannot
    /// resolve it, so it must refuse rather than compare the literal text.
    /// </summary>
    [Fact]
    public void ABraceBearingExpressionIsStillUnresolved()
    {
        var yaml = CompleteJob
            .Replace(
                "'${{ github.workspace }}/dumps/coredump.%p.dmp'",
                "\"${{hashFiles(format({0},x))}}/dumps/coredump.%p.dmp\"",
                StringComparison.Ordinal)
            .Replace(
                "        run: mkdir -p dumps",
                "        run: mkdir -p ${{hashFiles(format({0},x))}}/dumps",
                StringComparison.Ordinal);

        Assert.Equal(
            "ci.yml job 'suites' runs `dotnet test`, but DOTNET_DbgMiniDumpName "
                + "does not resolve to a directory",
            Report(yaml));
    }

    /// <summary>
    /// The workspace variable ends where its name ends. A longer name is a
    /// different variable, and a path under it is not the workspace.
    /// </summary>
    [Fact]
    public void AVariableWhoseNameExtendsTheWorkspaceName_IsReported()
    {
        var yaml = CompleteJob.Replace(
            "        run: mkdir -p dumps",
            "        run: mkdir -p $GITHUB_WORKSPACEdumps",
            StringComparison.Ordinal);

        Assert.Equal(NoCreate, Report(yaml));
    }

    [Fact]
    public void AMalformedWorkspaceVariable_IsReported()
    {
        var yaml = CompleteJob.Replace(
            "    runs-on: ubuntu-latest\n",
            "    runs-on: ubuntu-latest\n    defaults:\n      run:\n"
                + "        working-directory: \"${GITHUB_WORKSPACE\"\n",
            StringComparison.Ordinal);

        Assert.Equal(NoCreate, Report(yaml));
    }

    [Theory]
    [InlineData("${GITHUB_WORKSPACE}/dumps")]
    [InlineData("$GITHUB_WORKSPACE/dumps")]
    public void AWellFormedWorkspaceVariableStillReadsAsRooted(string path)
    {
        var yaml = CompleteJob.Replace(
            "        run: mkdir -p dumps",
            "        working-directory: src\n        run: mkdir -p " + path,
            StringComparison.Ordinal);

        Assert.Equal("", Report(yaml));
    }

    /// <summary>
    /// A sequence is an ordinary spelling for an upload path. The gate reads
    /// it rather than reporting an upload that is really there.
    /// </summary>
    [Fact]
    public void AnUploadPathWrittenAsASequence_IsRead()
    {
        var yaml = CompleteJob.Replace(
            "          path: |\n            dumps/**\n            **/*.dmp",
            "          path: [dumps/**, '**/*.dmp']",
            StringComparison.Ordinal);

        Assert.Equal("", Report(yaml));
    }

    /// <summary>
    /// Joining without a separator names a different directory. A reference
    /// glued to the next segment is therefore not the workspace root.
    /// </summary>
    [Theory]
    [InlineData("${GITHUB_WORKSPACE}dumps")]
    [InlineData("${{ github.workspace }}dumps")]
    [InlineData("$GITHUB_WORKSPACEdumps")]
    public void AWorkspaceReferenceGluedToTheNextSegment_IsReported(string path)
    {
        var yaml = CompleteJob.Replace(
            "        run: mkdir -p dumps",
            "        run: mkdir -p " + path,
            StringComparison.Ordinal);

        Assert.Equal(NoCreate, Report(yaml));
    }

    /// <summary>
    /// An upload path must name the dump directory at the workspace root. A
    /// path that ascends, or that sits under another directory, does not.
    /// </summary>
    [Theory]
    [InlineData("../dumps/**")]
    [InlineData("sub/dumps/**")]
    [InlineData("**/dumps/**")]
    public void AnUploadOfADirectoryThatIsNotTheDumpDirectory_IsReported(string path)
    {
        var yaml = CompleteJob.Replace(
            "          path: |\n            dumps/**\n            **/*.dmp",
            "          path: \"" + path + "\"",
            StringComparison.Ordinal);

        Assert.Equal(NoUpload, Report(yaml));
    }

    [Theory]
    [InlineData("dumps")]
    [InlineData("dumps/**")]
    [InlineData("${{ github.workspace }}/dumps/**")]
    public void AnUploadThatNamesTheDumpDirectory_IsAccepted(string path)
    {
        var yaml = CompleteJob.Replace(
            "          path: |\n            dumps/**\n            **/*.dmp",
            "          path: \"" + path + "\"",
            StringComparison.Ordinal);

        Assert.Equal("", Report(yaml));
    }

    /// <summary>
    /// A mention of the switch is not a setting. The guard reads the parsed env
    /// mapping, so a comment naming the key does not count.
    /// </summary>
    [Fact]
    public void TheSwitchNamedOnlyInAComment_DoesNotCount()
    {
        var yaml = """
            # This workflow does not set DOTNET_DbgEnableMiniDump anywhere.
            jobs:
              suites:
                steps:
                  - run: dotnet build src/A/A.csproj
            """;

        Assert.False(WorkflowCrashDumps.NamesTheCrashDumpSwitch(yaml));
    }

    [Fact]
    public void TheSwitchSetInTheEnvMapping_Counts()
    {
        Assert.True(WorkflowCrashDumps.NamesTheCrashDumpSwitch(CompleteJob));
    }

    // ---- Each row of the enumeration in the class doc is pinned below -------

    /// <summary>
    /// A file the parser cannot read gets a report line naming it. A stack
    /// trace is not a refusal.
    /// </summary>
    [Fact]
    public void AWorkflowThatIsNotValidYaml_IsReportedByName()
    {
        var yaml = """
            jobs:
              suites:
                steps: [unclosed
            """;

        Assert.StartsWith("ci.yml cannot be read as YAML:", Report(yaml), StringComparison.Ordinal);
    }

    /// <summary>
    /// The command boundary, pinned. A script file hides the command, so the
    /// job is not gated. This is the gate's declared limit.
    /// </summary>
    [Fact]
    public void AScriptFileHidesTheCommand_AndTheJobIsNotGated()
    {
        var yaml = """
            env:
              DOTNET_DbgEnableMiniDump: '1'
              DOTNET_DbgMiniDumpName: '${{ github.workspace }}/dumps/coredump.%p.dmp'

            jobs:
              suites:
                steps:
                  - run: ./scripts/test.sh
            """;

        Assert.Empty(WorkflowCrashDumps.GatedJobs([("ci.yml", yaml)]));
        Assert.Equal("", Report(yaml));
    }

    /// <summary>
    /// Only <c>mkdir</c> is read as a create. Another command that makes a
    /// directory is refused rather than guessed at.
    /// </summary>
    [Fact]
    public void AnotherCommandThatMakesTheDirectory_IsReported()
    {
        var yaml = CompleteJob.Replace(
            "        run: mkdir -p dumps",
            "        run: install -d dumps",
            StringComparison.Ordinal);

        Assert.Equal(NoCreate, Report(yaml));
    }

    /// <summary>
    /// Inside a block scalar a hash is shell text, not YAML. A hash in quotes
    /// is then not a shell comment either, so the create after it stands.
    /// </summary>
    [Fact]
    public void AHashInsideQuotes_DoesNotHideTheCreate()
    {
        var yaml = CompleteJob.Replace(
            "        run: mkdir -p dumps",
            "        run: |\n"
                + "          echo \"sharp # not a comment\"\n"
                + "          mkdir -p dumps",
            StringComparison.Ordinal);

        Assert.Equal("", Report(yaml));
    }

    /// <summary>
    /// An enable value the reader cannot parse counts as enabled. That checks
    /// more, never less.
    /// </summary>
    [Fact]
    public void AnEnableValueInAnUnreadableShape_CountsAsEnabled()
    {
        var yaml = """
            env:
              DOTNET_DbgEnableMiniDump: [1]
              DOTNET_DbgMiniDumpName: '${{ github.workspace }}/dumps/coredump.%p.dmp'

            jobs:
              suites:
                steps:
                  - run: dotnet test src/A/A.csproj
            """;

        Assert.Equal(
            "ci.yml job 'suites' runs `dotnet test`, but it does not create dumps/ "
                + "unconditionally before the first test step and it does not upload dumps/ "
                + "after the last test step, on failure",
            Report(yaml));
    }

    /// <summary>
    /// A value in a shape the reader does not parse is refused. It is not read
    /// as absent, and it is not guessed at.
    /// </summary>
    [Fact]
    public void AnUploadPathInAnUnreadableShape_IsReported()
    {
        var yaml = CompleteJob.Replace(
            "          path: |\n            dumps/**\n            **/*.dmp",
            "          path:\n            dir: dumps",
            StringComparison.Ordinal);

        Assert.Equal(NoUpload, Report(yaml));
    }

    /// <summary>
    /// A job shape the reader does not parse leaves the job ungated. GitHub
    /// refuses such a file, so it never runs and loses no dump.
    /// </summary>
    [Fact]
    public void AJobWhoseStepsAreNotASequence_IsNotGated()
    {
        var yaml = """
            env:
              DOTNET_DbgEnableMiniDump: '1'
              DOTNET_DbgMiniDumpName: '${{ github.workspace }}/dumps/coredump.%p.dmp'

            jobs:
              suites:
                steps: nonsense
            """;

        Assert.Empty(WorkflowCrashDumps.GatedJobs([("ci.yml", yaml)]));
        Assert.Equal("", Report(yaml));
    }

    [Fact]
    public void ADumpNameBuiltFromAnUnknownExpression_IsReported()
    {
        var yaml = CompleteJob.Replace(
            "'${{ github.workspace }}/dumps/coredump.%p.dmp'",
            "'${{ env.DUMP_ROOT }}/dumps/coredump.%p.dmp'",
            StringComparison.Ordinal);

        Assert.Equal(
            "ci.yml job 'suites' runs `dotnet test`, but DOTNET_DbgMiniDumpName "
                + "does not resolve to a directory",
            Report(yaml));
    }

    [Fact]
    public void UploadBeforeTheTestStep_IsReported()
    {
        var yaml = """
            env:
              DOTNET_DbgEnableMiniDump: '1'
              DOTNET_DbgMiniDumpName: '${{ github.workspace }}/dumps/coredump.%p.dmp'

            jobs:
              suites:
                steps:
                  - name: Create crash-dump directory
                    run: mkdir -p dumps

                  - name: Upload crash dumps
                    if: failure()
                    uses: actions/upload-artifact@v4
                    with:
                      path: dumps/**

                  - name: Unit Tests
                    run: dotnet test src/A/A.csproj
            """;

        Assert.Equal(NoUpload, Report(yaml));
    }

    [Fact]
    public void AShellCommentDoesNotCreateTheDirectory()
    {
        var yaml = """
            env:
              DOTNET_DbgEnableMiniDump: '1'
              DOTNET_DbgMiniDumpName: '${{ github.workspace }}/dumps/coredump.%p.dmp'

            jobs:
              suites:
                steps:
                  - name: Create crash-dump directory
                    run: |
                      # mkdir -p dumps  (disabled while we investigate)
                      echo skipped

                  - name: Unit Tests
                    run: dotnet test src/A/A.csproj

                  - name: Upload crash dumps
                    if: failure()
                    uses: actions/upload-artifact@v4
                    with:
                      path: dumps/**
            """;

        Assert.Equal(NoCreate, Report(yaml));
    }

    /// <summary>
    /// A create earlier in the test step's own script shares that step's
    /// condition. It runs first, so the dump directory is there.
    /// </summary>
    [Fact]
    public void ACreateInTheTestStepsOwnScript_IsAccepted()
    {
        var yaml = """
            env:
              DOTNET_DbgEnableMiniDump: '1'
              DOTNET_DbgMiniDumpName: '${{ github.workspace }}/dumps/coredump.%p.dmp'

            jobs:
              suites:
                steps:
                  - name: Unit Tests
                    run: |
                      mkdir -p dumps
                      dotnet test src/A/A.csproj

                  - name: Upload crash dumps
                    if: failure()
                    uses: actions/upload-artifact@v4
                    with:
                      path: dumps/**
            """;

        Assert.Equal("", Report(yaml));
    }

    /// <summary>
    /// A conditional test step may skip while a later test step still runs.
    /// Its create therefore cannot cover the job.
    /// </summary>
    [Fact]
    public void ACreateInAConditionalTestStep_DoesNotCoverALaterTestStep()
    {
        var yaml = """
            env:
              DOTNET_DbgEnableMiniDump: '1'
              DOTNET_DbgMiniDumpName: '${{ github.workspace }}/dumps/coredump.%p.dmp'

            jobs:
              suites:
                steps:
                  - if: github.event_name == 'push'
                    run: |
                      mkdir -p dumps
                      dotnet test src/A/A.csproj

                  - run: dotnet test src/B/B.csproj

                  - name: Upload crash dumps
                    if: failure()
                    uses: actions/upload-artifact@v4
                    with:
                      path: dumps/**
            """;

        Assert.Equal(NoCreate, Report(yaml));
    }

    /// <summary>
    /// A shell comment naming the command must not cut the create out of the
    /// part that runs before the test.
    /// </summary>
    [Fact]
    public void AShellCommentNamingTheCommand_DoesNotHideTheCreate()
    {
        var yaml = """
            env:
              DOTNET_DbgEnableMiniDump: '1'
              DOTNET_DbgMiniDumpName: '${{ github.workspace }}/dumps/coredump.%p.dmp'

            jobs:
              suites:
                steps:
                  - name: Unit Tests
                    run: |
                      # we dotnet test below
                      mkdir -p dumps
                      dotnet test src/A/A.csproj

                  - name: Upload crash dumps
                    if: failure()
                    uses: actions/upload-artifact@v4
                    with:
                      path: dumps/**
            """;

        Assert.Equal("", Report(yaml));
    }

    [Fact]
    public void ACreateAfterTheTestInTheSameScript_IsReported()
    {
        var yaml = """
            env:
              DOTNET_DbgEnableMiniDump: '1'
              DOTNET_DbgMiniDumpName: '${{ github.workspace }}/dumps/coredump.%p.dmp'

            jobs:
              suites:
                steps:
                  - name: Unit Tests
                    run: |
                      dotnet test src/A/A.csproj
                      mkdir -p dumps

                  - name: Upload crash dumps
                    if: failure()
                    uses: actions/upload-artifact@v4
                    with:
                      path: dumps/**
            """;

        Assert.Equal(NoCreate, Report(yaml));
    }

    // ---- Faults are named together -------------------------------------------

    [Fact]
    public void BothFaults_AreNamedOnOneLine()
    {
        var yaml = """
            env:
              DOTNET_DbgEnableMiniDump: '1'
              DOTNET_DbgMiniDumpName: '${{ github.workspace }}/dumps/coredump.%p.dmp'

            jobs:
              timezone:
                steps:
                  - name: E2E Tests
                    run: dotnet test src/A/A.csproj --no-build -c Release
            """;

        Assert.Equal(
            "ci.yml job 'timezone' runs `dotnet test`, but it does not create dumps/ "
                + "unconditionally before the first test step and it does not upload dumps/ "
                + "after the last test step, on failure",
            Report(yaml));
    }

    [Fact]
    public void MissingUploadStep_IsReported()
    {
        var yaml = CompleteJob.Replace(
            "uses: actions/upload-artifact@v4", "uses: actions/cache@v4", StringComparison.Ordinal);

        Assert.Equal(NoUpload, Report(yaml));
    }

    [Fact]
    public void UploadOfADifferentDirectory_IsReported()
    {
        var yaml = CompleteJob.Replace("dumps/**", "coverage/**", StringComparison.Ordinal);

        Assert.Equal(NoUpload, Report(yaml));
    }

    [Fact]
    public void APathOnAnotherStepDoesNotCountAsTheDumpUpload()
    {
        var yaml = """
            env:
              DOTNET_DbgEnableMiniDump: '1'
              DOTNET_DbgMiniDumpName: '${{ github.workspace }}/dumps/coredump.%p.dmp'

            jobs:
              suites:
                steps:
                  - name: Create crash-dump directory
                    run: mkdir -p dumps

                  - name: Unit Tests
                    run: dotnet test src/A/A.csproj

                  - name: Upload coverage
                    uses: actions/upload-artifact@v4
                    with:
                      name: coverage
                      path: coverage/*.xml

                  - name: Note the dumps
                    if: failure()
                    run: ls dumps
            """;

        Assert.Equal(NoUpload, Report(yaml));
    }

    // ---- Conditions that survive a failure -----------------------------------

    [Theory]
    [InlineData("if: failure()")]
    [InlineData("if: always()")]
    [InlineData("if: ${{ !cancelled() }}")]
    [InlineData("if: ${{ success() || failure() }}")]
    [InlineData("if: ${{ cancelled() == False }}")]
    public void AnUploadThatRunsAfterAFailedStep_IsAccepted(string condition)
    {
        var yaml = CompleteJob.Replace("if: failure()", condition, StringComparison.Ordinal);

        Assert.Equal("", Report(yaml));
    }

    [Theory]
    [InlineData("if: success()")]
    [InlineData("if: ${{ github.event_name == 'push' }}")]
    [InlineData("if: ${{ !failure() }}")]
    [InlineData("if: ${{ !always() }}")]
    [InlineData("if: ${{ failure() == false }}")]
    [InlineData("if: ${{ failure() == False }}")]
    [InlineData("if: ${{ always() == FALSE }}")]
    [InlineData("if: ${{ cancelled() }}")]
    public void AnUploadThatSkipsFailedRuns_IsReported(string condition)
    {
        var yaml = CompleteJob.Replace("if: failure()", condition, StringComparison.Ordinal);

        Assert.Equal(NoUpload, Report(yaml));
    }

    [Fact]
    public void AnUploadWithNoCondition_IsReported()
    {
        var yaml = CompleteJob.Replace("        if: failure()\n", "", StringComparison.Ordinal);

        Assert.Equal(NoUpload, Report(yaml));
    }

    // ---- Spellings the reader must not lose ----------------------------------

    [Fact]
    public void ATrailingCommentDoesNotHideAJobOrItsSteps()
    {
        var yaml = """
            env:
              DOTNET_DbgEnableMiniDump: '1'
              DOTNET_DbgMiniDumpName: '${{ github.workspace }}/dumps/coredump.%p.dmp'

            jobs:
              timezone:  # the zone matrix
                steps:  # sharded over three zones
                  - name: E2E Tests
                    run: dotnet test src/A/A.csproj
            """;

        Assert.Equal(["ci.yml job 'timezone'"], WorkflowCrashDumps.GatedJobs([("ci.yml", yaml)]));
        Assert.Contains("job 'timezone'", Report(yaml), StringComparison.Ordinal);
    }

    [Fact]
    public void AQuotedJobKeyIsStillAJob()
    {
        var yaml = """
            env:
              DOTNET_DbgEnableMiniDump: '1'
              DOTNET_DbgMiniDumpName: '${{ github.workspace }}/dumps/coredump.%p.dmp'

            jobs:
              suites:
                steps:
                  - name: Build
                    run: dotnet build src/A/A.csproj

              "timezone":
                steps:
                  - name: E2E Tests
                    run: dotnet test src/A/A.csproj
            """;

        Assert.Equal(["suites", "timezone"], WorkflowCrashDumps.JobNames(yaml));
        Assert.Equal(["ci.yml job 'timezone'"], WorkflowCrashDumps.GatedJobs([("ci.yml", yaml)]));
    }

    [Fact]
    public void ABackslashContinuationDoesNotHideTheCommand()
    {
        var yaml = """
            env:
              DOTNET_DbgEnableMiniDump: '1'
              DOTNET_DbgMiniDumpName: '${{ github.workspace }}/dumps/coredump.%p.dmp'

            jobs:
              suites:
                steps:
                  - name: Unit Tests
                    run: |
                      dotnet \
                        test src/A/A.csproj --no-build -c Release
            """;

        Assert.Equal(["ci.yml job 'suites'"], WorkflowCrashDumps.GatedJobs([("ci.yml", yaml)]));
    }

    [Fact]
    public void ABareDashListItemIsStillAStep()
    {
        var yaml = """
            env:
              DOTNET_DbgEnableMiniDump: '1'
              DOTNET_DbgMiniDumpName: '${{ github.workspace }}/dumps/coredump.%p.dmp'

            jobs:
              suites:
                steps:
                  -
                    name: Unit Tests
                    run: dotnet test src/A/A.csproj
            """;

        Assert.Equal(["ci.yml job 'suites'"], WorkflowCrashDumps.GatedJobs([("ci.yml", yaml)]));
    }

    [Fact]
    public void AFlowMappingIsStillAStep()
    {
        var yaml = """
            env:
              DOTNET_DbgEnableMiniDump: '1'
              DOTNET_DbgMiniDumpName: '${{ github.workspace }}/dumps/coredump.%p.dmp'

            jobs:
              suites:
                steps:
                  - { name: Unit Tests, run: dotnet test src/A/A.csproj }
            """;

        Assert.Equal(["ci.yml job 'suites'"], WorkflowCrashDumps.GatedJobs([("ci.yml", yaml)]));
    }

    [Fact]
    public void ProseThatNamesTheCommandDoesNotEnterTheJobSet()
    {
        var yaml = """
            env:
              DOTNET_DbgEnableMiniDump: '1'
              DOTNET_DbgMiniDumpName: '${{ github.workspace }}/dumps/coredump.%p.dmp'

            jobs:
              lint:
                steps:
                  # This job holds no dotnet test step, so it needs no dump.
                  - name: Format
                    run: dotnet format --verify-no-changes
            """;

        Assert.Empty(WorkflowCrashDumps.GatedJobs([("ci.yml", yaml)]));
        Assert.Equal("", Report(yaml));
    }

    [Fact]
    public void CommandInsideABlockScalarEntersTheJobSet()
    {
        var yaml = """
            env:
              DOTNET_DbgEnableMiniDump: '1'
              DOTNET_DbgMiniDumpName: '${{ github.workspace }}/dumps/coredump.%p.dmp'

            jobs:
              suites:
                steps:
                  - name: Unit Tests
                    run: |
                      dotnet-coverage collect -f cobertura -o coverage/unit.xml \
                        "dotnet test src/A/A.csproj --no-build -c Release"
            """;

        Assert.Equal(["ci.yml job 'suites'"], WorkflowCrashDumps.GatedJobs([("ci.yml", yaml)]));
    }

    [Fact]
    public void OneJobDoesNotInheritAnotherJobsMitigation()
    {
        var yaml = """
            env:
              DOTNET_DbgEnableMiniDump: '1'
              DOTNET_DbgMiniDumpName: '${{ github.workspace }}/dumps/coredump.%p.dmp'

            jobs:
              suites:
                steps:
                  - name: Create crash-dump directory
                    run: mkdir -p dumps

                  - name: Unit Tests
                    run: dotnet test src/A/A.csproj

                  - name: Upload crash dumps
                    if: failure()
                    uses: actions/upload-artifact@v4
                    with:
                      path: |
                        dumps/**

              timezone:
                steps:
                  - name: E2E Tests
                    run: dotnet test src/B/B.csproj
            """;

        Assert.Equal(
            ["ci.yml job 'suites'", "ci.yml job 'timezone'"],
            WorkflowCrashDumps.GatedJobs([("ci.yml", yaml)]));

        Assert.Equal(
            "ci.yml job 'timezone' runs `dotnet test`, but it does not create dumps/ "
                + "unconditionally before the first test step and it does not upload dumps/ "
                + "after the last test step, on failure",
            Report(yaml));
    }

}
