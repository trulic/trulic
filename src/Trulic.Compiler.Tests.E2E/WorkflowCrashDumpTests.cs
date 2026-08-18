namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// Fails when a job runs <c>dotnet test</c> under an enabled crash-dump setting
/// but cannot write or keep the dump. <c>DOTNET_DbgEnableMiniDump</c> has
/// workflow scope, so a job that misses the mitigation crashes with no stack
/// (#524, #806). The gate derives the job set from the workflow file, so a new
/// <c>dotnet test</c> job crosses it with no edit here.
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
        var workflows = WorkflowCrashDumps.ReadWorkflows(GoldenFile.RepoRoot());

        Assert.NotEmpty(workflows);

        var gated = WorkflowCrashDumps.GatedJobs(workflows);

        Assert.True(
            gated.Count > 0,
            "No workflow enables crash dumps over a `dotnet test` job, so the gate above "
                + "asserts nothing. Restore the crash-dump env block, or delete both tests.");
    }

    [Fact]
    public void CompleteJob_IsNotReported()
    {
        Assert.Equal("", WorkflowCrashDumps.UncoveredJobReport([("ci.yml", CompleteJob)]));
    }

    [Fact]
    public void DumpDirectory_ComesFromTheConfiguredDumpName()
    {
        Assert.Equal("dumps", WorkflowCrashDumps.DumpDirectory(CompleteJob));

        var renamed = CompleteJob.Replace(
            "/dumps/coredump.%p.dmp", "/crash/native/coredump.%p.dmp", StringComparison.Ordinal);

        Assert.Equal("native", WorkflowCrashDumps.DumpDirectory(renamed));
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
        Assert.Equal("", WorkflowCrashDumps.UncoveredJobReport([("ci.yml", absent)]));
        Assert.Empty(WorkflowCrashDumps.GatedJobs([("ci.yml", absent)]));
    }

    [Fact]
    public void MissingDirectoryStep_IsReported()
    {
        var yaml = CompleteJob.Replace("mkdir -p dumps", "echo skipped", StringComparison.Ordinal);

        Assert.Equal(
            "ci.yml job 'suites' runs `dotnet test`, but it does not create dumps/",
            WorkflowCrashDumps.UncoveredJobReport([("ci.yml", yaml)]));
    }

    [Fact]
    public void MissingUploadStep_IsReported()
    {
        var yaml = CompleteJob.Replace(
            "uses: actions/upload-artifact@v4", "uses: actions/cache@v4", StringComparison.Ordinal);

        Assert.Equal(
            "ci.yml job 'suites' runs `dotnet test`, but it does not upload dumps/ on failure",
            WorkflowCrashDumps.UncoveredJobReport([("ci.yml", yaml)]));
    }

    [Fact]
    public void UploadThatSkipsFailedRuns_IsReported()
    {
        var yaml = CompleteJob.Replace("if: failure()", "if: success()", StringComparison.Ordinal);

        Assert.Equal(
            "ci.yml job 'suites' runs `dotnet test`, but it does not upload dumps/ on failure",
            WorkflowCrashDumps.UncoveredJobReport([("ci.yml", yaml)]));
    }

    [Fact]
    public void UploadOfADifferentDirectory_IsReported()
    {
        var yaml = CompleteJob.Replace("dumps/**", "coverage/**", StringComparison.Ordinal);

        Assert.Equal(
            "ci.yml job 'suites' runs `dotnet test`, but it does not upload dumps/ on failure",
            WorkflowCrashDumps.UncoveredJobReport([("ci.yml", yaml)]));
    }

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
                + "and it does not upload dumps/ on failure",
            WorkflowCrashDumps.UncoveredJobReport([("ci.yml", yaml)]));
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
        Assert.Equal("", WorkflowCrashDumps.UncoveredJobReport([("ci.yml", yaml)]));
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
                + "and it does not upload dumps/ on failure",
            WorkflowCrashDumps.UncoveredJobReport([("ci.yml", yaml)]));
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

        Assert.Equal(
            "ci.yml job 'suites' runs `dotnet test`, but it does not upload dumps/ on failure",
            WorkflowCrashDumps.UncoveredJobReport([("ci.yml", yaml)]));
    }
}
