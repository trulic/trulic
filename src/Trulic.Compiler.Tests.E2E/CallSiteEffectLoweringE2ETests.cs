using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Views;
using Xunit;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// Effect lowering at the call site (#694): a rejecting or emitting call runs
/// in its statement's source order (ADR-0072), is unwrapped once, and is read
/// where it stood.
/// Two grids and the execution facts.
/// <list type="number">
///   <item>Every CONDITIONAL position <c>SyntaxWalk.ConditionalEdges</c> names —
///   an if-expression branch, a match-expression arm and guard, the right
///   operand of <c>&amp;&amp;</c> and <c>||</c>, a lambda body, a
///   decision-table row — refuses the call with exactly one
///   <c>TRULIC2139</c>, for a rejecting and for an emitting callee. Running
///   the call with its statement would run it when the program says it must
///   not.</item>
///   <item>Every UNCONDITIONAL position beside those — the condition of an
///   <c>if</c> statement, the left operand of <c>&amp;&amp;</c>, a call
///   argument, a list element, a binary operand, a member receiver, the
///   subject of a <c>match</c> over an emitting callee, and a call before,
///   inside and after a nested block — is clean under analysis, the emitted
///   C# compiles, and the host answers for 2 and for 0. The rejecting-callee
///   match subject is the handling form (#860) and is not a cell here.</item>
///   <item>The lowering RUNS: an emitting callee's intents reach the caller's
///   outcome, once per call; a rejecting callee's rejection returns the
///   caller's <c>Result</c> as an error; a caller that reads both returns the
///   value through both wrappers.</item>
///   <item>The hosts outside the lowering refuse: an effectful call in a
///   function's <c>check</c> clause, or in a transition's or a fact's guard,
///   check, target payload or <c>with</c> update, is <c>TRULIC2141</c> at the
///   call; a quiet call there is clean and guards the host.</item>
/// </list>
/// This class is the position axis, both callees.
/// </summary>
public class CallSiteEffectLoweringE2ETests
{
    private const string Declarations = """
        /// A failure.
        error E {
          Bad(Why: String)
        }

        /// An intent.
        union Ping {
          Pinged(N: Integer)
        }

        /// Doubles a number, refusing negatives.
        pure Risky(n: Integer): Integer
          rejects E
        {
          if (n < 0) {
            reject E.Bad("negative")
          }
          return n * 2

          verify "doubles a non-negative number" {
            (2) == 4
            (-1) rejects E.Bad
          }
        }

        /// Pings and doubles a number.
        pure Send(n: Integer): Integer
        {
          emit Ping.Pinged { N: n }
          return n * 2

          verify "pings and doubles" {
            (2) == 4 emits [Ping.Pinged { N: 2 }]
          }
        }

        /// Returns its input.
        pure Quiet(n: Integer): Integer
        {
          return n

          verify "returns its input" {
            (2) == 2
          }
        }
        """;

    /// <summary>
    /// Where the call sits in the host's body. <c>CALL</c> is the callee name.
    /// <paramref name="Expected"/> is the host's answer for input 2 over a
    /// doubling callee and <paramref name="ForZero"/> its answer for 0, so
    /// the rows re-take both under <c>trulic compile</c> where the cell is
    /// accepted (two rows, because a decision table asks for two traces).
    /// A table's INPUT is a name by grammar, so that unconditional edge has
    /// no cell: a call cannot be written there.
    /// </summary>
    public sealed record Position(string Id, string Body, int Expected, int ForZero, bool Conditional)
    {
        /// <summary>How many intents the emitting callee's host carries for input 2.</summary>
        public int Intents { get; init; } = 1;
    }

    private static readonly Position[] Positions =
    [
        // --- conditional: refused ------------------------------------------
        new("ternary-expression-branch", "return n > 0 ? CALL(n) : 0", 4, 0, Conditional: true),
        new("match-expression-arm", "return match n > 0 {\n    true => CALL(n)\n    false => 0\n  }", 4, 0, Conditional: true),
        new("match-guard", "return match n {\n    _ when CALL(n) > 0 => 1\n    _ => 0\n  }", 1, 0, Conditional: true),
        new("and-right-operand", "let ok = n > 0 && CALL(n) > 0\n  return ok ? 1 : 0", 1, 0, Conditional: true),
        new("or-right-operand", "let ok = n < 0 || CALL(n) > 0\n  return ok ? 1 : 0", 1, 0, Conditional: true),
        new("lambda-body", "let ys = [n].map(x => CALL(x))\n  return ys.Length", 1, 1, Conditional: true),
        new("table-row", "return table (n) {\n    (> 0) => CALL(n)\n    (_) => 0\n  }", 4, 0, Conditional: true),

        // --- unconditional: hoisted ----------------------------------------
        new("if-statement-condition", "if (CALL(n) > 0) {\n    return 1\n  }\n  return 0", 1, 0, Conditional: false),
        new("and-left-operand", "let ok = CALL(n) > 0 && n > 0\n  return ok ? 1 : 0", 1, 0, Conditional: false),
        new("call-argument", "return Quiet(CALL(n))", 4, 0, Conditional: false),
        new("list-element", "return [CALL(n)].Length", 1, 1, Conditional: false),
        new("binary-operand", "return CALL(n) + 1", 5, 1, Conditional: false),
        new("member-receiver", "return CALL(n).Text.Length", 1, 1, Conditional: false),
        new("match-subject", "return match CALL(n) {\n    4 => 1\n    _ => 0\n  }", 1, 0, Conditional: false),
        // A nested block shares the enclosing C# scope, so its temps must not
        // reuse an outer temp's name (CS0136 on the base of this fix).
        new("before-and-inside-an-if-block", "let a = CALL(n)\n  if (a > 0) {\n    let b = CALL(n)\n    return b\n  }\n  return a", 4, 0, Conditional: false) { Intents = 2 },
        new("inside-and-after-an-if-block", "if (n > 0) {\n    let b = CALL(n)\n    return b\n  }\n  let c = CALL(n)\n  return c", 4, 0, Conditional: false),
        new("before-and-inside-a-match-arm-block", "let a = CALL(n)\n  match a > 0 {\n    true => {\n      let b = CALL(n)\n      return b\n    }\n    false => {\n      return a\n    }\n  }", 4, 0, Conditional: false) { Intents = 2 },
    ];

