using System;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Xunit;

namespace Trulic.Verification.Tests;

/// <summary>
/// Tests for <see cref="VerifyRun"/>: HasFailures dispatch across diagnostic
/// severity + result states, and the four-bucket <see cref="VerifyRun.Counts"/>
/// switch.
/// </summary>
public class VerifyRunTests
{
    private static VerificationResult MakeResult(VerificationState state) =>
        new(EntryName: "e",
            SourceFile: "f.trulic",
            Line: 1,
            Column: 1,
            State: state);

    [Fact]
    public void Counts_Tallies_All_Four_States_Independently()
    {
        var run = new VerifyRun(
            Diagnostics: Array.Empty<Diagnostic>(),
            Results: new[]
            {
                MakeResult(VerificationState.Verified),
                MakeResult(VerificationState.Verified),
                MakeResult(VerificationState.Failed),
                MakeResult(VerificationState.Unverified),
                MakeResult(VerificationState.Unverified),
                MakeResult(VerificationState.Unverified),
                MakeResult(VerificationState.Refused),
            });

        var (verified, failed, unverified, refused) = run.Counts();

        Assert.Equal(2, verified);
        Assert.Equal(1, failed);
        Assert.Equal(3, unverified);
        Assert.Equal(1, refused);
    }

    [Fact]
    public void HasFailures_True_When_A_Result_Failed()
    {
        var run = new VerifyRun(
            Diagnostics: Array.Empty<Diagnostic>(),
            Results: new[] { MakeResult(VerificationState.Failed) });

        Assert.True(run.HasFailures);
    }

    [Fact]
    public void HasFailures_True_When_A_Result_Is_Unverified()
    {
        var run = new VerifyRun(
            Diagnostics: Array.Empty<Diagnostic>(),
            Results: new[] { MakeResult(VerificationState.Unverified) });

        Assert.True(run.HasFailures);
    }

    [Fact]
    public void HasFailures_False_When_Only_Refused_And_Verified()
    {
        // Refused is a non-failure non-clean state — does NOT trip HasFailures
        // (the CLI surfaces it as a warning, not an exit-code-1 failure).
        var run = new VerifyRun(
            Diagnostics: Array.Empty<Diagnostic>(),
            Results: new[]
            {
                MakeResult(VerificationState.Verified),
                MakeResult(VerificationState.Refused),
            });

        Assert.False(run.HasFailures);
    }

    [Fact]
    public void HasFailures_True_When_Diagnostic_Is_Error()
    {
        var error = new Diagnostic(
            Code: "TRULIC9999",
            Message: "synthetic",
            Severity: DiagnosticSeverity.Error,
            Location: new SourceLocation(1, 1));
        var run = new VerifyRun(
            Diagnostics: new[] { error },
            Results: Array.Empty<VerificationResult>());

        Assert.True(run.HasFailures);
    }

    [Fact]
    public void HasFailures_False_When_Only_Warnings()
    {
        var warning = new Diagnostic(
            Code: "TRULIC9999",
            Message: "synthetic",
            Severity: DiagnosticSeverity.Warning,
            Location: new SourceLocation(1, 1));
        var run = new VerifyRun(
            Diagnostics: new[] { warning },
            Results: Array.Empty<VerificationResult>());

        Assert.False(run.HasFailures);
    }

    [Theory]
    [InlineData(true, true, false, true)]
    [InlineData(true, true, true, false)]
    [InlineData(true, false, false, false)]
    [InlineData(false, true, false, false)]
    [InlineData(false, false, false, false)]
    public void StoppedBeforeRunning_OnlyWhenARunItCarriesWasAskedForAndNeverRan(
        bool executionAsked, bool carriesVerifications, bool executed, bool expected)
    {
        // The CLI fails a build that carries verify rows or claims and ran
        // none of them (#1276 pass 8, B12). A run asked not to execute, or a
        // program with nothing to run, is not one.
        Assert.Equal(expected, VerifyRunner.StoppedBeforeRunning(executionAsked, carriesVerifications, executed));
    }
}
