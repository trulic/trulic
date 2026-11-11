using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// A transition row's expected value, <c>== value</c>, is a value of the
/// row's result (#744): the union on a union's block, and the record on a
/// field machine, a block that decorates a union's graph and a whole record,
/// for a row that calls a transition and a row of facts alike. A value of
/// another type there is refused by analysis, as a transition row's state is
/// (TRULIC2147, or TRULIC2099 for a variant of another union at a union).
/// Before, it reached the host as TRULIC0001 on a union that holds type
/// cases, and elsewhere compiled to an equality that could never hold and
/// failed the row at run time. A function row's expected value keeps its
/// measured decline (ForeignVariantValueTests.VerifyExpectationSide_
/// ForeignVariant_Declines_WithEvidence); the numeric leniency a record's
/// fields take (#749) is unchanged.
/// </summary>
public class TransitionRowExpectedValueTests
{
    private static IReadOnlyList<Diagnostic> Errors(string source) =>
        [.. SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)];

    /// <summary>A union block (Lot, which holds the type case Chargeback), a
    /// field machine (Door on DoorState), a block that decorates Lot's graph
    /// (Desk on Spot) and a whole record (Meter, with a Decimal field).</summary>
    private static string Kinds(string lot = "", string door = "", string desk = "", string meter = "") => $$"""
        module Test.RowExpected

        shape Chargeback {
          Amount: Integer
        }

        shape Ticket {
          Id: Integer
        }

        union Ev(Chargeback) {
          Captured(Amount: Integer)
          Tick
        }

        union Lot(Chargeback) {
          Empty
          Parked(Until: Integer)
          Done

          transitions {
            init Empty
            Park(n: Integer): Empty => Parked(n)
            Ev {
              Captured { Amount: a }: Parked { Until: u } => Parked(u + a)
              Captured: _ => unchanged
              Chargeback c: _ => Done
              Tick: _ => unchanged
            }

            verify "lots" {
              Park(Empty, 3) == Parked(3)
              [Ev.Captured(2)] from Parked(1) == Parked(3)
              [Chargeback { Amount: 5 }] == Done
        {{lot}}
            }
          }
        }

        union DoorState {
          Shut
          Open(Width: Integer)
        }

        shape Door {
          Status: DoorState
          Seen: Integer

          transitions on Status {
            init { Status: DoorState.Shut, Seen: 0 }
            Ev {
              Captured { Amount: a }: _ => with { Seen: Seen + a }
              Chargeback c: _ => with { Seen: Seen + c.Amount }
              Tick: Shut => DoorState.Open(1)
              Tick: Open => unchanged
            }

            verify "door" {
              [Ev.Captured(2)] is { Seen: 2 }
              [Chargeback { Amount: 1 }] is { Seen: 1 }
              [Ev.Tick] from DoorState.Open(3) is { Status: DoorState.Open(3) }
              [Ev.Tick] is { Status: DoorState.Open(1) }
        {{door}}
            }
          }
        }

        shape Desk {
          Spot: Lot
          Seen: Integer

          transitions on Spot {
            init { Spot: Lot.Empty, Seen: 0 }
            Ev {
              Captured { Amount: a }: _ => with { Seen: Seen + a }
              Chargeback c: _ => with { Seen: Seen + c.Amount }
              Tick: _ => unchanged
            }

            verify "desk" {
              Park(Desk { Spot: Lot.Empty, Seen: 0 }, 3) is { Spot: Lot.Parked(3), Seen: 0 }
              [Ev.Captured(2)] from Lot.Parked(1) is { Spot: Lot.Parked(1), Seen: 2 }
              [Chargeback { Amount: 1 }] is { Seen: 1 }
        {{desk}}
            }
          }
        }

        shape Meter {
          Level: Rational

          transitions {
            init { Level: 0.0 }
            Ev {
              Captured: _ => unchanged
              Chargeback: _ => unchanged
              Tick: _ => with { Level: Level + 1 }
            }

            verify "meter" {
              [Ev.Tick] is { Level: 1.0 }
        {{meter}}
            }
          }
        }
        """;

    private static string With(string block, string row)
    {
        var line = "      " + row;
        return block switch
        {
            "lot" => Kinds(lot: line),
            "door" => Kinds(door: line),
            "desk" => Kinds(desk: line),
            _ => Kinds(meter: line),
        };
    }

    [Theory]
    // A union's block: the row's result is the union.
    [InlineData("lot", "Park(Empty, 3) == Ticket { Id: 1 }", DiagnosticCodes.DeclaredTypeMismatch, "Lot")]
    [InlineData("lot", "Park(Empty, 3) == Ev.Tick", DiagnosticCodes.ForeignUnionVariantValue, "Lot")]
    [InlineData("lot", "Park(Empty, 3) == 3", DiagnosticCodes.DeclaredTypeMismatch, "Lot")]
    [InlineData("lot", "[Ev.Tick] == Ticket { Id: 1 }", DiagnosticCodes.DeclaredTypeMismatch, "Lot")]
    [InlineData("lot", "[Ev.Tick] == Ev.Tick", DiagnosticCodes.ForeignUnionVariantValue, "Lot")]
    // A field machine: the row's result is the record, not its governed field.
    [InlineData("door", "[Ev.Tick] == Ticket { Id: 1 }", DiagnosticCodes.DeclaredTypeMismatch, "Door")]
    [InlineData("door", "[Ev.Tick] == DoorState.Open(1)", DiagnosticCodes.DeclaredTypeMismatch, "Door")]
    [InlineData("door", "[Ev.Tick] == Ev.Tick", DiagnosticCodes.DeclaredTypeMismatch, "Door")]
    // A block that decorates a union's graph, for a command and for facts.
    [InlineData("desk", "Park(Desk { Spot: Lot.Empty, Seen: 0 }, 3) == Lot.Parked(3)", DiagnosticCodes.DeclaredTypeMismatch, "Desk")]
    [InlineData("desk", "Park(Desk { Spot: Lot.Empty, Seen: 0 }, 3) == Ticket { Id: 1 }", DiagnosticCodes.DeclaredTypeMismatch, "Desk")]
    [InlineData("desk", "[Ev.Tick] == Lot.Empty", DiagnosticCodes.DeclaredTypeMismatch, "Desk")]
    [InlineData("desk", "[Ev.Tick] == Ticket { Id: 1 }", DiagnosticCodes.DeclaredTypeMismatch, "Desk")]
    // A whole record.
    [InlineData("meter", "[Ev.Tick] == Ticket { Id: 1 }", DiagnosticCodes.DeclaredTypeMismatch, "Meter")]
    [InlineData("meter", "[Ev.Tick] == 1", DiagnosticCodes.DeclaredTypeMismatch, "Meter")]
    // A field an `is { … }` pattern names: the field's type, on a field
    // machine, a decorating block and a whole record.
    [InlineData("door", "[Ev.Tick] is { Status: Ticket { Id: 1 } }", DiagnosticCodes.DeclaredTypeMismatch, "DoorState")]
    [InlineData("door", "[Ev.Tick] is { Status: Ev.Tick }", DiagnosticCodes.ForeignUnionVariantValue, "DoorState")]
    [InlineData("door", "[Ev.Tick] is { Seen: Ticket { Id: 1 } }", DiagnosticCodes.DeclaredTypeMismatch, "Integer")]
    [InlineData("desk", "Park(Desk { Spot: Lot.Empty, Seen: 0 }, 3) is { Spot: Ev.Tick }", DiagnosticCodes.ForeignUnionVariantValue, "Lot")]
    [InlineData("meter", "[Ev.Tick] is { Level: Lot.Empty }", DiagnosticCodes.DeclaredTypeMismatch, "Rational")]
    public void AnExpectedValueOfAnotherType_IsRefusedByAnalysis(string block, string row, string code, string result)
    {
        Assert.Equal([], Errors(Kinds()).Select(d => $"{d.Code} {d.Message}"));
        var fixture = With(block, row);

        foreach (var newline in new[] { "\n", "\r\n" })
        {
            var source = fixture.ReplaceLineEndings(newline);
            var error = Assert.Single(Errors(source));
            Assert.True(error.Code == code, $"{error.Code} {error.Message}");
            Assert.Contains($"`{result}`", error.Message.Replace($"'{result}'", $"`{result}`", StringComparison.Ordinal), StringComparison.Ordinal);
            Assert.Contains("expected value", error.Message, StringComparison.Ordinal);
            Assert.Equal(source.ReplaceLineEndings("\n").Split('\n').ToList().FindIndex(l => l == "      " + row) + 1, error.Location.Line);
        }
    }

    /// <summary>A text at a whole number in a pattern stays the one refusal
    /// the typing pass owns (TRULIC2115), not a second beside it.</summary>
    [Fact]
    public void AScalarMisfitInAPattern_IsReportedOnce()
    {
        var error = Assert.Single(Errors(With("door", "[Ev.Tick] is { Seen: \"x\" }")));
        Assert.Equal(DiagnosticCodes.ScalarSlotTypeMismatch, error.Code);
    }

    /// <summary>What the result takes stays legal: a variant, bare or
    /// qualified, a type case's value at the union that holds it, the record
    /// itself, and a record whose Decimal field an Integer literal fills.</summary>
    [Theory]
    [InlineData("lot", "Park(Empty, 3) == Parked(3)")]
    [InlineData("lot", "Park(Empty, 3) == Lot.Parked(3)")]
    [InlineData("lot", "[Ev.Tick] from Chargeback { Amount: 1 } == Chargeback { Amount: 1 }")]
    [InlineData("door", "[Ev.Tick] == Door { Status: DoorState.Open(1), Seen: 0 }")]
    [InlineData("desk", "Park(Desk { Spot: Lot.Empty, Seen: 0 }, 3) == Desk { Spot: Lot.Parked(3), Seen: 0 }")]
    [InlineData("desk", "[Chargeback { Amount: 2 }] == Desk { Spot: Lot.Empty, Seen: 2 }")]
    [InlineData("meter", "[Ev.Tick] == Meter { Level: 1 }")]
    [InlineData("meter", "[Ev.Tick, Ev.Tick] == Meter { Level: 2.0 }")]
    [InlineData("meter", "[Ev.Tick] is { Level: 1 }")]
    [InlineData("door", "[Ev.Tick] is { Status: DoorState.Open(1), Seen: 0 }")]
    [InlineData("desk", "[Ev.Tick] from Chargeback { Amount: 1 } is { Spot: Chargeback { Amount: 1 } }")]
    public void AnExpectedValueOfTheResult_StaysLegal(string block, string row) =>
        Assert.Equal([], Errors(With(block, row)).Select(d => $"{d.Code} {d.Message}"));
}
