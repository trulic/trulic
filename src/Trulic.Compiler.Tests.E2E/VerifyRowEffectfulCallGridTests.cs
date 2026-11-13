using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Xunit;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// A call that rejects or emits, written in a <c>verify</c> row or an
/// <c>example</c> value (language reference §4.3). The row is lowered as a
/// value with no <c>rejects</c> clause and no intents, so the call's effect
/// has nowhere to go: it is <c>TRULIC2141</c> at the call. It reached the host
/// compiler before, as a <c>Result</c> or a <c>DomainOutcome</c> where the
/// value belongs (<c>TRULIC0001</c> in the generated manifest), on a module
/// analysis passed.
/// <para>
/// The grid crosses the callee kind with the position the call sits in. A
/// quiet callee is clean in every position, and the emitted project compiles
/// and passes every row. A rejecting callee that does not emit and names one
/// owner is clean as the subject of a <c>match</c>, which is the handling form
/// (§4.2), and refused everywhere else. A callee whose clause names two
/// owners, and an emitting callee, are refused in every position.
/// </para>
/// <para>
/// <b>The two axes are hand-kept.</b> The positions are the row forms the
/// emitter lowers (each input, the <c>==</c> and ordering expectation, an
/// <c>is { … }</c> field, an <c>emits</c> value, a <c>rejects</c> payload)
/// under each host that carries rows (a function, an alias, a transitions
/// block), and an <c>example</c> value. Nothing derives them, so a row form
/// added later without a cell here can reach the host compiler unseen. A
/// <c>verify … forall</c> row has no cell: no emitter lowers it, and the proof
/// tier and the sampler refuse a call they cannot read (TRULIC3008).
/// </para>
/// </summary>
public class VerifyRowEffectfulCallGridTests
{
    private const string Declarations = """
        /// A failure.
        error E {
          Zero
          Bad(Why: String)
        }

        /// A late failure.
        error Late {
          Slow
        }

        /// A failure that carries a bound.
        error F {
          Big(Max: Integer)
        }

        /// An intent.
        union Ping {
          Pinged(N: Integer)
        }

        /// A record of a number.
        shape R {
          N: Integer
        }

        /// A wire number.
        type WireId: Integer
          check value < 100 rejects OutOfRange("too big")
          verify "range" {
            (3) == 3
            (100) rejects OutOfRange
          }

        /// Doubles a number on one owner.
        pure One(a: Integer): Integer
          rejects E
          check a != 0 rejects E.Zero
          check a >= 0 rejects E.Bad("negative")
          verify "doubles" {
            (3) == 6
            (0) rejects E.Zero
            (-1) rejects E.Bad
          }
        {
          return a * 2;
        }

        /// Doubles a number on two owners.
        pure Two(a: Integer): Integer
          rejects E | Late
          check a != 0 rejects E.Zero
          check a >= 0 rejects E.Bad("negative")
          check a < 100 rejects Late.Slow
          verify "doubles" {
            (3) == 6
            (0) rejects E.Zero
            (-1) rejects E.Bad
            (100) rejects Late.Slow
          }
        {
          return a * 2;
        }

        /// Pings, doubles, and refuses negatives.
        pure Both(a: Integer): Integer
          rejects E.Bad
          verify "pings and doubles" {
            (3) == 6 emits [Ping.Pinged { N: 3 }]
            (-1) rejects E.Bad
          }
        {
          emit Ping.Pinged { N: a };
          if (a < 0) {
            reject E.Bad("negative");
          }
          return a * 2;
        }

        /// Pings and doubles.
        pure Pings(a: Integer): Integer
          verify "pings and doubles" {
            (3) == 6 emits [Ping.Pinged { N: 3 }]
          }
        {
          emit Ping.Pinged { N: a };
          return a * 2;
        }

        /// Doubles.
        pure Quiet(a: Integer): Integer
          verify "doubles" {
            (3) == 6
          }
        {
          return a * 2;
        }

        /// Returns its input.
        pure Same(a: Integer): Integer
          verify "returns its input" {
            (3) == 3
          }
        {
          return a;
        }
        """;

    /// <summary>The first line of every host, after which the call is found.</summary>
    private const string HostMarker = "/// The host of the row.";

    /// <param name="Effect">How the refusal names the callee's effect, or null for a callee with none.</param>
    /// <param name="Handled">The call is the handling form as the subject of a <c>match</c>.</param>
    public sealed record Callee(string Name, string? Effect, bool Handled);

