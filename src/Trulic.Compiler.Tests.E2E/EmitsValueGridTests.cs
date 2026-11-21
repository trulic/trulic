using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// The value a row's <c>emits [...]</c> list expects, crossed by what kind
/// of value it is and which row carries it (#1374). An expectation is an
/// event when it is a case of an event union written through its union
/// (§7.5), and any other value is TRULIC2189 at the value: the run had
/// nothing to compare it with, so the row was unverified. A call of a
/// function stays legal, and its row stays unverified.
/// <para>
/// A function row runs; a <c>forall</c> row stops at analysis, since its
/// verdict is the solver's. A type alias's row takes no <c>emits</c>
/// (TRULIC2004), and a transition's row does not parse one.
/// </para>
/// <para>
/// <b>The axes are hand-kept.</b> Nothing derives the value kinds, so a kind
/// the language adds is not crossed until an axis names it.
/// </para>
/// </summary>
public class EmitsValueGridTests
{
    [AxisWithNoOwner(
        "the kinds of value an `emits` list can hold: a literal, a record, an `if`, a `match`, a case of a "
        + "union no function emits, a case of an event union, a type case's value written alone, "
        + "a case of an error, and a call of a function")]
    public enum ValueKind { Literal, Record, If, Match, NonEventCase, EventCase, TypeCaseValue, ErrorCase, Call }

    [AxisWithNoOwner(
        "the declarations whose verify rows could carry an `emits` list: a function's row, a "
        + "function's `forall` row, a type alias's row and a transition's row")]
    public enum EmitsRowKind { Function, Forall, Alias, Transition }

    public static TheoryData<ValueKind, EmitsRowKind> Cells()
    {
        var data = new TheoryData<ValueKind, EmitsRowKind>();
        foreach (var value in Enum.GetValues<ValueKind>())
            foreach (var row in Enum.GetValues<EmitsRowKind>())
                data.Add(value, row);
        return data;
    }

    [Fact]
    public void TheGrid_HasEveryCell() =>
        Assert.Equal(9 * 4, Cells().Count);

