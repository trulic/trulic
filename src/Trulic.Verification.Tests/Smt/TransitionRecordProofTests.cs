using System;
using System.IO;
using System.Linq;
using Trulic.Compiler.Diagnostics;
using Xunit;

namespace Trulic.Verification.Tests.Smt;

/// <summary>
/// A transition arrow's <c>with { … }</c> rebuilds the record, and the record's
/// guard runs its checks, so each check the update can break owes a proof
/// (#751, Q2 = A). Z3 reads the state the arrow starts from as a valid record,
/// the arrow's <c>when</c> guard and its own checks as passed, and each field
/// as the value the update sets it to. A proven arrow owes nothing, and an
/// arrow guard or an arrow check that restates the record check discharges it.
/// A command and a fact follow one rule: a record check never refuses an
/// arrow by itself, only the arrow's own <c>check … rejects</c> does, so an
/// arrow the gate cannot prove is <c>TRULIC3020</c>, whose remedies are the
/// arrow's <c>when</c> or its own check against the block's error union.
/// This replaces the pending stub of <c>vc.invariant</c>, which left every
/// such arrow Unverified.
/// </summary>
public class TransitionRecordProofTests
{
    // The code is spelled out, not read from DiagnosticCodes, so the file
    // states the contract on its own.
    private const string Unproven = "TRULIC3020";

    private static readonly Lazy<VerifyRun> SharedRun = new(RunModule);

    private readonly VerifyRun _run = SharedRun.Value;