    private static readonly Dictionary<string, Callee> Callees = new(StringComparer.Ordinal)
    {
        ["quiet"] = new("Quiet", null, Handled: false),
        ["one-owner"] = new("One", "(which rejects 'E')", Handled: true),
        ["two-owners"] = new("Two", "(which rejects 'E | Late')", Handled: false),
        ["rejects-and-emits"] = new("Both", "(which rejects 'E.Bad' and emits)", Handled: false),
        ["emits"] = new("Pings", "(which emits)", Handled: false),
    };

    private static string FunctionHost(string returnType, string firstRow, string row, string body = "return n;") => $$"""
        {{HostMarker}}
        pure Host(n: Integer): {{returnType}}
          verify "rows" {
            {{firstRow}}
            {{row}}
          }
        {
          {{body}}
        }
        """;

    private static string TransitionHost(string row) => $$"""
        {{HostMarker}}
        union Light {
          Off
          On(Level: Integer)

          transitions {
            init Off
            Dim(level: Integer): Off => On(level)

            verify "dims" {
              Dim(Off, 2) == On(2)
              {{row}}
            }
          }
        }
        """;

    /// <summary>
    /// Each position: the host declaration with <c>CALL</c> for the callee,
    /// the host and clause the refusal names, and whether the call is the
    /// subject of a <c>match</c>. Every quiet cell answers 6 for <c>CALL(3)</c>,
    /// so its rows pass.
    /// </summary>
    private static readonly Dictionary<string, (string Host, string Owner, string Clause, bool MatchSubject)> Positions =
        new(StringComparer.Ordinal)
        {
            ["input"] = (FunctionHost("Integer", "(2) == 2", "(CALL(3)) == 6"),
                "Function 'Host'", "a `verify` row", false),
            ["expected"] = (FunctionHost("Integer", "(2) == 2", "(6) == CALL(3)"),
                "Function 'Host'", "a `verify` row", false),
            ["expected-operand"] = (FunctionHost("Integer", "(2) == 2", "(3) == CALL(3) - 3"),
                "Function 'Host'", "a `verify` row", false),
            ["expected-argument"] = (FunctionHost("Integer", "(2) == 2", "(6) == Same(CALL(3))"),
                "Function 'Host'", "a `verify` row", false),
            ["expected-ordering"] = (FunctionHost("Integer", "(2) == 2", "(6) <= CALL(3)"),
                "Function 'Host'", "a `verify` row", false),
            ["expected-if-branch"] = (FunctionHost("Integer", "(2) == 2", "(6) == if (true) { CALL(3) } else { 0 }"),
                "Function 'Host'", "a `verify` row", false),
            ["expected-record-field"] = (FunctionHost("R", "(2) == R { N: 2 }", "(6) == R { N: CALL(3) }", "return R { N: n };"),
                "Function 'Host'", "a `verify` row", false),
            ["expected-option"] = (FunctionHost("Option<Integer>", "(2) == Some(2)", "(6) == Some(CALL(3))", "return Some(n);"),
                "Function 'Host'", "a `verify` row", false),
            ["expected-list"] = (FunctionHost("List<Integer>", "(2) == [2]", "(6) == [CALL(3)]", "return [n];"),
                "Function 'Host'", "a `verify` row", false),
            ["expected-lambda"] = (FunctionHost("List<Integer>", "(2) == [2]", "(3) == [3].map(x => CALL(x) - x)", "return [n];"),
                "Function 'Host'", "a `verify` row", false),
            ["expected-match-subject"] = (FunctionHost("Integer", "(2) == 2", "(6) == match CALL(3) { v => v }"),
                "Function 'Host'", "a `verify` row", true),
            ["is-field"] = (FunctionHost("R", "(2) == R { N: 2 }", "(6) is { N: CALL(3) }", "return R { N: n };"),
                "Function 'Host'", "a `verify` row", false),
            ["emits-value"] = (FunctionHost("Integer", "(2) == 2 emits [Ping.Pinged { N: 2 }]",
                    "(3) == 3 emits [Ping.Pinged { N: CALL(3) - 3 }]", "emit Ping.Pinged { N: n };\n  return n;"),
                "Function 'Host'", "a `verify` row", false),
            ["rejects-payload"] = (FunctionHost("Integer\n  rejects F\n  check n <= 10 rejects F.Big(3)", "(2) == 2",
                    "(11) rejects F.Big(CALL(3) - 3)"),
                "Function 'Host'", "a `verify` row", false),
            ["alias-row-input"] = ($$"""
                {{HostMarker}}
                type Small: Integer
                  check value < 100 rejects TooBig("too big")
                  verify "range" {
                    (100) rejects TooBig
                    (CALL(3)) == 6
                  }
                """, "Alias 'Small'", "a `verify` row", false),
            ["transition-row-argument"] = (TransitionHost("Dim(Off, CALL(3)) == On(6)"),
                "Union 'Light'", "a `verify` row", false),
            ["transition-row-expected"] = (TransitionHost("Dim(Off, 6) == On(CALL(3))"),
                "Union 'Light'", "a `verify` row", false),
            ["example-value"] = ($$"""
                {{HostMarker}}
                shape Box {
                  N: Integer

                  example Main {
                    N: CALL(3)
                  }
                }
                """, "Shape 'Box'", "an `example` value", false),
        };

