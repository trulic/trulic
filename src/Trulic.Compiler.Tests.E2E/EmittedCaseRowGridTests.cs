using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// The event a row's <c>emits [...]</c> list expects, crossed by how its case
/// is spelled, how its payload is written, which row carries it and the shape
/// of its union (#1374). The manifest names each event's case from the typed
/// table, so a bare, a qualified, an aliased and an import-qualified spelling
/// compare against one record; a union with a type case is unwrapped to its
/// case first. A bare or aliased case reached the host as CS0246 or CS0426
/// before, a positional payload compiled with no check on the case or the
/// payload, and every case of a union with a type case reached it as CS8121.
/// <para>
/// A legal cell compiles and runs three rows: the expectation that matches,
/// which passes, and one naming another case and one stating another value,
/// which fail. A fieldless case, and a payload case written with <c>{}</c>,
/// state no value, so they run two. A payload case named alone is refused
/// (TRULIC2157): <c>{}</c> states its case alone. A transition row takes no
/// <c>emits</c> list, so each transition cell is a parse error.
/// </para>
/// <para>
/// <b>The four axes are hand-kept.</b> Nothing derives the spellings, so a
/// spelling the language adds is not crossed until an axis names it.
/// </para>
/// </summary>
public class EmittedCaseRowGridTests
{
    [AxisWithNoOwner(
        "the ways §7.5 lets an event name its case: bare, through its union, through an alias "
        + "of the union and through an import qualifier")]
    public enum Form { Bare, Qualified, AliasedUnion, ImportQualified }

    [AxisWithNoOwner(
        "the payload forms an expectation writes: by name, by position, a fieldless case, a "
        + "payload case named alone, and a payload case with empty braces, which matches its "
        + "case alone")]
    public enum Payload { Named, Positional, None, PayloadCaseAlone, EmptyBraces }

    [AxisWithNoOwner("the declarations whose verify rows could carry an `emits` list")]
    public enum RowKind { Function, Transition }

    [AxisWithNoOwner(
        "the two shapes a union's generated code takes (§3.5): inline cases only, whose case "
        + "records are the union's subtypes, and inline cases beside a type case, where a "
        + "struct wraps each case's record")]
    public enum UnionShape { InlineOnly, WithATypeCase }

    public static TheoryData<Form, Payload, RowKind, UnionShape> Cells()
    {
        var data = new TheoryData<Form, Payload, RowKind, UnionShape>();
        foreach (var form in Enum.GetValues<Form>())
            foreach (var payload in Enum.GetValues<Payload>())
                foreach (var row in Enum.GetValues<RowKind>())
                    foreach (var shape in Enum.GetValues<UnionShape>())
                        data.Add(form, payload, row, shape);
        return data;
    }

    [Fact]
    public void TheGrid_HasEveryCell() =>
        Assert.Equal(4 * 5 * 2 * 2, Cells().Count);

    [Theory]
    [MemberData(nameof(Cells))]
    public void ACell_HasItsExactOutcome(Form form, Payload payload, RowKind row, UnionShape shape)
    {
        var sources = Sources(form, payload, row, shape);

        if (row == RowKind.Transition)
        {
            var parsed = TrulicParser.TryParse(sources[^1]);
            var error = Assert.Single(parsed.Diagnostics);
            Assert.Equal(DiagnosticCodes.UnexpectedToken, error.Code);
            Assert.Equal("expected `}` to close the verify block, found `emits`", error.Message);
            return;
        }

        if (payload == Payload.PayloadCaseAlone)
        {
            var analysis = SemanticAnalyzer.Analyze([.. sources.Select(TrulicParser.Parse)]);
            var errors = analysis.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
            Assert.Equal(2, errors.Count);
            Assert.All(errors, error => Assert.Equal(DiagnosticCodes.TypeNotInferred, error.Code));
            return;
        }

        var expected = payload is Payload.None or Payload.EmptyBraces
            ? new[] { "Emit_cell_Case1: Pass", "Emit_cell_Case2: Fail" }
            : new[] { "Emit_cell_Case1: Pass", "Emit_cell_Case2: Fail", "Emit_cell_Case3: Fail" };
        var outcomes = ListSlotElementGridTests.RunRows(sources, withActual: false, fullNames: true)
            .Where(outcome => outcome.StartsWith("Emit_cell", StringComparison.Ordinal))
            .ToList();
        Assert.Equal(expected, outcomes);
    }