    private static VerifyRun RunModule()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "trulic-transition-record-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            File.WriteAllText(Path.Combine(tempDir, "Wallets.trulic"), Module);
            return VerifyRunner.Run(tempDir);
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); }
            catch (IOException) { /* best-effort */ }
            catch (UnauthorizedAccessException) { /* best-effort */ }
        }
    }

    private const string Module = """
        module Wallets.Records

        error WalletError {
          TooLarge
          Short
        }

        union WalletStatus {
          Open
          Closed
        }

        union Booked {
          Credited(Amount: Rational)
          Debited(Amount: Rational)
        }

        shape Wallet {
          Balance: Rational
          Cap: Rational
          Status: WalletStatus

          check Balance >= 0 rejects Overdrawn("a wallet is never overdrawn")
          check Balance <= Cap rejects OverCap

          transitions on Status {
            Deposit(amount: Rational) {
              Open => Open
                with { Balance: Balance + amount }
            }
            DepositGuarded(amount: Rational) {
              Open => Open when amount >= 0 && Balance + amount <= Cap
                with { Balance: Balance + amount }
              Open => Open
            }
            Withdraw(amount: Rational) {
              Open => Open
                check amount >= 0 rejects WalletError.TooLarge
                check Balance - amount >= 0 rejects WalletError.Short
                with { Balance: Balance - amount }
            }
            Close {
              Open => Closed
            }

            verify "w" {
              Deposit(Wallet { Balance: 1, Cap: 10, Status: WalletStatus.Open }, 1) is { Balance: 2 }
              DepositGuarded(Wallet { Balance: 1, Cap: 10, Status: WalletStatus.Open }, 1) is { Balance: 2, Status: WalletStatus.Open }
              DepositGuarded(Wallet { Balance: 1, Cap: 10, Status: WalletStatus.Open }, -1) is { Balance: 1 }
              Withdraw(Wallet { Balance: 5, Cap: 10, Status: WalletStatus.Open }, 1) is { Balance: 4 }
              Withdraw(Wallet { Balance: 5, Cap: 10, Status: WalletStatus.Open }, -1) rejects WalletError.TooLarge
              Withdraw(Wallet { Balance: 5, Cap: 10, Status: WalletStatus.Open }, 6) rejects WalletError.Short
              Close(Wallet { Balance: 5, Cap: 10, Status: WalletStatus.Open }) is { Status: WalletStatus.Closed }
            }
          }
        }

        shape Ledger {
          Total: Rational
          Seen: Integer

          check Total >= 0 rejects Negative
          check Seen >= 0 rejects Unseen

          transitions {
            init { Total: 0, Seen: 0 }
            Booked {
              Credited { Amount: a }: _ => with { Total: Total + a, Seen: Seen + 1 } when a >= 0 && Seen < 1000
              Credited { Amount: a }: _ => unchanged
              Debited { Amount: a }: _ => with { Total: Total - a }
            }

            verify "l" {
              [Booked.Credited { Amount: 5 }] is { Total: 5, Seen: 1 }
              [Booked.Debited { Amount: 0 }] is { Total: 0, Seen: 0 }
            }
          }
        }
        """;

    private static int LineOf(string text)
    {
        var lines = Module.Replace("\r\n", "\n").Split('\n');
        return Array.FindIndex(lines, l => l.Contains(text, StringComparison.Ordinal)) + 1;
    }

    private Diagnostic UnprovenAt(string line)
    {
        var at = LineOf(line);
        Assert.True(at > 0, $"`{line}` is not in the module");
        return Assert.Single(_run.Diagnostics, d => d.Code == Unproven && d.Location.Line == at);
    }

    [Fact]
    public void ACommandsUpdateTheGateCannotProve_IsUnproven()
    {
        var at = LineOf("Deposit(amount: Rational) {");
        var error = Assert.Single(_run.Diagnostics, d => d.Code == Unproven && d.Location.Line == at + 2);
        Assert.StartsWith("`Deposit`'s `with { Balance: Balance + amount }` may not be a valid Wallet: Z3 found that for amount = ",
            error.Message, StringComparison.Ordinal);
        Assert.Contains("check it on the arrow", error.Help, StringComparison.Ordinal);
    }

    [Fact]
    public void AnArrowsError_IsAttributedToItsModule_SoItPrintsWithItsFile()
    {
        // Review N1: an arrow's TRULIC3020 printed with no file, since only a
        // landing row named its module.
        var arrows = _run.ModuleDiagnostics.Where(d => d.Diagnostic.Code == Unproven).ToList();
        Assert.NotEmpty(arrows);
        Assert.All(arrows, d => Assert.Equal("Wallets.Records", d.ModuleName));
    }

    [Fact]
    public void AFactsUpdateTheGateCannotProve_IsUnproven()
    {
        var error = UnprovenAt("Debited { Amount: a }: _ => with { Total: Total - a }");
        Assert.Equal("`Debited`'s `with { Total: Total - a }` may not be a valid Ledger: Z3 found that for a = <a>, Total = <total> it fails `Total >= 0` (Ledger.Negative).",
            System.Text.RegularExpressions.Regex.Replace(error.Message,
                @"for a = [^,]+, Total = [^ ]+ it fails", "for a = <a>, Total = <total> it fails"));
        var result = Assert.Single(_run.Results, row => row.Claim == ModuleVcClaim.InvariantPreservation
            && row.Line == error.Location.Line && row.State == VerificationState.Failed);
        var fields = Assert.IsType<WitnessModel>(result.Witness).Fields!;
        var amount = Assert.IsType<string>(fields["a"].PrimitiveValue);
        var state = fields["__state"].Fields!;
        var after = fields["__after"].Fields!;
        Assert.Equal(new[] { "Seen", "Total" }, state.Keys.Order());
        Assert.Equal(new[] { "Seen", "Total" }, after.Keys.Order());
        Assert.Equal("false", fields["__condition"].PrimitiveValue);
        Assert.Equal(state["Seen"], after["Seen"]);
        var total = Assert.IsType<string>(state["Total"].PrimitiveValue);
        Assert.True(Trulic.Verification.Smt.Z3Values.Rational(after["Total"].PrimitiveValue!)!.Value.Num < 0);
        var qa = Trulic.Verification.Smt.Z3Values.Rational(amount)!.Value;
        var qt = Trulic.Verification.Smt.Z3Values.Rational(total)!.Value;
        Assert.True(qa.Num * qt.Den > qt.Num * qa.Den);
        Assert.True(qt.Num >= 0);

    }

    [Theory]
    // The `when` guard: Z3 proves both checks from it and the state's checks.
    [InlineData("DepositGuarded")]
    // The arrow's own checks: one restates `Balance >= 0`, and Z3 proves
    // `Balance <= Cap` from the state's checks and `amount >= 0`.
    [InlineData("Withdraw")]
    // An arrow that writes only the state's field reads no checked field.
    [InlineData("Close")]
    public void ACommandTheGuardsOrTheStateProve_OwesNothing(string command)
    {
        var mine = _run.Results
            .Where(r => r.EntryName.StartsWith($"vc.invariant.Wallet.{command}.", StringComparison.Ordinal))
            .ToList();
        Assert.NotEmpty(mine);
        Assert.All(mine, r => Assert.True(r.State == Trulic.Verification.VerificationState.Verified, $"{r.EntryName}: {r.State} {r.Message}"));
        var first = LineOf($"{command}");
        Assert.DoesNotContain(_run.Diagnostics, d => d.Code == Unproven && d.Location.Line >= first && d.Location.Line <= first + 6);
    }

    [Fact]
    public void AFactTheGuardProves_OwesNothing()
    {
        var at = LineOf("Credited { Amount: a }: _ => with { Total: Total + a, Seen: Seen + 1 }");
        Assert.DoesNotContain(_run.Diagnostics, d => d.Code == Unproven && d.Location.Line == at);
    }

    [Fact]
    public void NoArrowIsLeftPending()
    {
        Assert.DoesNotContain(_run.Results, r => r.Reason == Trulic.Verification.VerificationFailureReason.DischargeDeferred);
    }
}