    public static TheoryData<string, string> Cells()
    {
        var cells = new TheoryData<string, string>();
        foreach (var callee in Callees.Keys)
            foreach (var position in Positions.Keys)
                cells.Add(callee, position);
        return cells;
    }

    /// <summary>Every cell has its exact outcome: clean, compiled and run, or one TRULIC2141 at the call.</summary>
    [Theory]
    [MemberData(nameof(Cells))]
    public void EveryCell_HasItsExactOutcome(string calleeId, string positionId)
    {
        var callee = Callees[calleeId];
        var position = Positions[positionId];
        var source = Program(position.Host.Replace("CALL", callee.Name, StringComparison.Ordinal));

        if (callee.Effect is null || (callee.Handled && position.MatchSubject))
        {
            AssertCleanAndEveryRowPasses(source);
            return;
        }
        AssertRefusedAtTheCall(source, $"{callee.Name}(", position.Owner, $"'{callee.Name}' {callee.Effect}", position.Clause);
    }

    /// <summary>The cell counts, by outcome, so a cell that moves bucket fails here as well as in its own row.</summary>
    [Fact]
    public void TheGrid_HasThisManyCellsInEachOutcome()
    {
        var outcomes = Callees.Values
            .SelectMany(callee => Positions.Values.Select(position =>
                callee.Effect is null || (callee.Handled && position.MatchSubject) ? "clean" : "refused"))
            .GroupBy(outcome => outcome)
            .ToDictionary(group => group.Key, group => group.Count());
        Assert.Equal(5, Callees.Count);
        Assert.Equal(18, Positions.Count);
        Assert.Equal(new Dictionary<string, int> { ["clean"] = 19, ["refused"] = 71 }, outcomes);
    }

    /// <summary>
    /// The subject keyword applied in a row (<c>it(3)</c>) calls the function
    /// under test. Over a function that rejects on one owner it is the
    /// handling form as a <c>match</c> subject and refused elsewhere; over one
    /// that rejects on two owners it is refused everywhere.
    /// </summary>
    [Theory]
    [InlineData("one-owner", "(3) == it(3)", false)]
    [InlineData("one-owner", "(3) == it(3) - 0", false)]
    [InlineData("one-owner", "(it(3)) == 3", false)]
    [InlineData("one-owner", "(3) == match it(3) { v => v }", true)]
    [InlineData("one-owner", "(3) == match it(3) {\n      E.Zero => 0\n      E.Bad(w) => 1\n      v => v\n    }", true)]
    [InlineData("two-owners", "(3) == it(3)", false)]
    [InlineData("two-owners", "(3) == it(3) - 0", false)]
    [InlineData("two-owners", "(it(3)) == 3", false)]
    [InlineData("two-owners", "(3) == match it(3) { v => v }", false)]
    public void TheSubjectApplied_IsJudgedAsItsCall(string subject, string row, bool clean)
    {
        var (clause, effect, rows) = subject == "one-owner"
            ? ("rejects E\n  check n != 0 rejects E.Zero", "(which rejects 'E')", "(2) == 2\n    (0) rejects E.Zero")
            : ("rejects E | Late\n  check n != 0 rejects E.Zero\n  check n < 100 rejects Late.Slow",
                "(which rejects 'E | Late')", "(2) == 2\n    (0) rejects E.Zero\n    (100) rejects Late.Slow");
        var source = Program(FunctionHost("Integer\n  " + clause, rows, row));
        if (clean)
        {
            AssertCleanAndEveryRowPasses(source);
            return;
        }
        AssertRefusedAtTheCall(source, "it(", "Function 'Host'", $"'it' {effect}", "a `verify` row");
    }