    /// <summary>
    /// A generic union's event is compared at the instance the table gives
    /// it, so its record type and its payload carry the type argument. The
    /// named form reached the host as CS0246, and the positional one checked
    /// only the event count. A generic union with a type case wraps its
    /// instance's case the same way.
    /// </summary>
    [Theory]
    [InlineData("Full { V: 1 }", "Full { V: 2 }", false)]
    [InlineData("Full(1)", "Full(2)", false)]
    [InlineData("Box.Full { V: 1 }", "Box.Full { V: 2 }", false)]
    [InlineData("Box.Full(1)", "Box.Full(2)", false)]
    [InlineData("Full { V: 1 }", "Full { V: 2 }", true)]
    [InlineData("Full(1)", "Full(2)", true)]
    [InlineData("Box.Full { V: 1 }", "Box.Full { V: 2 }", true)]
    [InlineData("Box.Full(1)", "Box.Full(2)", true)]
    public void AGenericUnionsEvent_IsComparedAtItsInstance(string matching, string otherValue, bool withATypeCase)
    {
        var outcomes = ListSlotElementGridTests.RunRows([$$"""
            module Grid.Generic

            /// A box.
            union Box<T>{{(withATypeCase ? "(List<T>)" : "")}} {
              Full(V: T)
              Spare(V: T)
            }

            /// Emits one event.
            pure Emit(n: Integer): Integer
              verify "cell" {
                (1) == 0 emits [{{matching}}]
                (1) == 0 emits [{{matching.Replace("Full", "Spare", StringComparison.Ordinal)}}]
                (1) == 0 emits [{{otherValue}}]
              }
            {
              emit Box.Full(n);
              return 0;
            }
            """], withActual: false, fullNames: true);
        Assert.Equal(
            ["Emit_cell_Case1: Pass", "Emit_cell_Case2: Fail", "Emit_cell_Case3: Fail"],
            outcomes.Where(outcome => outcome.StartsWith("Emit_cell", StringComparison.Ordinal)));
    }

    private const string TypeCases = """
        /// A card.
        shape Card {
          Number: Integer
        }

        /// An event with two type cases and an inline case.
        union Ev(Integer, Card) {
          Seen(N: Integer)
        }

        /// An event of type cases alone.
        union Only(Integer, String)

        /// A count.
        type Count: Integer

        /// Emits the inline case.
        pure EmitSeen(n: Integer): Integer
          verify "seen" {
            (1) == 0 emits [Ev.Seen(1)]
          }
        {
          emit Ev.Seen(n);
          return 0;
        }
        """;

    /// <summary>
    /// A type case holds one value, so its expectation states the value whole
    /// (<c>Ev.Integer(1)</c>), and the run reads it back at the case's type and
    /// compares it under the type's equality. A wrong case fails with the case
    /// the event holds. Each reached the host as CS0426 before: the check
    /// looked for a record under <c>Variants</c>, which only an inline case has.
    /// </summary>
    [Theory]
    [InlineData("emit Ev.Integer(n);", "Ev.Integer(1)", "Ev.Integer(2)", "1", "Ev.Seen(1)", "Integer")]
    [InlineData("emit Ev.Card(Card { Number: n });", "Ev.Card(Card { Number: 1 })", "Ev.Card(Card { Number: 2 })",
        "Card { Number = 1 }", "Ev.Integer(1)", "Card")]
    [InlineData("emit Only.Integer(n);", "Only.Integer(1)", "Only.Integer(2)", "1", "Only.String(\"x\")", "Integer")]
    public void ATypeCaseEvent_IsComparedAsTheValueItHolds(
        string emit, string matching, string otherValue, string otherValueActual, string otherCase, string held)
    {
        var outcomes = ListSlotElementGridTests.RunRows([$$"""
            module Grid.TypeCases

            {{TypeCases}}

            /// Emits one event.
            pure Emit(n: Integer): Integer
              verify "cell" {
                (1) == 0 emits [{{matching}}]
                (1) == 0 emits [{{otherValue}}]
                (1) == 0 emits [{{otherCase}}]
              }
            {
              {{emit}}
              return 0;
            }
            """], withActual: true, fullNames: true);
        Assert.Equal(
            [
                "Emit_cell_Case1: Pass",
                $"Emit_cell_Case2: Fail {otherValueActual}",
                $"Emit_cell_Case3: Fail {held}",
            ],
            outcomes.Where(outcome => outcome.StartsWith("Emit_cell", StringComparison.Ordinal)));
    }

