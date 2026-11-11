using System;
using System.IO;
using System.Linq;
using Trulic.Compiler.Diagnostics;
using Xunit;

namespace Trulic.Verification.Tests;

/// <summary>Exact arithmetic and explicit storage boundaries through the production pipeline.</summary>
public class DecimalContractPinTests : IDisposable
{
    private readonly string _tempDir;

    public DecimalContractPinTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "trulic-decimal-pin-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); }
        catch (IOException) { /* best-effort */ }
        catch (UnauthorizedAccessException) { /* best-effort */ }
        GC.SuppressFinalize(this);
    }

    private void WriteSource(string name, string content) =>
        File.WriteAllText(Path.Combine(_tempDir, name), content);

    [Fact]
    public void HalvingAtTheScaleLimit_RemainsExact_AndRejectsTheRoundingClaim()
    {
        WriteSource("halve.trulic", """
            module Audit.DecimalPrecision

            pure Halve(a: Decimal): Rational
              verify "ordinary" { (4.0) == 2.0 }
              verify "the smallest positive Decimal halves exactly" {
                (0.0000000000000000000000000001) == 0.00000000000000000000000000005
              }
              verify "a positive input stays positive" forall (a) where a > 0.0 {
                (a) > 0.0
              }
              verify "halving does not round to zero" forall (a) where a > 0.0 {
                (a) == 0.0
              }
            {
              return a * 0.5;
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        Assert.Equal(4, run.Results.Count);
        Assert.Equal(3, run.Results.Count(result => result.State == VerificationState.Verified));
        Assert.Equal(VerificationState.Failed, Assert.Single(run.Results, result => result.EntryName.EndsWith("halving_does_not_round_to_zero", StringComparison.Ordinal)).State);
        var proof = Assert.Single(run.Results, r => r.EntryName == "forall_Halve_a_positive_input_stays_positive");
        Assert.Null(proof.SampledCases);

        var module = Trulic.Compiler.Syntax.TrulicParser.Parse(
            File.ReadAllText(Path.Combine(_tempDir, "halve.trulic")));
        var fn = module.Declarations.OfType<Trulic.Compiler.Ast.FunctionDecl>().Single();
        var z3 = Trulic.Verification.Smt.ProofDischargeEngine.Discharge(fn.ForallBlocks[0], fn, module);
        Assert.Equal(Trulic.Verification.Smt.ProofDischargeEngine.Outcome.Verified, z3.Outcome);

    }

    [Fact]
    public void AnExplicitConversionDefectInAVerifyRow_IsUnverified()
    {
        WriteSource("row-defect.trulic", """
            module Audit.DecimalRowDefect

            pure Square(a: Decimal): Decimal
              verify "ordinary" { (2.0) == 4.0 }
              verify "the vector overflows at run time" {
                (79228162514264337593543950335.0) == 0.0
              }
            {
              return (a * a).toDecimalExact();
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        var row = Assert.Single(
            run.Results, r => r.EntryName.Contains("overflows_at_run_time", StringComparison.Ordinal));
        Assert.Equal(VerificationState.Unverified, row.State);
        Assert.Equal("The exact value exceeds Decimal range.", row.Message);

    }

    [Fact]
    public void AResultLeavingItsAliasRange_IsALandingTheBuildRejects()
    {
        WriteSource("result-alias.trulic", """
            module Audit.ResultAlias

            error AmountError {
              OutOfRange
            }

            type Amount: Rational
              check value >= -1000000.0 && value <= 1000000.0 rejects AmountError.OutOfRange

            pure Sum(a: Amount, b: Amount): Amount
              verify "ordinary" { (1.0, 2.0) == 3.0 }
              verify "addition commutes" forall (a, b) {
                (a, b) == it(b, a)
              }
            {
              return a + b;
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        var landing = Assert.Single(run.Results, r => r.Claim == ModuleVcClaim.AliasLanding);
        Assert.True(landing.State == VerificationState.Failed, landing.Message);
        var error = Assert.Single(run.Diagnostics, d => d.Code == DiagnosticCodes.UnprovenLanding);
        Assert.Contains("may not be a valid Amount", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AnAliasCheck_UsesExactArithmeticAcrossTheDecimalInputRange()
    {
        WriteSource("alias-check-overflow.trulic", """
            module Audit.AliasCheckOverflow

            error BigError {
              OutOfRange
            }

            type Big: Decimal
              check value * value >= 0.0 rejects BigError.OutOfRange

            pure Id(n: Big): Decimal
              verify "inside the band the check can be evaluated on" {
                (2.0) == 2.0
              }
              verify "the check remains exact on this input" {
                (1000000000000000.0) == 1000000000000000.0
              }
              verify "bounded" forall (n) {
                (n) < 100000000000000000000.0
              }
              verify "bounded sampled" forall (n) {
                (n) < 100000000000000000000.0
              }
            {
              return n;
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        Assert.Equal(5, run.Results.Count);
        var inhabitation = Assert.Single(run.Results, result => result.Claim == ModuleVcClaim.CheckSatisfiability);
        Assert.Equal(VerificationState.Verified, inhabitation.State);
        var rows = run.Results.Where(r => r.Claim == ModuleVcClaim.None && !r.EntryName.StartsWith("forall_", StringComparison.Ordinal)).ToArray();
        Assert.Equal(2, rows.Length);
        Assert.All(rows, row => Assert.Equal(VerificationState.Verified, row.State));
        var proved = Assert.Single(run.Results, r => r.EntryName == "forall_Id_bounded");
        Assert.Equal(VerificationState.Failed, proved.State);
        var sampled = SamplerTier.Answer(run, "forall_Id_bounded_sampled");
        Assert.Equal(VerificationState.Failed, sampled.State);

    }

    [Fact]
    public void AResultBeyondDecimalRange_RemainsExactUntilExplicitConversion()
    {
        WriteSource("round-back.trulic", """
            module Audit.RoundBack

            pure Nudge(a: Decimal): Rational
              verify "at the maximum the tenth stays exact" {
                (79228162514264337593543950335.0) == 79228162514264337593543950335.1
              }
              verify "adding a tenth does not decrease" forall (a) {
                (a) >= a
              }
              verify "adding a tenth does not decrease, sampled" forall (a) {
                (a) >= a
              }
              verify "the tenth does not disappear" forall (a) {
                (a) == a
              }
            {
              return a + 0.1;
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        Assert.Equal(4, run.Results.Count);
        Assert.Equal(3, run.Results.Count(result => result.State == VerificationState.Verified));
        Assert.Equal(VerificationState.Failed, Assert.Single(run.Results, result => result.EntryName.EndsWith("the_tenth_does_not_disappear", StringComparison.Ordinal)).State);
        var sampled = SamplerTier.Answer(run, "forall_Nudge_adding_a_tenth_does_not_decrease__sampled");
        Assert.Equal(VerificationState.Verified, sampled.State);
        var proved = Assert.Single(run.Results, r => r.EntryName == "forall_Nudge_adding_a_tenth_does_not_decrease");
        Assert.Null(proved.SampledCases);
        Assert.Null(proved.Reason);

    }
}