    [Theory]
    [MemberData(nameof(Cells))]
    public void ACell_HasItsExactOutcome(ValueKind kind, EmitsRowKind row)
    {
        var source = Source(Value(kind), row);

        if (row == EmitsRowKind.Transition)
        {
            var parsed = TrulicParser.TryParse(source);
            var error = Assert.Single(parsed.Diagnostics);
            Assert.Equal(DiagnosticCodes.UnexpectedToken, error.Code);
            Assert.Equal("expected `}` to close the verify block, found `emits`", error.Message);
            return;
        }

        var analysis = SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]);
        var errors = analysis.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
        if (row == EmitsRowKind.Alias)
        {
            var error = Assert.Single(errors);
            Assert.Equal(DiagnosticCodes.TypeMismatch, error.Code);
            return;
        }

        if (Refusal(kind) is { } message)
        {
            var error = Assert.Single(errors);
            Assert.Equal(DiagnosticCodes.NotAnEvent, error.Code);
            Assert.Equal(message, error.Message);
            Assert.Equal((RowLine(row), 21), (error.Location.Line, error.Location.Column));
            return;
        }

        Assert.Empty(errors);
        if (row == EmitsRowKind.Forall)
            return;
        var outcome = ListSlotElementGridTests.RunRows([source], withActual: false, fullNames: true)
            .Single(outcome => outcome.StartsWith("Emit_cell", StringComparison.Ordinal));
        Assert.Equal(
            kind == ValueKind.EventCase
                ? "Emit_cell: Pass"
                : "Emit_cell: Unverified the `emits` expectation 1 calls the function 'MakeSeen', "
                  + "whose value the run does not compare with an event",
            outcome);
    }

    /// <summary>
    /// A type case's value written alone is a value of its type, not of the
    /// union, so it is refused in the other module's words: the union that
    /// holds it is named with its module. A value of no type case's type
    /// names no union. A type case whose type is itself a union names a case
    /// of a union no function emits, and is told the union to write it
    /// through too.
    /// </summary>
    [Theory]
    [InlineData("L.Card { Number: 1 }", "emit L.Ev.Card(L.Card { Number: n });",
        "`L.Card { Number: 1 }` in an `emits` list is a value of `Card`, not an event: write the case "
        + "through its union, as `Grid.Lib.Ev.Card(…)`")]
    [InlineData("Card { Number: 1 }", "emit Local.Seen(n);",
        "`Card { Number: 1 }` in an `emits` list is a value of `Card`, not an event: an event is a case of "
        + "a union that a function emits")]
    [InlineData("L.St.On", "emit L.Ev.St(L.St.On);",
        "`L.St.On` in an `emits` list names a case of `St`, which no function emits, so no event can match "
        + "it: write the case through its union, as `Grid.Lib.Ev.St(…)`")]
    public void ATypeCaseValue_NamesTheUnionThatHoldsIt(string expectation, string emit, string message)
    {
        const string Library = """
            module Grid.Lib

            /// A card.
            shape Card {
              Number: Integer
            }

            /// A switch.
            union St {
              On
              Off
            }

            /// An event with two type cases.
            union Ev(Card, St) {
              Seen(N: Integer)
            }

            /// Emits the inline case.
            pure EmitLib(n: Integer): Integer
              verify "lib" {
                (1) == 0 emits [Ev.Seen(1)]
              }
            {
              emit Ev.Seen(n);
              return 0;
            }
            """;
        var imported = expectation.StartsWith("L.", StringComparison.Ordinal);
        var main = $$"""
            module Grid.Main
            {{(imported ? "\nimport Grid.Lib as L\n" : "")}}
            /// A local event.
            union Local {
              Seen(N: Integer)
            }
            {{(imported ? "" : "\n/// A card of this module.\nshape Card {\n  Number: Integer\n}\n")}}
            /// Emits one event.
            pure Emit(n: Integer): Integer
              verify "cell" {
                (1) == 0 emits [{{expectation}}]
              }
            {
              {{emit}}
              return 0;
            }
            """;
        var analysis = SemanticAnalyzer.Analyze([TrulicParser.Parse(Library), TrulicParser.Parse(main)]);
        var error = Assert.Single(analysis.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal(DiagnosticCodes.NotAnEvent, error.Code);
        Assert.Equal(message, error.Message);
    }

    /// <summary>
    /// A union only another module can see names no fix here: `H.Other`
    /// holds `Card` as a type case, but `H.Main` imports only `H.Lib`, so
    /// writing `H.Other.Wrap.Card(…)` there is TRULIC2157. The refusal of the
    /// value says what an event is instead, in an `emits` row and in an
    /// `emit`. Both named the unreachable union before.
    /// </summary>
    [Theory]
    [InlineData(true,
        "`Card { Number: 1 }` in an `emits` list is a value of `Card`, not an event: an event is a case of a "
        + "union that a function emits")]
    [InlineData(false,
        "`emit` takes an event, and `Card { Number: n }` is a value of `Card`: an event is a case of a union")]
    public void AUnionTheModuleCannotSee_IsNotOfferedAsTheFix(bool inARow, string message)
    {
        var main = $$"""
            module H.Main

            import H.Lib

            /// A local event.
            union Local {
              Seen(N: Integer)
            }

            /// Emits one event.
            pure Emit(n: Integer): Integer
              verify "cell" {
                (1) == 0{{(inARow ? " emits [Card { Number: 1 }]" : "")}}
              }
            {
              {{(inARow ? "emit Local.Seen(n);" : "emit Card { Number: n };")}}
              return 0;
            }
            """;
        var analysis = SemanticAnalyzer.Analyze([
            TrulicParser.Parse("""
                module H.Lib

                /// A card.
                shape Card {
                  Number: Integer
                }
                """),
            TrulicParser.Parse("""
                module H.Other

                import H.Lib

                /// An event that holds a card.
                union Wrap(Card) {
                  Empty
                }

                /// Emits a card.
                pure EmitCard(n: Integer): Integer
                  verify "card" {
                    (1) == 0 emits [Wrap.Card(Card { Number: 1 })]
                  }
                {
                  emit Wrap.Card(Card { Number: n });
                  return 0;
                }
                """),
            TrulicParser.Parse(main),
        ]);
        var error = Assert.Single(analysis.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal(DiagnosticCodes.NotAnEvent, error.Code);
        Assert.Equal(message, error.Message);
    }

    /// <summary>
    /// When an `emit` of the program has no union, because analysis refused
    /// it, the set of event unions is not known, so a row naming the union
    /// that `emit` meant draws no second refusal: the `emit`'s own error is
    /// the one to fix. Each row drew TRULIC2189 "which no function emits" too.
    /// </summary>
    [Theory]
    [InlineData(false, DiagnosticCodes.BareVariantValueWithoutUnion)]
    [InlineData(true, DiagnosticCodes.UndefinedSymbol)]
    public void AnEmitAnalysisRefuses_DrawsNoSecondRefusalAtItsRows(bool hiddenByAnImport, string code)
    {
        string[] sources = hiddenByAnImport
            ?
            [
                """
                module Grid.Lib

                /// An event.
                union Ev {
                  Seen(N: Integer)
                }

                /// A count.
                type Count: Integer
                """,
                """
                module Grid.Main

                import Grid.Lib { Count }

                /// Emits one event.
                pure Emit(n: Integer): Integer
                  verify "cell" {
                    (1) == 0 emits [Grid.Lib.Ev.Seen(1)]
                  }
                {
                  emit Ev.Seen(n);
                  return 0;
                }
                """,
            ]
            :
            [
                """
                module Grid.Main

                /// An event.
                union Ev {
                  Seen(N: Integer)
                }

                /// Another event that declares the case.
                union Ev2 {
                  Seen(N: Integer)
                }

                /// Emits one event.
                pure Emit(n: Integer): Integer
                  verify "cell" {
                    (1) == 0 emits [Ev.Seen(1)]
                  }
                {
                  emit Seen(n);
                  return 0;
                }
                """,
            ];
        var analysis = SemanticAnalyzer.Analyze([.. sources.Select(TrulicParser.Parse)]);
        var error = Assert.Single(analysis.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal(code, error.Code);
    }

    /// <summary>
    /// A case of an event union another module's function emits is an event
    /// here: the event unions are those of the whole program.
    /// </summary>
    [Fact]
    public void ACaseOfAnotherModulesEventUnion_IsAnEvent()
    {
        var outcomes = ListSlotElementGridTests.RunRows([
            """
            module Grid.Lib

            /// An event.
            union Ev {
              Seen(N: Integer)
            }

            /// Emits the case.
            pure EmitLib(n: Integer): Integer
              verify "lib" {
                (1) == 0 emits [Ev.Seen(1)]
              }
            {
              emit Ev.Seen(n);
              return 0;
            }
            """,
            """
            module Grid.Main

            import Grid.Lib as L

            /// Emits the case another module emits.
            pure Emit(n: Integer): Integer
              verify "cell" {
                (1) == 0 emits [L.Ev.Seen(1)]
              }
            {
              emit L.Ev.Seen(n);
              return 0;
            }
            """,
        ], withActual: false, fullNames: true);
        Assert.Equal(
            ["Emit_cell: Pass"],
            outcomes.Where(outcome => outcome.StartsWith("Emit_cell", StringComparison.Ordinal)));
    }

    private static string Value(ValueKind kind) => kind switch
    {
        ValueKind.Literal => "1",
        ValueKind.Record => "S { N: 1 }",
        ValueKind.If => "if (true) { Ev.Seen(1) } else { Ev.Seen(2) }",
        ValueKind.Match => "match true {\n      true => Ev.Seen(1)\n      false => Ev.Seen(2)\n    }",
        ValueKind.NonEventCase => "Audit.Logged(1)",
        ValueKind.EventCase => "Ev.Seen(1)",
        ValueKind.TypeCaseValue => "Card { Number: 1 }",
        ValueKind.ErrorCase => "Bad.Broke(1)",
        _ => "MakeSeen(1)",
    };

    private static string? Refusal(ValueKind kind) => kind switch
    {
        ValueKind.Literal =>
            "`1` in an `emits` list is a value of `Integer`, not an event: an event is a case of a union that "
            + "a function emits",
        ValueKind.Record =>
            "`S { N: 1 }` in an `emits` list is a value of `S`, not an event: an event is a case of a union "
            + "that a function emits",
        ValueKind.If =>
            "an `if` in an `emits` list names no case: write the event as a case through its union",
        ValueKind.Match =>
            "a `match` in an `emits` list names no case: write the event as a case through its union",
        ValueKind.NonEventCase =>
            "`Audit.Logged(1)` in an `emits` list names a case of `Audit`, which no function emits, so no "
            + "event can match it",
        ValueKind.TypeCaseValue =>
            "`Card { Number: 1 }` in an `emits` list is a value of `Card`, not an event: write the case "
            + "through its union, as `Ev.Card(…)`",
        ValueKind.ErrorCase =>
            "`Bad.Broke(1)` in an `emits` list is a case of the error `Bad`, not an event: an error is "
            + "rejected, never emitted",
        _ => null,
    };

    /// <summary>The line of the row that holds the value.</summary>
    private static int RowLine(EmitsRowKind row) => row == EmitsRowKind.Forall ? 38 : 35;

    private static string Source(string value, EmitsRowKind row) => $$"""
        module Grid.Values

        /// A card.
        shape Card {
          Number: Integer
        }

        /// A record.
        shape S {
          N: Integer
        }

        /// An event with a type case.
        union Ev(Card) {
          Seen(N: Integer)
        }

        /// A union no function emits.
        union Audit {
          Logged(N: Integer)
        }

        /// Returns the seen case.
        pure MakeSeen(n: Integer): Ev
          verify "made" {
            (1) == Ev.Seen(1)
          }
        {
          return Ev.Seen(n);
        }

        /// Emits one event.
        pure Emit(n: Integer): Integer
          verify "cell" {
            (1) == 0{{(row == EmitsRowKind.Function ? $" emits [{value}]" : "")}}
          }
          verify "all" forall (n: Integer) {
            (n) == 0{{(row == EmitsRowKind.Forall ? $" emits [{value}]" : "")}}
          }
        {
          emit Ev.Seen(n);
          return 0;
        }

        /// A count.
        type Count: Integer
          check value > 0 rejects NotPositive
          verify "count" {
            (1) == 1{{(row == EmitsRowKind.Alias ? $" emits [{value}]" : "")}}
          }

        /// A door.
        union Door {
          Open
          Closed

          transitions {
            Close: Open => Closed

            verify "door" {
              Close(Open) == Closed{{(row == EmitsRowKind.Transition ? $" emits [{value}]" : "")}}
            }
          }
        }

        /// An error.
        error Bad {
          Broke(N: Integer)
        }
        """;
}
