using System;
using System.IO;
using System.Linq;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Verification.Smt;
using Xunit;

namespace Trulic.Verification.Tests;

/// <summary>
/// A landing that throws when a row runs (#751, R2.4). The gate leaves a
/// constant to the run: one that fails its alias fails on every path, so the
/// throw is a sure failure (TRULIC2173), whatever the clause declares. A
/// landing the gate proved must never throw: where one does, the proof and
/// the run disagree, and the build raises the soundness alarm (TRULIC3021).
/// Where a landing is unproven, its TRULIC3020 already explains the throw.
/// </summary>
public class LandingRunFailureTests : IDisposable
{
    // The codes are spelled out, not read from DiagnosticCodes, so the file
    // states the contract on its own.
    private const string SureFailure = "TRULIC2173";
    private const string SoundnessAlarm = "TRULIC3021";

    private readonly string _tempDir;

    public LandingRunFailureTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "trulic-landing-run-" + Guid.NewGuid().ToString("N"));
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
    public void AStringConstantThatFailsItsCheck_IsASureFailure_WhenTheRowRuns()
    {
        // The build judges numeric constants only; this one fails at run time.
        File.WriteAllText(Path.Combine(_tempDir, "Run.trulic"), """
            module Run.Probe

            type Code: String
              check value.length == 3 rejects Malformed("a code has three letters")

            pure CodeLength(): Integer
              verify "rows" {
                () == 2
              }
            {
              let code: Code = "ab";
              return code.Value.length;
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        var error = Assert.Single(run.Diagnostics, d => d.Code == SureFailure);
        Assert.Equal(DiagnosticSeverity.Error, error.Severity);
        Assert.StartsWith("`CodeLength_rows` lands a constant that is not a valid Code: ", error.Message, StringComparison.Ordinal);
        // The error points at the landing (`"ab"`), not at the row that ran it.
        Assert.Equal(11, error.Location.Line);
        Assert.Equal(20, error.Location.Column);
        Assert.DoesNotContain(run.Diagnostics, d => d.Code == SoundnessAlarm);
    }

    private const string Proven = """
        module Alarm.Probe

        type WireId: Integer
          check value >= 0 rejects OutOfRange("a wire id is not negative")

        pure Make(i: Integer): Integer
          verify "rows" { (1) == 1 }
        {
          if (i >= 0) {
            let w: WireId = i;
            return w.Value;
          }
          return 0;
        }
        """;

    private static VerificationResult Thrown(string file) => new(
        EntryName: "Make_rows",
        SourceFile: file,
        Line: 7,
        Column: 19,
        State: VerificationState.Unverified,
        Message: "Value '-1' is not a valid WireId: a wire id is not negative (Parameter 'value')",
        TargetFunction: "Alarm.Probe.Make");

    private static VerificationResult Landing(string file, VerificationState state) => new(
        EntryName: "vc.landing.Make.WireId.10.21",
        SourceFile: file,
        Line: 10,
        Column: 21,
        State: state,
        TargetFunction: "Alarm.Probe.Make",
        Claim: ModuleVcClaim.AliasLanding);

    [Fact]
    public void AProvenLandingThatThrows_RaisesTheSoundnessAlarm()
    {
        // No real proof is wrong today, so the run is stated: the gate proved
        // the landing, and the row threw at it anyway.
        const string file = "/probe/Alarm.trulic";
        var modules = new[] { TrulicParser.Parse(Proven) };

        var found = VerifyRunner.LandingRunFailures(
            [Thrown(file)],
            new ModuleVcGenerator.Output([Landing(file, VerificationState.Verified)], []),
            modules,
            [file]).ToList();

        var alarm = Assert.Single(found);
        Assert.Equal("Alarm.Probe", alarm.ModuleName);
        Assert.Equal(SoundnessAlarm, alarm.Diagnostic.Code);
        Assert.Equal(DiagnosticSeverity.Error, alarm.Diagnostic.Severity);
        Assert.Contains("threw at a landing the gate proved valid", alarm.Diagnostic.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AThrowAtAnUnprovenLanding_AddsNothing()
    {
        // Its TRULIC3020 already fails the build; the throw is the
        // counterexample that error names.
        const string file = "/probe/Alarm.trulic";

        var found = VerifyRunner.LandingRunFailures(
            [Thrown(file)],
            new ModuleVcGenerator.Output([Landing(file, VerificationState.Failed)], []),
            [TrulicParser.Parse(Proven)],
            [file]);

        Assert.Empty(found);
    }
}
