using System;
using System.IO;
using Xunit;

namespace Trulic.Verification.Tests.Smt;

/// <summary>
/// The sampler reads an alias value as the host does (#751, R2.10): it
/// evaluates <c>.Value</c>, and a sample whose landing the function's clause
/// carries is a rejected input, so it leaves the claim's domain rather than
/// failing the claim. A sampled claim over an alias-typed input is then
/// judged, not refused.
/// </summary>
public class SamplerLandingTests : IDisposable
{
    private readonly string _tempDir;

    public SamplerLandingTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "trulic-sampler-landing-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); }
        catch (IOException) { /* best-effort */ }
        catch (UnauthorizedAccessException) { /* best-effort */ }
        GC.SuppressFinalize(this);
    }

    private const string Module = """
        module Sampler.Landing

        error MoneyError {
          Negative
        }

        type Money: Decimal
          check value >= 0.0 rejects MoneyError.Negative
          check value <= 1000000.0 rejects MoneyError.Negative

        type WireId: Integer
          check value >= 0 rejects OutOfRange("a wire id is not negative")

        pure Half(w: Money): Decimal
          verify "happy" { (2.0) == 1.0 }
          verify "half is no more" forall (w) {
            (w) <= w.Value
          }
        {
          return w.Value / 2.0;
        }

        pure Shift(i: Integer): Decimal
          rejects WireId.OutOfRange
          verify "happy" {
            (7) == 1.0
            (1) rejects WireId.OutOfRange
          }
          verify "a shifted wire halves to at most itself" forall (i) where i > -100 && i < 100 {
            (i) <= i
          }
        {
          let w: WireId = i - 5;
          return w.Value / 2.0;
        }
        """;

    private VerificationResult Claim(string entry)
    {
        File.WriteAllText(Path.Combine(_tempDir, "Sampler.trulic"), Module);
        var run = VerifyRunner.Run(_tempDir);
        return Assert.Single(run.Results, r => r.EntryName == entry);
    }

    [Fact]
    public void AClaimOverAnAliasValue_IsSampled()
    {
        // Z3 refuses the decimal `/`, so the sampler judges the claim; it
        // reads `w.Value` from each sampled Money.
        var claim = Claim("forall_Half_half_is_no_more");

        Assert.Equal(VerificationState.Verified, claim.State);
        Assert.NotNull(claim.SampledCases);
        Assert.True(claim.SampledCases > 0);
    }

    [Fact]
    public void ASampleTheCarriedLandingRejects_LeavesTheDomain()
    {
        // `i - 5` lands as a WireId and rejects for i < 5, which the clause
        // carries: those samples are rejected inputs, not failures.
        var claim = Claim("forall_Shift_a_shifted_wire_halves_to_at_most_itself");

        Assert.Equal(VerificationState.Verified, claim.State);
        Assert.NotNull(claim.SampledCases);
        Assert.True(claim.SampledCases > 0);
    }
}
