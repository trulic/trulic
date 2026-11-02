using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// A record built from constants that fail its shape's or entity's check
/// fails on every path, as an alias's constant does (#751): the build reports
/// <c>TRULIC2173</c> at the record literal, the <c>with</c>, the example, the
/// <c>init</c> seed or the arrow's <c>with { … }</c> that builds it, and at a
/// row's input, in a <c>rejects</c> row too, since no boundary refuses a
/// record a row builds. A check the judge cannot decide from the constants
/// (a field set to no constant, a call) is left to the landing gate. A list
/// literal is read for its length, also where an item is no constant, and an
/// alias over a list gains the same.
/// </summary>
public class RecordSureFailureTests
{
    // The code is spelled out, not read from DiagnosticCodes, so the file
    // states the contract on its own.
    private const string SureFailure = "TRULIC2173";

    private const string Header = """
        module Sure.Records

        shape Account {
          Balance: Integer
          Limit: Integer

          check Balance >= 0 - Limit rejects Overdrawn("a balance stays above the limit")
        }

        shape Order {
          Items: List<Integer>

          check Items.Length > 0 rejects Empty("an order holds an item")
        }

        entity Ledger {
          Id: String
          Total: Integer

          check Total >= 0 rejects Negative
        }

        """;

    private static IReadOnlyList<Diagnostic> Analyze(string body) =>
        SemanticAnalyzer.Analyze([TrulicParser.Parse(Header + body)]).Diagnostics;

    private static List<Diagnostic> Sure(string body) =>
        Analyze(body).Where(d => d.Code == SureFailure).ToList();

    /// <summary>The line and column of the first <paramref name="text"/> in
    /// the analyzed source.</summary>
    private static (int Line, int Column) At(string body, string text)
    {
        var lines = (Header + body).ReplaceLineEndings("\n").Split('\n');
        for (var i = 0; i < lines.Length; i++)
            if (lines[i].IndexOf(text, StringComparison.Ordinal) is var column and >= 0)
                return (i + 1, column + 1);
        throw new InvalidOperationException($"`{text}` is not in the source");
    }

    private static void AssertAt(Diagnostic diagnostic, string body, string text) =>
        Assert.Equal(At(body, text), (diagnostic.Location.Line, diagnostic.Location.Column));

    [Fact]
    public void ARecordLiteralThatFailsACheck_IsAnError_EvenUnderAClauseThatCarriesIt()
    {
        const string body = """
            pure Open(): Integer
              rejects Account.Overdrawn
              verify "rows" { () rejects Account.Overdrawn }
            {
              let a = Account { Balance: -5, Limit: 2 };
              return a.Balance;
            }
            """;

        var error = Assert.Single(Sure(body));
        Assert.Equal(DiagnosticSeverity.Error, error.Severity);
        AssertAt(error, body, "Account { Balance: -5");
        Assert.Equal(
            "`Account { Balance: -5, Limit: 2 }` is not a valid Account: it fails `Balance >= 0 - Limit` "
            + "(Account.Overdrawn). The fields it sets fail on every path, so a declared rejection does not make it valid.",
            error.Message);
        Assert.Equal(
            "write `reject Account.Overdrawn` where the code means to reject, or build a Account its checks accept.",
            error.Help);
    }

    [Theory]
    // Every field the check reads is a constant, and the check holds.
    [InlineData("Account { Balance: -1, Limit: 2 }")]
    // The check reads a field set to no constant: the landing gate's question.
    [InlineData("Account { Balance: -1, Limit: n }")]
    // A list's length is known though its item is no constant.
    [InlineData("Order { Items: [n] }")]
    public void ARecordTheJudgeAcceptsOrCannotDecide_IsNoSureFailure(string literal)
    {
        var body = $$"""
            pure Build(n: Integer): Integer
              verify "rows" { (1) == 1 }
            {
              let built = {{literal}};
              return n;
            }
            """;

        Assert.Empty(Sure(body));
    }

