using System;
using System.IO;
using System.Linq;
using Trulic.Compiler.Diagnostics;
using Xunit;

namespace Trulic.Verification.Tests.Smt;

/// <summary>
/// A record a <c>with</c>'s nested or indexed path rebuilds is a landing of
/// its own type (Codex round 3 on #1286): the emitted <c>with</c> re-runs its
/// checks where it is built, and keeps the throw, since the function's clause
/// does not reach a record built inside another. So the gate proves each of
/// its checks, as it does a landing in a lambda, whether or not the outer
/// record has a check: a guard that restates the check over the value the
/// path sets proves it, Z3 proves what it reads, and anything else is
/// <c>TRULIC3020</c> at the path. Z3 reads a nested path's record as the
/// field's record with the one field set; it does not read an item of a
/// list, so an indexed path's record is proven by a restating guard or not
/// at all. The outer record does not read the field such a path rebuilds as
/// the field it was (<see cref="RestatedGuardBindingTests"/>).
/// </summary>
public sealed class NestedRebuildLandingTests
{
    private const string Unproven = "TRULIC3020";

    private static readonly Lazy<VerifyRun> SharedRun = new(RunAll);

    private static VerifyRun RunAll()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "trulic-nested-rebuild-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            File.WriteAllText(Path.Combine(tempDir, "Rebuild.trulic"), Rebuild);
            File.WriteAllText(Path.Combine(tempDir, "Arrow.trulic"), Arrow);
            return VerifyRunner.Run(tempDir);
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); }
            catch (IOException) { /* best-effort */ }
            catch (UnauthorizedAccessException) { /* best-effort */ }
        }
    }

    private const string Rebuild = """
        module Nr.Rebuild

        shape Account {
          Balance: Integer

          check Balance >= 0 rejects Negative
        }

        shape Address {
          Zip: Integer

          check Zip > 0 rejects NoZip
        }

        shape Person {
          Home: Address
        }

        shape Ledger {
          Items: List<Account>
        }

        pure Debit(l: Ledger, n: Integer): Ledger
          verify "debits" {
            (Ledger { Items: [Account { Balance: 5 }] }, 1) is { Items: [Account { Balance: 1 }] }
          }
        {
          return l with {
            Items[0].Balance: n
          };
        }

        pure GuardedDebit(l: Ledger, k: Integer): Ledger
          verify "debits" {
            (Ledger { Items: [Account { Balance: 5 }] }, 1) is { Items: [Account { Balance: 1 }] }
          }
        {
          if (k >= 0) {
            return l with {
              Items[0].Balance: k
            };
          }
          return l;
        }

        pure Move(p: Person, z: Integer): Person
          verify "moves" {
            (Person { Home: Address { Zip: 1 } }, 2) is { Home: Address { Zip: 2 } }
          }
        {
          return p with {
            Home.Zip: z
          };
        }

        pure GuardedMove(p: Person, y: Integer): Person
          verify "moves" {
            (Person { Home: Address { Zip: 1 } }, 2) is { Home: Address { Zip: 2 } }
          }
        {
          if (y > 0) {
            return p with {
              Home.Zip: y
            };
          }
          return p;
        }
        """;

    // A transition arrow's nested update rebuilds the field's record as a
    // function's `with` does.
    private const string Arrow = """
        module Nr.Arrow

        shape Address {
          Zip: Integer

          check Zip > 0 rejects NoZip
        }

        union Phase {
          Active
          Moved
        }

        shape Person {
          Home: Address
          Phase: Phase

          transitions on Phase {
            Move(z: Integer) {
              Active => Moved
                with { Home.Zip: z }
            }

            verify "move" {
              Move(Person { Home: Address { Zip: 1 }, Phase: Phase.Active }, 2) is { Phase: Phase.Moved }
            }
          }
        }

        shape Card {
          Home: Address
          Phase: Phase

          transitions on Phase {
            Move(y: Integer) {
              Active => Moved when y > 0
                with { Home.Zip: y }
              Active => Active
            }

            verify "move" {
              Move(Card { Home: Address { Zip: 1 }, Phase: Phase.Active }, 2) is { Phase: Phase.Moved }
              Move(Card { Home: Address { Zip: 1 }, Phase: Phase.Active }, 0) is { Phase: Phase.Active }
            }
          }
        }
        """;

    [Fact]
    public void ARecordAnArrowsNestedUpdateRebuilds_OwesItsChecks_AndItsRemedyIsTheArrows()
    {
        var lines = Arrow.Replace("\r\n", "\n").Split('\n');
        var error = Assert.Single(SharedRun.Value.ModuleDiagnostics,
            d => d.ModuleName == "Nr.Arrow" && d.Diagnostic.Code == Unproven).Diagnostic;
        Assert.Equal(Array.FindIndex(lines, l => l.Contains("with { Home.Zip: z }", StringComparison.Ordinal)) + 1, error.Location.Line);
        Assert.Contains("`Home with { Zip: z }`", error.Message, StringComparison.Ordinal);
        Assert.Contains("z = 0", error.Message, StringComparison.Ordinal);
        Assert.Contains("`when z > 0`", error.Help, StringComparison.Ordinal);
    }

    private static int LineIn(string text) =>
        Array.FindIndex(Rebuild.Replace("\r\n", "\n").Split('\n'), l => l.Contains(text, StringComparison.Ordinal)) + 1;

    private static int[] UnprovenLines() =>
        SharedRun.Value.ModuleDiagnostics
            .Where(d => d.ModuleName == "Nr.Rebuild" && d.Diagnostic.Code == Unproven)
            .Select(d => d.Diagnostic.Location.Line)
            .OrderBy(l => l)
            .ToArray();

    private static Diagnostic UnprovenAt(int line) =>
        Assert.Single(SharedRun.Value.ModuleDiagnostics,
            d => d.ModuleName == "Nr.Rebuild" && d.Diagnostic.Code == Unproven && d.Diagnostic.Location.Line == line).Diagnostic;

    [Fact]
    public void AnItemAnIndexedPathRebuilds_OwesItsChecks()
    {
        var error = UnprovenAt(LineIn("Items[0].Balance: n"));
        Assert.Contains("`l.Items[0] with { Balance: n }`", error.Message, StringComparison.Ordinal);
        Assert.Contains("Account", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AFieldsRecordANestedPathRebuilds_OwesItsChecks_WithZ3sValues()
    {
        var error = UnprovenAt(LineIn("Home.Zip: z"));
        Assert.Contains("`p.Home with { Zip: z }`", error.Message, StringComparison.Ordinal);
        Assert.Contains("z = 0", error.Message, StringComparison.Ordinal);
        Assert.Contains("Zip > 0", error.Message, StringComparison.Ordinal);
    }

    /// <summary>The record keeps its throw: declaring its rejection does not
    /// help, so the remedies do not offer it, and the message says the
    /// record is the one the <c>with</c> rebuilds, which also keeps the
    /// editor's clause fix off it.</summary>
    [Theory]
    [InlineData("Home.Zip: z")]
    [InlineData("Items[0].Balance: n")]
    public void ItsRemedies_DoNotOfferTheClause(string path)
    {
        var error = UnprovenAt(LineIn(path));
        Assert.DoesNotContain("rejects", error.Help ?? "", StringComparison.Ordinal);
        Assert.Contains("`, which the `with` rebuilds, ", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AGuardThatRestatesTheCheckOverTheValueSet_ProvesIt()
    {
        var lines = UnprovenLines();
        Assert.DoesNotContain(LineIn("Items[0].Balance: k"), lines);
        Assert.DoesNotContain(LineIn("Home.Zip: y"), lines);
    }
}
