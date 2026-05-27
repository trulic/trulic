using System;
using System.IO;
using System.Linq;
using Xunit;

namespace Trulic.Verification.Tests;

/// <summary>
/// End-to-end tests for <see cref="VerifyRunner"/>: parse → analyze →
/// emit → Roslyn compile → manifest discover → execute, all from a
/// .trulic source file on disk.
/// </summary>
public class VerifyRunnerTests : IDisposable
{
    private readonly string _tempDir;

    public VerifyRunnerTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "trulic-verify-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); }
        catch (IOException) { /* best-effort */ }
        catch (UnauthorizedAccessException) { /* best-effort */ }
        GC.SuppressFinalize(this);
    }

    [Fact]
    public void Empty_Input_Directory_Returns_Empty_Run()
    {
        var run = VerifyRunner.Run(_tempDir);

        Assert.Empty(run.Diagnostics);
        Assert.Empty(run.Results);
        Assert.False(run.HasFailures);
    }

    [Fact]
    public void Passing_Verify_Yields_Verified_Result()
    {
        WriteSource("test.trulic", """
            module Test.E

            pure Double(n: Integer): Integer
              verify "Double value" {
                (2) == 4
              }
            {
              return n * 2;
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        Assert.False(run.HasFailures);
        Assert.Single(run.Results);
        Assert.Equal(VerificationState.Verified, run.Results[0].State);
        var (verified, _, _, _) = run.Counts();
        Assert.Equal(1, verified);
    }

    [Fact]
    public void Failing_Verify_Yields_Failed_Result_With_Actual_And_Expected()
    {
        WriteSource("test.trulic", """
            module Test.F

            pure Double(n: Integer): Integer
              verify "Double value" {
                (2) == 5
              }
            {
              return n * 2;
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        Assert.True(run.HasFailures);
        Assert.Single(run.Results);
        Assert.Equal(VerificationState.Failed, run.Results[0].State);
        Assert.Equal("4", run.Results[0].Actual);
        Assert.Equal("5", run.Results[0].Expected);
    }

    [Fact]
    public void Multiple_Verifies_All_Execute()
    {
        WriteSource("test.trulic", """
            module Test.M

            pure Double(n: Integer): Integer
              verify "value 1" {
                (1) == 2
              }
              verify "value 2" {
                (3) == 6
              }
              verify "value 3" {
                (5) == 10
              }
            {
              return n * 2;
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        Assert.False(run.HasFailures);
        Assert.Equal(3, run.Results.Count);
        Assert.All(run.Results, r => Assert.Equal(VerificationState.Verified, r.State));
    }

    [Fact]
    public void Parse_Error_Is_Surfaced_As_Diagnostic_With_No_Results()
    {
        WriteSource("test.trulic", "this is not valid trulic");

        var run = VerifyRunner.Run(_tempDir);

        Assert.True(run.HasFailures);
        Assert.NotEmpty(run.Diagnostics);
        Assert.Empty(run.Results);
    }

    [Fact]
    public void Multiple_Files_Discover_All_Manifests()
    {
        WriteSource("a.trulic", """
            module Test.A

            pure One(): Integer
              verify "a" { () == 1 }
            { return 1; }
            """);
        WriteSource("b.trulic", """
            module Test.B

            pure Two(): Integer
              verify "b" { () == 2 }
            { return 2; }
            """);

        var run = VerifyRunner.Run(_tempDir);

        Assert.False(run.HasFailures);
        Assert.Equal(2, run.Results.Count);
    }

    private void WriteSource(string fileName, string content) =>
        File.WriteAllText(Path.Combine(_tempDir, fileName), content);
}
