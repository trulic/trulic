using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Config;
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
    /// the owner and position the refusal names, and whether the call is the
    /// subject of a <c>match</c>. Every quiet cell answers 6 for <c>CALL(3)</c>,
    /// so its rows pass.
    /// </summary>
    private static readonly Dictionary<string, (string Host, string Owner, string Position, bool MatchSubject)> Positions =
        new(StringComparer.Ordinal)
        {
            ["input"] = (FunctionHost("Integer", "(2) == 2", "(CALL(3)) == 6"),
                "A `verify` row of 'Host'", "a row", false),
            ["expected"] = (FunctionHost("Integer", "(2) == 2", "(6) == CALL(3)"),
                "A `verify` row of 'Host'", "a row", false),
            ["expected-operand"] = (FunctionHost("Integer", "(2) == 2", "(3) == CALL(3) - 3"),
                "A `verify` row of 'Host'", "a row", false),
            ["expected-argument"] = (FunctionHost("Integer", "(2) == 2", "(6) == Same(CALL(3))"),
                "A `verify` row of 'Host'", "a row", false),
            ["expected-ordering"] = (FunctionHost("Integer", "(2) == 2", "(6) <= CALL(3)"),
                "A `verify` row of 'Host'", "a row", false),
            ["expected-if-branch"] = (FunctionHost("Integer", "(2) == 2", "(6) == if (true) { CALL(3) } else { 0 }"),
                "A `verify` row of 'Host'", "a row", false),
            ["expected-record-field"] = (FunctionHost("R", "(2) == R { N: 2 }", "(6) == R { N: CALL(3) }", "return R { N: n };"),
                "A `verify` row of 'Host'", "a row", false),
            ["expected-option"] = (FunctionHost("Option<Integer>", "(2) == Some(2)", "(6) == Some(CALL(3))", "return Some(n);"),
                "A `verify` row of 'Host'", "a row", false),
            ["expected-list"] = (FunctionHost("List<Integer>", "(2) == [2]", "(6) == [CALL(3)]", "return [n];"),
                "A `verify` row of 'Host'", "a row", false),
            ["expected-lambda"] = (FunctionHost("List<Integer>", "(2) == [2]", "(3) == [3].map(x => CALL(x) - x)", "return [n];"),
                "A `verify` row of 'Host'", "a row", false),
            ["expected-match-subject"] = (FunctionHost("Integer", "(2) == 2", "(6) == match CALL(3) { v => v\n_ => 0 }"),
                "A `verify` row of 'Host'", "a row", true),
            ["is-field"] = (FunctionHost("R", "(2) == R { N: 2 }", "(6) is { N: CALL(3) }", "return R { N: n };"),
                "A `verify` row of 'Host'", "a row", false),
            ["emits-value"] = (FunctionHost("Integer", "(2) == 2 emits [Ping.Pinged { N: 2 }]",
                    "(3) == 3 emits [Ping.Pinged { N: CALL(3) - 3 }]", "emit Ping.Pinged { N: n };\n  return n;"),
                "A `verify` row of 'Host'", "a row", false),
            ["rejects-payload"] = (FunctionHost("Integer\n  rejects F\n  check n <= 10 rejects F.Big(3)", "(2) == 2",
                    "(11) rejects F.Big(CALL(3) - 3)"),
                "A `verify` row of 'Host'", "a row", false),
            ["alias-row-input"] = ($$"""
                {{HostMarker}}
                type Small: Integer
                  check value < 100 rejects TooBig("too big")
                  verify "range" {
                    (100) rejects TooBig
                    (CALL(3)) == 6
                  }
                """, "A `verify` row of 'Small'", "a row", false),
            ["transition-row-argument"] = (TransitionHost("Dim(Off, CALL(3)) == On(6)"),
                "A `verify` row of 'Light'", "a row", false),
            ["transition-row-expected"] = (TransitionHost("Dim(Off, 6) == On(CALL(3))"),
                "A `verify` row of 'Light'", "a row", false),
            ["example-value"] = ($$"""
                {{HostMarker}}
                shape Box {
                  N: Integer

                  example Main {
                    N: CALL(3)
                  }
                }
                """, "An `example` value of 'Box'", "an example value", false),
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
            VerifyPredicateEmitGridTests.AssertCleanAndEveryRowPasses(source);
            return;
        }
        AssertRefusedAtTheCall(source, $"{callee.Name}(", position.Owner, $"'{callee.Name}' {callee.Effect}", position.Position,
            position.MatchSubject ? calleeId switch
            {
                "two-owners" => "a match does not handle a call whose rejects clause names more than one owner",
                "rejects-and-emits" => "a match does not handle a call that also emits",
                _ => null,
            } : null);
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
    /// The subject keyword applied in a row (<c>it(3)</c>, or a bare <c>it</c>
    /// over a function that takes no arguments) calls the function under test.
    /// Over a function that rejects on one owner it is the handling form as a
    /// <c>match</c> subject and refused elsewhere; over one that rejects on two
    /// owners, or emits, it is refused everywhere. A refusal of a rejecting
    /// subject adds the <c>rejects</c> row as the way to test the rejection.
    /// A zero-argument function's row takes no input, so a bare <c>it</c> has
    /// no input cell (<c>(it) == 3</c> is TRULIC2183).
    /// </summary>
    [Theory]
    [InlineData("one-owner", "(3) == it(3)", false)]
    [InlineData("one-owner", "(3) == it(3) - 0", false)]
    [InlineData("one-owner", "(it(3)) == 3", false)]
    [InlineData("one-owner", "(3) == match it(3) { v => v\n_ => 0 }", true)]
    [InlineData("one-owner", "(3) == match it(3) {\n      E.Zero => 0\n      E.Bad(w) => 1\n      v => v\n    }", true)]
    [InlineData("two-owners", "(3) == it(3)", false)]
    [InlineData("two-owners", "(3) == it(3) - 0", false)]
    [InlineData("two-owners", "(it(3)) == 3", false)]
    [InlineData("two-owners", "(3) == match it(3) { v => v }", false)]
    [InlineData("zero-arguments-rejects", "() == it - 0", false)]
    [InlineData("zero-arguments-rejects", "() == it", false)]
    [InlineData("zero-arguments-rejects", "() == it() - 0", false)]
    [InlineData("zero-arguments-rejects", "() == match it { v => v\n_ => 0 }", true)]
    [InlineData("zero-arguments-rejects", "() == match it {\n      E.Zero => 0\n      v => v\n      _ => 0\n    }", true)]
    [InlineData("zero-arguments-emits", "() == it emits [Ping.Pinged { N: 3 }]", false)]
    [InlineData("zero-arguments-emits", "() == it - 0 emits [Ping.Pinged { N: 3 }]", false)]
    [InlineData("zero-arguments-emits", "() == match it { v => v } emits [Ping.Pinged { N: 3 }]", false)]
    public void TheSubjectApplied_IsJudgedAsItsCall(string subject, string row, bool clean)
    {
        var source = Program(subject switch
        {
            "one-owner" => FunctionHost("Integer\n  rejects E\n  check n != 0 rejects E.Zero\n  check n >= 0 rejects E.Bad(\"negative\")",
                "(2) == 2\n    (0) rejects E.Zero\n    (-1) rejects E.Bad", row),
            "two-owners" => FunctionHost("Integer\n  rejects E | Late\n  check n != 0 rejects E.Zero\n  check n >= 0 rejects E.Bad(\"negative\")\n  check n < 100 rejects Late.Slow",
                "(2) == 2\n    (0) rejects E.Zero\n    (-1) rejects E.Bad\n    (100) rejects Late.Slow", row),
            "zero-arguments-rejects" => ZeroArgumentHost(
                "rejects E", "() == 3", row, "return 3;"),
            _ => ZeroArgumentHost("", "() == 3 emits [Ping.Pinged { N: 3 }]", row, "emit Ping.Pinged { N: 3 };\n  return 3;"),
        });
        // A zero-argument function has one input. Keep its hypothetical channel for the row test.
        var config = subject == "zero-arguments-rejects"
            ? TrulicProjectConfig.Empty with
            {
                Diagnostics = new Dictionary<string, ConfigSeverityOverride>
                {
                    [DiagnosticCodes.DeadContractMember] = ConfigSeverityOverride.Warning,
                },
            } : null;
        if (clean)
        {
            VerifyPredicateEmitGridTests.AssertCleanAndEveryRowPasses(source, config);
            return;
        }
        var effect = subject switch
        {
            "two-owners" => "(which rejects 'E | Late')",
            "zero-arguments-emits" => "(which emits)",
            _ => "(which rejects 'E')",
        };
        var refusal = Assert.Single(Errors(source, config));
        Assert.Equal(DiagnosticCodes.EffectfulCallInCheckClause, refusal.Code);
        Assert.Equal(
            $"A `verify` row of 'Host' calls 'it' {effect}; a row {NoChannel}"
            + (subject.Contains("emits", StringComparison.Ordinal) ? "" : RejectsRowAdvice)
            + (subject == "two-owners" && row.Contains("match it", StringComparison.Ordinal)
                ? "; a match does not handle a call whose rejects clause names more than one owner" : ""),
            refusal.Message);
        var rowStart = LocationOf(source, row);
        Assert.Equal(
            rowStart with { Column = rowStart.Column + System.Text.RegularExpressions.Regex.Match(row, @"\bit\b").Index },
            refusal.Location);
    }

    private static string ZeroArgumentHost(string clause, string firstRow, string row, string body) => $$"""
        {{HostMarker}}
        pure Host(): Integer
          {{clause}}
          verify "rows" {
            {{firstRow}}
            {{row}}
          }
        {
          {{body}}
        }
        """;

    /// <summary>
    /// A union case and a rejecting function of one name (<c>On</c>): a row's
    /// bare <c>On(3)</c> calls the function, as the emitter reads it, so it is
    /// refused in a function's, an alias's and a transition's row. It reached
    /// the host before (<c>Result&lt;Light, E&gt;</c> where a <c>Light</c>
    /// belongs). The qualified case <c>Light.On(3)</c> builds the case and is
    /// clean and passes in each.
    /// </summary>
    [Theory]
    [InlineData("function", "On(3)", "A `verify` row of 'Host'")]
    [InlineData("function", "Light.On(3)", null)]
    [InlineData("alias", "On(3)", "A `verify` row of 'Lit'")]
    [InlineData("alias", "Light.On(3)", null)]
    [InlineData("transition", "On(3)", "A `verify` row of 'Light'")]
    [InlineData("transition", "Light.On(3)", null)]
    public void ACaseNamedLikeARejectingFunction_IsTheFunctionOnlyBare(string host, string expected, string? owner)
    {
        var transitions = host == "transition"
            ? $$"""

                  transitions {
                    init Off
                    Switch(n: Integer): Off => On(n)

                    verify "switch" {
                      Switch(Off, 3) == {{expected}}
                    }
                  }
                """
            : "";
        var rows = host switch
        {
            "function" => $$"""
                {{HostMarker}}
                pure Host(l: Light): Light
                  verify "rows" {
                    (Off) == {{expected}}
                  }
                {
                  return Light.On(3);
                }
                """,
            "alias" => $$"""
                {{HostMarker}}
                type Lit: Light
                  check value != Light.Off rejects Dark("dark")
                  verify "lit" {
                    (Light.On(3)) == {{expected}}
                    (Light.Off) rejects Dark
                  }
                """,
            _ => "",
        };
        var source = $$"""
            module Rows.Named

            /// A failure.
            error E {
              Zero
            }

            {{(host == "transition" ? HostMarker : "/// A light.")}}
            union Light {
              Off
              On(N: Integer)
            {{transitions}}
            }

            /// Turns a light on.
            pure On(n: Integer): Light
              rejects E
              check n != 0 rejects E.Zero
              verify "on" {
                (3) == Light.On(3)
                (0) rejects E.Zero
              }
            {
              return Light.On(n);
            }

            {{rows}}
            """;
        if (owner is null)
        {
            VerifyPredicateEmitGridTests.AssertCleanAndEveryRowPasses(source);
            return;
        }
        var refusal = Assert.Single(Errors(source));
        Assert.Equal(DiagnosticCodes.EffectfulCallInCheckClause, refusal.Code);
        Assert.Equal($"{owner} calls 'On' (which rejects 'E'); a row {NoChannel}", refusal.Message);
        var at = LocationOf(source, $"== {expected}");
        Assert.Equal(at with { Column = at.Column + 3 }, refusal.Location);
    }

    /// <summary>
    /// A row in one module calling a rejecting function of another through
    /// its import qualifier: refused, naming the qualified call; as the
    /// subject of a <c>match</c> it is the handling form, clean, and passes.
    /// </summary>
    [Fact]
    public void AnImportedRejectingCall_IsJudgedInARow()
    {
        const string lib = """
            module Rows.Lib

            /// A failure.
            error E {
              Zero
            }

            /// Doubles a number, refusing zero.
            pure One(a: Integer): Integer
              rejects E
              check a != 0 rejects E.Zero
              verify "doubles" {
                (3) == 6
                (0) rejects E.Zero
              }
            {
              return a * 2;
            }
            """;
        string App(string row) => $$"""
            module Rows.Use

            import Rows.Lib as Lib

            {{HostMarker}}
            pure Host(n: Integer): Integer
              verify "rows" {
                (2) == 2
                {{row}}
              }
            {
              return n;
            }
            """;
        var refused = App("(6) == Lib.One(3)");
        var refusal = Assert.Single(
            SemanticAnalyzer.Analyze([TrulicParser.Parse(lib), TrulicParser.Parse(refused)]).Diagnostics,
            d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal(DiagnosticCodes.EffectfulCallInCheckClause, refusal.Code);
        Assert.Equal($"A `verify` row of 'Host' calls 'Lib.One' (which rejects 'E'); a row {NoChannel}", refusal.Message);
        Assert.Equal(LocationOf(refused, "Lib.One("), refusal.Location);

        var analysis = SemanticAnalyzer.Analyze(
            [TrulicParser.Parse(lib), TrulicParser.Parse(App("(6) == match Lib.One(3) { v => v\n_ => 0 }"))]);
        Assert.DoesNotContain(analysis.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        var emitted = CodeGenPipeline.EmitProject(analysis.Modules, ["Lib.trulic", "Use.trulic"], config: null).ToList();
        var compilation = RoslynReferences.CreateCompilation(
            emitted.Select(e => Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)));
        using var pe = new System.IO.MemoryStream();
        var result = compilation.Emit(pe);
        Assert.True(result.Success, string.Join(Environment.NewLine, result.Diagnostics));
        RoslynReferences.RunInCollectible(pe, assembly =>
        {
            var entries = EmittedManifest.EntriesIn(assembly);
            Assert.NotEmpty(entries);
            foreach (var entry in entries)
            {
                var context = new RecordingRunContext();
                entry.Run(context);
                Assert.True(context.Outcome == VerifyOutcome.Pass, $"{entry.Name}: {context.Outcome}");
            }
        });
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
        VerifyPredicateEmitGridTests.AssertCleanAndEveryRowPasses(Program(FunctionHost("Integer", "(2) == 2", row)));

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
            "A `verify` row of 'Next' calls `.plus(CalendarDuration)` on a `Date` (which rejects 'CalendarShiftFault'); "
            + "a row " + NoChannel,
            refusal.Message);
        var plus = row.IndexOf(".plus(", StringComparison.Ordinal);
        var receiver = row.LastIndexOf("Date(", plus, StringComparison.Ordinal);
        Assert.Equal(LocationOf(source, row[receiver..plus] + ".plus("), refusal.Location);
    }

    /// <summary>
    /// The row remedy §4.3 gives, read from the reference as written: it parses,
    /// compiles and passes, and the CHANGELOG gives the same text.
    /// </summary>
    [Fact]
    public void TheDocumentedRemedy_ParsesCompilesAndPasses()
    {
        var reference = File.ReadAllText(Path.Combine(GoldenFile.RepoRoot(), "docs", "language-reference.md"));
        var lead = reference.IndexOf("with an arm for each kind:", StringComparison.Ordinal);
        Assert.True(lead >= 0, "§4.3 no longer introduces the row remedy");
        var start = reference.IndexOf('`', lead) + 1;
        var remedy = reference[start..reference.IndexOf('`', start)];

        VerifyPredicateEmitGridTests.AssertCleanAndEveryRowPasses(Program(FunctionHost("Integer", "(2) == 2", remedy)));
        Assert.Contains($"`{remedy}`",
            File.ReadAllText(Path.Combine(GoldenFile.RepoRoot(), "CHANGELOG.md")), StringComparison.Ordinal);
    }

    /// <summary>
    /// A row that calls the function under test by its own name is the same
    /// call as <c>it(6)</c>, so its refusal names the <c>rejects</c> row too.
    /// </summary>
    [Fact]
    public void TheSubjectCalledByItsName_GetsTheRejectsRowAdvice()
    {
        var source = Program(FunctionHost("Integer\n  rejects E\n  check n != 0 rejects E.Zero\n  check n >= 0 rejects E.Bad(\"negative\")",
            "(2) == 2\n    (0) rejects E.Zero\n    (-1) rejects E.Bad", "(6) == Host(6)"));
        var refusal = Assert.Single(Errors(source));
        Assert.Equal(DiagnosticCodes.EffectfulCallInCheckClause, refusal.Code);
        Assert.Equal(
            $"A `verify` row of 'Host' calls 'Host' (which rejects 'E'); a row {NoChannel}{RejectsRowAdvice}",
            refusal.Message);
        Assert.Equal(LocationOf(source, "Host(6)"), refusal.Location);
    }

    /// <summary>The whole message one refused cell carries.</summary>
    [Fact]
    public void TheRefusal_ReadsWhole()
    {
        var source = Program(FunctionHost("Integer", "(2) == 2", "(3) == One(3) - 3"));
        var refusal = Assert.Single(Errors(source));
        Assert.Equal(
            "A `verify` row of 'Host' calls 'One' (which rejects 'E'); a row has no channel for a "
            + "rejection or an intent; write the value the call returns, or a `match` over it (§4.2) "
            + "when it rejects on one owner and does not emit",
            refusal.Message);
    }

    [Theory]
    [InlineData("Two", "(which rejects 'E | Late')",
        "a match does not handle a call whose rejects clause names more than one owner")]
    [InlineData("Both", "(which rejects 'E.Bad' and emits)",
        "a match does not handle a call that also emits")]
    public void AMatchWithNoHandlingForm_SaysWhy(string callee, string effect, string reason)
    {
        var source = Program(FunctionHost("Integer", "(2) == 2",
            $"(3) == match {callee}(3) {{ v => v }}"));
        var refusal = Assert.Single(Errors(source));
        Assert.Equal(DiagnosticCodes.EffectfulCallInCheckClause, refusal.Code);
        Assert.Equal(
            $"A `verify` row of 'Host' calls '{callee}' {effect}; a row {NoChannel}; {reason}",
            refusal.Message);
        Assert.Equal(LocationOf(source, $"{callee}(3)"), refusal.Location);
    }

    private const string NoChannel =
        "has no channel for a rejection or an intent; write the value the call returns, "
        + "or a `match` over it (§4.2) when it rejects on one owner and does not emit";

    private const string RejectsRowAdvice = "; to test that it rejects, write a `rejects` row";

    private static string Program(string host) => $"module Rows.App\n\n{Declarations}\n\n{host}\n";

    private static List<Diagnostic> Errors(string source, TrulicProjectConfig? config = null) =>
        TrulicProjectConfigLoader.ApplyOverrides(
                SemanticAnalyzer.Analyze([TrulicParser.Parse(source)], config).Diagnostics,
                config ?? TrulicProjectConfig.Empty)
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .ToList();

    private static SourceLocation LocationOf(string source, string text)
    {
        var index = source.IndexOf(text, source.IndexOf(HostMarker, StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.True(index >= 0, $"'{text}' is not in the host");
        return new SourceLocation(1 + source.Take(index).Count(c => c == '\n'), index - source.LastIndexOf('\n', index));
    }

    private static void AssertRefusedAtTheCall(
        string source, string call, string owner, string effect, string position, string? matchLimit = null)
    {
        var refusal = Assert.Single(Errors(source));
        Assert.Equal(DiagnosticCodes.EffectfulCallInCheckClause, refusal.Code);
        Assert.Equal($"{owner} calls {effect}; {position} {NoChannel}"
            + (matchLimit is null ? "" : "; " + matchLimit), refusal.Message);
        Assert.Equal(LocationOf(source, call), refusal.Location);
    }
}
