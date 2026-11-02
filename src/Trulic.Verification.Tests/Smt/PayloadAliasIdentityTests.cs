using System;
using System.IO;
using System.Linq;
using Xunit;

namespace Trulic.Verification.Tests.Smt;

/// <summary>
/// What Z3 assumes of a value a case of an imported union holds is what its
/// own module's alias says (Codex round 3 on #1286): <c>Bumped(Amount: Years)</c>
/// and the type case <c>Pick(Years)</c> hold the importing module's
/// <c>Years</c>, never the proving module's alias of that name. Read by name,
/// the proving module's positive <c>Years</c> was assumed of a negative
/// payload, and a false claim was proven.
/// </summary>
public sealed class PayloadAliasIdentityTests
{
    private static readonly Lazy<VerifyRun> SharedRun = new(RunAll);

    private static VerifyRun RunAll()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "trulic-payload-identity-" + Guid.NewGuid().ToString("N"));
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
        module Py.Lib

        type Years: Integer
          check value < 0 rejects NotNegative

        union Ev {
          Bumped(Amount: Years)
          Reset
        }

        union Pick(Years) {
          Empty
        }
        """;

    private const string App = """
        module Py.App

        import Py.Lib { Ev, Pick }

        type Years: Integer
          check value > 0 rejects NotPositive

        pure Amount(e: Ev): Integer
          verify "amounts" {
            (Ev.Bumped(-2)) == -2
            (Ev.Reset) == 1
          }
          verify "an amount is positive" forall (e) {
            (e) > 0
          }
        {
          return match e {
            Ev.Bumped(a) => a
            Ev.Reset => 1
          };
        }

        pure Picked(p: Pick): Integer
          verify "picks" {
            (Pick.Empty) == 1
          }
          verify "a pick is positive" forall (p) {
            (p) > 0
          }
        {
          return match p {
            Years y => y
            Pick.Empty => 1
          };
        }
        """;

    private static VerificationResult Claim(string entry) =>
        Assert.Single(SharedRun.Value.Results, r => r.EntryName == entry);

    [Fact]
    public void APayloadFieldOfAnImportedCase_CarriesItsOwnModulesAlias()
    {
        var result = Claim("forall_Amount_an_amount_is_positive");
        Assert.True(result.State == VerificationState.Failed, $"{result.State}: {result.Message}");
    }

    [Fact]
    public void AnImportedTypeCase_CarriesItsOwnModulesAlias()
    {
        var result = Claim("forall_Picked_a_pick_is_positive");
        Assert.True(result.State == VerificationState.Failed, $"{result.State}: {result.Message}");
    }
}
