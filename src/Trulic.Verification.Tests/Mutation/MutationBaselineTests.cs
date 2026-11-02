using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Trulic.Verification.Mutation;
using Xunit;

namespace Trulic.Verification.Tests.Mutation;

/// <summary>
/// The green-baseline smart constructor's contract: <see cref="MutationBaseline.From"/>
/// refuses Result-style — naming the offenders — on any non-green run, and a
/// green run's value records the effective-oracle honesty figures (Verified
/// rows in, Refused rows counted out).
/// </summary>
public sealed class MutationBaselineTests : IDisposable
{
    private readonly string _tempDir;

    public MutationBaselineTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "trulic-mutbase-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); }
        catch (IOException) { /* best-effort */ }
        catch (UnauthorizedAccessException) { /* best-effort */ }
    }

    private VerifyRun RunSource(string source)
    {
        var path = Path.Combine(_tempDir, Guid.NewGuid().ToString("N") + ".trulic");
        File.WriteAllText(path, source);
        return VerifyRunner.RunFiles(new[] { path });
    }

    private const string GreenSource = """
        module Probe.MutationBaselineGreen

        pure Step(n: Integer): Integer
          verify "step" {
            (1) == 2
            (-1) == -2
          }
        {
          if (n > 0) {
            return n + 1;
          }
          return n - 1;
        }
        """;

    [Fact]
    public void From_GreenRun_CarriesEffectiveOracle()
    {
        var run = RunSource(GreenSource);
        var result = MutationBaseline.From(run, config: null);

        Assert.True(result.IsOk, result.IsError ? result.Error.ToString() : "");
        var baseline = result.Value;
        Assert.Equal(2, baseline.EffectiveOracleSize);
        Assert.Equal(0, baseline.RefusedVerifyRowCount);
        Assert.All(baseline.OracleRows, r => Assert.Equal(VerificationState.Verified, r.State));
        Assert.Single(baseline.Modules);
        Assert.Equal(run.ModulePaths, baseline.ModulePaths);
        // Branch tables ride the baseline: Step's `if` is one decision point.
        var site = Assert.Single(baseline.BranchTables["Probe.MutationBaselineGreen.Step"]);
        Assert.Equal(2, site.Outcomes.Count);
    }

    [Fact]
    public void From_FailingVerifyRow_RefusesNamingTheRow()
    {
        var run = RunSource("""
            module Probe.MutationBaselineRed

            pure Step(n: Integer): Integer
              verify "step" {
                (1) == 3
              }
            {
              return n + 1;
            }
            """);
        var result = MutationBaseline.From(run, config: null);

        Assert.True(result.IsError);
        Assert.Equal("baseline verify rows are not green", result.Error.Reason);
        var offender = Assert.Single(result.Error.Offenders);
        Assert.Contains("step", offender, StringComparison.Ordinal);
        Assert.Contains("Failed", offender, StringComparison.Ordinal);
    }

    [Fact]
    public void From_FailingVerifyRow_WithSkip_RecordsItsDeclaration_AndKeepsTheRest()
    {
        // Q48: the build's mutation step skips the declaration whose rows
        // failed instead of refusing the whole run.
        var run = RunSource("""
            module Probe.MutationBaselineSkip

            pure Red(n: Integer): Integer
              verify "red" {
                (1) == 3
              }
            {
              return n + 1;
            }

            pure Green(n: Integer): Integer
              verify "green" {
                (1) == 2
              }
            {
              return n + 1;
            }
            """);

        var result = MutationBaseline.From(run, skipFailedDeclarations: true, config: null);

        Assert.True(result.IsOk, result.IsError ? result.Error.ToString() : "");
        Assert.Equal(new[] { "Probe.MutationBaselineSkip.Red" }, result.Value.SkippedTargets);
        var oracle = Assert.Single(result.Value.OracleRows);
        Assert.Equal("Probe.MutationBaselineSkip.Green", oracle.TargetFunction);
    }

    [Fact]
    public void From_ErrorDiagnostic_RefusesNamingTheCode()
    {
        var run = RunSource("""
            module Probe.MutationBaselineBroken

            pure Step(n: Integer): Integer
              verify "step" {
                (1) == 2
              }
            {
              return ghost + 1;
            }
            """);
        var result = MutationBaseline.From(run, config: null);

        Assert.True(result.IsError);
        Assert.Equal("baseline run has error diagnostics", result.Error.Reason);
        Assert.NotEmpty(result.Error.Offenders);
        Assert.All(result.Error.Offenders, o => Assert.StartsWith("TRULIC", o, StringComparison.Ordinal));
        Assert.Contains(result.Error.Offenders, o => o.Contains("ghost", StringComparison.Ordinal));
    }

    [Fact]
    public void From_RefusedRows_ArePermittedButExcludedFromTheOracle()
    {
        // A Refused verify row is hard to produce end-to-end, so the gate's
        // exclusion arithmetic is pinned against a hand-built run whose
        // modules still come from a real, analysis-clean baseline.
        var green = RunSource(GreenSource);
        Assert.True(MutationBaseline.From(green, config: null).IsOk);

        var verified = green.Results.First(r => r.State == VerificationState.Verified);
        var refused = verified with
        {
            EntryName = verified.EntryName + "_refused",
            State = VerificationState.Refused,
            Message = "declined",
        };
        var synthetic = new VerifyRun(Array.Empty<Trulic.Compiler.Diagnostics.Diagnostic>(),
            new[] { verified, refused })
        {
            Modules = green.Modules,
            ModulePaths = green.ModulePaths,
            BranchTables = green.BranchTables,
        };

        var result = MutationBaseline.From(synthetic, config: null);
        Assert.True(result.IsOk);
        Assert.Equal(1, result.Value.EffectiveOracleSize);
        Assert.Equal(1, result.Value.RefusedVerifyRowCount);
        Assert.DoesNotContain(result.Value.OracleRows, r => r.State == VerificationState.Refused);
    }

    [Fact]
    public void From_RunWithoutModules_Refuses()
    {
        var empty = new VerifyRun(
            Array.Empty<Trulic.Compiler.Diagnostics.Diagnostic>(),
            Array.Empty<VerificationResult>());
        var result = MutationBaseline.From(empty, config: null);
        Assert.True(result.IsError);
        Assert.Equal("baseline run carries no modules", result.Error.Reason);
    }

    [Fact]
    public void Run_ExecutesTheFullPipeline_AndGates()
    {
        var path = Path.Combine(_tempDir, "green.trulic");
        File.WriteAllText(path, GreenSource);

        var result = MutationBaseline.Run(new[] { path });
        Assert.True(result.IsOk);
        Assert.Equal(2, result.Value.EffectiveOracleSize);
    }
}
