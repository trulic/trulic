using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Diagnostics;
using Xunit;

namespace Trulic.Verification.Tests;

/// <summary>
/// Every example and every <c>init { … }</c> seed of a record is judged when
/// the build runs (#751, plan H). The constant judge decides one built from
/// constants; any other is evaluated in the build's row run, by reading the
/// value the host builds, whose guard runs the record's checks. A guard that
/// fails is <c>TRULIC2173</c> at the example or the seed; any other throw, or
/// a value the run cannot read, is <c>TRULIC3020</c>. An example is built on
/// its own first read, so one that fails does not take its type's other
/// examples down with it, and no read raises a
/// <c>TypeInitializationException</c>.
/// <para>
/// A generic owner has no <c>Initial</c> the run could read, and its seed's
/// fields cannot involve its type parameters, so the landing gate models the
/// seed like any landing and proves the record's checks over it. Only a seed
/// Z3 cannot prove is <c>TRULIC3020</c>.
/// </para>
/// </summary>
public sealed class ExampleSeedJudgementTests
{
    // The codes are spelled out, not read from DiagnosticCodes, so the file
    // states the contract on its own.
    private const string SureFailure = "TRULIC2173";
    private const string Unproven = "TRULIC3020";

    // One run over every module: each fixture is its own module and file.
    private static readonly Lazy<VerifyRun> SharedRun = new(RunAll);

