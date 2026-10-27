using System;
using System.IO;
using System.Linq;
using Trulic.Compiler.Diagnostics;
using Xunit;

namespace Trulic.Verification.Tests.Smt;

/// <summary>
/// The Z3 tier reads a rejection a function raises (#751, ADR-0040): a
/// <c>reject</c> statement and a landing whose rejection the clause carries
/// leave the function as that rejection, so a value claim holds only where the
/// function does not reject. Before, the encoder read the body as if every
/// input reached the <c>return</c>, and proved a claim the host refutes.
/// </summary>
public class AliasLandingProofTests : IDisposable
{
    private readonly string _tempDir;

    public AliasLandingProofTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "trulic-alias-landing-" + Guid.NewGuid().ToString("N"));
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
        module Test.LandingProof

        type WireId: Integer
          check value >= 0 rejects OutOfRange("a wire id is not negative")

        pure Make(i: Integer): Integer
          rejects WireId.OutOfRange
          verify "rows" {
            (1) == 1
            (-1) rejects WireId.OutOfRange
          }
          verify "a non-negative input lands" forall (i) where i >= 0 {
            (i) == i
          }
          verify "every input lands" forall (i) where i < 1 {
            (i) == i
          }
        {
          let wire: WireId = i;
          return wire.Value;
        }

        pure Bare(i: Integer): Integer
          rejects OutOfRange
          verify "rows" {
            (1) == 1
            (-1) rejects OutOfRange
          }
          verify "a non-negative input passes" forall (i) where i >= 0 {
            (i) == i
          }
          verify "every input passes" forall (i) {
            (i) == i
          }
        {
          if (i < 0) {
            reject OutOfRange;
          }
          return i;
        }
        """;

    private static VerificationResult Claim(VerifyRun run, string entry) =>
        Assert.Single(run.Results, r => r.EntryName == entry);

    [Fact]
    public void AValueClaim_HoldsWhereTheLandingAccepts_AndFailsWhereItRejects()
    {
        File.WriteAllText(Path.Combine(_tempDir, "Proof.trulic"), Module);

        var run = VerifyRunner.Run(_tempDir);

        Assert.DoesNotContain(run.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal(VerificationState.Verified, Claim(run, "forall_Make_a_non_negative_input_lands").State);
        var landing = Claim(run, "forall_Make_every_input_lands");
        Assert.Equal(VerificationState.Failed, landing.State);
        Assert.Contains("i = -1", landing.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AValueClaim_HoldsWhereABareRejectDoesNotFire_AndFailsWhereItDoes()
    {
        File.WriteAllText(Path.Combine(_tempDir, "Proof.trulic"), Module);

        var run = VerifyRunner.Run(_tempDir);

        Assert.Equal(VerificationState.Verified, Claim(run, "forall_Bare_a_non_negative_input_passes").State);
        var bare = Claim(run, "forall_Bare_every_input_passes");
        Assert.Equal(VerificationState.Failed, bare.State);
        Assert.Contains("i = -", bare.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void RejectionCompleteness_RunsForAWholeErrorInAnyChannel()
    {
        // ADR-0010 as amended: the whole error in the SECOND channel owes its
        // members too. A row witnesses `DivideByZero`; `Overflow` has no site.
        File.WriteAllText(Path.Combine(_tempDir, "Channels.trulic"), """
            module Test.LandingChannels

            error MathError {
              DivideByZero
              Overflow
            }

            type WireId: Integer
              check value >= 0 rejects OutOfRange("a wire id is not negative")

            pure Mixed(i: Integer, d: Integer): Integer
              rejects WireId.OutOfRange | MathError
              verify "rows" {
                (4, 2) == 2
                (4, 0) rejects MathError.DivideByZero
                (1, 2) rejects WireId.OutOfRange
              }
            {
              if (d == 0) {
                reject MathError.DivideByZero;
              }
              let w: WireId = i - d;
              return w.Value;
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        Assert.Equal(VerificationState.Verified, Claim(run, "vc.reject.Mixed.DivideByZero").State);
        Assert.Equal(VerificationState.Failed, Claim(run, "vc.reject.Mixed.Overflow").State);
    }
}
