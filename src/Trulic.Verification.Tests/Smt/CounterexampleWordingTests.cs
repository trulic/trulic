using System;
using System.IO;
using System.Linq;
using Trulic.Compiler.Diagnostics;
using Xunit;

namespace Trulic.Verification.Tests.Smt;

/// <summary>
/// A counterexample names the inputs that fail (review N5): a field a fact's
/// payload binding is read through (<c>evt.Amount = -1</c>), and the field of
/// a record a <c>with</c> keeps (<c>a.Limit = 0</c>), each where Z3's value is
/// one the author can write. An example the build reads says once that it is
/// not valid, then why.
/// </summary>
public sealed class CounterexampleWordingTests
{
    private const string Unproven = "TRULIC3020";
    private const string SureFailure = "TRULIC2173";

    private static readonly Lazy<VerifyRun> SharedRun = new(RunAll);

    private static VerifyRun RunAll()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "trulic-counterexample-wording-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            File.WriteAllText(Path.Combine(tempDir, "Facts.trulic"), Facts);
            File.WriteAllText(Path.Combine(tempDir, "Kept.trulic"), Kept);
            File.WriteAllText(Path.Combine(tempDir, "Examples.trulic"), Examples);
            return VerifyRunner.Run(tempDir);
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); }
            catch (IOException) { /* best-effort */ }
            catch (UnauthorizedAccessException) { /* best-effort */ }
        }
    }

    private static Diagnostic Single(string module, string code) =>
        Assert.Single(SharedRun.Value.ModuleDiagnostics, d => d.ModuleName == module && d.Diagnostic.Code == code).Diagnostic;

    private const string Facts = """
        module Words.Facts

        union OrderEvent {
          Submitted(Amount: Integer)
          Cancelled
        }

        shape Ledger {
          Total: Integer
          Count: Integer

          check Total >= 0 rejects Negative("a ledger never goes negative")

          transitions {
            init { Total: 0, Count: 0 }

            OrderEvent {
              Submitted evt: _ => with { Total: Total + evt.Amount, Count: Count + 1 }
              Cancelled: _ => unchanged
            }

            verify "ledger" {
              [OrderEvent.Submitted(5)] is { Total: 5 }
              [OrderEvent.Cancelled] is { Total: 0 }
            }
          }
        }
        """;

    [Fact]
    public void AFactArrowsCounterexample_ShowsThePayloadFieldItReads()
    {
        var error = Single("Words.Facts", Unproven);
        Assert.StartsWith("`Submitted`'s `with { Total: Total + evt.Amount, Count: Count + 1 }` may not be a valid Ledger: Z3 found that for ",
            error.Message, StringComparison.Ordinal);
        Assert.Matches(@"evt\.Amount = \(?-\d+", error.Message);
    }

    private const string Kept = """
        module Words.Kept

        shape Account {
          Balance: Integer
          Limit: Integer

          check Balance <= Limit rejects Over("a balance stays under its limit")
        }

        pure Fill(a: Account): Account
          verify "f" {
            (Account { Balance: 1, Limit: 100 }) is { Balance: 100 }
          }
        {
          return a with { Balance: 100 };
        }
        """;

    [Fact]
    public void AWithsCounterexample_ShowsTheKeptFieldTheCheckReads()
    {
        var error = Single("Words.Kept", Unproven);
        Assert.StartsWith("`a with { Balance: 100 }` may not be a valid Account: Z3 found that for a.Limit = ",
            error.Message, StringComparison.Ordinal);
        Assert.Contains("it fails `Balance <= Limit` (Account.Over).", error.Message, StringComparison.Ordinal);
    }

    private const string Examples = """
        module Words.Examples

        pure Neg(n: Integer): Integer
          verify "negates" {
            (5) == -5
          }
        {
          return 0 - n;
        }

        shape Account {
          Balance: Integer

          check Balance >= 0 rejects Negative("a balance is never negative")

          example ByCall {
            Balance: Neg(5)
          }
        }

        shape Plain {
          Balance: Integer

          check Balance >= 0 rejects Low

          example ByCall {
            Balance: Neg(5)
          }
        }
        """;

    [Fact]
    public void AnExamplesSureFailure_SaysOnceThatItIsNotValid()
    {
        var errors = SharedRun.Value.ModuleDiagnostics
            .Where(d => d.ModuleName == "Words.Examples" && d.Diagnostic.Code == SureFailure)
            .Select(d => d.Diagnostic.Message)
            .ToList();
        Assert.Contains("example `ByCall` is not a valid Account: a balance is never negative. "
            + "The build read it, and it fails on every read, so a declared rejection does not make it valid.", errors);
        // A record whose one check has no message names the check.
        Assert.Contains("example `ByCall` is not a valid Plain: it fails `Balance >= 0` (Plain.Low). "
            + "The build read it, and it fails on every read, so a declared rejection does not make it valid.", errors);
    }
}
