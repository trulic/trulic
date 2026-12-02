using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// A row's expected value over a slot typed by a union with type cases
/// (#1241, D8; found in #744's ship-plan). The value a row writes is a value
/// of the case's type, and it is built as the union's case through the typed
/// conversion, as a transition's target enters it, before it is compared.
/// An <c>is { Spot: 3 }</c> pattern over a field whose union lists
/// <c>Integer</c> cast both sides to the literal's primitive, which the
/// union's struct does not convert to, so the generated manifest did not
/// compile ("Cannot convert type 'Slot' to 'decimal'", TRULIC0001). Each
/// kind of case is run: scalars, a record, a list and a built-in a
/// constructor call spells, in a function's row, a command's row and a row
/// of facts.
/// </summary>
public class TypeCaseRowExpectationE2ETests
{
    [Fact]
    public void WholeResultInequalityRetainsItsTypeRule()
    {
        var source = TrulicParser.Parse("""
            module Tc.Inequality
            shape Wrap { V: String }
            union Box(Wrap) { Nothing }
            pure Make(s: String): Box
              verify "different" { ("a") != Wrap { V: "b" } }
            { return Wrap { V: s }; }
            """);

        var diagnostic = Assert.Single(SemanticAnalyzer.Analyze([source]).Diagnostics,
            item => item.Severity == DiagnosticSeverity.Error);
        Assert.Equal(("TRULIC2147", 5), (diagnostic.Code, diagnostic.Location.Line));
    }

    [Fact]
    public void WholeResultRows_CompareTheConvertedCaseValue()
    {
        var rows = ListSlotElementGridTests.RunRows(["""
            module Tc.WholeRows

            shape Wrap { V: String }
            union Box(Wrap) { Nothing }

            pure Make(s: String): Box
              verify "equal" { ("a") == Wrap { V: "a" } }
              verify "value" { ("a") is Wrap { V: "a" } }
              verify "explicit" { ("a") == Box.Wrap(Wrap { V: "a" }) }
              verify "payload" { ("a") == Wrap { V: "b" } }
              verify "case" { ("") is Wrap { V: "a" } }
            {
              return if (s == "") { Box.Nothing } else { Wrap { V: s } };
            }
            """], withActual: false);

        Assert.Equal(
            ["equal: Pass", "value: Pass", "explicit: Pass", "payload: Fail", "case: Fail"],
            rows);
    }

    [Theory]
    [InlineData("Choice(String)", DiagnosticCodes.DeclaredTypeMismatch)]
    [InlineData("Choice(First, Second)", DiagnosticCodes.AmbiguousUnionCase)]
    public void WholeResultRows_RejectAnExpectationWithoutOneCase(string declaration, string code)
    {
        var source = TrulicParser.Parse($$"""
            module Tc.RefusedRows
            shape Item { N: Integer }
            type First: Item
            type Second: Item
            union {{declaration}} { Empty }
            pure Make(): Choice
              verify "value" { () == Item { N: 1 } }
            { return Choice.Empty; }
            """);

        var errors = SemanticAnalyzer.Analyze([source]).Diagnostics
            .Where(item => item.Severity == DiagnosticSeverity.Error).ToList();
        var diagnostic = Assert.Single(errors, item => item.Code == code);
        Assert.Equal(7, diagnostic.Location.Line);
        Assert.Contains("Choice", diagnostic.Message, StringComparison.Ordinal);
    }

    /// <summary>Each case kind: its type, a value and another value.</summary>
    public static TheoryData<string, string, string> Kinds() => new()
    {
        { "Integer", "3", "4" },
        { "Integer", "-3", "3" },
        { "String", "\"a\"", "\"b\"" },
        { "Boolean", "true", "false" },
        { "Decimal", "(1.5).toDecimalExact()", "(2.5).toDecimalExact()" },
        { "Rational", "1.5", "2.5" },
        { "Instant", "Instant(\"2026-01-01T00:00:00Z\")", "Instant(\"2026-01-02T00:00:00Z\")" },
        { "Card", "Card { Number: 2 }", "Card { Number: 3 }" },
        { "List<Integer>", "[1, 2]", "[2, 1]" },
    };

