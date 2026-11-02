using System;
using System.IO;
using System.Linq;
using Xunit;

namespace Trulic.Verification.Tests.Smt;

/// <summary>
/// What Z3 assumes of a value is what the declarations its type names say,
/// each read in the module that writes it (the sweep after Codex P2 on
/// #1286). An imported record's <c>Amount: Signed</c> carries its own
/// module's alias's checks, and its <c>Owner: Person</c> its own module's
/// record's checks, even where the proving module declares a
/// <c>Signed</c> and a <c>Person</c> of its own; so does a <c>let</c> typed
/// off an imported function's result, and each link of an alias chain after
/// the first (an imported <c>type Mid: Base</c> is its module's <c>Base</c>).
/// Read through this module's names, each assumed a fact the value does not
/// have: a false claim was proven, and an inhabited alias was reported empty.
/// </summary>
public sealed class ProofTypeIdentityTests
{
    private const string Unproven = "TRULIC3020";

    private static readonly Lazy<VerifyRun> SharedRun = new(RunAll);

    private static VerifyRun RunAll()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "trulic-proof-identity-" + Guid.NewGuid().ToString("N"));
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
        module Pi.Lib

        type Signed: Integer
          check value > 0 rejects NotPositive

        shape Account {
          Amount: Signed
        }

        shape Person {
          Age: Integer

          check Age > 0 rejects Unborn
        }

        shape Holder {
          Owner: Person
        }

        type Base: Integer
          check value > 0 rejects NotPositive

        type Mid: Base

        pure Make(n: Integer): Signed
          verify "makes" {
            (5) == 5
            (0) == 1
          }
        {
          if (n > 0) {
            let s: Signed = n;
            return s;
          }
          return 1;
        }
        """;

    // Each claim and the landing are false of a valid value: an Account of
    // amount 3, a Holder of a Person of age 3, `Make(100)`.
    private const string App = """
        module Pi.App

        import Pi.Lib { Account, Holder, Make, Mid }

        type Signed: Integer
          check value < 0 rejects NotNegative

        shape Person {
          Age: Integer

          check Age < 0 rejects Odd
        }

        type Neg: Integer
          check value < 0 rejects NotNeg

        type Base: Integer
          check value < 0 rejects NotNegativeBase

        type Small: Mid
          check value > 5 rejects TooSmall

        pure Keep(s: Small, b: Base): Integer
          verify "keeps" {
            (6, -1) == 6
          }
        {
          return s;
        }

        pure Amount(a: Account): Integer
          verify "amounts" {
            (Account { Amount: 3 }) == 3
          }
          verify "an amount is negative" forall (a) {
            (a) < 0
          }
        {
          return a.Amount;
        }

        pure Age(h: Holder): Integer
          verify "ages" {
            (Holder { Owner: Pi.Lib.Person { Age: 3 } }) == 3
          }
          verify "an age is negative" forall (h) {
            (h) < 0
          }
        {
          return h.Owner.Age;
        }

        pure Use(k: Integer): Integer
          verify "uses" {
            (5) == 0
          }
        {
          let s = Make(k);
          let n: Neg = s - 10;
          return 0;
        }

        pure Flip(s: Signed, p: Person): Integer
          verify "flips" {
            (-3, Person { Age: -1 }) == 3
          }
        {
          return 0 - s;
        }
        """;

    private static VerificationResult Claim(string entry) =>
        Assert.Single(SharedRun.Value.Results, r => r.EntryName == entry);

    [Fact]
    public void AnImportedRecordsAliasField_CarriesItsOwnModulesChecks()
    {
        var claim = Claim("forall_Amount_an_amount_is_negative");
        Assert.True(claim.State == VerificationState.Failed, $"{claim.State}: {claim.Message}");
    }

    [Fact]
    public void AnImportedRecordsRecordField_CarriesItsOwnModulesChecks()
    {
        var claim = Claim("forall_Age_an_age_is_negative");
        Assert.True(claim.State == VerificationState.Failed, $"{claim.State}: {claim.Message}");
    }

    [Fact]
    public void ALetTypedOffAnImportedResult_IsNotThisModulesAliasOfTheSameName()
    {
        var landing = Assert.Single(SharedRun.Value.Results, r => r.EntryName.StartsWith("vc.landing.Use.Neg.", StringComparison.Ordinal));
        Assert.True(landing.State != VerificationState.Verified, $"{landing.State}: {landing.Message}");
        Assert.Contains(SharedRun.Value.ModuleDiagnostics, d => d.ModuleName == "Pi.App" && d.Diagnostic.Code == Unproven);
    }

    [Fact]
    public void AnAliasChainsLaterLink_IsTheBaseItsDeclarationWrites()
    {
        var check = Claim("vc.check.Small");
        Assert.True(check.State == VerificationState.Verified, $"{check.State}: {check.Message}");
    }
}