    /// <summary>
    /// The inline case a function emits fails a row that expects a type case,
    /// with the inline case's name as the actual value.
    /// </summary>
    [Fact]
    public void AnInlineEvent_FailsATypeCaseExpectation_NamingItsCase()
    {
        var outcomes = ListSlotElementGridTests.RunRows([$$"""
            module Grid.TypeCases

            {{TypeCases}}

            /// Emits the inline case, and expects a type case.
            pure Emit(n: Integer): Integer
              verify "cell" {
                (1) == 0 emits [Ev.Integer(1)]
                (1) == 0 emits [Ev.Card(Card { Number: 1 })]
              }
            {
              emit Ev.Seen(n);
              return 0;
            }
            """], withActual: true, fullNames: true);
        Assert.Equal(
            ["Emit_cell_Case1: Fail Seen", "Emit_cell_Case2: Fail Seen"],
            outcomes.Where(outcome => outcome.StartsWith("Emit_cell", StringComparison.Ordinal)));
    }

    /// <summary>
    /// A wrong inline case of a union with a type case fails with the case the
    /// event holds, read from the union's <c>Case</c>, not the union's type.
    /// </summary>
    [Fact]
    public void AWrongInlineCaseOfAWrappingUnion_NamesTheHeldCase()
    {
        var outcomes = ListSlotElementGridTests.RunRows(
            Sources(Form.Qualified, Payload.Positional, RowKind.Function, UnionShape.WithATypeCase),
            withActual: true, fullNames: true);
        Assert.Equal("Emit_cell_Case2: Fail Seen",
            outcomes.Single(outcome => outcome.StartsWith("Emit_cell_Case2", StringComparison.Ordinal)));
    }

    /// <summary>
    /// A type case's value written alone takes no union (§3.5.3), so the run
    /// does not compare it, and its reason names the event union that holds
    /// the type. An alias call is a value of no case.
    /// </summary>
    [Theory]
    [InlineData("1", TypeCaseReason)]
    [InlineData("Card { Number: 1 }", TypeCaseReason)]
    [InlineData("Count(1)", "names no case")]
    public void AValueNoCaseIsWrittenFor_IsUnverifiedWithItsReason(string expectation, string reason)
    {
        var outcomes = ListSlotElementGridTests.RunRows([$$"""
            module Grid.TypeCases

            {{TypeCases}}

            /// Emits one event.
            pure Emit(n: Integer): Integer
              verify "cell" {
                (1) == 0 emits [{{expectation}}]
              }
            {
              emit Ev.Integer(n);
              return 0;
            }
            """], withActual: false, fullNames: true);
        Assert.Equal(
            [$"Emit_cell: Unverified the `emits` expectation 1 {reason}"],
            outcomes.Where(outcome => outcome.StartsWith("Emit_cell", StringComparison.Ordinal)));
    }

