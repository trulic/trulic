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
        "ci.yml job 'suites' runs `dotnet test`, but no step before the first test step "
        + "runs exactly `mkdir -p dumps`";

    private const string NoUpload =
        "ci.yml job 'suites' runs `dotnet test`, but it does not upload dumps/ "
        + "after the last test step, on failure";

    private const string MovedByWorkingDirectory =
        "ci.yml job 'suites' runs `dotnet test`, but a default working directory is set, "
        + "so the create cannot be read";

    private const string MovedByContainerOption =
        "ci.yml job 'suites' runs `dotnet test`, but a container option can move the "
        + "working directory, so the create cannot be read";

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
        ["ConditionsThatSurviveAFailure"] =
            ["AnUploadThatRunsAfterAFailedStep_IsAccepted", "AnUploadThatSkipsFailedRuns_IsReported"],
        ["ContainerOptions"] =
            ["AContainerWithNoOptions_StaysInsideTheGate", "AContainerOptionThatCanMoveTheCreate_IsReported"],
        ["DefaultWorkingDirectory"] =
            ["AWorkingDirectoryOnTheWorkflow_IsReported", "AWorkingDirectoryOnTheJob_IsReported"],
        ["Creates"] =
            ["ACreateThatIsNotTheExactCommand_IsReported", "ConditionalCreate_IsReported"],
        ["DirectoryOf"] =
            ["DumpDirectory_ComesFromTheConfiguredDumpName", "ADumpNameTheGateCannotRead_IsReported"],
        ["DumpDirectory"] =
            ["DumpDirectory_ComesFromTheConfiguredDumpName", "ADumpNameTheGateCannotRead_IsReported"],
        ["DumpNameKey"] =
            ["DumpDirectory_ComesFromTheConfiguredDumpName", "ADumpNameTheGateCannotRead_IsReported"],
        ["DumpNameShape"] =
            ["DumpDirectory_ComesFromTheConfiguredDumpName", "ADumpNameTheGateCannotRead_IsReported"],
        ["EnableKey"] =
            ["TheSwitchSetInTheEnvMapping_Counts", "TheSwitchNamedOnlyInAComment_DoesNotCount"],
        ["Entries"] =
            ["AQuotedJobKeyIsStillAJob", "ATrailingCommentDoesNotHideAJobOrItsSteps"],
        ["Faults"] =
            ["CompleteJob_IsNotReported", "BothFaults_AreNamedOnOneLine"],
        ["FirstTestStep"] =
            ["CreateAfterTheTestStep_IsReported", "CompleteJob_IsNotReported"],
        ["GatedJobs"] =
            ["CommittedWorkflows_GiveTheGateAtLeastOneJobToCheck", "EveryWorkflowThatNamesTheSwitch_ContributesAGatedJob"],
        ["JobNames"] =
            ["CommittedWorkflow_ParsesEveryJobItDeclares", "AQuotedJobKeyIsStillAJob"],
        ["JoinContinuations"] =
            ["ABackslashContinuationDoesNotHideTheCommand"],
        ["LastTestStep"] =
            ["UploadBeforeTheTestStep_IsReported", "CompleteJob_IsNotReported"],
        ["Lines"] =
            ["AnUploadPathWrittenAsASequence_IsRead", "AnUploadPathInAnUnreadableShape_IsReported"],
        ["Map"] =
            ["AnUploadPathInAnUnreadableShape_IsReported"],
        ["NamesTheCrashDumpSwitch"] =
            ["TheSwitchSetInTheEnvMapping_Counts", "TheSwitchNamedOnlyInAComment_DoesNotCount"],
        ["OneLine"] =
            ["AWorkflowThatIsNotValidYaml_IsReportedByName"],
        ["Parse"] =
            ["CommittedWorkflow_ParsesEveryJobItDeclares", "AWorkflowThatIsNotValidYaml_IsReportedByName"],
        ["ReadSteps"] =
            ["ABareDashListItemIsStillAStep", "AJobWhoseStepsAreNotASequence_IsNotGated"],
        ["ReadWorkflows"] =
            ["CommittedWorkflows_EveryDotnetTestJobCanProduceACrashDump", "CommittedWorkflows_GiveTheGateAtLeastOneJobToCheck"],
        ["RunsAfterAFailedStep"] =
            ["AnUploadWithNoCondition_IsReported", "AnUploadThatSkipsFailedRuns_IsReported"],
        ["RunsDotnetTest"] =
            ["ProseThatNamesTheCommandDoesNotEnterTheJobSet", "AScriptFileHidesTheCommand_AndTheJobIsNotGated"],
        ["Scalar"] =
            ["AnUploadPathWrittenAsASequence_IsRead", "AnUploadPathInAnUnreadableShape_IsReported"],
        ["IsTheUploadAction"] =
            ["TheUploadActionAtAnyVersion_IsAccepted", "AnotherActionThatIsNotTheUpload_IsReported"],
        ["UncoveredJobReport"] =
            ["CompleteJob_IsNotReported", "BothFaults_AreNamedOnOneLine"],
        ["UnknownMarker"] =
            ["AnUploadPathInAnUnreadableShape_IsReported", "AnEnableValueInAnUnreadableShape_CountsAsEnabled"],
        ["UploadAction"] =
            ["TheUploadActionAtAnyVersion_IsAccepted", "AnotherActionThatIsNotTheUpload_IsReported"],
        ["Uploads"] =
            ["AnUploadThatNamesTheDumpDirectory_IsAccepted", "AnUploadPathThatIsNotTheExactDirectory_IsReported"],
    };

    /// <summary>
    /// A member that decides nothing carries an excuse rather than a row.
    /// The excuse names its reason, and pins the member's own text.
    /// </summary>
    /// <remarks>
    /// The pin is the whole member, with whitespace collapsed. Any edit to
    /// an excused member fails, which asks whoever made it to justify the
    /// excuse again. That is wider than "it began reading nodes", and it is
    /// exact. A doc comment is leading trivia, so rewording one is free.
    /// </remarks>
    private static readonly Dictionary<string, (string Reason, string Body)> ExcusedMembers =
        new(StringComparer.Ordinal)
        {
            ["Name"] = (
                "formatting only, decides nothing",
                """private static string Name(string workflow, Job job) => workflow + " job '" + job.Name + "'";"""),
        };


    private static string ReaderSource() =>
        File.ReadAllText(Path.Combine(
            GoldenFile.RepoRoot(), "src", "Trulic.Compiler.Tests.E2E", "WorkflowCrashDumps.cs"));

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

    // ---- The enumeration is derived from the reader --------------------------

    /// <summary>
    /// Every member the reader declares carries a row or an excuse.
    /// </summary>
    /// <remarks>
    /// The left side comes from the reader's syntax tree, and it is every
    /// method, property and field. A new member is therefore in the table on
    /// the day it is written. It cannot wait for somebody to list it.
    /// <para>
    /// The earlier version asked which members called a matcher, from a list
    /// of call names. `Lines` and `Entries` read nodes through LINQ, called
    /// none of those names, and so were absent. A list cannot enumerate what
    /// nobody thought of, and deriving from a list is still enumerating.
    /// </para>
    /// </remarks>
    [Fact]
    public void EveryMemberOfTheReaderIsPinnedOrExcused()
    {
        var declared = WorkflowReaderSurface.DeclaredMembers(ReaderSource());
        var covered = PinnedRows.Keys.Concat(ExcusedMembers.Keys).ToHashSet(StringComparer.Ordinal);

        var loose = declared.Where(name => !covered.Contains(name)).ToList();
        Assert.True(
            loose.Count == 0,
            "The reader declares these members, and nothing pins them: "
                + string.Join(", ", loose)
                + ". Add a row to PinnedRows naming the tests that pin what each one "
                + "understands and what it refuses. Add it to ExcusedMembers only if it "
                + "decides nothing, and say why.");

        var stale = covered.Where(name => !declared.Contains(name)).OrderBy(
            name => name, StringComparer.Ordinal).ToList();
        Assert.True(
            stale.Count == 0,
            "These rows or excuses name a member the reader no longer has: "
                + string.Join(", ", stale) + ". Remove it, or restore the member.");
    }

    /// <summary>
    /// An excused member must still be the member that was excused.
    /// </summary>
    /// <remarks>
    /// The excuse says the member decides nothing. That claim ages the moment
    /// somebody edits it, so the text is pinned and any edit fails here.
    /// </remarks>
    [Fact]
    public void EveryExcusedMemberIsStillTheMemberThatWasExcused()
    {
        foreach (var (name, excuse) in ExcusedMembers)
        {
            Assert.Equal(excuse.Body, WorkflowReaderSurface.BodyOf(ReaderSource(), name));
        }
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

    // ---- Rule 1: the workflow must enable crash dumps ------------------------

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
            "ci.yml job 'suites' runs `dotnet test`, but no step before the first test step "
                + "runs exactly `mkdir -p dumps` and it does not upload dumps/ after the last "
                + "test step, on failure",
            Report(yaml));
    }

    // ---- The dump name is read in one shape, or refused ----------------------

    [Fact]
    public void DumpDirectory_ComesFromTheConfiguredDumpName()
    {
        Assert.Equal("dumps", WorkflowCrashDumps.DumpDirectory(CompleteJob));

        var renamed = CompleteJob.Replace("/dumps/", "/crash/", StringComparison.Ordinal);

        Assert.Equal("crash", WorkflowCrashDumps.DumpDirectory(renamed));
    }

    /// <summary>
    /// The gate reads one dump-name shape. Every other spelling is refused, not
    /// resolved, because resolving a path is what this gate does not do.
    /// </summary>
    [Theory]
    [InlineData("coredump.%p.dmp")]
    [InlineData("/dumps/coredump.%p.dmp")]
    [InlineData("${{ github.workspace }}/nested/dumps/coredump.%p.dmp")]
    [InlineData("${{ env.ROOT }}/dumps/coredump.%p.dmp")]
    [InlineData("${{ github.workspace }}/../dumps/coredump.%p.dmp")]
    public void ADumpNameTheGateCannotRead_IsReported(string dumpName)
    {
        var yaml = CompleteJob.Replace(
            "'${{ github.workspace }}/dumps/coredump.%p.dmp'",
            "\"" + dumpName + "\"",
            StringComparison.Ordinal);

        Assert.Equal(
            "ci.yml job 'suites' runs `dotnet test`, but DOTNET_DbgMiniDumpName "
                + "does not name a directory the gate can read",
            Report(yaml));
    }

    // ---- Rules 2 and 3: order, and an exact literal --------------------------

    [Fact]
    public void CompleteJob_IsNotReported()
    {
        Assert.Equal("", Report(CompleteJob));
    }

    /// <summary>
    /// The create must be the whole script. Containment would count a mention
    /// inside a quoted string, and reading through quoting is resolution.
    /// </summary>
    [Theory]
    [InlineData("install -d dumps")]
    [InlineData("mkdir -p /dumps")]
    [InlineData("mkdir -p ../dumps")]
    [InlineData("mkdir -p ${{ github.workspace }}/dumps")]
    [InlineData("echo \"mkdir -p dumps\"")]
    [InlineData("mkdir -p dumps && echo done")]
    public void ACreateThatIsNotTheExactCommand_IsReported(string script)
    {
        var yaml = CompleteJob.Replace(
            "        run: mkdir -p dumps",
            "        run: " + script,
            StringComparison.Ordinal);

        Assert.Equal(NoCreate, Report(yaml));
    }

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
            "      - name: Create crash-dump directory\n        if: runner.os == 'Windows'\n"
                + "        run: mkdir -p dumps",
            StringComparison.Ordinal);

        Assert.Equal(NoCreate, Report(yaml));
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
    public void BothFaults_AreNamedOnOneLine()
    {
        var yaml = """
            env:
              DOTNET_DbgEnableMiniDump: '1'
              DOTNET_DbgMiniDumpName: '${{ github.workspace }}/dumps/coredump.%p.dmp'

            jobs:
              suites:
                steps:
                  - name: E2E Tests
                    run: dotnet test src/A/A.csproj --no-build -c Release
            """;

        Assert.Equal(NoCreate + " and it does not upload dumps/ after the last test step, on failure",
            Report(yaml));
    }

    /// <summary>
    /// An upload path must name the dump directory as a whole literal line. A
    /// path that ascends, or that sits elsewhere, names another place.
    /// </summary>
    [Theory]
    [InlineData("/dumps/**")]
    [InlineData("../dumps/**")]
    [InlineData("sub/dumps/**")]
    [InlineData("**/dumps/**")]
    [InlineData("coverage/**")]
    public void AnUploadPathThatIsNotTheExactDirectory_IsReported(string path)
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
    public void AnUploadThatNamesTheDumpDirectory_IsAccepted(string path)
    {
        var yaml = CompleteJob.Replace(
            "          path: |\n            dumps/**\n            **/*.dmp",
            "          path: \"" + path + "\"",
            StringComparison.Ordinal);

        Assert.Equal("", Report(yaml));
    }

    /// <summary>
    /// A longer action name is a different action, so a prefix does not count.
    /// </summary>
    [Theory]
    [InlineData("actions/upload-artifact-extra@v1")]
    [InlineData("myorg/upload-artifact@v4")]
    [InlineData("actions/cache@v4")]
    public void AnotherActionThatIsNotTheUpload_IsReported(string uses)
    {
        var yaml = CompleteJob.Replace(
            "uses: actions/upload-artifact@v4", "uses: " + uses, StringComparison.Ordinal);

        Assert.Equal(NoUpload, Report(yaml));
    }

    [Theory]
    [InlineData("actions/upload-artifact@v4")]
    [InlineData("actions/upload-artifact")]
    public void TheUploadActionAtAnyVersion_IsAccepted(string uses)
    {
        var yaml = CompleteJob.Replace(
            "uses: actions/upload-artifact@v4", "uses: " + uses, StringComparison.Ordinal);

        Assert.Equal("", Report(yaml));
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
            "ci.yml job 'timezone' runs `dotnet test`, but no step before the first test step "
                + "runs exactly `mkdir -p dumps` and it does not upload dumps/ after the last "
                + "test step, on failure",
            Report(yaml));
    }

    // ---- A working directory is refused, not resolved ------------------------

    /// <summary>
    /// A default working directory moves the create somewhere the gate cannot
    /// follow. It is reported, because a gate that cannot check must say so.
    /// </summary>
    [Fact]
    public void AWorkingDirectoryOnTheWorkflow_IsReported()
    {
        var yaml = CompleteJob.Replace(
            "jobs:\n", "defaults:\n  run:\n    working-directory: src\n\njobs:\n", StringComparison.Ordinal);

        Assert.Equal(MovedByWorkingDirectory, Report(yaml));
    }

    [Fact]
    public void AWorkingDirectoryOnTheJob_IsReported()
    {
        var yaml = CompleteJob.Replace(
            "    runs-on: ubuntu-latest\n",
            "    runs-on: ubuntu-latest\n    defaults:\n      run:\n        working-directory: src\n",
            StringComparison.Ordinal);

        Assert.Equal(MovedByWorkingDirectory, Report(yaml));
    }

    [Fact]
    public void AWorkingDirectoryOnTheCreateStep_IsReported()
    {
        var yaml = CompleteJob.Replace(
            "        run: mkdir -p dumps",
            "        working-directory: src\n        run: mkdir -p dumps",
            StringComparison.Ordinal);

        Assert.Equal(NoCreate, Report(yaml));
    }

    /// <summary>
    /// A container carries no options, so GitHub mounts the workspace and the
    /// create lands where the dump name says. The job stays inside the gate.
    /// </summary>
    [Fact]
    public void AContainerWithNoOptions_StaysInsideTheGate()
    {
        var yaml = CompleteJob.Replace(
            "    runs-on: ubuntu-latest\n",
            "    runs-on: ubuntu-latest\n    container: mcr.microsoft.com/dotnet/sdk:9.0\n",
            StringComparison.Ordinal);

        Assert.NotEqual(CompleteJob, yaml);
        Assert.Equal("", Report(yaml));
    }

    /// <summary>
    /// A container option can carry <c>--workdir</c>, which moves the create
    /// the same way a default working directory does. The gate does not read
    /// docker options, so it refuses rather than guesses.
    /// </summary>
    /// <remarks>
    /// Presence of the option is the whole test. An option that moves nothing
    /// is refused too, which is a false report rather than a false pass.
    /// </remarks>
    [Fact]
    public void AContainerOptionThatCanMoveTheCreate_IsReported()
    {
        var yaml = CompleteJob.Replace(
            "    runs-on: ubuntu-latest\n",
            "    runs-on: ubuntu-latest\n"
            + "    container:\n"
            + "      image: mcr.microsoft.com/dotnet/sdk:9.0\n"
            + "      options: --workdir /work\n",
            StringComparison.Ordinal);

        Assert.NotEqual(CompleteJob, yaml);
        Assert.Equal(MovedByContainerOption, Report(yaml));
    }

    // ---- Where the dump lands is not checked yet (#833) ----------------------

    /// <summary>
    /// A job sets its own <c>DOTNET_DbgMiniDumpName</c>, so its dumps go to
    /// <c>other/</c>. The gate takes the dump directory from the workflow env,
    /// sees <c>mkdir -p dumps</c>, and credits the job. Nothing writes to
    /// <c>dumps/</c>, so the upload collects an empty directory.
    /// </summary>
    /// <remarks>
    /// This is #833's property stated exactly: the created directory is not
    /// the one the dump name points at. A job-level env block is ordinary, and
    /// this PR exists because these variables carry workflow scope.
    /// <para>
    /// The fixture is synthetic on purpose. A test reading the committed
    /// workflows would pass as soon as those four files are correct.
    /// Unskipping it later would then certify nothing.
    /// </para>
    /// <para>
    /// This test fails today when the skip is removed, and that was measured.
    /// It asserts only that the job is reported, so it holds whether #833
    /// resolves the override or refuses it.
    /// </para>
    /// </remarks>
    [Fact(Skip = "Requires #833: the gate does not verify where the dump lands")]
    public void AJobLevelDumpNameOverride_MovesTheDumpOffTheCreatedDirectory()
    {
        var yaml = CompleteJob.Replace(
            "    runs-on: ubuntu-latest\n",
            "    runs-on: ubuntu-latest\n"
            + "    env:\n"
            + "      DOTNET_DbgMiniDumpName: '${{ github.workspace }}/other/coredump.%p.dmp'\n",
            StringComparison.Ordinal);

        Assert.NotEqual(CompleteJob, yaml);

        var report = Report(yaml);

        Assert.NotEqual("", report);
        Assert.Contains("ci.yml job 'suites'", report, StringComparison.Ordinal);
    }

    // ---- Conditions that survive a failure -----------------------------------

    [Theory]
    [InlineData("if: failure()")]
    [InlineData("if: always()")]
    [InlineData("if: '!cancelled()'")]
    [InlineData("if: ${{ failure() }}")]
    [InlineData("if: ${{ always() }}")]
    [InlineData("if: ${{ !cancelled() }}")]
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
    [InlineData("if: ${{ cancelled() }}")]
    [InlineData("if: ${{ ! failure() }}")]
    [InlineData("if: ${{ !(failure()) }}")]
    [InlineData("if: ${{ success() || failure() }}")]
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

    // ---- Node shapes ---------------------------------------------------------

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
}
