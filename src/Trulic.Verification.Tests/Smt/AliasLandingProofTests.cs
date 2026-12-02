using System;
using System.IO;
using System.Linq;
using Trulic.Compiler.Config;
using Trulic.Compiler.Diagnostics;
using Xunit;

namespace Trulic.Verification.Tests.Smt;

/// <summary>
/// The Z3 tier reads a rejection a function raises (#751, ADR-0041): a
/// <c>reject</c> statement and a landing whose rejection the clause carries
/// leave the function as that rejection. An input the function rejects leaves
/// a value claim's domain, as an input a <c>check</c> rejects does (§6.9.2),
/// so a claim speaks of the inputs the function returns a value for. A claim
/// false on a returning input still fails.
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
          verify "a returning input is zero" forall (i) where i < 2 {
            (i) == 0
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
          verify "a returning input is zero" forall (i) where i < 2 {
            (i) == 0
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
    public void AnInputTheLandingRejects_LeavesTheClaimsDomain()
    {
        File.WriteAllText(Path.Combine(_tempDir, "Proof.trulic"), Module);

        var run = VerifyRunner.Run(_tempDir);

        Assert.DoesNotContain(run.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal(VerificationState.Verified, Claim(run, "forall_Make_a_non_negative_input_lands").State);
        Assert.Equal(VerificationState.Verified, Claim(run, "forall_Make_every_input_lands").State);
    }

    [Fact]
    public void AnInputABareRejectRejects_LeavesTheClaimsDomain()
    {
        File.WriteAllText(Path.Combine(_tempDir, "Proof.trulic"), Module);

        var run = VerifyRunner.Run(_tempDir);

        Assert.Equal(VerificationState.Verified, Claim(run, "forall_Bare_a_non_negative_input_passes").State);
        Assert.Equal(VerificationState.Verified, Claim(run, "forall_Bare_every_input_passes").State);
    }

    [Theory]
    [InlineData("forall_Make_a_returning_input_is_zero")]
    [InlineData("forall_Bare_a_returning_input_is_zero")]
    public void AClaimFalseOnAReturningInput_StillFails(string entry)
    {
        // The differential: the domain loses the rejected inputs only. The
        // claim holds at 0 and fails at 1, the one returning input it is false
        // on; a rejected input is never the counter-example.
        File.WriteAllText(Path.Combine(_tempDir, "Proof.trulic"), Module);

        var run = VerifyRunner.Run(_tempDir);

        var claim = Claim(run, entry);
        Assert.Equal(VerificationState.Failed, claim.State);
        Assert.Contains("i = 1", claim.Message, StringComparison.Ordinal);
    }

    [Theory]
    // The arm runs only where `k == 7`, so its landing rejects only there.
    // Read under the pattern alone, the landing rejected every negative `i`
    // and emptied the claim's domain, which Verified a false claim (B-1).
    [InlineData("_ when k == 7")]
    // The control: a pattern, not a guard, already stood on the path.
    [InlineData("7")]
    public void ALandingInAnArm_RejectsOnlyWhereTheArmRuns(string arm)
    {
        File.WriteAllText(Path.Combine(_tempDir, "Arm.trulic"), $$"""
            module Test.LandingArm

            type A: Integer
              check value >= 0 rejects ANeg("a is not negative")

            pure F(i: Integer, k: Integer): Integer
              rejects A.ANeg
              verify "rows" {
                (1, 0) == 0
                (5, 7) == 5
                (-1, 7) rejects A.ANeg
              }
              verify "negative inputs give 99" forall (i, k) where i < 0 {
                (i, k) == 99
              }
            {
              return match k {
                {{arm}} => A(i).Value
                _ => 0
              };
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        var claim = Claim(run, "forall_F_negative_inputs_give_99");
        Assert.Equal(VerificationState.Failed, claim.State);
    }

    [Fact]
    public void AnOperandOfAComparison_IsNoLanding_SoTheClaimIsNotVacuous()
    {
        // `n > 2000` runs as `n.Value > 2000`: the literal is typed by the
        // other operand but never becomes a `Small`. Read as a landing, it
        // refused the claim here, and once every landing position is encoded
        // it would fail on every input, reject every input under the carried
        // clause, and leave the claim an empty domain to be Verified over.
        // The claim is false on every input the function returns for.
        File.WriteAllText(Path.Combine(_tempDir, "Operand.trulic"), """
            module Test.LandingOperand

            type Small: Integer
              check value <= 1000 rejects TooBig("a small number is at most 1000")

            pure Flag(i: Integer): Integer
              rejects Small.TooBig
              verify "rows" {
                (5) == 0
                (2000) rejects Small.TooBig
              }
              verify "never seven" forall (i) {
                (i) == 7
              }
            {
              let n: Small = i;
              if (n > 2000) {
                return 1;
              }
              return 0;
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        Assert.Equal(VerificationState.Failed, Claim(run, "forall_Flag_never_seven").State);
    }

    [Fact]
    public void ARejectAndTheSameCheck_GetOneVerdict()
    {
        // A `reject` statement and the `check` the build says it can be
        // written as are one function; the tier answers both alike.
        File.WriteAllText(Path.Combine(_tempDir, "Twins.trulic"), """
            module Test.LandingTwins

            error E {
              Neg
            }

            pure ByCheck(i: Integer): Integer
              rejects E
              check i >= 0 rejects E.Neg
              verify "rows" {
                (1) == 1
                (-1) rejects E.Neg
              }
              verify "every input" forall (i) {
                (i) == i
              }
            {
              return i;
            }

            pure ByReject(i: Integer): Integer
              rejects E
              verify "rows" {
                (1) == 1
                (-1) rejects E.Neg
              }
              verify "every input" forall (i) {
                (i) == i
              }
            {
              if (i < 0) {
                reject E.Neg;
              }
              return i;
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        Assert.Equal(VerificationState.Verified, Claim(run, "forall_ByCheck_every_input").State);
        Assert.Equal(VerificationState.Verified, Claim(run, "forall_ByReject_every_input").State);
    }

    [Fact]
    public void ACalleeLanding_IsReadAgainstTheCalleesClause()
    {
        // `ToWire` declares no rejection, so its landing throws at run time:
        // it is not `F`'s rejection, and it must not take an input out of
        // `F`'s claims. Read against `F`'s clause, it excluded every input
        // below 5 and blessed "never negative".
        File.WriteAllText(Path.Combine(_tempDir, "Frames.trulic"), """
            module Test.LandingFrames

            type WireId: Integer
              check value >= 0 rejects OutOfRange("a wire id is not negative")

            pure ToWire(i: Integer): WireId
              verify "rows" {
                (1) == 1
              }
            {
              return i;
            }

            pure F(i: Integer): Integer
              rejects WireId.OutOfRange
              verify "rows" {
                (9) == 4
                (-1) rejects WireId.OutOfRange
              }
              verify "shift" forall (i) where i >= 0 {
                (i) == i - 5
              }
              verify "never negative" forall (i) where i >= 0 {
                (i) >= 0
              }
            {
              let a: WireId = i;
              let b: WireId = ToWire(a.Value - 5);
              return b.Value;
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        var shift = Claim(run, "forall_F_shift");
        Assert.Equal(VerificationState.Verified, shift.State);
        // Z3 does not read the landing's checks, and the sample's landing
        // throws: the landing gate answers for it, so the proof is not
        // disputed, and the run says it could not check it (#1049).
        Assert.Equal(CrossCheckKind.NotRun, shift.CrossCheck?.Kind);
        Assert.StartsWith("a landing threw when run", shift.CrossCheck!.Detail, StringComparison.Ordinal);
        var negative = Claim(run, "forall_F_never_negative");
        Assert.Equal(VerificationState.Failed, negative.State);
        Assert.Contains("i = ", negative.Message, StringComparison.Ordinal);
        // Z3's counterexample runs into the same throwing landing, which
        // says nothing about the claim: not run, never a confirmation (#1049).
        Assert.Equal(CrossCheckKind.NotRun, negative.CrossCheck?.Kind);
        Assert.StartsWith("a landing threw when run", negative.CrossCheck!.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void ALandingAtAnArgument_IsReadTheSameInAnInlinedCallee()
    {
        // `H` lands `i` at an argument. The tier reads that landing (R2.9,
        // #751): `H` carries its rejection, so a negative `i` leaves the
        // claim's domain and the claim proves. `G` reaches the same landing
        // through `H` and gets the same verdict; it was once proved while
        // `H` was refused, because only the top-level body was searched.
        File.WriteAllText(Path.Combine(_tempDir, "Inlined.trulic"), """
            module Test.LandingInlined

            type WireId: Integer
              check value >= 0 rejects OutOfRange("a wire id is not negative")

            pure Use(w: WireId): Integer
              verify "rows" {
                (WireId(1)) == 1
              }
            {
              return w.Value;
            }

            pure H(i: Integer): Integer
              rejects WireId.OutOfRange
              verify "rows" {
                (1) == 1
                (-1) rejects WireId.OutOfRange
              }
              verify "every input" forall (i) {
                (i) == i
              }
            {
              return Use(i);
            }

            pure G(i: Integer): Integer
              rejects WireId.OutOfRange
              verify "rows" {
                (1) == 1
                (-1) rejects WireId.OutOfRange
              }
              verify "every input" forall (i) {
                (i) == i
              }
            {
              return H(i);
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        var top = Claim(run, "forall_H_every_input");
        var inlined = Claim(run, "forall_G_every_input");
        Assert.Equal(VerificationState.Verified, top.State);
        Assert.Equal(top.State, inlined.State);
    }

    [Fact]
    public void ALandingInACheck_RefusesTheClaim()
    {
        // `Use(i)` in `P`'s check lands `i` at an argument; the tier does not
        // encode that landing, so it refuses rather than reading the check as
        // a plain precondition.
        File.WriteAllText(Path.Combine(_tempDir, "CheckLanding.trulic"), """
            module Test.LandingInCheck

            type WireId: Integer
              check value >= 0 rejects OutOfRange("a wire id is not negative")
              check value < 1000 rejects TooBig("a wire id is under a thousand")

            pure Use(w: WireId): Integer
              verify "rows" {
                (WireId(1)) == 1
              }
            {
              return w.Value;
            }

            pure P(i: Integer): Integer
              rejects WireId.OutOfRange | WireId.TooBig
              check Use(i) < 100 rejects WireId.TooBig
              verify "p" {
                (1) == 1
                (500) rejects WireId.TooBig
                (-1) rejects WireId.OutOfRange
              }
              verify "every input" forall (i) {
                (i) == i
              }
            {
              let w: WireId = i;
              return w.Value;
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        var claim = Claim(run, "forall_P_every_input");
        Assert.NotEqual(VerificationState.Verified, claim.State);
        Assert.Contains("does not encode", claim.Message, StringComparison.Ordinal);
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

        var config = TrulicProjectConfig.Empty with
        {
            Diagnostics = new System.Collections.Generic.Dictionary<string, ConfigSeverityOverride>
            {
                [DiagnosticCodes.DeadContractMember] = ConfigSeverityOverride.Warning,
            },
        };
        var run = VerifyRunner.Run(_tempDir, config: config);

        Assert.Equal(VerificationState.Verified, Claim(run, "vc.reject.Mixed.DivideByZero").State);
        Assert.Equal(VerificationState.Failed, Claim(run, "vc.reject.Mixed.Overflow").State);
    }

    /// <summary>
    /// A row's rejection arms carry the kind, not the payload, so a claim
    /// that states a payload is refused: compared by kind it would pass on
    /// any payload of that kind. Source writes no `rejects` row in a `forall`
    /// block (TRULIC1001), so the claim is built from a concrete row's
    /// expectation and discharged directly.
    /// </summary>
    [Fact]
    public void ARejectsClaimThatStatesAPayload_IsRefused()
    {
        var module = Trulic.Compiler.Syntax.TrulicParser.Parse("""
            module Test.PayloadClaim

            error E {
              Bad(Code: Integer)
            }

            pure P(n: Integer): Integer
              rejects E
              verify "rows" {
                (1) == 1
                (0) rejects E.Bad { Code: 999 }
              }
              verify "zero" forall (n) where n == 0 {
                (n) == n
              }
            {
              if (n <= 0) {
                reject E.Bad { Code: n };
              }
              return n;
            }
            """);
        var fn = module.Declarations.OfType<Trulic.Compiler.Ast.FunctionDecl>().Single();
        var row = fn.VerifyBlocks[0].Assertions[1];
        var proof = fn.ForallBlocks[0];
        var claim = proof with
        {
            Assertions = [proof.Assertions[0] with { Expected = row.Expected }],
        };

        var result = Trulic.Verification.Smt.ProofDischargeEngine.Discharge(claim, fn, module);

        Assert.NotEqual(Trulic.Verification.Smt.ProofDischargeEngine.Outcome.Verified, result.Outcome);
        Assert.Contains("payload", result.Detail ?? "", StringComparison.Ordinal);
    }
}
