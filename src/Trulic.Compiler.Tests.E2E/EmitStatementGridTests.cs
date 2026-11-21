using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// The event an <c>emit</c> statement writes, crossed by how its case is
/// spelled, how its payload is written, the shape of its union and what
/// emits it (#1374). The union an <c>emit</c> marks as an event union is the
/// one the typed table gives its value, so every spelling marks the union the
/// case belongs to, and a function emits whatever spelling it uses. A bare
/// case reached the host with no intent list (CS0103) and named nothing there,
/// and an alias-qualified case marked the alias, so its union took no event
/// interface (CS1503).
/// <para>
/// A function cell compiles and runs the rows of the function that emits:
/// the expectation that matches passes, and one naming another case and one
/// stating another value fail. A fieldless case states no value, so it runs
/// two. A transition takes no <c>emit</c> (§7.3), so a transition cell calls
/// the emitting function in a <c>with</c> update, which is TRULIC2141 for
/// every spelling.
/// </para>
/// <para>
/// <b>The four axes are hand-kept.</b> Nothing derives the spellings, so a
/// spelling the language adds is not crossed until an axis names it.
/// </para>
/// </summary>
public class EmitStatementGridTests
{
    [AxisWithNoOwner(
        "the ways an `emit` can name its case: bare, through its union, through an alias of the "
        + "union, through an import qualifier, and through a generic union")]
    public enum EmitForm { Bare, Qualified, AliasQualified, ImportQualified, Generic }

    [AxisWithNoOwner("the payload forms an emitted case writes: by name, by position, and none")]
    public enum EmitPayload { Named, Positional, None }

    [AxisWithNoOwner(
        "the two shapes a union's generated code takes (§3.5): inline cases only, and inline "
        + "cases beside a type case, where a struct wraps each case's record")]
    public enum EmitUnionShape { InlineOnly, WithATypeCase }

    [AxisWithNoOwner("the declarations that could emit an event: a function, and a transition")]
    public enum Emitter { Function, Transition }

    public static TheoryData<EmitForm, EmitPayload, EmitUnionShape, Emitter> Cells()
    {
        var data = new TheoryData<EmitForm, EmitPayload, EmitUnionShape, Emitter>();
        foreach (var form in Enum.GetValues<EmitForm>())
            foreach (var payload in Enum.GetValues<EmitPayload>())
                foreach (var shape in Enum.GetValues<EmitUnionShape>())
                    foreach (var emitter in Enum.GetValues<Emitter>())
                        data.Add(form, payload, shape, emitter);
        return data;
    }

    [Fact]
    public void TheGrid_HasEveryCell() =>
        Assert.Equal(5 * 3 * 2 * 2, Cells().Count);

    [Theory]
    [MemberData(nameof(Cells))]
    public void ACell_HasItsExactOutcome(EmitForm form, EmitPayload payload, EmitUnionShape shape, Emitter emitter)
    {
        var sources = Sources(form, payload, shape, emitter);

        if (emitter == Emitter.Transition)
        {
            var analysis = SemanticAnalyzer.Analyze([.. sources.Select(TrulicParser.Parse)]);
            var error = Assert.Single(analysis.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
            Assert.Equal(DiagnosticCodes.EffectfulCallInCheckClause, error.Code);
            Assert.StartsWith("Transition 'Bump' of shape 'Counter' calls 'Emit' (which emits)", error.Message);
            return;
        }

        var expected = payload == EmitPayload.None
            ? new[] { "Emit_cell_Case1: Pass", "Emit_cell_Case2: Fail" }
            : new[] { "Emit_cell_Case1: Pass", "Emit_cell_Case2: Fail", "Emit_cell_Case3: Fail" };
        var outcomes = ListSlotElementGridTests.RunRows(sources, withActual: false, fullNames: true)
            .Where(outcome => outcome.StartsWith("Emit_cell", StringComparison.Ordinal))
            .ToList();
        Assert.Equal(expected, outcomes);
    }

    /// <summary>
    /// The §7.3 example's <c>emits</c> clause on a transition arrow is not
    /// Trulic: an arrow ends at its target, its <c>with</c> update or its
    /// guard.
    /// </summary>
    [Fact]
    public void ATransitionEmitsClause_IsAParseError()
    {
        var parsed = TrulicParser.TryParse("""
            module Grid.Clause

            /// An event.
            union OrderEvent {
              Submitted(By: String)
            }

            /// A status.
            union OrderStatus {
              Draft
              Submitted

              transitions {
                Submit(user: String): Draft => Submitted
                  emits OrderEvent.Submitted(user)
              }
            }
            """);
        var error = Assert.Single(parsed.Diagnostics);
        Assert.Equal(DiagnosticCodes.UnexpectedToken, error.Code);
        Assert.Equal("expected `}` to close the `transitions` block, found `emits`", error.Message);
        Assert.Equal((14, 46), (error.Location.Line, error.Location.Column));
    }

    /// <summary>
    /// An <c>emit</c> takes a value of a union, which it marks as an event
    /// union, so a value held by a <c>let</c>, an <c>if</c> or a call emits
    /// as a case does, and a fieldless case emits without a payload. A value
    /// of no union, a type case's value written alone and an error's case are
    /// TRULIC2189 at the value. Each refused value, and each value that is no
    /// case, reached the host before (CS0103 or CS1503).
    /// </summary>
    [Theory]
    [InlineData("emit n;", "`emit` takes an event, and `n` is a value of `Integer`: an event is a case of a union")]
    [InlineData("emit S { N: n };",
        "`emit` takes an event, and `S { N: n }` is a value of `S`: an event is a case of a union")]
    [InlineData("emit Card { Number: n };",
        "`emit` takes an event, and `Card { Number: n }` is a value of `Card`: write the case through its union, "
        + "as `Ev.Card(…)`")]
    [InlineData("emit Bad.Broke(n);",
        "`emit` takes an event, and `Bad.Broke(n)` is a case of the error `Bad`: an error is rejected, never emitted")]
    [InlineData("let e = Ev.Seen(n);\n  emit e;", null)]
    [InlineData("emit if (n > 0) { Ev.Seen(n) } else { Ev.Seen(0) };", null)]
    [InlineData("emit MakeSeen(n);", null)]
    [InlineData("let e: Events = Events.Seen(n);\n  emit e;", null)]
    [InlineData("emit Ev.Card(Card { Number: n });", null)]
    public void AnEmitValue_HasItsExactOutcome(string emit, string? refusal)
    {
        var source = $$"""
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

            /// The event union by another name.
            type Events: Ev

            /// An error.
            error Bad {
              Broke(N: Integer)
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
                (1) == 0{{(refusal is not null ? "" : emit.Contains("Card", StringComparison.Ordinal) ? " emits [Ev.Card(Card { Number: 1 })]" : " emits [Ev.Seen(1)]")}}
              }
            {
              {{emit}}
              return 0;
            }
            """;
        if (refusal is not null)
        {
            var analysis = SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]);
            var error = Assert.Single(analysis.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
            Assert.Equal(DiagnosticCodes.NotAnEvent, error.Code);
            Assert.Equal(refusal, error.Message);
            Assert.Equal((41, emit.IndexOf(' ', StringComparison.Ordinal) + 4), (error.Location.Line, error.Location.Column));
            return;
        }
        Assert.Equal(
            ["Emit_cell: Pass"],
            ListSlotElementGridTests.RunRows([source], withActual: false, fullNames: true)
                .Where(outcome => outcome.StartsWith("Emit_cell", StringComparison.Ordinal)));
    }