    /// <summary>
    /// The union a type case's value belongs to is found by the case's type,
    /// not its name: a record that only shares the name of another module's
    /// type case names no case, and a holder in another module is named with
    /// its module.
    /// </summary>
    [Theory]
    [InlineData("Card { Number: 1 }", "emit Local.Seen(n);", "names no case")]
    [InlineData("L.Card { Number: 1 }", "emit L.Ev.Card(L.Card { Number: n });",
        "is a value of a type case of 'Grid.Lib.Ev', which the run does not compare: write the case through its union")]
    public void ATypeCaseHolder_IsFoundByTheCasesType(string expectation, string emit, string reason)
    {
        const string Library = """
            module Grid.Lib

            /// A card.
            shape Card {
              Number: Integer
            }

            /// An event with a type case.
            union Ev(Card) {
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
        var outcomes = ListSlotElementGridTests.RunRows([Library, main], withActual: false, fullNames: true);
        Assert.Equal(
            [$"Emit_cell: Unverified the `emits` expectation 1 {reason}"],
            outcomes.Where(outcome => outcome.StartsWith("Emit_cell", StringComparison.Ordinal)));
    }

    private const string TypeCaseReason =
        "is a value of a type case of 'Ev', which the run does not compare: write the case through its union";

    /// <summary>A union called as a constructor in an <c>emits</c> list is
    /// refused by analysis (TRULIC2157), so it never reaches the run.</summary>
    [Fact]
    public void AUnionCalledAsAConstructor_IsRefused()
    {
        var analysis = SemanticAnalyzer.Analyze([TrulicParser.Parse($$"""
            module Grid.TypeCases

            {{TypeCases}}

            /// Emits one event.
            pure Emit(n: Integer): Integer
              verify "cell" {
                (1) == 0 emits [Ev(1)]
              }
            {
              emit Ev.Integer(n);
              return 0;
            }
            """)]);
        var error = Assert.Single(analysis.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal(DiagnosticCodes.TypeNotInferred, error.Code);
    }

    /// <summary>
    /// Analysis accepts a value of no event union in an <c>emits</c> list,
    /// and the manifest has no case to compare it with, so the row is
    /// unverified with the reason: no case at all, or a case of a union no
    /// function emits. A literal or a record passed on the event count alone
    /// before, and a case of a union no run emits stopped in the host (CS8121).
    /// </summary>
    [Theory]
    [InlineData("1", "names no case")]
    [InlineData("\"x\"", "names no case")]
    [InlineData("S { N: 1 }", "names no case")]
    [InlineData("Audit.Logged { N: 1 }", AuditReason)]
    [InlineData("Audit.Logged(1)", AuditReason)]
    [InlineData("Logged { N: 1 }", AuditReason)]
    public void AValueOfNoEventUnion_LeavesTheRowUnverified(string expectation, string reason)
    {
        var outcomes = ListSlotElementGridTests.RunRows([$$"""
            module Grid.NotAnEvent

            /// An event.
            union Ev {
              Seen(N: Integer)
            }

            /// A union no function emits.
            union Audit {
              Logged(N: Integer)
            }

            /// A record.
            shape S {
              N: Integer
            }

            /// Emits one event.
            pure Emit(n: Integer): Integer
              verify "cell" {
                (1) == 0 emits [{{expectation}}]
              }
            {
              emit Ev.Seen(n);
              return 0;
            }
            """], withActual: false, fullNames: true);
        Assert.Equal(
            [$"Emit_cell: Unverified the `emits` expectation 1 {reason}"],
            outcomes.Where(outcome => outcome.StartsWith("Emit_cell", StringComparison.Ordinal)));
    }

    private const string AuditReason = "names a case of 'Audit', which no function emits";

    /// <summary>
    /// A function of a case's name outranks the bare case, so
    /// <c>emits [Seen(1)]</c> calls the function. The manifest compares no
    /// called value, so the row is unverified whichever case the body emits.
    /// It read the call as the case before: a row failed where the function
    /// returned the event the body emits, and passed where it did not.
    /// </summary>
    [Theory]
    [InlineData("Seen(1)", "Other", false)]
    [InlineData("Seen(1)", "Seen", false)]
    [InlineData("L.Seen(1)", "Other", true)]
    [InlineData("L.Seen(1)", "Seen", true)]
    public void AFunctionNamedLikeACase_LeavesTheRowUnverified(string expectation, string emitted, bool imported)
    {
        const string Library = """
            /// An event.
            union Ev {
              Seen(N: Integer)
              Other(N: Integer)
            }

            /// Returns the other case.
            pure Seen(n: Integer): Ev
              verify "result" {
                (1) == Ev.Other(1)
              }
            {
              return Ev.Other(n);
            }
            """;
        var emitter = $$"""
            /// Emits one event.
            pure Emit(n: Integer): Integer
              verify "cell" {
                (1) == 0 emits [{{expectation}}]
              }
            {
              emit {{(imported ? "L.Ev" : "Ev")}}.{{emitted}}(n);
              return 0;
            }
            """;
        string[] sources = imported
            ? [$"module Grid.Lib\n\n{Library}\n", $"module Grid.Named\n\nimport Grid.Lib as L\n\n{emitter}\n"]
            : [$"module Grid.Named\n\n{Library}\n\n{emitter}\n"];
        var outcomes = ListSlotElementGridTests.RunRows(sources, withActual: false, fullNames: true);
        Assert.Equal(
            ["Emit_cell: Unverified the `emits` expectation 1 calls the function 'Seen', "
             + "whose value the run does not compare with an event"],
            outcomes.Where(outcome => outcome.StartsWith("Emit_cell", StringComparison.Ordinal)));
    }

    /// <summary>
    /// A bare case two visible unions declare names no union, so it is
    /// refused at the case (TRULIC2157); the qualified spelling compares.
    /// </summary>
    [Fact]
    public void ABareCaseTwoUnionsDeclare_IsRefused()
    {
        var analysis = SemanticAnalyzer.Analyze([TrulicParser.Parse("""
            module Grid.Ambiguous

            /// An event.
            union Ev {
              Seen(N: Integer)
            }

            /// Another event.
            union Ev2 {
              Seen(N: Integer)
            }

            /// Emits one event.
            pure Emit(n: Integer): Integer
              verify "cell" {
                (1) == 0 emits [Seen { N: 1 }]
              }
            {
              emit Ev.Seen(n);
              return 0;
            }
            """)]);
        var error = Assert.Single(analysis.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal(DiagnosticCodes.TypeNotInferred, error.Code);
        Assert.Equal((16, 21), (error.Location.Line, error.Location.Column));
    }

    private static string Owner(Form form) => form switch
    {
        Form.Bare => "",
        Form.Qualified => "Ev.",
        Form.AliasedUnion => "Events.",
        _ => "L.Ev.",
    };

    /// <summary>The expected event for <paramref name="caseName"/>, carrying
    /// <paramref name="at"/> where the payload form has one.</summary>
    private static string Event(Form form, Payload payload, string caseName, string at) => payload switch
    {
        Payload.Named => $"{Owner(form)}{caseName} {{ At: \"{at}\" }}",
        Payload.Positional => $"{Owner(form)}{caseName}(\"{at}\")",
        Payload.EmptyBraces => $"{Owner(form)}{caseName} {{}}",
        _ => $"{Owner(form)}{caseName}",
    };

    private static string[] Sources(Form form, Payload payload, RowKind row, UnionShape shape)
    {
        const string At = "2026-03-01T00:00:00Z";
        const string Later = "2026-03-02T00:00:00Z";
        var (matching, otherCase) = payload == Payload.None ? ("Ping", "Pong") : ("Seen", "Other");
        var expectations = new List<string>
        {
            Event(form, payload, matching, At),
            Event(form, payload, otherCase, At),
        };
        if (payload is Payload.Named or Payload.Positional)
            expectations.Add(Event(form, payload, matching, Later));

        var union = $$"""
            /// An event.
            union Ev{{(shape == UnionShape.WithATypeCase ? "(Integer)" : "")}} {
              Seen(At: Instant)
              Other(At: Instant)
              Ping
              Pong
            }
            """;
        var imported = form == Form.ImportQualified;
        var header = imported
            ? "module Grid.Emits\n\nimport Grid.Lib as L\n"
            : $"module Grid.Emits\n\n{union}\n\n/// The event union by another name.\ntype Events: Ev\n";
        var emitted = payload == Payload.None ? "Ping" : "Seen(t)";
        var qualifier = imported ? "L.Ev" : "Ev";

        string module;
        if (row == RowKind.Function)
        {
            var rows = string.Join("\n", expectations.Select(expectation =>
                $"    (\"{At}\") == 0 emits [{expectation}]"));
            module = $$"""
                {{header}}
                /// Emits one event.
                pure Emit(t: Instant): Integer
                  verify "cell" {
                {{rows}}
                  }
                {
                  emit {{qualifier}}.{{emitted}};
                  return 0;
                }
                """;
        }
        else
        {
            module = $$"""
                {{header}}
                /// A door.
                union Door {
                  Open
                  Closed

                  transitions {
                    Close(): Open => Closed

                    verify "cell" {
                      Close(Open) == Closed emits [{{expectations[0]}}]
                    }
                  }
                }
                """;
        }
        return imported ? [$"module Grid.Lib\n\n{union}\n", module] : [module];
    }
}
