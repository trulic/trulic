using System;
using System.IO;
using System.Linq;
using Xunit;

namespace Trulic.Verification.Tests.Smt;

/// <summary>
/// The landing gate over a shape's or an entity's checks (#751): a record
/// literal or a <c>with</c> in a body builds the record and runs its checks,
/// so it lands as a value at an alias does. One the clause does not carry
/// owes a proof, <c>TRULIC3020</c> at the literal or the <c>with</c> where Z3
/// cannot give one. A check reads the record's fields, so the proof reads
/// each field as the value the literal sets, or, for a field a <c>with</c>
/// leaves, the base's own; a record the function is given passed its checks,
/// so they are facts about its fields. A guard that restates a check proves
/// it as for an alias, with the fields read as the values they are set to.
/// </summary>
public class RecordLandingGateTests
{
    // The codes are spelled out, not read from DiagnosticCodes, so the file
    // states the contract on its own.
    private const string Unproven = "TRULIC3020";

    private static readonly Lazy<VerifyRun> SharedRun = new(RunModule);

    private readonly VerifyRun _run = SharedRun.Value;

    private static VerifyRun RunModule()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "trulic-record-landing-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            File.WriteAllText(Path.Combine(tempDir, "Records.trulic"), Module);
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
        module Gate.Records

        shape Account {
          Balance: Integer
          Limit: Integer

          check Balance >= 0 rejects Negative("a balance is not negative")
          check Balance <= Limit rejects OverLimit("a balance stays within its limit")
        }

        entity Ledger {
          Id: String
          Total: Integer

          check Total >= 0 rejects Overdrawn
        }

        shape Plain {
          N: Integer
        }

        pure Open(n: Integer): Account
          verify "rows" { (1) == Account { Balance: 1, Limit: 10 } }
        {
          return Account { Balance: n, Limit: 10 };
        }

        pure OpenGuarded(n: Integer): Account
          verify "rows" { (1) == Account { Balance: 1, Limit: 10 } }
        {
          if (n >= 0 && n <= 10) {
            return Account { Balance: n, Limit: 10 };
          }
          return Account { Balance: 0, Limit: 10 };
        }

        pure OpenNested(n: Integer): Account
          verify "rows" { (1) == Account { Balance: 1, Limit: 1 } }
        {
          if (n >= 0) {
            if (n <= n) {
              return Account { Balance: n, Limit: n };
            }
          }
          return Account { Balance: 0, Limit: 0 };
        }

        pure OpenCarried(n: Integer): Account
          rejects Account.Negative | Account.OverLimit
          verify "rows" {
            (1) == Account { Balance: 1, Limit: 10 }
            (-1) rejects Account.Negative
            (11) rejects Account.OverLimit
          }
        {
          return Account { Balance: n, Limit: 10 };
        }

        pure Constant(n: Integer): Integer
          verify "rows" { (1) == 1 }
        {
          let a = Account { Balance: 1, Limit: 10 };
          return n;
        }

        pure Spend(a: Account, n: Integer): Account
          verify "rows" { (Account { Balance: 5, Limit: 10 }, 1) == Account { Balance: 4, Limit: 10 } }
        {
          if (n >= 0 && a.Balance - n >= 0) {
            return a with { Balance: a.Balance - n };
          }
          return a;
        }

        pure SpendUnguarded(b: Account, n: Integer): Account
          verify "rows" { (Account { Balance: 5, Limit: 10 }, 1) == Account { Balance: 4, Limit: 10 } }
        {
          return b with { Balance: b.Balance - n };
        }

        pure Raise(a: Account): Account
          verify "rows" { (Account { Balance: 5, Limit: 10 }) == Account { Balance: 5, Limit: 11 } }
        {
          if (a.Limit < 1000) {
            return a with { Limit: a.Limit + 1 };
          }
          return a;
        }

        pure Lowered(a: Account): Account
          verify "rows" { (Account { Balance: 0, Limit: 10 }) == Account { Balance: 0, Limit: 0 } }
        {
          return a with { Limit: 0 };
        }