    private static string Owner(EmitForm form) => form switch
    {
        EmitForm.Bare => "",
        EmitForm.AliasQualified => "Events.",
        EmitForm.ImportQualified => "L.Ev.",
        _ => "Ev.",
    };

    /// <summary>The case <paramref name="form"/> and <paramref name="payload"/>
    /// spell, carrying <paramref name="value"/> where the payload form has one.
    /// A generic union's fieldless case states its instance, which nothing
    /// else pins.</summary>
    private static string Event(EmitForm form, EmitPayload payload, string caseName, string value) => payload switch
    {
        EmitPayload.Named => $"{Owner(form)}{caseName} {{ N: {value} }}",
        EmitPayload.Positional => $"{Owner(form)}{caseName}({value})",
        _ when form == EmitForm.Generic => $"Ev<Integer>.{caseName}",
        _ => $"{Owner(form)}{caseName}",
    };

    private static string[] Sources(EmitForm form, EmitPayload payload, EmitUnionShape shape, Emitter emitter)
    {
        var generic = form == EmitForm.Generic;
        var typeCase = shape == EmitUnionShape.WithATypeCase ? generic ? "(List<T>)" : "(Integer)" : "";
        var union = $$"""
            /// An event.
            union Ev{{(generic ? "<T>" : "")}}{{typeCase}} {
              Seen(N: {{(generic ? "T" : "Integer")}})
              Other(N: {{(generic ? "T" : "Integer")}})
              Ping
              Pong
            }
            """;
        var imported = form == EmitForm.ImportQualified;
        var header = imported
            ? "module Grid.Emit\n\nimport Grid.Lib as L\n"
            : $"module Grid.Emit\n\n{union}\n"
              + (generic ? "" : "\n/// The event union by another name.\ntype Events: Ev\n");

        // The expectations name the case through its union, so only the
        // `emit` changes from cell to cell.
        var expectation = imported ? EmitForm.ImportQualified : form == EmitForm.Generic ? EmitForm.Generic : EmitForm.Qualified;
        var (matching, otherCase) = payload == EmitPayload.None ? ("Ping", "Pong") : ("Seen", "Other");
        var expectedPayload = payload == EmitPayload.None ? EmitPayload.None : EmitPayload.Positional;
        var expectations = new List<string>
        {
            Event(expectation, expectedPayload, matching, "1"),
            Event(expectation, expectedPayload, otherCase, "1"),
        };
        if (payload != EmitPayload.None)
            expectations.Add(Event(expectation, expectedPayload, matching, "2"));
        var rows = string.Join("\n", expectations.Select(expected => $"    (1) == 0 emits [{expected}]"));

        var module = $$"""
            {{header}}
            /// Emits one event.
            pure Emit(n: Integer): Integer
              verify "cell" {
            {{rows}}
              }
            {
              emit {{Event(form, payload, matching, "n")}};
              return 0;
            }
            """;
        if (emitter == Emitter.Transition)
        {
            module += """


                /// A counter.
                shape Counter {
                  Count: Integer

                  transitions {
                    Bump: _ => with { Count: Emit(Count) }
                  }
                }
                """;
        }
        return imported ? [$"module Grid.Lib\n\n{union}\n", module] : [module];
    }
}