    public static TheoryData<string, string> Cells()
    {
        var data = new TheoryData<string, string>();
        foreach (var position in Positions)
        {
            data.Add("emitting-callee", position.Id);
            // A rejecting call as a `match` subject is the handling form
            // (language reference §4.2), owned by #860: not a lowering cell.
            if (position.Id != "match-subject")
                data.Add("rejecting-callee", position.Id);
        }
        return data;
    }

    private static string Program(bool rejects, Position position, string checks = "")
    {
        var call = rejects ? "Risky" : "Send";
        var rejectsClause = rejects ? "\n  rejects E" : "";
        return $$"""
            module Cs.App

            {{Declarations}}

            /// The host.
            pure Host(n: Integer): Integer{{rejectsClause}}{{checks.Replace("CALL", call, StringComparison.Ordinal)}}
            {
              {{position.Body.Replace("CALL", call, StringComparison.Ordinal)}}

              verify "answers for 2 and for 0" {
                (2) == {{position.Expected}}
                (0) == {{position.ForZero}}
              }
            }
            """;
    }

    /// <summary>
    /// The location of the first call of <paramref name="callee"/> in the
    /// host's text (the declarations before it spell the callee's name only
    /// at its declaration), as the parser records a call: at its first
    /// character, one-based.
    /// </summary>
    private static SourceLocation LocationOfCall(string source, string callee)
    {
        var host = source.IndexOf("pure Host", StringComparison.Ordinal);
        Assert.True(host >= 0, "the program declares Host");
        var index = source.IndexOf(callee + "(", host, StringComparison.Ordinal);
        Assert.True(index >= 0, $"Host calls {callee}");
        var line = 1 + source.Take(index).Count(c => c == '\n');
        var column = index - source.LastIndexOf('\n', index);
        return new SourceLocation(line, column);
    }

    /// <summary>A rejecting host that returns its input under
    /// <paramref name="checks"/>, with a verify row for the rejection the
    /// <c>check</c> raises.</summary>
    private static string CheckedHost(string checks) =>
        Program(rejects: true, new Position("check", "return n", 2, 0, Conditional: false), checks)
            .Replace("(0) == 0", "(1) rejects E.Bad", StringComparison.Ordinal);