        pure Post(id: String, n: Integer): Ledger
          verify "rows" { ("a", 1) == Ledger { Id: "a", Total: 1 } }
        {
          return Ledger { Id: id, Total: n };
        }

        pure Unchecked(n: Integer): Plain
          verify "rows" { (1) == Plain { N: 1 } }
        {
          return Plain { N: n };
        }
        """;

    private static int LineOf(string text)
    {
        var lines = Module.Replace("\r\n", "\n").Split('\n');
        return Array.FindIndex(lines, l => l.Contains(text, StringComparison.Ordinal)) + 1;
    }

    private static int ColumnOf(string line, string text)
    {
        var lines = Module.Replace("\r\n", "\n").Split('\n');
        var at = lines[LineOf(line) - 1];
        return at.IndexOf(text, at.IndexOf(line, StringComparison.Ordinal), StringComparison.Ordinal) + 1;
    }

    [Theory]
    [InlineData("return Account { Balance: n, Limit: 10 };", "Account { Balance: n, Limit: 10 }", "Account", "n = -1")]
    [InlineData("return b with { Balance: b.Balance - n };", "b with { Balance: b.Balance - n }", "Account", "n = ")]
    [InlineData("return a with { Limit: 0 };", "a with { Limit: 0 }", "Account", "Balance <= Limit")]
    [InlineData("return Ledger { Id: id, Total: n };", "Ledger { Id: id, Total: n }", "Ledger", "n = -1")]
    public void ARecordTheCheckMayRefuse_OwesTheProof(string line, string value, string record, string shown)
    {
        var at = LineOf(line);
        Assert.True(at > 0);
        var error = Assert.Single(_run.Diagnostics, d => d.Code == Unproven && d.Location.Line == at);
        Assert.Equal(ColumnOf(line, value), error.Location.Column);
        Assert.StartsWith($"`{value}` may not be a valid {record}: Z3 found", error.Message, StringComparison.Ordinal);
        Assert.Contains(shown, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AnUnprovenRecord_NamesTheRejectionAndItsRemedies()
    {
        var at = LineOf("return Account { Balance: n, Limit: 10 };");
        var error = Assert.Single(_run.Diagnostics, d => d.Code == Unproven && d.Location.Line == at);
        Assert.Contains("(Account.Negative)", error.Message, StringComparison.Ordinal);
        Assert.Contains("declare the rejection: `rejects Account.Negative`", error.Help, StringComparison.Ordinal);
    }

    [Theory]
    // A guard Z3 reads.
    [InlineData("    return Account { Balance: n, Limit: 10 };\n  }")]
    // A guard that restates one check, and the other check Z3 proves.
    [InlineData("return Account { Balance: n, Limit: n };")]
    // The clause carries each rejection.
    [InlineData("rejects Account.Negative | Account.OverLimit")]
    // A constant record the build judges.
    [InlineData("let a = Account { Balance: 1, Limit: 10 };")]
    // The record the function is given passed its checks.
    [InlineData("return a with { Balance: a.Balance - n };\n  }")]
    [InlineData("return a with { Limit: a.Limit + 1 };")]
    // A record with no check builds as before.
    [InlineData("return Plain { N: n };")]
    public void ARecordTheCodeProvesOrCarries_OwesNoProof(string text)
    {
        var lines = Module.Replace("\r\n", "\n");
        var offset = lines.IndexOf(text, StringComparison.Ordinal);
        Assert.True(offset >= 0, $"`{text}` is not in the module");
        var start = lines[..offset].Count(c => c == '\n') + 1;
        var end = start + text.Count(c => c == '\n');
        // The function the text stands in, from its `pure` to the next one.
        var all = lines.Split('\n');
        var first = Array.FindLastIndex(all, start - 1, l => l.StartsWith("pure ", StringComparison.Ordinal)) + 1;
        var next = Array.FindIndex(all, end, l => l.StartsWith("pure ", StringComparison.Ordinal));
        var last = next < 0 ? all.Length : next;
        Assert.DoesNotContain(_run.Diagnostics, d => d.Code == Unproven && d.Location.Line >= first && d.Location.Line <= last);
    }
}
