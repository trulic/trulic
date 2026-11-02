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

    [Fact]
    public void HasFailures_ReadsEachDiagnostic_AtTheSeverityTheConfigGivesIt()
    {
        // A2: HasFailures read the raw severity, so a lowered error was a
        // failure and a warning the project raises to an error was none.
        var lowered = new Diagnostic("TRULIC3001", "synthetic", DiagnosticSeverity.Error, new SourceLocation(1, 1));
        var raised = new Diagnostic("TRULIC2030", "synthetic", DiagnosticSeverity.Warning, new SourceLocation(1, 1));
        var config = Trulic.Compiler.Config.TrulicProjectConfig.Empty with
        {
            Diagnostics = new System.Collections.Generic.Dictionary<string, Trulic.Compiler.Config.ConfigSeverityOverride>
            {
                ["TRULIC3001"] = Trulic.Compiler.Config.ConfigSeverityOverride.Warning,
                ["TRULIC2030"] = Trulic.Compiler.Config.ConfigSeverityOverride.Error,
            },
        };

        Assert.Equal(
            (false, true, true, false),
            (new VerifyRun([lowered], []) { Config = config }.HasFailures,
             new VerifyRun([raised], []) { Config = config }.HasFailures,
             new VerifyRun([lowered], []).HasFailures,
             new VerifyRun([raised], []).HasFailures));
    }

    [Theory]
    [InlineData(DiagnosticSeverity.Error, null, true, true)]
    [InlineData(DiagnosticSeverity.Error, Trulic.Compiler.Config.ConfigSeverityOverride.Warning, false, false)]
    [InlineData(DiagnosticSeverity.Error, Trulic.Compiler.Config.ConfigSeverityOverride.None, false, false)]
    [InlineData(DiagnosticSeverity.Warning, Trulic.Compiler.Config.ConfigSeverityOverride.Error, false, true)]
    [InlineData(DiagnosticSeverity.Warning, null, false, false)]
    public void StopsTheRun_AndTheBuildRejects_AreTwoQuestions(
        DiagnosticSeverity raw, Trulic.Compiler.Config.ConfigSeverityOverride? configured, bool stopsTheRun, bool theBuildRejects)
    {
        // Pass-8 N17: what stops a run is an error the project leaves one; what
        // the build rejects is any diagnostic that is an error at its configured
        // severity, a raised warning included.
        var diagnostic = new Diagnostic("TRULIC3001", "synthetic", raw, new SourceLocation(1, 1));
        var config = Trulic.Compiler.Config.TrulicProjectConfig.Empty with
        {
            Diagnostics = configured is { } severity
                ? new System.Collections.Generic.Dictionary<string, Trulic.Compiler.Config.ConfigSeverityOverride> { ["TRULIC3001"] = severity }
                : new System.Collections.Generic.Dictionary<string, Trulic.Compiler.Config.ConfigSeverityOverride>(),
        };

        Assert.Equal(
            (stopsTheRun, theBuildRejects),
            (Trulic.Verification.Internal.VerificationPipeline.StopsTheRun(diagnostic, config),
             Trulic.Verification.Internal.VerificationPipeline.TheBuildRejects(diagnostic, config)));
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
        // A run that carries verify rows or claims and ran none of them
        // proves nothing (#1276 pass 8, B12). A run asked not to execute, or
        // a program with nothing to run, is not one.
        Assert.Equal(expected, VerifyRunner.StoppedBeforeRunning(executionAsked, carriesVerifications, executed));
    }

    [Theory]
    [InlineData(false, "True True 0 True TRULIC3012 Error")]
    [InlineData(true, "False True 1 False Twice_doubles Failed")]
    public void AConfigBuiltInCode_CannotLowerAMissingExternImpl_AndTheRunSaysItRanNothing(bool implPresent, string expected)
    {
        // Pass-9 review N23: the loader refuses to lower TRULIC3012, but a
        // config built in code reached TryApplyOverride without that check,
        // and no test reached the run's fail-closed flag. The run over a
        // missing impl stops before anything runs and says so, and the code
        // stays an error under the lowering; the twin with the impl runs the
        // wrong row.
        var dir = System.IO.Directory.CreateTempSubdirectory("trulic-stopped-").FullName;
        try
        {
            System.IO.File.WriteAllText(System.IO.Path.Combine(dir, "D.trulic"), """
                extern module Test.Ext impl "D.impl.cs"

                public extern Run(data: Bytes): Bytes
                  because "x"
                """);
            System.IO.File.WriteAllText(System.IO.Path.Combine(dir, "App.trulic"), """
                module Test.App

                pure Twice(n: Integer): Integer
                  verify "doubles" {
                    (2) == 5
                  }
                {
                  return n * 2;
                }
                """);
            if (implPresent)
            {
                System.IO.File.WriteAllText(System.IO.Path.Combine(dir, "D.impl.cs"), """
                    using Trulic.Runtime;

                    namespace Test.Ext;
                    public static partial class ExtFunctions
                    {
                        private static partial TrulicBytes Run__Impl(TrulicBytes data) => data;
                    }
                    """);
            }
            var config = Trulic.Compiler.Config.TrulicProjectConfig.Empty with
            {
                Diagnostics = new System.Collections.Generic.Dictionary<string, Trulic.Compiler.Config.ConfigSeverityOverride>
                {
                    [DiagnosticCodes.ExternImplFileNotFound] = Trulic.Compiler.Config.ConfigSeverityOverride.Warning,
                },
            };

            var run = VerifyRunner.Run(dir, config: config);

            var configured = Trulic.Compiler.Config.TrulicProjectConfigLoader.ApplyOverrides(run.Diagnostics, config);
            var what = implPresent
                ? string.Join(",", System.Linq.Enumerable.Select(run.Results, r => $"{r.EntryName} {r.State}"))
                : string.Join(",", System.Linq.Enumerable.Select(
                    System.Linq.Enumerable.Where(configured, d => d.Code == DiagnosticCodes.ExternImplFileNotFound),
                    d => $"{d.Code} {d.Severity}"));
            Assert.Equal(
                expected,
                $"{run.StoppedBeforeRunning} {run.HasFailures} {run.Results.Count} "
                + $"{Internal.VerificationPipeline.StopTheRun(run.Diagnostics, config)} {what}");
        }
        finally
        {
            System.IO.Directory.Delete(dir, recursive: true);
        }
    }
}