    /// <summary>
    /// A <c>check</c> clause is lowered as a predicate ahead of the body and has
    /// no statement to hoist a call ahead of, so an effectful call anywhere in
    /// its condition is refused with exactly one <c>TRULIC2141</c>, at the
    /// call, for a rejecting and for an emitting callee. The twin <c>check</c>
    /// over the quiet callee is clean, compiles, and guards the host.
    /// </summary>
    [Theory]
    [InlineData("rejecting-callee", "\n  check CALL(n) > 2 rejects E.Bad(\"small\")")]
    [InlineData("emitting-callee", "\n  check CALL(n) > 2 rejects E.Bad(\"small\")")]
    [InlineData("rejecting-callee", "\n  check [n].map(x => CALL(x)).Length > 0 rejects E.Bad(\"small\")")]
    public void AnEffectfulCallInACheckClause_IsRefusedAtTheCall(string callee, string checks)
    {
        var rejects = callee == "rejecting-callee";
        var call = rejects ? "Risky" : "Send";
        // The host rejects E so that its `check` can, whichever callee it calls.
        var source = CheckedHost(checks.Replace("CALL", call, StringComparison.Ordinal));
        var module = TrulicParser.Parse(source);
        var errors = SemanticAnalyzer.Analyze([module]).Diagnostics
            .Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error)
            .ToList();
        var refusal = Assert.Single(errors);
        Assert.Equal(DiagnosticCodes.EffectfulCallInCheckClause, refusal.Code);
        Assert.Contains("Function 'Host' calls '" + call + "' (which " + (rejects ? "rejects 'E'" : "emits") + ")",
            refusal.Message, StringComparison.Ordinal);
        Assert.Contains("`check` clause", refusal.Message, StringComparison.Ordinal);
        Assert.Equal(LocationOfCall(source, call), refusal.Location);
    }

    /// <summary>
    /// A receiver call <c>n.Risky()</c> applies <c>Risky</c> to <c>n</c>, so it
    /// is refused where <c>Risky(n)</c> is: with <c>TRULIC2141</c> in a
    /// <c>check</c> clause and with <c>TRULIC2139</c> in a conditional
    /// position, with the same message at the same place.
    /// </summary>
    [Theory]
    [InlineData("\n  check CALL > 2 rejects E.Bad(\"small\")", "return n", "TRULIC2141")]
    [InlineData("", "return n > 0 ? CALL : 0", "TRULIC2139")]
    public void AReceiverCall_IsRefusedAsTheCallItApplies(string checks, string body, string code)
    {
        IReadOnlyList<(string Code, string Message, SourceLocation Location)> Errors(string call)
        {
            var source = Program(
                rejects: true,
                new Position("receiver", body.Replace("CALL", call, StringComparison.Ordinal), 4, 0, Conditional: true),
                checks.Replace("CALL", call, StringComparison.Ordinal));
            // A `check` raises E.Bad, so the host carries a row for it.
            if (checks.Length > 0)
                source = source.Replace("(0) == 0", "(1) rejects E.Bad", StringComparison.Ordinal);
            return SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics
                .Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error)
                .Select(d => (d.Code, d.Message, d.Location))
                .ToList();
        }

        var applied = Errors("Risky(n)");
        Assert.True(applied.Count == 1 && applied[0].Code == code, string.Join("\n", applied));
        Assert.Equal(applied, Errors("n.Risky()"));
    }

    /// <summary>
    /// A declaration's <c>check</c> carries no rejection channel, so a callee
    /// rejecting on any channel, or emitting, is refused there at the call;
    /// the quiet callee is clean and the declaration's validator runs it.
    /// </summary>
    [Theory]
    [InlineData("shape", "Risky")]
    [InlineData("shape", "Send")]
    [InlineData("entity", "Risky")]
    [InlineData("entity", "Send")]
    [InlineData("alias", "Risky")]
    [InlineData("alias", "Send")]
    [InlineData("transition", "Risky")]
    [InlineData("transition", "Send")]
    [InlineData("shape", "Quiet")]
    [InlineData("entity", "Quiet")]
    [InlineData("alias", "Quiet")]
    [InlineData("transition", "Quiet")]
    public void AnEffectfulCallInADeclarationCheck_IsRefusedAtTheCall(string kind, string callee)
    {
        var declaration = kind switch
        {
            "shape" => "/// A guarded number.\nshape Guarded {\n  N: Integer\n  check CALL(N) > 0 rejects E.Bad(\"small\")\n}",
            "entity" => "/// A guarded entity.\nentity Guarded {\n  Id: String\n  N: Integer\n  check CALL(N) > 0 rejects E.Bad(\"small\")\n}",
            "alias" => "/// A guarded alias.\ntype Guarded: Integer\n  check CALL(value) > 0 rejects E.Bad(\"small\")",
            _ => "/// A state.\nunion Phase {\n  Open\n  Closed\n}\n\n/// A guarded entity.\nentity Guarded {\n  Id: String\n  N: Integer\n  Phase: Phase\n\n  transitions on Phase {\n    Close {\n      Open => Closed\n        check CALL(N) > 0 rejects E.Bad(\"small\")\n    }\n\n    verify \"closes a positive entity\" {\n      Close(Guarded { Id: \"a\", N: 2, Phase: Phase.Open }) is { Phase: Phase.Closed }\n      Close(Guarded { Id: \"a\", N: 0, Phase: Phase.Open }) rejects E.Bad\n    }\n  }\n}",
        };
        var source = $$"""
            module Cs.App

            {{Declarations}}

            {{declaration.Replace("CALL", callee, StringComparison.Ordinal)}}
            """;
        var module = TrulicParser.Parse(source);
        var errors = SemanticAnalyzer.Analyze([module]).Diagnostics
            .Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error)
            .ToList();
        if (callee == "Quiet")
        {
            Assert.Empty(errors);
            Load([module], ["App.trulic"], $"a quiet call in a {kind} check");
            return;
        }
        var refusal = Assert.Single(errors);
        Assert.Equal(DiagnosticCodes.EffectfulCallInCheckClause, refusal.Code);
        var host = kind switch
        {
            "shape" => "Shape 'Guarded'",
            "entity" => "Entity 'Guarded'",
            "alias" => "Alias 'Guarded'",
            _ => "Transition 'Close' of entity 'Guarded'",
        };
        var effect = callee == "Risky" ? "(which rejects 'E')" : "(which emits)";
        Assert.Contains($"{host} calls '{callee}' {effect} in a `check` clause", refusal.Message, StringComparison.Ordinal);
        var index = source.IndexOf(callee + "(", source.IndexOf("Guarded", StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.Equal(
            new SourceLocation(1 + source.Take(index).Count(c => c == '\n'), index - source.LastIndexOf('\n', index)),
            refusal.Location);
    }

    /// <summary>
    /// The positions of a transition arrow outside its <c>check</c> and
    /// <c>when</c>, and every position of a fact (#744). A <c>with</c> update
    /// and a target's payload are lowered as values inside a switch arm, with
    /// no statement to hoist a call ahead of, and a fact's guard and checks
    /// are lowered as a command's are. <c>CALL</c> is the callee.
    /// </summary>
    private static readonly Dictionary<string, string> TransitionPositions = new()
    {
        ["command-with"] = """
            /// A state.
            union Phase {
              Open
              Closed(N: Integer)
            }

            /// A counted entity.
            entity Counted {
              Id: String
              N: Integer
              Phase: Phase

              transitions on Phase {
                Bump: Open => Open with { N: CALL(N) }

                verify "bumps" {
                  Bump(Counted { Id: "a", N: 2, Phase: Phase.Open }) is { N: 4 }
                }
              }
            }
            """,
        ["command-target"] = """
            /// A state.
            union Phase {
              Open
              Closed(N: Integer)
            }

            /// A counted entity.
            entity Counted {
              Id: String
              N: Integer
              Phase: Phase

              transitions on Phase {
                Close: Open => Closed(CALL(N))

                verify "closes" {
                  Close(Counted { Id: "a", N: 2, Phase: Phase.Open }) is { Phase: Phase.Closed(4) }
                }
              }
            }
            """,
        ["fact-with"] = """
            /// An event.
            union Ev {
              Tick(G: Integer)
            }

            /// A read model.
            shape Counted {
              N: Integer

              transitions {
                init { N: 0 }

                Ev {
                  Tick evt: _ => with { N: CALL(evt.G) }
                }

                verify "ticks" {
                  [Ev.Tick(2)] is { N: 4 }
                }
              }
            }
            """,
        ["fact-when"] = """
            /// An event.
            union Ev {
              Tick(G: Integer)
            }

            /// A read model.
            shape Counted {
              N: Integer

              transitions {
                init { N: 0 }

                Ev {
                  Tick evt {
                    _ => with { N: 4 } when CALL(evt.G) > 2
                    _ => unchanged
                  }
                }

                verify "ticks" {
                  [Ev.Tick(2)] is { N: 4 }
                  [Ev.Tick(0)] is { N: 0 }
                }
              }
            }
            """,
        ["fact-check"] = """
            /// An event.
            union Ev {
              Tick(G: Integer)
            }

            /// A read model.
            shape Counted {
              N: Integer

              transitions {
                init { N: 0 }

                Ev {
                  Tick evt: _ => with { N: evt.G }
                    check CALL(evt.G) > 2 rejects E.Bad("small")
                }

                verify "ticks" {
                  [Ev.Tick(2)] is { N: 2 }
                  [Ev.Tick(0)] rejects E.Bad
                }
              }
            }
            """,
        ["fact-target"] = """
            /// An event.
            union Ev {
              Tick(G: Integer)
            }

            /// A state.
            union Phase {
              Open
              Closed(N: Integer)

              transitions {
                init Open

                Ev {
                  Tick evt: Open => Closed(CALL(evt.G))
                  Tick: _ => unchanged
                }

                verify "ticks" {
                  [Ev.Tick(2)] == Closed(4)
                }
              }
            }
            """,
    };

    /// <summary>
    /// An effectful call in a transition's <c>with</c> update or target
    /// payload, and in any position of a fact, is refused with exactly one
    /// <c>TRULIC2141</c> at the call, for a rejecting and for an emitting
    /// callee. It reached the host compiler as a wrapper it could not convert
    /// (<c>TRULIC0001</c>) before. The quiet callee is clean.
    /// </summary>
    [Theory]
    [InlineData("command-with", "Risky", "Transition 'Bump' of entity 'Counted'", "a `with` update")]
    [InlineData("command-with", "Send", "Transition 'Bump' of entity 'Counted'", "a `with` update")]
    [InlineData("command-target", "Risky", "Transition 'Close' of entity 'Counted'", "a target's payload")]
    [InlineData("command-target", "Send", "Transition 'Close' of entity 'Counted'", "a target's payload")]
    [InlineData("fact-with", "Risky", "Fact 'Tick' of shape 'Counted'", "a `with` update")]
    [InlineData("fact-with", "Send", "Fact 'Tick' of shape 'Counted'", "a `with` update")]
    [InlineData("fact-when", "Risky", "Fact 'Tick' of shape 'Counted'", "a `when` guard")]
    [InlineData("fact-when", "Send", "Fact 'Tick' of shape 'Counted'", "a `when` guard")]
    [InlineData("fact-check", "Risky", "Fact 'Tick' of shape 'Counted'", "a `check` clause")]
    [InlineData("fact-check", "Send", "Fact 'Tick' of shape 'Counted'", "a `check` clause")]
    [InlineData("fact-target", "Risky", "Fact 'Tick' of union 'Phase'", "a target's payload")]
    [InlineData("fact-target", "Send", "Fact 'Tick' of union 'Phase'", "a target's payload")]
    [InlineData("command-with", "Quiet", "", "")]
    [InlineData("command-target", "Quiet", "", "")]
    [InlineData("fact-with", "Quiet", "", "")]
    [InlineData("fact-when", "Quiet", "", "")]
    [InlineData("fact-check", "Quiet", "", "")]
    [InlineData("fact-target", "Quiet", "", "")]
    public void AnEffectfulCallInATransitionValue_IsRefusedAtTheCall(
        string position, string callee, string host, string clause)
    {
        var declaration = TransitionPositions[position].Replace("CALL", callee, StringComparison.Ordinal);
        var source = $$"""
            module Cs.App

            {{Declarations}}

            {{declaration}}
            """;
        var module = TrulicParser.Parse(source);
        var errors = SemanticAnalyzer.Analyze([module]).Diagnostics
            .Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error)
            .ToList();
        if (callee == "Quiet")
        {
            Assert.Empty(errors);
            return;
        }
        var refusal = Assert.Single(errors);
        Assert.Equal(DiagnosticCodes.EffectfulCallInCheckClause, refusal.Code);
        var effect = callee == "Risky" ? "(which rejects 'E')" : "(which emits)";
        Assert.StartsWith($"{host} calls '{callee}' {effect} in {clause}", refusal.Message, StringComparison.Ordinal);
        var index = source.IndexOf(callee + "(", source.IndexOf("Counted", StringComparison.Ordinal) is var at and >= 0
            ? at : source.IndexOf("union Phase", StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.Equal(
            new SourceLocation(1 + source.Take(index).Count(c => c == '\n'), index - source.LastIndexOf('\n', index)),
            refusal.Location);
    }

    /// <summary>
    /// A civil conversion that rejects (#797) is a rejecting site as a call
    /// is. Where the position carries no channel, a fact's <c>with</c> above
    /// all (the cell the retired projection rejection tests held), it is
    /// refused with one <c>TRULIC2141</c> at the conversion; it reached the
    /// host as <c>TRULIC0001</c> (a <c>Result</c> where the value was
    /// expected). A command's <c>with</c> and a shape's <c>check</c> took the
    /// same route.
    /// </summary>
    [Theory]
    [InlineData("fact-with", "Fact 'A' of shape 'S'", "a `with` update")]
    [InlineData("command-with", "Transition 'Close' of entity 'S'", "a `with` update")]
    [InlineData("shape-check", "Shape 'S'", "a `check` clause")]
    public void ARejectingCivilConversionWhereNoChannelCarriesIt_IsRefusedAtTheConversion(
        string position, string host, string clause)
    {
        const string conversion = "At.at(Zone.Of(\"Europe/Stockholm\"))";
        var declaration = position switch
        {
            "fact-with" => $$"""
                union Ev {
                  A(At: LocalDateTime)
                }

                shape S {
                  W: Instant

                  transitions {
                    init { W: Instant("2000-01-01T00:00:00Z") }

                    Ev {
                      A evt: _ => with { W: evt.{{conversion}} }
                    }

                    verify "at" {
                      [Ev.A { At: LocalDateTime("2026-01-10T10:00") }] is { W: Instant("2026-01-10T09:00:00Z") }
                    }
                  }
                }
                """,
            "command-with" => $$"""
                union Phase {
                  Open
                  Closed
                }

                entity S(Id) {
                  Id: String
                  W: Instant
                  At: LocalDateTime
                  Phase: Phase

                  transitions on Phase {
                    Close: Open => Closed
                      with { W: {{conversion}} }

                    verify "close" {
                      Close(S { Id: "a", W: Instant("2000-01-01T00:00:00Z"), At: LocalDateTime("2026-01-10T10:00"), Phase: Phase.Open }) is { W: Instant("2026-01-10T09:00:00Z") }
                    }
                  }
                }
                """,
            _ => $$"""
                shape S {
                  At: LocalDateTime
                  check {{conversion}} > Instant("2000-01-01T00:00:00Z") rejects "late"
                }
                """,
        };
        var source = $"module Cs.Civil\n\n{declaration}\n";
        var errors = SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics
            .Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error)
            .ToList();

        var refusal = Assert.Single(errors);
        Assert.Equal(DiagnosticCodes.EffectfulCallInCheckClause, refusal.Code);
        Assert.StartsWith($"{host} calls `", refusal.Message, StringComparison.Ordinal);
        Assert.Contains($"(which rejects 'DaylightSavingFault') in {clause}", refusal.Message, StringComparison.Ordinal);
        Assert.Equal(
            1 + source[..source.IndexOf(".at(", StringComparison.Ordinal)].Count(c => c == '\n'),
            refusal.Location.Line);
    }

    [Fact]
    public void AQuietCallInACheckClause_IsClean_AndGuardsTheHost()
    {
        var source = CheckedHost("\n  check Quiet(n) > 1 rejects E.Bad(\"small\")");
        var module = TrulicParser.Parse(source);
        var errors = SemanticAnalyzer.Analyze([module]).Diagnostics
            .Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error)
            .ToList();
        Assert.Empty(errors);
        var assembly = Load([module], ["App.trulic"], "a quiet call in a check clause");
        var host = Function(assembly, "Cs.App", "AppFunctions", "Host");
        var passes = host.Invoke(null, [2L])!;
        Assert.False((bool)Member(passes, "IsError"));
        Assert.Equal(2L, Member(passes, "Value"));
        Assert.True((bool)Member(host.Invoke(null, [1L])!, "IsError"));
    }

    [Theory]
    [MemberData(nameof(Cells))]
    public void EveryPosition_IsRefusedWhenConditional_AndLoweredOtherwise(string callee, string positionId)
    {
        var position = Positions.Single(p => p.Id == positionId);
        var rejects = callee == "rejecting-callee";
        var call = rejects ? "Risky" : "Send";
        var source = Program(rejects, position);
        var module = TrulicParser.Parse(source);
        var what = $"{callee}/{positionId}";

        var errors = SemanticAnalyzer.Analyze([module]).Diagnostics
            .Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error)
            .ToList();

        if (position.Conditional)
        {
            var refusal = Assert.Single(errors);
            Assert.Equal(DiagnosticCodes.EffectfulCallInConditionalPosition, refusal.Code);
            Assert.Contains(rejects ? "'" + call + "' (which rejects 'E')" : "'" + call + "' (which emits)",
                refusal.Message, StringComparison.Ordinal);
            Assert.Contains("Function 'Host'", refusal.Message, StringComparison.Ordinal);
            Assert.Equal(LocationOfCall(source, call), refusal.Location);
            return;
        }

        Assert.True(errors.Count == 0,
            $"{what}: semantic analysis reported errors:\n" + string.Join(
                Environment.NewLine, errors.Select(d => $"  {d.Code}: {d.Message}")));
        var assembly = Load([module], ["App.trulic"], what);
        var host = Function(assembly, "Cs.App", "AppFunctions", "Host");
        var outcome = host.Invoke(null, [2L])!;
        var forZero = host.Invoke(null, [0L])!;
        if (rejects)
        {
            Assert.False((bool)Member(outcome, "IsError"));
            Assert.Equal((long)position.Expected, Member(outcome, "Value"));
            Assert.Equal((long)position.ForZero, Member(forZero, "Value"));
            Assert.True((bool)Member(host.Invoke(null, [-1L])!, "IsError"));
        }
        else
        {
            Assert.Equal((long)position.Expected, Member(outcome, "Result"));
            Assert.Equal(position.Intents, ((IEnumerable<object>)Member(outcome, "Intents")).Count());
            Assert.Equal((long)position.ForZero, Member(forZero, "Result"));
        }
    }

    /// <summary>
    /// A <c>match</c> whose subject both rejects and emits is the handling form
    /// (#1348, language reference §4.2): its arms handle the rejection directly
    /// without hoisting the call, the caller needs no <c>rejects</c> clause,
    /// the callee's intents merge on success, and a handled rejection keeps no
    /// callee intents.
    /// </summary>
    [Fact]
    public void ABothEffectMatchSubject_IsTheHandlingForm_AndMergesIntentsOnSuccess()
    {
        var module = TrulicParser.Parse($$"""
            module Cs.App

            {{Declarations}}

            /// Pings, doubles, and refuses negatives.
            pure Both(n: Integer): Integer
              rejects E
            {
              emit Ping.Pinged { N: n }
              return Risky(n)

              verify "pings and doubles a non-negative number" {
                (2) == 4 emits [Ping.Pinged { N: 2 }]
                (-1) rejects E.Bad
              }
            }

            /// The host.
            pure Host(n: Integer): Integer
            {
              return match Both(n) {
                Bad(_) => 0
                4 => 1
                _ => 2
              }

              verify "answers for 2 and -1" {
                (2) == 1 emits [Ping.Pinged { N: 2 }]
                (-1) == 0 emits []
              }
            }
            """);
        var errors = SemanticAnalyzer.Analyze([module]).Diagnostics
            .Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error)
            .Select(d => d.Code)
            .ToList();
        Assert.Equal(Array.Empty<string>(), errors);

        var emitted = CodeGenPipeline.EmitProject([module], ["App.trulic"], config: null).ToList();
        var hostText = emitted.Single(e => e.SourceText.Contains(" Host(", StringComparison.Ordinal)).SourceText;
        Assert.DoesNotContain("__trulic_r", hostText, StringComparison.Ordinal);

        var assembly = Load([module], ["App.trulic"], "both-effect match subject");
        var host = Function(assembly, "Cs.App", "AppFunctions", "Host");
        var accepted = host.Invoke(null, [2L])!;
        Assert.Equal(1L, Member(accepted, "Result"));
        Assert.Single((IEnumerable<object>)Member(accepted, "Intents"));
        var recovered = host.Invoke(null, [-1L])!;
        Assert.Equal(0L, Member(recovered, "Result"));
        Assert.Empty((IEnumerable<object>)Member(recovered, "Intents"));
    }

    /// <summary>
    /// The same subject in a conditional position: the match handles the
    /// rejection, but the call still emits and runs only on some paths, so it
    /// is TRULIC2139 at the call (#1348).
    /// </summary>
    [Fact]
    public void ABothEffectMatchSubject_InAnIfBranch_IsTRULIC2139()
    {
        const string source = $$"""
            module Cs.App

            {{Declarations}}

            /// Pings, doubles, and refuses negatives.
            pure Both(n: Integer): Integer
              rejects E
            {
              emit Ping.Pinged { N: n }
              return Risky(n)

              verify "pings and doubles a non-negative number" {
                (2) == 4 emits [Ping.Pinged { N: 2 }]
                (-1) rejects E.Bad
              }
            }

            /// The host.
            pure Host(n: Integer, flag: Boolean): Integer
            {
              return flag ? match Both(n) {
                  Bad(_) => 0
                  4 => 1
                  _ => 2
                } : 0

              verify "answers" {
                (2, false) == 0
              }
            }
            """;
        var refusal = Assert.Single(
            SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics,
            d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error);
        Assert.Equal(DiagnosticCodes.EffectfulCallInConditionalPosition, refusal.Code);
        Assert.Contains("'Both' (which emits)", refusal.Message, StringComparison.Ordinal);
        var index = source.IndexOf("Both(n) {", StringComparison.Ordinal);
        Assert.Equal(
            new SourceLocation(1 + source.Take(index).Count(c => c == '\n'), index - source.LastIndexOf('\n', index)),
            refusal.Location);
    }

    /// <summary>
    /// A match-arm pattern <c>Ready(v)</c> parses as a call over <c>Ready</c>
    /// and names no function, so the refusal of an effectful call in a fact's
    /// value (TRULIC2141) must not fire on it when an emitting function shares
    /// the name. The twin is the same fact calling that function, which is
    /// refused. (#744: re-expressed from the retired projection handler, whose
    /// refusal was TRULIC2140; D5.)
    /// </summary>
    [Theory]
    [InlineData("match KindOf(evt.G) {\n          Ready(v) => Total + v\n          Idle => Total\n        }", false)]
    [InlineData("Total + Ready(evt.G)", true)]
    public void AFactPatternNamedLikeAnEmittingFunction_IsNotACall(string value, bool refused)
    {
        var source = $$"""
            module Cs.App

            /// An intent.
            union Ping {
              Pinged(N: Integer)
            }

            /// A kind.
            union Kind {
              Ready(V: Integer)
              Idle
            }

            /// An input event.
            union Ev {
              Tick(G: Integer)
            }

            /// Pings and returns the number.
            pure Ready(n: Integer): Integer
            {
              emit Ping.Pinged { N: n }
              return n

              verify "pings" {
                (2) == 2 emits [Ping.Pinged { N: 2 }]
              }
            }

            /// Classifies a number.
            pure KindOf(n: Integer): Kind
            {
              return n > 0 ? Kind.Ready(n) : Kind.Idle

              verify "classifies" {
                (2) == Kind.Ready(2)
                (0) == Kind.Idle
              }
            }

            /// A running total.
            shape Counter {
              Total: Integer

              transitions {
                init { Total: 0 }

                Ev {
                  Tick evt: _ => with {
                    Total: {{value}},
                  }
                }

                verify "adds the payload" {
                  [
                    Ev.Tick { G: 2 },
                  ] is { Total: 2 }
                }
              }
            }
            """;
        var module = TrulicParser.Parse(source);
        var errors = SemanticAnalyzer.Analyze([module]).Diagnostics
            .Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error)
            .ToList();
        if (!refused)
        {
            Assert.Empty(errors);
            Load([module], ["App.trulic"], "a fact pattern named like an emitting function");
            return;
        }
        var refusal = Assert.Single(errors);
        Assert.Equal(DiagnosticCodes.EffectfulCallInCheckClause, refusal.Code);
        Assert.Contains("Fact 'Tick' of shape 'Counter' calls 'Ready' (which emits) in a `with` update",
            refusal.Message, StringComparison.Ordinal);
        var fact = source.IndexOf("Tick evt: _", StringComparison.Ordinal);
        var index = source.IndexOf("Ready(evt.G)", fact, StringComparison.Ordinal);
        Assert.Equal(
            new SourceLocation(1 + source.Take(index).Count(c => c == '\n'), index - source.LastIndexOf('\n', index)),
            refusal.Location);
    }

    /// <summary>
    /// A BARE call resolves in the module's own registry, not in the
    /// project-wide rejection map: a foreign rejecting function that shares
    /// the spelling of the module's own total function must not make an
    /// operand position propagate (#704).
    /// </summary>
    [Fact]
    public void ABareNamesakeOfAForeignRejectingFunction_IsNotHoisted()
    {
        var app = TrulicParser.Parse("""
            module Cs.App

            /// A failure.
            error E {
              Bad(Why: String)
            }

            /// Doubles a number. TOTAL, and local to this module.
            pure Risky(n: Integer): Integer
            {
              return n * 2

              verify "doubles a number" {
                (2) == 4
              }
            }

            /// Adds one to a doubled number through a BARE call.
            pure Bump(n: Integer): Integer
              rejects E
              check n != -99 rejects E.Bad("reserved input")
            {
              return Risky(n) + 1

              verify "rejects the reserved input" { (-99) rejects E.Bad }
              verify "bumps a number" {
                (2) == 5
              }
            }
            """);
        var foreign = TrulicParser.Parse("""
            module Cs.Foreign

            import Cs.App { Bump }

            /// A failure.
            error E {
              Bad(Why: String)
            }

            /// Refuses negatives, and shares its bare spelling with the total
            /// function the consumer beside it declares.
            pure Risky(n: Integer): Integer
              rejects E
            {
              if (n < 0) {
                reject E.Bad("negative")
              }
              return n * 2

              verify "doubles a non-negative number" {
                (2) == 4
                (-1) rejects E.Bad
              }
            }
            """);
        var assembly = Load([app, foreign], ["App.trulic", "Foreign.trulic"], "a bare namesake in an operand");
        var bump = Function(assembly, "Cs.App", "AppFunctions", "Bump");
        Assert.Equal(5L, Member(bump.Invoke(null, [2L])!, "Value"));
    }

    /// <summary>
    /// The emitted text, not only its behaviour: the hoist is what reads the
    /// call where it stood, so the temp and the unwrapped read must both be
    /// present, and the unconditional cells must not carry the wrapper type
    /// into the expression.
    /// </summary>
    [Theory]
    [InlineData("emitting-callee", "binary-operand", ".Intents", ".Result + 1")]
    [InlineData("rejecting-callee", "binary-operand", ".IsError", ".Value + 1")]
    [InlineData("emitting-callee", "match-subject", ".Intents", ".Result));")]
    public void TheHoistedCall_IsReadThroughItsTemp(string callee, string positionId, string unwrap, string read)
    {
        var position = Positions.Single(p => p.Id == positionId);
        var module = TrulicParser.Parse(Program(callee == "rejecting-callee", position));
        var text = string.Join("\n", CodeGenPipeline.EmitProject([module], ["App.trulic"], config: null)
            .Select(e => e.SourceText));

        Assert.Contains(" @__trulic_r0 = ", text, StringComparison.Ordinal);
        Assert.DoesNotContain("var @__trulic_r0", text, StringComparison.Ordinal);
        Assert.Contains("@__trulic_r0" + unwrap, text, StringComparison.Ordinal);
        Assert.Contains(positionId == "binary-operand"
            ? $"TrulicMath.AddInteger(@__trulic_r0{(callee == "rejecting-callee" ? ".Value" : ".Result")}, 1)"
            : "@__trulic_r0" + read, text, StringComparison.Ordinal);
    }

    [Fact]
    public void ACallerReadingBothCallees_ReturnsThroughBothWrappers_AndMergesIntentsOncePerCall()
    {
        var module = TrulicParser.Parse($$"""
            module Cs.App

            {{Declarations}}

            /// Reads an emitting and a rejecting callee in one expression.
            pure Both(n: Integer): Integer
              rejects E
            {
              return Send(n) + Risky(n)

              verify "adds both doublings" {
                (2) == 8 emits [Ping.Pinged { N: 2 }]
                (-1) rejects E.Bad
              }
            }

            /// Reads an emitting callee twice.
            pure Twice(n: Integer): Integer
            {
              return Send(n) + Send(n)

              verify "pings twice" {
                (2) == 8 emits [Ping.Pinged { N: 2 }, Ping.Pinged { N: 2 }]
              }
            }

            /// Reads an emitting callee through a sibling that emits transitively.
            pure Relay(n: Integer): Integer
            {
              let doubled = Send(n)
              return doubled + 1

              verify "relays the ping" {
                (2) == 5 emits [Ping.Pinged { N: 2 }]
              }
            }

            /// Reads the relay: the intent arrives once, not once per hop.
            pure ThroughRelay(n: Integer): Integer
            {
              return Relay(n) + 1

              verify "the ping arrives once" {
                (2) == 6 emits [Ping.Pinged { N: 2 }]
              }
            }
            """);
        var assembly = Load([module], ["App.trulic"], "both callees in one expression");

        var both = Function(assembly, "Cs.App", "AppFunctions", "Both");
        var accepted = both.Invoke(null, [2L])!;
        Assert.False((bool)Member(accepted, "IsError"));
        var outcome = Member(accepted, "Value");
        Assert.Equal(8L, Member(outcome, "Result"));
        Assert.Single((IEnumerable<object>)Member(outcome, "Intents"));
        var rejected = both.Invoke(null, [-1L])!;
        Assert.True((bool)Member(rejected, "IsError"));
        Assert.Equal("negative", Member(Member(rejected, "Error"), "Why"));

        var twice = Function(assembly, "Cs.App", "AppFunctions", "Twice").Invoke(null, [2L])!;
        Assert.Equal(8L, Member(twice, "Result"));
        Assert.Equal(2, ((IEnumerable<object>)Member(twice, "Intents")).Count());

        var relayed = Function(assembly, "Cs.App", "AppFunctions", "ThroughRelay").Invoke(null, [2L])!;
        Assert.Equal(6L, Member(relayed, "Result"));
        Assert.Single((IEnumerable<object>)Member(relayed, "Intents"));
    }

    /// <summary>
    /// A .NET caller sees one source order (ADR-0072): each reached operand
    /// runs once, left to right, and the first rejection or defect ends the
    /// call. Two calls with different rejections give the left one in either
    /// order, an overflow on the left wins over a rejection on the right, and
    /// a success carries the events in the order the calls are written.
    /// </summary>
    [Fact]
    public void ACaller_RunsItsOperandsInSourceOrder()
    {
        var module = TrulicParser.Parse("""
            module Cs.Order

            /// A failure.
            error Fault {
              Halt
              Stop
            }

            /// Which call ran.
            union Ran {
              FirstRan
              SecondRan
            }

            /// Rejects at three and from five.
            pure First(n: Integer): Integer
              rejects Fault.Halt
              check n < 5 && n != 3 rejects Fault.Halt
            {
              emit Ran.FirstRan
              return n

              verify "first" {
                (1) == 1 emits [Ran.FirstRan]
                (5) rejects Fault.Halt
              }
            }

            /// Rejects at two and from five.
            pure Second(n: Integer): Integer
              rejects Fault.Stop
              check n < 5 && n != 2 rejects Fault.Stop
            {
              emit Ran.SecondRan
              return n

              verify "second" {
                (1) == 1 emits [Ran.SecondRan]
                (5) rejects Fault.Stop
              }
            }

            /// Calls First, then Second.
            pure HaltFirst(n: Integer): Integer
              rejects Fault
            {
              return First(n) + Second(n)

              verify "first, then second" {
                (1) == 2 emits [Ran.FirstRan, Ran.SecondRan]
                (2) rejects Fault.Stop
                (3) rejects Fault.Halt
                (6) rejects Fault.Halt
              }
            }

            /// Calls Second, then First.
            pure StopFirst(n: Integer): Integer
              rejects Fault
            {
              return Second(n) + First(n)

              verify "second, then first" {
                (1) == 2 emits [Ran.SecondRan, Ran.FirstRan]
                (2) rejects Fault.Stop
                (3) rejects Fault.Halt
                (6) rejects Fault.Stop
              }
            }

            /// Adds before it calls First, so the sum overflows before First rejects.
            pure OverflowFirst(n: Integer): Integer
              rejects Fault.Halt
            {
              return n + 9223372036854775800 - First(n)

              verify "the sum runs first" {
                (1) == 9223372036854775800 emits [Ran.FirstRan]
                (6) rejects Fault.Halt
              }
            }
            """);
        var assembly = Load([module], ["Order.trulic"], "source order");

        object Call(string name, long n) => Function(assembly, "Cs.Order", "OrderFunctions", name).Invoke(null, [n])!;
        string Rejection(string name, long n)
        {
            var result = Call(name, n);
            Assert.True((bool)Member(result, "IsError"), $"{name}({n}) returned a value");
            return Member(result, "Error").GetType().Name;
        }
        string[] Events(string name, long n)
        {
            var result = Call(name, n);
            Assert.False((bool)Member(result, "IsError"), $"{name}({n}) rejected");
            return ((IEnumerable<object>)Member(Member(result, "Value"), "Intents")).Select(intent => intent.GetType().Name).ToArray();
        }

        Assert.Equal(["FirstRan", "SecondRan"], Events("HaltFirst", 1));
        Assert.Equal(["SecondRan", "FirstRan"], Events("StopFirst", 1));
        Assert.Equal(
            [("Stop", "Halt", "Halt"), ("Stop", "Halt", "Stop")],
            new[] { "HaltFirst", "StopFirst" }.Select(name => (Rejection(name, 2), Rejection(name, 3), Rejection(name, 6))));

        Assert.Equal("Halt", Rejection("OverflowFirst", 6));
        var fault = Assert.Throws<TargetInvocationException>(() => Call("OverflowFirst", 8));
        Assert.IsType<OverflowException>(fault.InnerException);
    }

    /// <summary>
    /// The refusal's position list and the hoist's skip list are one list:
    /// <see cref="SyntaxWalk.ConditionalEdges"/>. A kind added to the walk with a
    /// conditional edge fails here until the grid carries a cell for it.
    /// </summary>
    [Fact]
    public void TheConditionalGrid_CoversEveryConditionalEdgeTheWalkDeclares()
    {
        var module = TrulicParser.Parse(Program(rejects: false,
            new("all", string.Join("\n  ", Positions.Where(p => p.Conditional).Select(p => p.Body)), 0, 0, true)));
        var kinds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var function in module.Declarations.OfType<FunctionDeclarationSyntax>())
            foreach (var node in Descend(function.Body!))
                foreach (var (_, conditional) in SyntaxWalk.ConditionalEdges(node))
                    if (conditional) kinds.Add(node.GetType().Name);

        Assert.Equal(
            ["BinaryExpressionSyntax", "LambdaExpressionSyntax", "MatchExpressionSyntax", "TableExpressionSyntax", "TernaryExpressionSyntax"],
            kinds.OrderBy(k => k, StringComparer.Ordinal).ToArray());
    }

    private static IEnumerable<SyntaxView> Descend(SyntaxView node)
    {
        yield return node;
        foreach (var child in SyntaxWalk.Children(node))
            foreach (var descendant in Descend(child))
                yield return descendant;
    }

    // -----------------------------------------------------------------
    // Harness
    // -----------------------------------------------------------------

    private static Assembly Load(
        IReadOnlyList<ParsedModule> modules, IReadOnlyList<string> paths, string what)
    {
        var errors = SemanticAnalyzer.Analyze(modules).Diagnostics
            .Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error)
            .ToList();
        Assert.True(errors.Count == 0,
            $"{what}: semantic analysis reported errors:\n" + string.Join(
                Environment.NewLine, errors.Select(d => $"  {d.Code}: {d.Message}")));

        var emitted = CodeGenPipeline.EmitProject(modules, paths, config: null).ToList();
        var compilation = CSharpCompilation.Create(
            "CallSiteEffectLowering_" + Guid.NewGuid().ToString("N"),
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        var roslyn = compilation.GetDiagnostics()
            .Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error)
            .ToList();
        Assert.True(roslyn.Count == 0,
            $"{what}: the emitted project does not compile:\n" + string.Join(
                Environment.NewLine, roslyn.Select(d => $"  {d.Id} {d.Location}: {d.GetMessage()}")));

        using var pe = new MemoryStream();
        var result = compilation.Emit(pe);
        Assert.True(result.Success, $"{what}: emit failed");
        return Assembly.Load(pe.ToArray());
    }

    private static MethodInfo Function(Assembly assembly, string ns, string className, string name) =>
        (assembly.GetType($"{ns}.{className}")
         ?? throw new InvalidOperationException($"Type '{ns}.{className}' not found in the emitted assembly"))
            .GetMethod(name, BindingFlags.Public | BindingFlags.Static)
        ?? throw new InvalidOperationException($"Method '{name}' not found on '{ns}.{className}'");

    private static object Member(object instance, string name)
    {
        var type = instance.GetType();
        return (type.GetProperty(name)?.GetValue(instance)
                ?? type.GetField(name)?.GetValue(instance))
               ?? throw new InvalidOperationException(
                   $"'{name}' is not a readable member of '{type.FullName}'");
    }
}