    private static VerifyRun RunAll()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "trulic-example-seed-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            File.WriteAllText(Path.Combine(tempDir, "Examples.trulic"), Examples);
            File.WriteAllText(Path.Combine(tempDir, "Bare.trulic"), Bare);
            File.WriteAllText(Path.Combine(tempDir, "Overflow.trulic"), Overflow);
            File.WriteAllText(Path.Combine(tempDir, "Ledgers.trulic"), Seeded);
            File.WriteAllText(Path.Combine(tempDir, "Fine.trulic"), Fine);
            File.WriteAllText(Path.Combine(tempDir, "Tallies.trulic"), GenericProven);
            File.WriteAllText(Path.Combine(tempDir, "Counts.trulic"), GenericUnproven);
            File.WriteAllText(Path.Combine(tempDir, "Boxes.trulic"), GenericExamples);
            return VerifyRunner.Run(tempDir);
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); }
            catch (IOException) { /* best-effort */ }
            catch (UnauthorizedAccessException) { /* best-effort */ }
        }
    }

    private static List<Diagnostic> DiagnosticsOf(string module, string code) =>
        SharedRun.Value.ModuleDiagnostics
            .Where(d => d.ModuleName == module && d.Diagnostic.Code == code)
            .Select(d => d.Diagnostic)
            .ToList();

    private static int LineOf(string source, string text)
    {
        var lines = source.Replace("\r\n", "\n").Split('\n');
        return Array.FindIndex(lines, l => l.Contains(text, StringComparison.Ordinal)) + 1;
    }

    private const string Examples = """
        module Seeds.Examples

        pure Neg(n: Integer): Integer
          verify "negates" {
            (5) == -5
          }
        {
          return 0 - n;
        }

        shape Account {
          Balance: Integer
          Limit: Integer

          check Balance >= 0 rejects Negative("a balance is not negative")
          check Balance <= Limit rejects OverLimit

          example Good {
            Balance: 1
            Limit: 10
          }

          example ByCall {
            Balance: Neg(5)
            Limit: 10
          }

          example ByRef {
            Balance: Account.Good.Balance + 2
            Limit: 10
          }
        }

        pure Spare(a: Account): Integer
          verify "spare" {
            (Account.Good) == 9
            (Account.ByRef) == 7
          }
        {
          return a.Limit - a.Balance;
        }
        """;

    [Fact]
    public void AnExampleTheRunBuildsThatFailsItsChecks_IsASureFailureAtTheExample()
    {
        var error = Assert.Single(DiagnosticsOf("Seeds.Examples", SureFailure));
        Assert.Equal(LineOf(Examples, "example ByCall"), error.Location.Line);
        Assert.StartsWith("example `ByCall` is not a valid Account: ", error.Message, StringComparison.Ordinal);
        Assert.Contains("a balance is not negative", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AFailingExample_LeavesTheTypesOtherExamplesReadable()
    {
        // `ByRef` reads `Good`, and the row reads both: neither is touched by
        // `ByCall`'s failure, and no row reports a type initializer.
        var run = SharedRun.Value;
        Assert.Empty(DiagnosticsOf("Seeds.Examples", Unproven));
        var rows = run.Results.Where(r => r.EntryName.StartsWith("Spare_", StringComparison.Ordinal)).ToList();
        Assert.NotEmpty(rows);
        Assert.All(rows, r => Assert.True(r.State == VerificationState.Verified, $"{r.EntryName}: {r.State} {r.Message}"));
        Assert.DoesNotContain(run.Results, r => r.Message?.Contains("type initializer", StringComparison.Ordinal) == true);
    }

    private const string Bare = """
            module Seeds.Bare

            shape Account {
              Balance: Integer
              Limit: Integer

              check Balance >= 0 rejects Negative
              check Balance <= Limit rejects OverLimit

              example Over {
                Balance: Account.Base.Limit + 1
                Limit: 10
              }

              example Base {
                Balance: 0
                Limit: 10
              }
            }
            """;

    [Fact]
    public void AnExampleInAModuleWithNoRows_IsStillJudged()
    {
        var error = Assert.Single(DiagnosticsOf("Seeds.Bare", SureFailure));
        Assert.Equal(LineOf(Bare, "example Over"), error.Location.Line);
    }

    // The call overflows: the example cannot be built, and no check names
    // why.
    private const string Overflow = """
            module Seeds.Overflow

            pure Huge(n: Integer): Integer
              verify "grows" {
                (1) == 4611686018427387904
              }
            {
              return n * 4611686018427387904;
            }

            shape Account {
              Balance: Integer

              check Balance >= 0 rejects Negative

              example Big {
                Balance: Huge(4)
              }
            }
            """;

    [Fact]
    public void AnExampleThatThrowsAnythingElse_IsUnproven()
    {
        var error = Assert.Single(DiagnosticsOf("Seeds.Overflow", Unproven));
        Assert.Equal(LineOf(Overflow, "example Big"), error.Location.Line);
        Assert.StartsWith("example `Big` could not be evaluated when the build ran: ", error.Message, StringComparison.Ordinal);
    }

    private const string Seeded = """
        module Seeds.Ledgers

        pure Start(n: Integer): Integer
          verify "start" {
            (2) == -2
          }
        {
          return 0 - n;
        }

        union Booked {
          Credited(Amount: Integer)
        }

        shape Ledger {
          Total: Integer

          check Total >= 0 rejects Negative

          transitions {
            init { Total: Start(2) }
            Booked {
              Credited { Amount: a }: _ => with { Total: Total + a } when a >= 0 && Total + a <= 1000000
              Credited { Amount: a }: _ => unchanged
            }

            verify "l" {
              [Booked.Credited { Amount: 5 }] is { Total: 3 }
            }
          }
        }
        """;

    [Fact]
    public void ASeedTheRunBuildsThatFailsItsChecks_IsASureFailureAtTheSeed()
    {
        var error = Assert.Single(DiagnosticsOf("Seeds.Ledgers", SureFailure));
        Assert.Equal(LineOf(Seeded, "init { Total: Start(2) }"), error.Location.Line);
        Assert.StartsWith("the `init { … }` seed is not a valid Ledger: ", error.Message, StringComparison.Ordinal);
    }

    private const string Fine = """
            module Seeds.Fine

            pure Double(n: Integer): Integer
              verify "doubles" {
                (2) == 4
              }
            {
              return n * 2;
            }

            shape Account {
              Balance: Integer

              check Balance >= 0 rejects Negative

              example Doubled {
                Balance: Double(3)
              }
            }

            pure Construct(n: Integer): Integer rejects Account.Negative
              verify "account boundary" {
                (-1) rejects Account.Negative
                (0) == 0
              }
            { let value = Account { Balance: n }; return n; }

            pure Read(a: Account): Integer
              verify "reads" {
                (Account.Doubled) == 6
              }
            {
              return a.Balance;
            }
            """;

    [Fact]
    public void ANonConstantExampleThatHolds_RaisesNothing()
    {
        Assert.DoesNotContain(SharedRun.Value.ModuleDiagnostics,
            d => d.ModuleName == "Seeds.Fine" && d.Diagnostic.Severity == DiagnosticSeverity.Error);
    }

    // A generic owner's seed: no `Initial` builds it, so Z3 proves the
    // record's checks over the seed, reading `Start`'s body.
    private const string GenericProven = """
        module Seeds.Tallies

        pure Start(n: Integer): Integer
          verify "start" {
            (2) == 2
            (-1) == 0
          }
        {
          if (n >= 0) {
            return n;
          }
          return 0;
        }

        shape Tally<T> {
          Total: Integer

          check Total >= 0 rejects Negative

          transitions {
            init { Total: Start(2) }
            Add(n: Integer) {
              _ => unchanged
            }
          }
        }

        pure Construct(n: Integer): Integer rejects Tally.Negative
          verify "tally boundary" {
            (-1) rejects Tally.Negative
            (0) == 0
          }
        { let value = Tally<Integer> { Total: n }; return n; }
        """;

    [Fact]
    public void AGenericOwnersSeedZ3Proves_RaisesNothing()
    {
        Assert.DoesNotContain(SharedRun.Value.ModuleDiagnostics,
            d => d.ModuleName == "Seeds.Tallies" && d.Diagnostic.Severity == DiagnosticSeverity.Error);
    }

    // `Start(2)` is -2: the seed is not valid, and with no `Initial` to read
    // the build cannot show it either way, so the seed is unproven.
    private const string GenericUnproven = """
        module Seeds.Counts

        pure Start(n: Integer): Integer
          verify "start" {
            (2) == -2
          }
        {
          return 0 - n;
        }

        shape Count<T> {
          Total: Integer

          check Total >= 0 rejects Negative

          transitions {
            init { Total: Start(2) }
            Add(n: Integer) {
              _ => unchanged
            }
          }
        }
        """;

    [Fact]
    public void AGenericOwnersSeedZ3CannotProve_IsUnproven()
    {
        var error = Assert.Single(DiagnosticsOf("Seeds.Counts", Unproven));
        Assert.Equal(LineOf(GenericUnproven, "init { Total: Start(2) }"), error.Location.Line);
        Assert.StartsWith(
            "the `init { … }` seed could not be evaluated when the build ran: "
            + "`Count` is generic, so no `Initial` builds its seed, and the build cannot read it",
            error.Message, StringComparison.Ordinal);
    }

    // A generic record's examples are spelled at their arguments and live
    // beside its rejections in one companion class, which the run reads.
    private const string GenericExamples = """
        module Seeds.Boxes

        pure Neg(n: Integer): Integer
          verify "neg" {
            (2) == -2
          }
        {
          return 0 - n;
        }

        shape Box<T> {
          Items: List<T>
          Weight: Integer

          check Weight >= 0 rejects Light

          example Bad: Box<Integer> {
            Items: []
            Weight: Neg(2)
          }

          example Good: Box<Integer> {
            Items: []
            Weight: Neg(0 - 3)
          }
        }

        pure Construct(n: Integer): Integer rejects Box.Light
          verify "box boundary" {
            (-1) rejects Box.Light
            (0) == 0
          }
        { let value = Box<Integer> { Items: [], Weight: n }; return n; }
        """;

    [Fact]
    public void AGenericRecordsExample_IsJudgedAtItsArguments()
    {
        var error = Assert.Single(DiagnosticsOf("Seeds.Boxes", SureFailure));
        Assert.Equal(LineOf(GenericExamples, "example Bad"), error.Location.Line);
        Assert.StartsWith("example `Bad` is not a valid Box: ", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(SharedRun.Value.ModuleDiagnostics,
            d => d.ModuleName == "Seeds.Boxes" && d.Diagnostic.Code != SureFailure
                && d.Diagnostic.Severity == DiagnosticSeverity.Error);
    }
}