    [Theory]
    [InlineData("Order { Items: [] }", "`Order { Items: [] }` is not a valid Order: it fails `Items.Length > 0` (Order.Empty).")]
    [InlineData("Ledger { Id: \"a\", Total: -1 }", "`Ledger { Id: \"a\", Total: -1 }` is not a valid Ledger: it fails `Total >= 0` (Ledger.Negative).")]
    public void AListLiteralOrAnEntity_IsJudgedLikeAnyRecord(string literal, string message)
    {
        var body = $$"""
            pure Build(n: Integer): Integer
              verify "rows" { (1) == 1 }
            {
              let built = {{literal}};
              return n;
            }
            """;

        var error = Assert.Single(Sure(body));
        Assert.StartsWith(message, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AWith_IsJudgedOverTheFieldsItSets()
    {
        const string body = """
            pure Adjust(a: Account): Integer
              verify "rows" { (Account { Balance: 1, Limit: 0 }) == 1 }
            {
              let both = a with { Balance: -9, Limit: 1 };
              let one = a with { Balance: -9 };
              return a.Balance;
            }
            """;

        // `with { Balance: -9 }` keeps a Limit the judge does not know.
        var error = Assert.Single(Sure(body));
        AssertAt(error, body, "a with { Balance: -9, Limit: 1 }");
        Assert.StartsWith("`a with { Balance: -9, Limit: 1 }` is not a valid Account", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AnExampleASeedAndAnArrowsWith_AreJudged()
    {
        const string body = """
            union Phase {
              Open
              Closed
            }

            shape Wallet {
              State: Phase
              Funds: Integer

              check Funds >= 0 rejects Short("a wallet holds no debt")

              example Full {
                State: Phase.Open
                Funds: 10
              }

              example Owing {
                State: Phase.Open
                Funds: -3
              }

              transitions on State {
                init { State: Phase.Open, Funds: -1 }

                Spend(n: Integer) {
                  Open => Open
                    with { Funds: Funds - n }
                }

                Empty {
                  Open => Closed
                    with { Funds: -2 }
                }

                verify "moves" {
                  Spend(Wallet.Full, 4) is { Funds: 6 }
                  Empty(Wallet.Full) is { State: Phase.Closed }
                }
              }
            }
            """;

        var errors = Sure(body).OrderBy(d => d.Location.Line).ToList();
        Assert.Equal(3, errors.Count);
        Assert.StartsWith("example `Owing` is not a valid Wallet: it fails `Funds >= 0` (Wallet.Short).", errors[0].Message, StringComparison.Ordinal);
        AssertAt(errors[0], body, "example Owing");
        Assert.StartsWith("the `init { … }` seed is not a valid Wallet", errors[1].Message, StringComparison.Ordinal);
        AssertAt(errors[1], body, "State: Phase.Open, Funds: -1");
        Assert.StartsWith("`Empty`'s `with { … }` is not a valid Wallet", errors[2].Message, StringComparison.Ordinal);
        AssertAt(errors[2], body, "Funds: -2");
    }

    [Fact]
    public void ARowsInput_IsJudged_InARejectsRowToo_ButItsExpectationIsNot()
    {
        const string body = """
            pure Read(a: Account): Integer
              rejects Account.Overdrawn
              check a.Balance <= 100 rejects Account.Overdrawn
              verify "rows" {
                (Account { Balance: 1, Limit: 0 }) == 1
                (Account { Balance: -4, Limit: 0 }) == -4
                (Account { Balance: -7, Limit: 0 }) rejects Account.Overdrawn
              }
            {
              return a.Balance;
            }

            pure Echo(n: Integer): Account
              verify "rows" {
                (1) == Account { Balance: -1, Limit: 0 }
              }
            {
              return Account { Balance: n, Limit: 0 };
            }
            """;

        var errors = Sure(body).OrderBy(d => d.Location.Line).ToList();
        Assert.Equal(2, errors.Count);
        AssertAt(errors[0], body, "Account { Balance: -4");
        AssertAt(errors[1], body, "Account { Balance: -7");
    }

    [Fact]
    public void ARecordNestedInAField_IsJudgedWhereItStands()
    {
        const string body = """
            shape Holder {
              Main: Account
            }

            pure Hold(): Integer
              verify "rows" { () == 0 }
            {
              let h = Holder { Main: Account { Balance: -3, Limit: 1 } };
              return 0;
            }
            """;

        var error = Assert.Single(Sure(body));
        AssertAt(error, body, "Account { Balance: -3");
    }

    /// <summary>
    /// A record a <c>with</c>'s nested or indexed path rebuilds is built where
    /// the <c>with</c> stands, and its guard runs there (Codex round 3 on
    /// #1286), so one the path sets to constants that fail its check fails on
    /// every path, whether or not the outer record has a check. Each is
    /// reported at the path that rebuilds it, spelled as the record it is.
    /// </summary>
    [Fact]
    public void ARecordANestedOrIndexedPathRebuilds_IsJudged()
    {
        const string body = """
            shape Slot {
              Count: Integer

              check Count >= 0 rejects Below
            }

            shape Rack {
              Main: Slot
              Slots: List<Slot>
              Named: Map<String, Slot>
            }

            shape Room {
              Rack: Rack
            }

            pure Rebuild(r: Rack, m: Room, n: Integer): Integer
              verify "rows" { (Rack { Main: Slot { Count: 1 }, Slots: [], Named: Map { "a": Slot { Count: 1 } } }, Room { Rack: Rack { Main: Slot { Count: 1 }, Slots: [], Named: Map { "a": Slot { Count: 1 } } } }, 1) == 0 }
            {
              let a = r with { Main.Count: -1 };
              let b = r with { Slots[0].Count: -2 };
              let c = r with { Named["a"].Count: -3 };
              let d = m with { Rack.Main.Count: -4 };
              let e = r with { Slots[0].Count: n, Main.Count: n };
              return 0;
            }
            """;

        var errors = Sure(body);
        Assert.Equal(4, errors.Count);
        AssertAt(errors[0], body, "Main.Count: -1");
        Assert.StartsWith("`r.Main with { Count: -1 }` is not a valid Slot: it fails `Count >= 0` (Slot.Below)", errors[0].Message, StringComparison.Ordinal);
        AssertAt(errors[1], body, "Slots[0].Count: -2");
        Assert.StartsWith("`r.Slots[0] with { Count: -2 }` is not a valid Slot", errors[1].Message, StringComparison.Ordinal);
        AssertAt(errors[2], body, "Named[\"a\"].Count: -3");
        Assert.StartsWith("`r.Named[\"a\"] with { Count: -3 }` is not a valid Slot", errors[2].Message, StringComparison.Ordinal);
        AssertAt(errors[3], body, "Rack.Main.Count: -4");
        Assert.StartsWith("`m.Rack.Main with { Count: -4 }` is not a valid Slot", errors[3].Message, StringComparison.Ordinal);
    }

    /// <summary>A transition arrow's nested update rebuilds the field's
    /// record as a function's <c>with</c> does, whatever the host checks.</summary>
    [Fact]
    public void ARecordAnArrowsNestedUpdateRebuilds_IsJudged()
    {
        const string body = """
            shape Slot {
              Count: Integer

              check Count >= 0 rejects Below
            }

            union Phase {
              Up
              Down
            }

            shape Lift {
              Main: Slot
              Phase: Phase

              transitions on Phase {
                Drop: Up => Down
                  with { Main.Count: -1 }

                verify "drop" {
                  Drop(Lift { Main: Slot { Count: 1 }, Phase: Phase.Up }) is { Phase: Phase.Down }
                }
              }
            }
            """;

        var error = Assert.Single(Sure(body));
        AssertAt(error, body, "Main.Count: -1");
        Assert.StartsWith("`Main with { Count: -1 }`, which `Drop`'s `with { … }` rebuilds, is not a valid Slot", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AnAliasOverAList_IsJudgedOnALiteral()
    {
        const string body = """
            type Items: List<Integer>
              check value.Length > 0 rejects NoItems("a list of items is not empty")

            type Tagged: List<Integer>
              check value.contains(0) rejects Untagged

            pure Pick(n: Integer): Integer
              verify "rows" { (1) == 1 }
            {
              let none: Items = [];
              let some: Items = [n];
              let missing: Tagged = [1, 2];
              let maybe: Tagged = [n];
              let found: Tagged = [n, 0];
              return n;
            }
            """;

        var errors = Sure(body).OrderBy(d => d.Location.Line).ToList();
        Assert.Equal(2, errors.Count);
        Assert.StartsWith("`[]` is not a valid Items: it fails `value.Length > 0` (Items.NoItems).", errors[0].Message, StringComparison.Ordinal);
        Assert.StartsWith("`[1, 2]` is not a valid Tagged: it fails `value.contains(0)` (Tagged.Untagged).", errors[1].Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AListLiteralTheJudgeDecides_NeedsNoProof()
    {
        var module = TrulicParser.Parse("""
            module Judge.Lists

            type Items: List<Integer>
              check value.Length > 0 rejects NoItems
            """);
        var alias = module.Declarations.OfType<TypeAliasDecl>().Single();
        var known = new ListExpr([new IdentifierExpr("n", alias.Location)], alias.Location);
        var empty = new ListExpr([], alias.Location);

        Assert.True(LandingConstantJudge.Judges(known, alias, isDecimal: false));
        Assert.True(LandingConstantJudge.Judges(empty, alias, isDecimal: false));
        // A list whose items are not all constants is no constant a row's
        // input is: the row's throw would come from the landing.
        Assert.Null(LandingConstantJudge.ConstantOf(known, isDecimal: false));
        Assert.NotNull(LandingConstantJudge.ConstantOf(empty, isDecimal: false));
    }
}
