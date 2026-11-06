using System;
using System.IO;
using System.Linq;
using Xunit;

namespace Trulic.Verification.Tests.Smt;

/// <summary>
/// The sampler draws a value of the type the binder resolves, read in the
/// module that writes it (Codex P2 on #1286). An imported record's
/// <c>Amount: Signed</c> is its own module's <c>Signed</c>, so a module with
/// a <c>Signed</c> of its own draws the record's amounts from the record's
/// alias, not from its own, and reports no counter-example a valid record
/// cannot be. A check an imported record writes calls its own module's
/// function, so the interpreter does not answer it with a function of this
/// module spelled alike. The module's own alias still narrows its own
/// bindings.
/// </summary>
public sealed class SamplerTypeIdentityTests
{
    private static readonly Lazy<VerifyRun> SharedRun = new(RunAll);

    private static VerifyRun RunAll()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "trulic-sampler-identity-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            File.WriteAllText(Path.Combine(tempDir, "Lib.trulic"), Lib);
            File.WriteAllText(Path.Combine(tempDir, "App.trulic"), App);
            return VerifyRunner.Run(tempDir);
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); }
            catch (IOException) { /* best-effort */ }
            catch (UnauthorizedAccessException) { /* best-effort */ }
        }
    }

    private const string Lib = """
        module Si.Lib

        type Signed: Decimal
          check value > 0.0 rejects NotPositive

        shape Account {
          Amount: Signed
        }

        pure Good(n: Decimal): Boolean
          verify "good" {
            (1.0) == true
            (0.0) == false
          }
        {
          return n > 0.0;
        }

        shape Wallet {
          Amount: Decimal

          check Good(Amount) rejects NotGood
        }
        """;

    // Z3 refuses the inexact `/`, so each claim below is sampled.
    private const string App = """
        module Si.App

        import Si.Lib { Account, Wallet }

        type Signed: Decimal
          check value < 0.0 rejects NotNegative

        pure Good(n: Decimal): Boolean
          verify "good" {
            (-1.0) == true
            (0.0) == false
          }
        {
          return n < 0.0;
        }

        pure Third(a: Account): Rational
          verify "thirds" {
            (Account { Amount: 3.0 }) == 1.0
          }
          verify "a third of an account is not negative" forall (a) {
            (a) >= 0.0
          }
        {
          return a.Amount / 3.0;
        }

        pure Share(w: Wallet): Rational
          verify "shares" {
            (Wallet { Amount: 3.0 }) == 1.0
          }
          verify "a share of a wallet is not negative" forall (w) {
            (w) >= 0.0
          }
        {
          return w.Amount / 3.0;
        }

        pure Halve(s: Signed): Rational
          verify "halves" {
            (-4.0) == -2.0
          }
          verify "a half of its own signed is not positive" forall (s) {
            (s) <= 0.0
          }
        {
          return s / 2.0;
        }
        """;

    private static VerificationResult Claim(string entry) =>
        Assert.Single(SharedRun.Value.Results, r => r.EntryName == entry);

    [Fact]
    public void AnImportedRecordsField_DrawsFromItsOwnModulesAlias()
    {
        var claim = Claim("forall_Third_a_third_of_an_account_is_not_negative");
        Assert.True(claim.State == VerificationState.Verified, $"{claim.State}: {claim.Message}");
    }

    [Fact]
    public void AnImportedRecordsCheck_IsNotAnsweredByThisModulesFunctionOfTheSameName()
    {
        var claim = Claim("forall_Share_a_share_of_a_wallet_is_not_negative");
        Assert.True(claim.State != VerificationState.Failed, $"{claim.State}: {claim.Message}");
    }

    [Fact]
    public void ThisModulesOwnAlias_StillNarrowsItsOwnBinding()
    {
        var claim = Claim("forall_Halve_a_half_of_its_own_signed_is_not_positive");
        Assert.True(claim.State == VerificationState.Verified, $"{claim.State}: {claim.Message}");
    }
}