    /// <summary>
    /// A match over a one-owner call that names its kinds is the handling
    /// form on a row's expected side, at the top and inside a value, and an
    /// alias call is no effectful call: each is clean, compiles, and passes.
    /// </summary>
    [Theory]
    [InlineData("(6) == match One(3) {\n      E.Zero => 0\n      E.Bad(w) => 1\n      v => v\n    }")]
    [InlineData("(3) == (match One(3) {\n      E.Zero => 0\n      E.Bad(w) => 1\n      v => v\n    }) - 3")]
    [InlineData("(match One(3) {\n      E.Zero => 0\n      E.Bad(w) => 1\n      v => v\n    }) == 6")]
    [InlineData("(3) == WireId(3)")]
    [InlineData("(3) == match WireId(3) {\n      WireId.OutOfRange => 0\n      w => w\n    }")]
    public void AHandledCallOrAnAliasCall_IsCleanAndPasses(string row) =>
        AssertCleanAndEveryRowPasses(Program(FunctionHost("Integer", "(2) == 2", row)));

    /// <summary>
    /// A civil conversion that rejects (§3.1) is a rejecting call: in a row's
    /// input or expectation it is TRULIC2141 at the conversion, which starts at
    /// its receiver. It reached the host as a <c>Result</c>.
    /// </summary>
    [Theory]
    [InlineData("(Date(\"2023-12-15\").plus(CalendarDuration.Months(1))) == Date(\"2024-02-15\")")]
    [InlineData("(Date(\"2024-01-15\")) == Date(\"2024-01-15\").plus(CalendarDuration.Months(1))")]
    public void ARejectingCivilConversionInARow_IsRefusedAtTheConversion(string row)
    {
        var source = Program($$"""
            {{HostMarker}}
            pure Next(day: Date): Date
              verify "shifts" {
                (Date("2024-01-15")) == Date("2024-02-15")
                {{row}}
              }
            {
              return day.plusClamping(CalendarDuration.Months(1));
            }
            """);
        var refusal = Assert.Single(Errors(source));
        Assert.Equal(DiagnosticCodes.EffectfulCallInCheckClause, refusal.Code);
        Assert.Equal(
            "Function 'Next' calls `.plus(CalendarDuration)` on a `Date` (which rejects 'CalendarShiftFault') in a `verify` row, "
            + SpecificationWhy,
            refusal.Message);
        var plus = row.IndexOf(".plus(", StringComparison.Ordinal);
        var receiver = row.LastIndexOf("Date(", plus, StringComparison.Ordinal);
        Assert.Equal(LocationOf(source, row[receiver..plus] + ".plus("), refusal.Location);
    }

    /// <summary>The whole message one refused cell carries.</summary>
    [Fact]
    public void TheRefusal_ReadsWhole()
    {
        var source = Program(FunctionHost("Integer", "(2) == 2", "(3) == One(3) - 3"));
        var refusal = Assert.Single(Errors(source));
        Assert.Equal(
            "Function 'Host' calls 'One' (which rejects 'E') in a `verify` row, "
            + "which is lowered as a value with no `rejects` clause and no intents to carry "
            + "the call's effect; write the value the call returns",
            refusal.Message);
    }

    private const string SpecificationWhy =
        "which is lowered as a value with no `rejects` clause and no intents to carry "
        + "the call's effect; write the value the call returns";

    private static string Program(string host) => $"module Rows.App\n\n{Declarations}\n\n{host}\n";

    private static List<Diagnostic> Errors(string source) =>
        SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .ToList();

    private static SourceLocation LocationOf(string source, string text)
    {
        var index = source.IndexOf(text, source.IndexOf(HostMarker, StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.True(index >= 0, $"'{text}' is not in the host");
        return new SourceLocation(1 + source.Take(index).Count(c => c == '\n'), index - source.LastIndexOf('\n', index));
    }

    private static void AssertRefusedAtTheCall(string source, string call, string owner, string effect, string clause)
    {
        var refusal = Assert.Single(Errors(source));
        Assert.Equal(DiagnosticCodes.EffectfulCallInCheckClause, refusal.Code);
        Assert.Equal($"{owner} calls {effect} in {clause}, {SpecificationWhy}", refusal.Message);
        Assert.Equal(LocationOf(source, call), refusal.Location);
    }

    private static void AssertCleanAndEveryRowPasses(string source)
    {
        var rows = VerifyPredicateEmitGridTests.RunVerifyRows(source);
        var wrong = rows.Where(row => row.Outcome != VerifyOutcome.Pass).ToList();
        Assert.True(wrong.Count == 0,
            "A row of a clean cell did not pass:\n"
            + string.Join(Environment.NewLine, wrong.Select(row => $"  {row.Name}: {row.Outcome}")));
    }
}
