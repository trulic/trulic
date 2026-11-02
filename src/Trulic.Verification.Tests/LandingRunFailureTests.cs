using System;
using System.IO;
using System.Linq;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Verification.Smt;
using Xunit;

namespace Trulic.Verification.Tests;

/// <summary>
/// A landing that throws when a row runs (#751, R2.4). A row whose own input
/// fails the alias of the parameter it is passed to fails on every run: a
/// sure failure at that input (TRULIC2173), not the gate's. A landing the gate
/// proved must never throw: where one does, the proof and the run disagree,
/// and the build raises the soundness alarm (TRULIC3021), only where the gate
/// proved that function's landings of that alias. Where one of them is
/// unproven, its TRULIC3020 already explains the throw. The command line and
/// the editor read a throw by the same rule.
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
    public void AStringConstantThatFailsItsCheck_IsASureFailure_BeforeAnyRowRuns()
    {
        // The build judges the constant itself, so no row needs to reach it.
        File.WriteAllText(Path.Combine(_tempDir, "Run.trulic"), """
            module Run.Probe

            type Code: String
              check value.Length == 3 rejects Malformed("a code has three letters")

            pure CodeLength(): Integer
              verify "rows" {
                () == 2
              }
            {
              let code: Code = "ab";
              return code.Value.Length;
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        var error = Assert.Single(run.Diagnostics, d => d.Code == SureFailure);
        Assert.Equal(DiagnosticSeverity.Error, error.Severity);
        Assert.StartsWith("\"ab\" is not a valid Code: it fails `value.Length == 3`", error.Message, StringComparison.Ordinal);
        // The error points at the landing (`"ab"`), not at a row.
        Assert.Equal(11, error.Location.Line);
        Assert.Equal(20, error.Location.Column);
        Assert.DoesNotContain(run.Diagnostics, d => d.Code == SoundnessAlarm);
    }

    [Fact]
    public void ARowInputThatFailsItsParametersAlias_IsTheRowsOwnSureFailure()
    {
        // `Minus(5)` is -5, which the row converts into `w: WireId` before
        // `Show` runs. No landing of `Show` threw, and the gate proved none.
        File.WriteAllText(Path.Combine(_tempDir, "Row.trulic"), """
            module Row.Probe

            type WireId: Integer
              check value >= 0 rejects OutOfRange("a wire id is not negative")

            pure Minus(x: Integer): Integer
              verify "m" {
                (5) == -5
              }
            {
              return x - 10;
            }

            pure Show(w: WireId): Integer
              verify "s" {
                (1) == 1
                (Minus(5)) == -5
              }
            {
              return w.Value;
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        Assert.DoesNotContain(run.Diagnostics, d => d.Code == SoundnessAlarm);
        var error = Assert.Single(run.Diagnostics, d => d.Code == SureFailure);
        Assert.Equal((17, 6), (error.Location.Line, error.Location.Column));
        Assert.StartsWith(
            "`Show_s_Case2` passes `Minus(5)` as `w`, which is not a valid WireId: ",
            error.Message, StringComparison.Ordinal);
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
    public void AThrowWhereTheGateProvedNoLandingOfThatAlias_IsNoAlarm()
    {
        // The alarm accuses a proof; with no proven landing of `WireId` in
        // `Make`, there is none to accuse.
        const string file = "/probe/Alarm.trulic";

        var found = VerifyRunner.LandingRunFailures(
            [Thrown(file)],
            new ModuleVcGenerator.Output([], []),
            [TrulicParser.Parse(Proven)],
            [file]);

        Assert.Empty(found);
    }

    [Fact]
    public void AnUnprovenLandingElsewhere_DoesNotHideTheAlarm()
    {
        // The unproven landing is another function's: it explains only its
        // own throws.
        const string file = "/probe/Alarm.trulic";
        var elsewhere = Landing(file, VerificationState.Failed) with
        {
            EntryName = "vc.landing.Other.WireId.20.5",
            TargetFunction = "Alarm.Probe.Other",
        };

        var found = VerifyRunner.LandingRunFailures(
            [Thrown(file)],
            new ModuleVcGenerator.Output([Landing(file, VerificationState.Verified), elsewhere], []),
            [TrulicParser.Parse(Proven)],
            [file]).ToList();

        Assert.Equal(SoundnessAlarm, Assert.Single(found).Diagnostic.Code);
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
    // A record's guard throws RecordValidationException, "Not a valid T: …",
    // and the run reads it by the same rule (#751, plan step 5).

    [Fact]
    public void ARecordRowInputThatFailsItsChecks_IsTheRowsOwnSureFailure()
    {
        // `Open(-2)` builds an Account its check refuses, before `Show` runs.
        // `Open`'s own landing is TRULIC3020, which explains its own row.
        File.WriteAllText(Path.Combine(_tempDir, "Rec.trulic"), """
            module Rec.Probe

            shape Account {
              Balance: Integer
              Limit: Integer

              check Balance >= 0 rejects Negative("a balance is not negative")
            }

            pure Open(n: Integer): Account
              verify "o" {
                (1) == Account { Balance: 1, Limit: 10 }
              }
            {
              return Account { Balance: n, Limit: 10 };
            }

            pure Show(a: Account): Integer
              verify "s" {
                (Open(1)) == 1
                (Open(-2)) == 1
              }
            {
              return a.Balance;
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        Assert.DoesNotContain(run.Diagnostics, d => d.Code == SoundnessAlarm);
        var error = Assert.Single(run.Diagnostics, d => d.Code == SureFailure);
        Assert.Equal((21, 6), (error.Location.Line, error.Location.Column));
        Assert.StartsWith(
            "`Show_s_Case2` passes `Open(-2)` as `a`, which is not a valid Account: Not a valid Account: a balance is not negative.",
            error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AProvenRecordLandingThatThrows_RaisesTheSoundnessAlarm()
    {
        const string source = """
            module Alarm.Records

            shape Account {
              Balance: Integer

              check Balance >= 0 rejects Negative("a balance is not negative")
            }

            pure Make(i: Integer): Integer
              verify "rows" { (1) == 1 }
            {
              if (i >= 0) {
                let a = Account { Balance: i };
                return a.Balance;
              }
              return 0;
            }
            """;
        const string file = "/probe/Records.trulic";
        var thrown = new VerificationResult(
            EntryName: "Make_rows",
            SourceFile: file,
            Line: 10,
            Column: 19,
            State: VerificationState.Unverified,
            Message: "Not a valid Account: a balance is not negative",
            TargetFunction: "Alarm.Records.Make");
        var landing = new VerificationResult(
            EntryName: "vc.landing.Make.Account.13.17",
            SourceFile: file,
            Line: 13,
            Column: 17,
            State: VerificationState.Verified,
            TargetFunction: "Alarm.Records.Make",
            Claim: ModuleVcClaim.AliasLanding);

        var found = VerifyRunner.LandingRunFailures(
            [thrown],
            new ModuleVcGenerator.Output([landing], []),
            [TrulicParser.Parse(source)],
            [file]).ToList();

        Assert.Equal(SoundnessAlarm, Assert.Single(found).Diagnostic.Code);
    }
}