    private static string Module(string type, string value, string other) => $$"""
        module Tc.Rows

        shape Card {
          Number: Integer
        }

        union Slot({{type}}) {
          Empty
          Closed
        }

        union Ev {
          Tick(N: {{type}})
        }

        shape Desk {
          Spot: Slot
          N: Integer
        }

        shape Hold {
          Inner: Desk
        }

        pure Make(n: {{type}}): Desk
          verify "make" {
            ({{value}}) is { Spot: {{value}} }
            ({{value}}) is { Spot: {{value}}, N: 0 }
          }
          verify "wrong" {
            ({{value}}) is { Spot: {{other}} }
          }
        {
          return Desk { Spot: n, N: 0 };
        }

        pure Nest(n: {{type}}): Hold
          verify "nest" {
            ({{value}}) is { Inner.Spot: {{value}} }
          }
        {
          return Hold { Inner: Desk { Spot: n, N: 0 } };
        }

        shape Box {
          Spot: Slot

          transitions on Spot {
            init { Spot: Slot.Empty }
            Put(n: {{type}}): Empty => n
            Close: {{type}} => Slot.Closed
            Ev {
              Tick t: Empty => t.N
              Tick: _ => unchanged
            }

            verify "box" {
              Put(Box { Spot: Slot.Empty }, {{value}}) is { Spot: {{value}} }
              Put(Box { Spot: Slot.Empty }, {{value}}) == Box { Spot: {{value}} }
              [Ev.Tick { N: {{value}} }] is { Spot: {{value}} }
              [Ev.Tick { N: {{value}} }] == Box { Spot: {{value}} }
              Close(Box { Spot: {{value}} }) is { Spot: Slot.Closed }
            }
            verify "box wrong" {
              Put(Box { Spot: Slot.Empty }, {{value}}) is { Spot: {{other}} }
              [Ev.Tick { N: {{value}} }] is { Spot: {{other}} }
            }
          }
        }
        """;

    /// <summary>
    /// Each row compiles and runs: a row that names the value passes, and a
    /// row that names another value of the case fails, so the comparison
    /// reads the values the union holds.
    /// </summary>
    [Theory]
    [MemberData(nameof(Kinds))]
    public void ARowsExpectedValue_EntersTheTypeCase_AndIsCompared(string type, string value, string other)
    {
        var rows = ListSlotElementGridTests.RunRows([Module(type, value, other)], withActual: false);

        Assert.Equal(
            [
                "Case1: Pass", "Case2: Pass", "wrong: Fail",
                "nest: Pass",
                "Case1: Pass", "Case2: Pass", "Case3: Pass", "Case4: Pass", "Case5: Pass",
                "Case1: Fail", "Case2: Fail",
            ],
            rows);
    }

    /// <summary>
    /// A built-in's constructor call is its own value beside a union that
    /// lists the built-in, and fills the case at the union's slot: the rows
    /// run and pass.
    /// </summary>
    [Fact]
    public void AConstructorCall_BesideAUnionListingItsType_RunsAsItsOwnValue()
    {
        var rows = ListSlotElementGridTests.RunRows(["""
            module Tc.Names

            union Seat(Instant, Date) {
              Idle
            }

            pure At(): Instant
              verify "at" {
                () == Instant("2026-01-01T00:00:00Z")
              }
            {
              return Instant("2026-01-01T00:00:00Z");
            }

            pure Day(): Date
              verify "day" {
                () == Date("2026-01-01")
              }
            {
              return Date("2026-01-01");
            }

            pure Held(): Seat
              verify "held" {
                () == Seat.Instant(Instant("2026-01-01T00:00:00Z"))
              }
            {
              return Instant("2026-01-01T00:00:00Z");
            }
            """], withActual: true);

        Assert.Equal(["at: Pass", "day: Pass", "held: Pass"], rows);
    }

    /// <summary>
    /// A call of a type case's name at its union's slot is the type's
    /// constructor, whose value enters the case through the slot's
    /// conversion; it was emitted as a constructor of the union named after
    /// the case, which the union's struct does not have ("'Seat' does not
    /// contain a definition for 'Instant'").
    /// </summary>
    [Fact]
    public void AConstructorCall_AtItsUnionsSlot_EntersTheCase()
    {
        var rows = ListSlotElementGridTests.RunRows(["""
            module Tc.Names

            union Seat(Instant) {
              Idle
            }

            pure Held(): Seat
              verify "held" {
                () != Seat.Idle
              }
            {
              return Instant("2026-01-01T00:00:00Z");
            }

            pure IsHeld(): Boolean
              verify "matched" {
                () == true
              }
            {
              let seat: Seat = Instant("2026-01-01T00:00:00Z");
              return match seat {
                Instant i => i == Instant("2026-01-01T00:00:00Z")
                Idle => false
              };
            }
            """], withActual: true);

        Assert.Equal(["held: Pass", "matched: Pass"], rows);
    }
}
