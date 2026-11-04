using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// The rules of facts, whole-record blocks and record seeds (#744, PR 4). A
/// fact is never refused, so every (state, variant) pair is covered
/// (TRULIC2029) and a fact rejects only through its group's <c>rejects</c>
/// (TRULIC2095). <c>never</c> and <c>never ever</c> walk fact arrows. An
/// <c>init { … }</c> record sets every field, and on a field machine its
/// governed field is the start node.
/// </summary>
public class TransitionHandlesTests
{
    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    public void FactGroupPositions_KeepTheCompletePopulation_WithEitherNewline(string newline)
    {
        var source = "union A {\n  transitions {\n    Ev {\n    }\n    Ev {\n    }\n  }\n}".ReplaceLineEndings(newline);
        Assert.Equal([(3, 5), (5, 5)], EvGroups(source));
    }

    private static IReadOnlyList<Diagnostic> Analyze(string source) =>
        SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics;

    // The rows a fact owes (TRULIC3001, TRULIC3002) have tests of their own,
    // below; the rules above them are read without them.
    private static IReadOnlyList<Diagnostic> Errors(string source) =>
        [.. Analyze(source).Where(d => d.Severity == DiagnosticSeverity.Error && !IsOwedRow(d))];

    private static bool IsOwedRow(Diagnostic d) =>
        d.Code is DiagnosticCodes.MissingHappyPathVerification or DiagnosticCodes.MissingRejectionVerification;

    private static IReadOnlyList<Diagnostic> OwedRows(string source) =>
        [.. Analyze(source).Where(IsOwedRow)];

    /// <summary>Every error, owed rows included, as code and message.</summary>
    private static List<string> AllErrors(string source) =>
        [.. Analyze(source).Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => $"{d.Code} {d.Message}")];

    private static string Lamp(string facts, string extra = "", string surge = "Surge") => $$"""
        module Test.Lamp

        union PowerEvent {
          {{surge}}
          Restored
        }

        error LampError {
          Fused
        }

        union Lamp {
          Off
          On
          Broken

          transitions {
            init Off
            Toggle {
              Off => On
              On => Off
            }
            PowerEvent {
        {{facts}}
            }
        {{extra}}
          }
        }
        """;

    private const string Covered = """
              Surge: [Off, On] => Broken
              Surge: Broken => unchanged
              Restored: _ => unchanged
        """;

    [Fact]
    public void FactsThatCoverEveryState_AnalyseClean()
    {
        Assert.Empty(Errors(Lamp(Covered)));
    }

    [Fact]
    public void AStateAFactDoesNotLeave_IsTRULIC2029_NamingTheStates()
    {
        var error = Assert.Single(Errors(Lamp("""
                  Surge: Off => Broken
                  Restored: _ => unchanged
            """)));

        Assert.Equal(DiagnosticCodes.NonExhaustiveProjection, error.Code);
        Assert.Equal(
            "Union 'Lamp' does not handle fact 'Surge' of 'PowerEvent' in states 'On', 'Broken': " +
                "a fact has already happened, so it cannot be refused, and every state must take it",
            error.Message);
        Assert.Equal(
            "close the chain with an unguarded arrow, or add `Surge: _ => unchanged` after it in the `PowerEvent` group; " +
                "to reject it instead, give it an arrow with `check … rejects SomeError.Member`",
            error.Help);
    }

    [Fact]
    public void AVariantNoFactNames_IsTRULIC2029_InEveryState()
    {
        var error = Assert.Single(Errors(Lamp("""
                  Surge: _ => Broken
            """)));

        Assert.Equal(DiagnosticCodes.NonExhaustiveProjection, error.Code);
        Assert.Equal(
            "Union 'Lamp' does not handle fact 'Restored' of 'PowerEvent' in states 'Off', 'On', 'Broken': " +
                "a fact has already happened, so it cannot be refused, and every state must take it",
            error.Message);
        Assert.Equal(
            "add `Restored: _ => unchanged` to the `PowerEvent` group to take it and change nothing; " +
                "to reject it instead, give it an arrow with `check … rejects SomeError.Member`",
            error.Help);
    }

    [Fact]
    public void AGuardedChain_LeavesItsStateOpen_UntilAnUnguardedArrowClosesIt()
    {
        var open = Assert.Single(Errors(Lamp("""
                  Surge: _ => Broken when true
                  Restored: _ => unchanged
            """)));
        Assert.Equal(DiagnosticCodes.NonExhaustiveProjection, open.Code);
        Assert.Empty(Errors(Lamp("""
                  Surge: _ => Broken when true
                  Surge: _ => unchanged
                  Restored: _ => unchanged
            """)));
    }

    /// <summary>A fact's own <c>check … rejects E.Member</c> is the opt-in:
    /// the group's facts then reject into <c>E</c>, with no header to
    /// declare it.</summary>
    [Fact]
    public void AFactsOwnCheck_OptsTheGroupIntoItsErrorUnion()
    {
        var source = Lamp("""
                  Surge: _ => Broken
                    check false rejects LampError.Fused
                  Restored: _ => unchanged
            """);

        Assert.Empty(Errors(source));
        var group = Assert.Single(TrulicParser.Parse(source).Declarations.OfType<Trulic.Compiler.Ast.UnionDecl>()
            .Single(u => u.Name == "Lamp").Transitions!.Handles);
        Assert.Equal("LampError", group.Rejects?.Name);
    }

    /// <summary>A bare member names no error union, and no group head
    /// declares one any more, so the check must name it.</summary>
    [Fact]
    public void AFactsCheckThatNamesNoErrorUnion_IsTRULIC2095()
    {
        var error = Assert.Single(Errors(Lamp("""
                  Surge: _ => Broken
                    check false rejects Fused
                  Restored: _ => unchanged
            """)));

        Assert.Equal(DiagnosticCodes.ProjectionRejectionWithoutContract, error.Code);
        Assert.Equal(
            "fact 'Surge' in union 'Lamp' rejects 'Fused', which names no error union; " +
                "a fact is refused only through its own `check … rejects E.Member`",
            error.Message);
        Assert.Equal("name the error union the member belongs to, `rejects SomeError.Fused`, or drop the check", error.Help);
    }

    [Fact]
    public void AFactNamedLikeACommand_IsTRULIC2003()
    {
        var error = Assert.Single(Errors(Lamp(Covered).ReplaceOnce(
            "union PowerEvent {\n  Surge\n  Restored\n}",
            "union PowerEvent {\n  Surge\n  Restored\n  Toggle\n}").Replace(
            "Restored: _ => unchanged", "Restored: _ => unchanged\n      Toggle: _ => unchanged", StringComparison.Ordinal)));

        Assert.Equal(DiagnosticCodes.DuplicateDeclaration, error.Code);
        Assert.StartsWith("'Toggle' in union 'Lamp' is both a transition and a fact of `PowerEvent`", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AFactNoVariantDeclares_IsTRULIC2006()
    {
        var error = Assert.Single(Errors(Lamp(Covered + "\n      Flicker: _ => unchanged")));

        Assert.Equal(DiagnosticCodes.InvalidTransitionState, error.Code);
        Assert.Equal(
            "the `PowerEvent` facts in union 'Lamp' name 'Flicker', which is not a variant of union 'PowerEvent'",
            error.Message);
    }

    [Fact]
    public void NeverEver_WalksAFactArrow_AndNamesTheRoute()
    {
        var error = Assert.Single(Errors(Lamp(Covered, """
                never ever Off => Broken
            """)));

        Assert.Equal(DiagnosticCodes.NeverEverRouteExists, error.Code);
        Assert.Equal("'never ever Off => Broken' is false: the route Off => Broken reaches 'Broken'", error.Message);
    }

    /// <summary>The arrows of a variant read top down across its members, and
    /// three that an earlier unguarded arrow takes first: from a listed state,
    /// from a state of a later list, and a `_` after a `_`.</summary>
    internal const string ShadowedLamp = """
        module Test.Shadowed

        union PowerEvent {
          Surge
          Restored
        }

        union LampState {
          Lit
          Dim
          Broken

          transitions {
            init Lit
            PowerEvent {
              Surge {
                _ => Broken
                Lit => Dim
              }
              Restored {
                Dim => Lit
                [Dim, Broken] => Broken
                _ => unchanged
              }
              Restored: _ => Lit
            }

            verify "power" {
              [PowerEvent.Surge] == Broken
              [PowerEvent.Restored] == Lit
              [PowerEvent.Surge, PowerEvent.Restored] == Broken
            }
          }
        }
        """;

    /// <summary>
    /// A fact's arrow that an earlier unguarded arrow of its variant takes
    /// first is never taken, as a command's is (TRULIC2049): <c>Apply</c> has
    /// no arm for it, so the graph has no edge for it either.
    /// </summary>
    [Fact]
    public void AFactArrowAnEarlierUnguardedArrowTakesFirst_IsNeverTaken_AndIsNoEdge()
    {
        var warnings = Analyze(ShadowedLamp).Where(d => d.Code == DiagnosticCodes.UnreachableMatchArm).ToList();

        Assert.Equal(
            [
                "An arrow of fact 'Surge' in union 'LampState' is never taken from 'Lit': " +
                    "an earlier arrow from there has no `when` guard and is taken first",
                "An arrow of fact 'Restored' in union 'LampState' is never taken from 'Dim': " +
                    "an earlier arrow from there has no `when` guard and is taken first",
                "An arrow of fact 'Restored' in union 'LampState' is never taken from `_`: " +
                    "an earlier arrow from there has no `when` guard and is taken first",
            ],
            warnings.Select(w => w.Message));
        Assert.All(warnings, w => Assert.Equal(DiagnosticSeverity.Warning, w.Severity));
        Assert.Equal([18, 22, 25], warnings.Select(w => w.Location.Line));
        Assert.DoesNotContain(Analyze(ShadowedLamp), d => d.Severity == DiagnosticSeverity.Error);

        var union = TrulicParser.Parse(ShadowedLamp).Declarations.OfType<Trulic.Compiler.Ast.UnionDecl>()
            .Single(u => u.Name == "LampState");
        var graph = TransitionGraph.Of(union.Transitions!, union);
        Assert.False(graph.HasEdge("Lit", "Dim"));
        Assert.False(graph.HasEdge("Broken", "Lit"));
        Assert.True(graph.HasEdge("Dim", "Lit"));
        Assert.True(graph.HasEdge("Broken", "Broken"));
        Assert.DoesNotContain("Dim", graph.ReachableFromEntry());
    }

    [Fact]
    public void Never_SeesAFactArrow_AsAnArrow()
    {
        var error = Assert.Single(Errors(Lamp(Covered, """
                never On => Broken
            """)));

        Assert.Equal(DiagnosticCodes.NeverArrowExists, error.Code);
    }

    [Fact]
    public void ARowOfFacts_WithoutASeed_IsRefused()
    {
        var error = Assert.Single(Errors(Lamp(Covered, """
                verify "power" {
                  [PowerEvent.Surge] == Broken
                }
            """).ReplaceOnce("init Off\n", "")));

        Assert.Equal(DiagnosticCodes.InvalidTransitionState, error.Code);
        Assert.Equal("a row of facts in union 'Lamp' folds from the block's `init`, which the block does not seed", error.Message);
    }

    [Fact]
    public void ARowOfFactsThatRejects_InAGroupWithoutRejects_IsTRULIC2007()
    {
        var error = Assert.Single(Errors(Lamp(Covered, """
                verify "power" {
                  [PowerEvent.Surge] rejects LampError.Fused
                }
            """)));

        Assert.Equal(DiagnosticCodes.UndeclaredRejection, error.Code);
    }

    /// <summary>
    /// A guarded fact arrow that moves the state owes a row of facts that
    /// takes it. A plain one (<c>Surge: [Off, On] =&gt; Broken</c>, no guard,
    /// <c>with</c>, payload or <c>check</c>) owes none, as an unguarded
    /// command arrow owes none.
    /// </summary>
    [Fact]
    public void AFactArrowThatMovesTheState_OwesARowOfFacts_ThatTakesIt()
    {
        Assert.Empty(OwedRows(Lamp(Covered)));

        const string guarded = """
                  Surge s: [Off, On] => Broken when s.Volts > 100
                  Surge: _ => unchanged
                  Restored: _ => unchanged
            """;
        var error = Assert.Single(OwedRows(Lamp(guarded, surge: "Surge(Volts: Integer)")));

        Assert.Equal(DiagnosticCodes.MissingHappyPathVerification, error.Code);
        Assert.Equal(
            "Fact 'Lamp.Surge' has no row of facts that ends with it in 'Broken': " +
                "a fact arrow that moves the state owes a row for each distinct target",
            error.Message);
        // `Restored: _ => unchanged` moves nothing, so it owes nothing.
        Assert.Empty(OwedRows(Lamp(guarded, """
                verify "power" {
                  [PowerEvent.Restored, PowerEvent.Surge(200)] == Broken
                }
            """, surge: "Surge(Volts: Integer)")));
    }

    /// <summary>
    /// A guarded fact's arrows owe a row each per distinct target, as a
    /// guarded command's do: a row whose last fact is the fact and whose
    /// result is the target. A row that ends on another fact, or in another
    /// state, does not pin the arrow down. A plain arm of the chain
    /// (<c>Surge: On =&gt; Broken</c>) owes its row too.
    /// </summary>
    [Fact]
    public void AFactOwesARowForEachDistinctTarget_EndingWithItInThatTarget()
    {
        const string facts = """
                  Surge s: Off => On when s.Volts < 100
                  Surge: Off => Broken
                  Surge: On => Broken
                  Surge: Broken => unchanged
                  Restored: _ => unchanged
            """;
        static string Lamp(string facts, string extra) => TransitionHandlesTests.Lamp(facts, extra, surge: "Surge(Volts: Integer)");
        static string Rows(string rows) => $$"""
                verify "power" {
            {{rows}}
                }
            """;

        var bothOwed = OwedRows(Lamp(facts, Rows("      [PowerEvent.Surge(5), PowerEvent.Restored] == On")));
        Assert.Equal(
            [
                "Fact 'Lamp.Surge' has no row of facts that ends with it in 'On': " +
                    "a fact arrow that moves the state owes a row for each distinct target",
                "Fact 'Lamp.Surge' has no row of facts that ends with it in 'Broken': " +
                    "a fact arrow that moves the state owes a row for each distinct target",
            ],
            bothOwed.Select(d => d.Message));
        Assert.Equal(
            "add a row of facts that ends with `PowerEvent.Surge` and whose result is 'Broken'",
            bothOwed[1].Help);

        var broken = Assert.Single(OwedRows(Lamp(facts, Rows("      [PowerEvent.Surge(5)] == On"))));
        Assert.Contains("in 'Broken'", broken.Message, StringComparison.Ordinal);

        Assert.Empty(OwedRows(Lamp(facts, Rows("      [PowerEvent.Surge(5)] == On\n      [PowerEvent.Surge(5), PowerEvent.Surge(5)] == Broken"))));
    }

    /// <summary>
    /// A row of facts folds from the block's seed, or from the state it names
    /// (<c>[Ev.Refund] from Paid is Refunded</c>). A fact that leaves a state
    /// only a command enters (the review's e13: <c>Pay: Draft =&gt; Paid</c>,
    /// <c>Refund: Paid =&gt; Refunded</c>) owes a row for each distinct
    /// target that starts from such a state, and the help writes one; the
    /// same arrow from a state a row from the seed reaches owes a row as
    /// before, which a row from the seed or a <c>from</c> row discharges.
    /// The arrows are guarded: a plain one owes no row from any state.
    /// </summary>
    [Fact]
    public void AFactArrowFromAStateOnlyACommandEnters_OwesAFromRow_FromOneOfThoseStates()
    {
        static string Mixed(string refund, string rows) => $$"""
            module Exp.Mixed

            union Ev {
              Refund(Amount: Integer)
            }

            union OrderStatus {
              Draft
              Paid
              Refunded

              transitions {
                init Draft
                Pay: Draft => Paid
                Ev {
                  Refund r {
            {{refund}}
                    _ => unchanged
                  }
                }
                verify "pay" {
                  Pay(Draft) is Paid
                  [Ev.Refund(5)] is Draft
            {{rows}}
                }
              }
            }
            """;

        var owed = Assert.Single(OwedRows(Mixed("        Paid => Refunded when r.Amount > 0", "")));
        Assert.Equal(
            "Fact 'OrderStatus.Refund' has no row of facts that ends with it in 'Refunded': " +
                "it is taken only from states a command enters, which no row from the seed reaches, " +
                "so its row starts `from` one of them",
            owed.Message);
        Assert.Equal(
            "no row from the seed reaches a state the arrow is taken from, so add a row of facts that starts from one " +
                "and ends with `Ev.Refund` in 'Refunded': `[Ev.Refund] from Paid is Refunded`",
            owed.Help);
        Assert.Equal([], AllErrors(Mixed("        Paid => Refunded when r.Amount > 0", "      [Ev.Refund(5)] from Paid is Refunded")));
        Assert.Equal([], AllErrors(Mixed("        Paid => Refunded when r.Amount > 0", "      [Ev.Refund(5)] from Paid == Refunded")));

        var reached = Assert.Single(OwedRows(Mixed("        [Draft, Paid] => Refunded when r.Amount > 0", "")));
        Assert.Equal(
            "add a row of facts that ends with `Ev.Refund` and whose result is 'Refunded'",
            reached.Help);
        Assert.Empty(OwedRows(Mixed("        [Draft, Paid] => Refunded when r.Amount > 0", "      [Ev.Refund(5)] is Refunded")));
        Assert.Empty(OwedRows(Mixed("        [Draft, Paid] => Refunded when r.Amount > 0", "      [Ev.Refund(5)] from Paid is Refunded")));

        // A field machine starts where its record seed puts the governed
        // field, and a `from` row sets the governed field of that record.
        static string Field(string rows) => $$"""
            module Exp.MixedField

            union Ev {
              Refund(Amount: Integer)
            }

            union OrderStatus {
              Draft
              Paid
              Refunded
            }

            shape Order {
              Status: OrderStatus

              transitions on Status {
                init { Status: Draft }
                Pay: Draft => Paid
                Ev {
                  Refund r {
                    Paid => Refunded when r.Amount > 0
                    _ => unchanged
                  }
                }
                verify "pay" {
                  Pay(Order { Status: OrderStatus.Draft }) is { Status: OrderStatus.Paid }
                  [Ev.Refund(5)] is { Status: OrderStatus.Draft }
            {{rows}}
                }
              }
            }
            """;
        var field = Assert.Single(OwedRows(Field("")));
        Assert.EndsWith("`[Ev.Refund] from Paid is { Status: Refunded }`", field.Help, StringComparison.Ordinal);
        Assert.Equal([], AllErrors(Field("      [Ev.Refund(5)] from Paid is { Status: OrderStatus.Refunded }")));
    }

    /// <summary>
    /// A <c>_</c> arrow below arrows that take every state is never taken
    /// (TRULIC2049), so it owes no row (the review's e9).
    /// </summary>
    [Fact]
    public void ACatchAllBelowArrowsFromEveryState_OwesNoRow_OnlyItsWarning()
    {
        var diagnostics = Analyze("""
            module Exp.Dead

            union Ev {
              Foo
            }

            union Machine {
              A
              B
              C

              transitions {
                init A
                Ev {
                  Foo {
                    A => B
                    B => A
                    C => A
                    _ => C
                  }
                }
                verify "rows" {
                  [Ev.Foo] is B
                  [Ev.Foo, Ev.Foo] is A
                }
              }
            }
            """);

        Assert.Equal([], diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => $"{d.Code} {d.Message}"));
        Assert.Equal(
            DiagnosticSeverity.Warning,
            Assert.Single(diagnostics, d => d.Code == DiagnosticCodes.UnreachableMatchArm).Severity);
    }

    /// <summary>
    /// The help of an owed row of facts names the seed the block's host
    /// takes: a union's block starts in a state (<c>init State</c>; the
    /// parser refuses <c>init { … }</c> there), a shape's from a record.
    /// </summary>
    [Fact]
    public void AnOwedRowsHelp_NamesTheSeedTheHostTakes()
    {
        var door = Assert.Single(OwedRows("""
            module Test.Door

            union DoorEvent {
              Kicked(Force: Integer)
            }

            union Door {
              Open
              Shut

              transitions {
                Close: Open => Shut
                DoorEvent {
                  Kicked k: Shut => Open when k.Force > 5
                  Kicked: _ => unchanged
                }

                verify "close" {
                  Close(Open) is Shut
                }
              }
            }
            """));
        Assert.Equal(
            "a row of facts folds from the block's seed, so declare the state the block starts in, `init State`, " +
                "and add a row of facts that ends with `DoorEvent.Kicked` and whose result is 'Open'",
            door.Help);

        var tally = Assert.Single(OwedRows("""
            module Test.Tally

            union Ev {
              Hit
            }

            shape Tally {
              Count: Integer

              transitions {
                Ev {
                  Hit: _ => with { Count: Count + 1 }
                }
              }
            }
            """));
        Assert.Equal(
            "a row of facts folds from the block's seed, so seed it with `init { Field: value, ... }`, " +
                "and add a row of facts with `Ev.Hit` in it",
            tally.Help);
    }

    /// <summary>
    /// A row that a fact's check rejects stops at that fact, whose update
    /// never runs: it takes the facts before it, not that one (Codex
    /// 4403268745, the same credit on a field machine). A fact that only sets
    /// fields still owes a successful row that takes it.
    /// </summary>
    [Fact]
    public void ARejectedRow_DoesNotTakeTheFactThatRejects()
    {
        const string meter = """
            module Test.Meter

            error MeterError {
              NonPositive
            }

            union Lamp {
              Off
              On
            }

            union Ev {
              Read(N: Integer)
              Bump
            }

            shape Meter {
              Status: Lamp
              Total: Integer

              transitions on Status {
                init { Status: Lamp.Off, Total: 0 }
                Ev {
                  Read r: _ => with { Total: Total + r.N }
                    check r.N > 0 rejects MeterError.NonPositive
                  Bump: _ => with { Total: Total + 10 }
                }

                verify "meter" {
                  [Ev.Bump, Ev.Read(0)] rejects MeterError.NonPositive
                ROW
                }
              }
            }
            """;

        // `Bump`, before the fact that rejects, ran: the rejected row takes
        // it. `Read` never ran its update.
        var owed = Assert.Single(OwedRows(meter.Replace("ROW", "", StringComparison.Ordinal)));
        Assert.Equal(DiagnosticCodes.MissingHappyPathVerification, owed.Code);
        Assert.Equal(
            "Fact 'Meter.Read' moves the state, but no row of facts takes it: a fact arrow that moves the state owes a sequence",
            owed.Message);
        Assert.Equal(24, owed.Location.Line);
        Assert.Empty(OwedRows(meter.Replace("ROW", "  [Ev.Read(2)] is { Total: 2 }", StringComparison.Ordinal)));
    }

    /// <summary>
    /// A row takes the facts of the group it folds through: two groups may
    /// name a variant alike, and a row of one does not take the other's.
    /// </summary>
    [Fact]
    public void ARowTakesItsOwnGroupsFact_NotASameNamedVariantOfAnother()
    {
        const string tally = """
            module Test.Tally

            union A {
              Hit
            }

            union B {
              Hit
              Miss
            }

            shape Tally {
              Count: Integer

              transitions {
                init { Count: 0 }
                A {
                  Hit: _ => with { Count: Count + 1 }
                }
                B {
                  Hit: _ => with { Count: Count + 10 }
                  Miss: _ => unchanged
                }

                verify "a" {
                  [A.Hit] is { Count: 1 }
                ROW
                }
              }
            }
            """;

        var owed = Assert.Single(OwedRows(tally.Replace("ROW", "", StringComparison.Ordinal)));
        Assert.Equal(DiagnosticCodes.MissingHappyPathVerification, owed.Code);
        Assert.Equal(
            "Fact 'Tally.Hit' moves the state, but no row of facts takes it: a fact arrow that moves the state owes a sequence",
            owed.Message);
        Assert.Equal(21, owed.Location.Line);
        Assert.Equal("add a row of facts with `B.Hit` in it", owed.Help);
        Assert.Empty(OwedRows(tally.Replace("ROW", "  [B.Hit] is { Count: 10 }", StringComparison.Ordinal)));
    }

    /// <summary>
    /// A <c>rejects</c> row credits the rejection of the group it folds
    /// through: two groups may reject with same-named variants of different
    /// unions, and a row of one does not discharge the other's (Codex P2 on
    /// #1269).
    /// </summary>
    [Fact]
    public void ARejectsRowCreditsItsOwnGroupsRejection_NotASameNamedVariantOfAnother()
    {
        const string gate = """
            module Test.Gate

            union A {
              Hit
            }

            union B {
              Hit
            }

            error E1 {
              Nope
            }

            error E2 {
              Nope
            }

            shape Gate {
              Open: Boolean
              Count: Integer

              transitions {
                init { Open: false, Count: 0 }
                A {
                  Hit: _ => with { Count: Count + 1 }
                    check Open rejects E1.Nope
                }
                B {
                  Hit: _ => with { Count: Count + 10 }
                    check Open rejects E2.Nope
                }

                verify "gate" {
                  [A.Hit] rejects E1.Nope
                ROW
                }
              }
            }
            """;

        var owed = OwedRows(gate.Replace("ROW", "", StringComparison.Ordinal))
            .Where(d => d.Code == DiagnosticCodes.MissingRejectionVerification)
            .ToList();
        var nope = Assert.Single(owed);
        Assert.Equal("Rejection 'Nope' is declared on fact 'Gate.Hit' but has no verification", nope.Message);
        Assert.Equal(31, nope.Location.Line); // group B's `check Open rejects E2.Nope`
        Assert.DoesNotContain(
            OwedRows(gate.Replace("ROW", "  [B.Hit] rejects E2.Nope", StringComparison.Ordinal)),
            d => d.Code == DiagnosticCodes.MissingRejectionVerification);
    }

    private const string Ledger = """
        module Test.Ledger

        union LedgerEvent {
          Opened
          Paid
        }

        error LedgerError {
          NotOpen
        }

        shape Ledger {
          IsOpen: Boolean
          Payments: Integer

          transitions {
            init { IsOpen: false, Payments: 0 }
            LedgerEvent {
              Opened: _ => with { IsOpen: true }
              Paid: _ => with { Payments: Payments + 1 }
                check IsOpen rejects LedgerError.NotOpen
            }
        ROWS
          }
        }
        """;

    [Fact]
    public void AFactsCheck_OwesARejectsRow_AndARejectsRowTakesItsFactsBeforeTheRejectingOne()
    {
        // A `rejects` row stops at the first fact that can reject: it never
        // takes the `Opened` after it, and it does not take `Paid` either,
        // whose update never runs (Codex 4403268745).
        var owed = OwedRows(Ledger.Replace("ROWS", """
                verify "ledger" {
                  [LedgerEvent.Paid, LedgerEvent.Opened] rejects LedgerError.NotOpen
                }
            """, StringComparison.Ordinal));

        Assert.Equal(
            [
                "Fact 'Ledger.Opened' moves the state, but no row of facts takes it: a fact arrow that moves the state owes a sequence",
                "Fact 'Ledger.Paid' moves the state, but no row of facts takes it: a fact arrow that moves the state owes a sequence",
            ],
            owed.Select(d => d.Message).Order());

        var rejection = Assert.Single(OwedRows(Ledger.Replace("ROWS", """
                verify "ledger" {
                  [LedgerEvent.Opened, LedgerEvent.Paid] is { Payments: 1 }
                }
            """, StringComparison.Ordinal)));
        Assert.Equal(DiagnosticCodes.MissingRejectionVerification, rejection.Code);
        Assert.Equal("Rejection 'NotOpen' is declared on fact 'Ledger.Paid' but has no verification", rejection.Message);
    }

    /// <summary>
    /// Every fact a <c>rejects</c> row stops before is reported, not only the
    /// first: the successor of the retired projection test
    /// <c>RejectionRow_EveryDeadHandler_IsReported_NotJustTheFirst</c>, whose
    /// handlers are facts here and whose rejecting handler is a fact's
    /// <c>check</c>.
    /// </summary>
    [Fact]
    public void ARejectsRow_LeavesEveryFactAfterTheRejectingOneOwed_NotJustTheFirst()
    {
        var owed = OwedRows("""
            module Test.P

            error E1 {
              Boom
            }

            union Ev {
              A(N: Integer)
              B(N: Integer)
              C(N: Integer)
            }

            shape S {
              T: Integer

              transitions {
                init { T: 0 }
                Ev {
                  A evt: _ => unchanged
                    check evt.N > 1 rejects E1.Boom
                  B evt: _ => with { T: T + evt.N * 7 }
                  C evt: _ => with { T: T - evt.N }
                }

                verify "one row claims all three" {
                  [Ev.A { N: 1 }, Ev.B { N: 2 }, Ev.C { N: 3 }] rejects E1.Boom
                }
              }
            }
            """).OrderBy(d => d.Location.Line).ToList();

        Assert.Equal(2, owed.Count);
        Assert.All(owed, d => Assert.Equal(DiagnosticCodes.MissingHappyPathVerification, d.Code));
        Assert.StartsWith("Fact 'S.B' moves the state, but no row of facts takes it", owed[0].Message, StringComparison.Ordinal);
        Assert.Equal(21, owed[0].Location.Line);
        Assert.StartsWith("Fact 'S.C' moves the state, but no row of facts takes it", owed[1].Message, StringComparison.Ordinal);
        Assert.Equal(22, owed[1].Location.Line);
    }

    private static string Order(string init, string extra = "") => $$"""
        module Test.Order

        union OrderStatus {
          Draft
          Paid
        }

        shape Order {
          Status: OrderStatus
          Payments: Integer

          transitions on Status {
            {{init}}
            Pay: Draft => Paid
        {{extra}}
          }
        }
        """;

    [Fact]
    public void ARecordSeed_SetsEveryField_AndStartsTheGraphAtItsState()
    {
        Assert.Empty(Errors(Order("init { Status: Draft, Payments: 0 }")));

        var missing = Assert.Single(Errors(Order("init { Status: Draft }")));
        Assert.Equal(DiagnosticCodes.ConstructionMissingField, missing.Code);
        Assert.Equal(
            "`init` of the `transitions` block of shape 'Order' leaves 'Payments' unset; " +
                "the record it seeds is the first state, so it sets every field",
            missing.Message);

        var unknown = Assert.Single(Errors(Order("init { Status: Draft, Payments: 0, Total: 1 }")));
        Assert.Equal(DiagnosticCodes.InvalidFieldAccess, unknown.Code);

        var notAState = Assert.Single(Errors(Order("init { Status: Shipped, Payments: 0 }")));
        Assert.Equal(DiagnosticCodes.InvalidTransitionState, notAState.Code);
        Assert.Equal(
            "Transition in shape 'Order' references variant 'Shipped', which is not declared on union 'OrderStatus'",
            notAState.Message);

        // The seed's state is the start node: a seed in `Paid` leaves `Draft`
        // unreachable.
        var unreachable = Assert.Single(Analyze(Order("init { Status: Paid, Payments: 0 }")),
            d => d.Code == DiagnosticCodes.UnreachableState);
        Assert.Equal(
            "State 'Draft' in shape 'Order' is unreachable: no route from `init` enters it",
            unreachable.Message);
    }

    private static string Seeded(string init) => $$"""
        module Test.Seeded

        union OrderStatus {
          Draft
          Paid
        }

        union OrderEvent {
          PaymentCaptured
        }

        shape Order {
          Status: OrderStatus
          Payments: Integer

          transitions on Status {
            {{init}}
            Pay: Draft => Paid
            OrderEvent {
              PaymentCaptured {
                Draft => Paid
                  with { Payments: Payments + 1 }
                Paid => unchanged
              }
            }

            verify "facts" {
              [OrderEvent.PaymentCaptured] is { Status: OrderStatus.Paid, Payments: 1 }
            }
          }
        }
        """;

    /// <summary>
    /// A field machine's <c>init State</c> is its start node only (D7): it
    /// seeds no record, so the facts a block handles have nothing to fold
    /// from. A field machine that handles facts is seeded by a record, and
    /// the refusal says how to write it, once, for the cause rather than for
    /// each row.
    /// </summary>
    [Fact]
    public void AFieldMachineThatHandlesFacts_IsSeededByARecord_NotByAState()
    {
        Assert.Empty(Errors(Seeded("init { Status: Draft, Payments: 0 }")));

        var state = Assert.Single(Errors(Seeded("init Draft")));
        Assert.Equal(DiagnosticCodes.InvalidTransitionState, state.Code);
        Assert.Equal(
            "`init Draft` in the `transitions on Status` block of shape 'Order' is its start state only, "
                + "but the block handles facts, which fold from a record that `init Draft` does not seed",
            state.Message);
        Assert.Equal("write the record the facts fold from: `init { Status: Draft, ... }`, setting every field", state.Help);

        // A block with no `init` seeds no record either.
        var none = Assert.Single(Errors(Seeded("")));
        Assert.Equal(DiagnosticCodes.InvalidTransitionState, none.Code);
        Assert.Equal(
            "the `transitions on Status` block of shape 'Order' handles facts, which fold from a record, "
                + "but it seeds none",
            none.Message);
        Assert.Equal("write the record the facts fold from: `init { Status: <State>, ... }`, setting every field", none.Help);
    }

    [Fact]
    public void ARecordSeed_AndACreationArrow_AreNotBoth()
    {
        var errors = Errors(Order("init { Status: Draft, Payments: 0 }", "    Open: init => Draft"));

        Assert.Contains(errors, d => d.Code == DiagnosticCodes.InitDeclaredAndUsed);
    }

    private const string Counter = """
        module Test.Counter

        union CounterEvent {
          Visited
        }

        shape Counter {
          Visits: Integer

          transitions {
            init { Visits: 0 }
            CounterEvent {
              Visited: _ => with { Visits: Visits + 1 }
            }
          }
        }
        """;

    [Fact]
    public void AWholeRecordBlock_GovernsEveryField()
    {
        Assert.Empty(Errors(Counter));

        var error = Assert.Single(Errors(Counter + """

            pure Bump(c: Counter): Counter {
              return c with { Visits: 1 };
            }
            """), d => d.Code == DiagnosticCodes.TransitionGovernedFieldWrite);
        Assert.StartsWith(
            "Field 'Visits' of shape 'Counter' is governed by its 'transitions' block, which governs the whole record,",
            error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AWholeRecordBlock_TakesNoNeverClaim()
    {
        var error = Assert.Single(Errors(Counter.Replace(
            "init { Visits: 0 }", "init { Visits: 0 }\n    never Draft => Paid", StringComparison.Ordinal)));

        Assert.Equal(DiagnosticCodes.InvalidTransitionState, error.Code);
    }

    private static string Profile(string command) => $$"""
        module Test.Profile

        error ProfileError {
          Blank
        }

        shape Profile {
          Name: String

          transitions {
            init { Name: "" }
        {{command}}
          }
        }
        """;

    [Fact]
    public void AWholeRecordCommand_WhoseChainOnlyGuards_IsTRULIC2097()
    {
        var error = Assert.Single(Errors(Profile("""
                Rename(name: String): _ => with { Name: name } when name != ""
            """)));

        Assert.Equal(DiagnosticCodes.GuardedArmCannotCloseMatch, error.Code);
        Assert.StartsWith(
            "Transition 'Rename' in shape 'Profile' does not close its chain from `_`:",
            error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(Errors(Profile("""
                Rename(name: String) {
                  _ => with { Name: name } when name != ""
                  otherwise rejects ProfileError.Blank
                }
            """)), d => d.Code == DiagnosticCodes.GuardedArmCannotCloseMatch);
    }

    [Fact]
    public void AWholeRecordArrow_AfterAnUnguardedOne_IsNeverTaken()
    {
        var warning = Assert.Single(Analyze(Profile("""
                Rename(name: String) {
                  _ => with { Name: name }
                  _ => with { Name: "" }
                }
            """)), d => d.Code == DiagnosticCodes.UnreachableMatchArm);

        Assert.Equal(
            "An arrow of transition 'Rename' in shape 'Profile' is never taken from `_`: " +
                "an earlier arrow from there has no `when` guard and is taken first",
            warning.Message);
    }

    [Fact]
    public void AUnionsFact_SetsNoField()
    {
        var error = Assert.Single(Errors(Lamp("""
                  Surge: _ => unchanged
                    with { Count: 1 }
                  Restored: _ => unchanged
            """)));

        Assert.Equal(DiagnosticCodes.InvalidFieldAccess, error.Code);
    }

    private static string Tally(string handled, string extra) => $$"""
        module Test.Tally

        union Status {
          Draft
          Active
        }

        {{extra}}

        shape Tally {
          Latest: Status

          transitions {
            init { Latest: Status.Draft }

            {{handled}} {
              Draft: _ => unchanged
              Active: _ => unchanged
            }
          }
        }
        """;

    /// <summary>
    /// A <c>handles</c> group names the union itself, as <c>transitions on</c>
    /// reads a field declared with the union (TRULIC2065). An alias of one is
    /// refused naming the union to write instead.
    /// </summary>
    [Theory]
    [InlineData("type SA: Status", "SA")]
    [InlineData("type SA: Status\ntype SB: SA", "SB")]
    public void AHandlesGroupOverAnAliasOfAUnion_IsRefused_NamingTheUnion(string aliases, string handled)
    {
        var error = Assert.Single(Errors(Tally(handled, aliases)));

        Assert.Equal(DiagnosticCodes.TypeMismatch, error.Code);
        Assert.Equal(
            $"the fact group `{handled}` names an alias of union 'Status'; a fact group names the union itself: `Status {{ … }}`",
            error.Message);
        // The union's name is in scope here, so there is nothing to import.
        Assert.Null(error.Help);
    }

    /// <summary>
    /// The alias declared in another module, its import listing only the
    /// alias: the union's own name is not in scope here, and the message
    /// still names it, read in the module that wrote the alias.
    /// </summary>
    [Fact]
    public void AHandlesGroupOverAnImportedAlias_IsRefused_NamingTheUnionItRenames()
    {
        var lib = TrulicParser.Parse("""
            module Test.Lib

            union Status {
              Draft
              Active
            }

            type Feed: Status
            """);
        var app = TrulicParser.Parse("""
            module Test.App

            import Test.Lib { Feed }

            shape Tally {
              Count: Integer

              transitions {
                init { Count: 0 }
                Feed {
                  Draft: _ => unchanged
                  Active: _ => unchanged
                }
              }
            }
            """);
        var error = Assert.Single(
            SemanticAnalyzer.Analyze([lib, app]).Diagnostics,
            d => d.Code == DiagnosticCodes.TypeMismatch);

        Assert.Equal(
            "the fact group `Feed` names an alias of union 'Status'; a fact group names the union itself: `Status { … }`",
            error.Message);
        Assert.Equal("import the union by its name: `import Test.Lib { Status }`", error.Help);
    }

    [Fact]
    public void AHandlesGroupOverATypeThatIsNoUnion_IsRefused()
    {
        var error = Assert.Single(Errors(Tally("Count", "type Count: Integer")));

        Assert.Equal(DiagnosticCodes.TypeMismatch, error.Code);
        Assert.Equal("the fact group `Count` names a type that is not a union; a fact is a variant of a union", error.Message);
    }

    /// <summary>
    /// A generic owner's block has no <c>Apply</c> or <c>Replay</c>: its type
    /// arguments are the host's to name per call, and a row of facts names
    /// none, so the manifest could not run the fold (it reached the host as
    /// TRULIC0001). A <c>handles</c> group there is refused once, at the
    /// group. An <c>init { … }</c> without facts seeds nothing a row folds,
    /// so it stays.
    /// </summary>
    [Theory]
    [InlineData("shape Box<T> {\n  Count: Integer\n\n  transitions {\n    init { Count: 0 }\n    HANDLES\n    ROWS\n  }\n}", "shape 'Box'")]
    [InlineData("entity Box<T>(Id) {\n  Id: String\n  Count: Integer\n\n  transitions {\n    init { Id: \"a\", Count: 0 }\n    HANDLES\n    ROWS\n  }\n}", "entity 'Box'")]
    [InlineData("union Box<T> {\n  Empty\n  Full\n\n  transitions {\n    init Empty\n    UNION_HANDLES\n    UNION_ROWS\n  }\n}", "union 'Box'")]
    public void AHandlesGroupOnAGenericOwner_IsRefused(string owner, string named)
    {
        var source = "module Test.Generic\n\nunion Ev {\n  Put(N: Integer)\n}\n\n" + owner
            .Replace("UNION_HANDLES", "Ev {\n      Put: _ => Full\n    }", StringComparison.Ordinal)
            .Replace("UNION_ROWS", "verify \"put\" {\n      [Ev.Put { N: 2 }] == Full\n    }", StringComparison.Ordinal)
            .Replace("HANDLES", "Ev {\n      Put evt: _ => with { Count: Count + evt.N }\n    }", StringComparison.Ordinal)
            .Replace("ROWS", "verify \"put\" {\n      [Ev.Put { N: 2 }] is { Count: 2 }\n    }", StringComparison.Ordinal);

        var error = Assert.Single(Analyze(source), d => d.Severity == DiagnosticSeverity.Error);

        Assert.Equal(DiagnosticCodes.InvalidTransitionState, error.Code);
        Assert.Equal(
            $"the `Ev` facts in {named}, which is generic in `T`: a generic owner's block has no `Apply` or `Replay`, "
                + "since its type arguments are the host's to name per call, and a row of facts names none",
            error.Message);
        Assert.Equal("handle the facts in a block whose owner is not generic", error.Help);
        Assert.Equal(source.ReplaceLineEndings("\n").Split('\n').ToList().FindIndex(line => line.TrimStart().StartsWith("Ev {", StringComparison.Ordinal)) + 1,
            error.Location.Line);
    }

    [Fact]
    public void ARecordSeedOnAGenericOwner_WithNoFacts_AnalysesClean()
    {
        Assert.DoesNotContain(Analyze("""
            module Test.Generic

            shape Box<T> {
              Count: Integer

              transitions {
                init { Count: 0 }
                Bump: _ => with { Count: Count + 1 }

                verify "bump" {
                  Bump(Box<Integer> { Count: 0 }) is { Count: 1 }
                }
              }
            }
            """), d => d.Severity == DiagnosticSeverity.Error);
    }

    /// <summary>
    /// A fact arrow's <c>with</c> value fills its field as a command's does
    /// (#744; local review B3 of c90d0c02): a value of another type is
    /// TRULIC2147 at the value, not a host compile failure. Each binding
    /// form reads the same check: no binding, the whole value, a positional
    /// head.
    /// </summary>
    [Theory]
    [InlineData("Captured c", "5", "Integer")]
    [InlineData("Captured", "5", "Integer")]
    [InlineData("Captured(p)", "p.Amount + 1", "Integer")]
    [InlineData("Captured c", "c", "Ev")]
    public void AFactArrowsWithValue_OfAnotherTypeThanItsField_IsRefusedAtTheValue(string head, string value, string written)
    {
        var source = $$"""
            module Test.FactWith

            shape Payload {
              Amount: Integer
            }

            union Ev {
              Captured(Amount: Payload)
              Shipped
            }

            union Status {
              Draft
              Paid
            }

            shape Order {
              Status: Status
              Last: Payload

              transitions on Status {
                init { Status: Draft, Last: Payload { Amount: 0 } }

                Ev {
                  {{head}} {
                    Draft => Paid
                      with { Last: {{value}} }
                    _ => unchanged
                  }
                  Shipped: _ => unchanged
                }

                verify "rows" {
                  [Ev.Captured(Payload { Amount: 5 })] is { Status: Paid }
                }
              }
            }
            """;

        var error = Assert.Single(Errors(source));
        Assert.Equal(DiagnosticCodes.DeclaredTypeMismatch, error.Code);
        Assert.Contains($"A value of type `{written}` cannot fill the `Payload` slot", error.Message, StringComparison.Ordinal);
        Assert.Equal(source.ReplaceLineEndings("\n").Split('\n').ToList().FindIndex(line => line.Contains("with { Last:", StringComparison.Ordinal)) + 1, error.Location.Line);
    }

    /// <summary>
    /// A row of facts on a whole record that starts <c>from</c> a state is
    /// one refusal (#744; local review N2 of c90d0c02): TRULIC2006, whose help
    /// says to drop <c>from</c>. The state it names is no value the block
    /// reads, so it is not also TRULIC2002.
    /// </summary>
    [Fact]
    public void AFromRow_OnAWholeRecord_IsOneRefusal()
    {
        const string source = """
            module Test.FromRecord

            union Ev {
              Bump
            }

            shape Counter {
              Count: Integer

              transitions {
                init { Count: 0 }

                Ev {
                  Bump: _ => with { Count: Count + 1 }
                }

                verify "rows" {
                  [Ev.Bump] from Paid is { Count: 1 }
                }
              }
            }
            """;

        var error = Assert.Single(AllErrors(source));
        Assert.StartsWith($"{DiagnosticCodes.InvalidTransitionState} a row of facts in shape 'Counter' starts `from` a state", error, StringComparison.Ordinal);
    }

    private const string TwoGroupsEvent = """
        union Ev {
          Captured
          Refunded
        }
        """;

    /// <summary>
    /// The block of each host a group of facts stands on, holding two groups
    /// of <c>Ev</c>: a union's own block, a shape's and an entity's whole
    /// record, and a shape's block that decorates a union with a graph of its
    /// own (#744, Q5).
    /// </summary>
    private static (string Source, string Owner) TwoGroups(string host) => host switch
    {
        "union" => ($$"""
            module Test.TwoGroups

            {{TwoGroupsEvent}}

            union Status {
              Draft
              Paid

              transitions {
                init Draft
                Ev {
                  Captured: _ => Paid
                  Refunded: _ => unchanged
                }
                Ev {
                  Captured: _ => unchanged
                  Refunded: _ => unchanged
                }

                verify "facts" {
                  [Ev.Captured] is Paid
                }
              }
            }
            """, "union 'Status'"),
        "shape" => ($$"""
            module Test.TwoGroups

            {{TwoGroupsEvent}}

            shape Ledger {
              Total: Integer

              transitions {
                init { Total: 0 }
                Ev {
                  Captured: _ => with { Total: Total + 1 }
                  Refunded: _ => unchanged
                }
                Ev {
                  Captured: _ => unchanged
                  Refunded: _ => unchanged
                }

                verify "facts" {
                  [Ev.Captured] is { Total: 1 }
                }
              }
            }
            """, "shape 'Ledger'"),
        "entity" => ($$"""
            module Test.TwoGroups

            {{TwoGroupsEvent}}

            entity Account {
              Id: Integer
              Total: Integer

              transitions {
                init { Id: 0, Total: 0 }
                Ev {
                  Captured: _ => with { Total: Total + 1 }
                  Refunded: _ => unchanged
                }
                Ev {
                  Captured: _ => unchanged
                  Refunded: _ => unchanged
                }

                verify "facts" {
                  [Ev.Captured] is { Total: 1 }
                }
              }
            }
            """, "entity 'Account'"),
        _ => ($$"""
            module Test.TwoGroups

            {{TwoGroupsEvent}}

            union Status {
              Draft
              Paid

              transitions {
                init Draft
                Pay: Draft => Paid
              }
            }

            shape Order {
              St: Status
              Total: Integer

              transitions on St {
                init { St: Draft, Total: 0 }
                Ev {
                  Captured: _ => with { Total: Total + 1 }
                  Refunded: _ => unchanged
                }
                Ev {
                  Captured: _ => unchanged
                  Refunded: _ => unchanged
                }

                verify "facts" {
                  [Ev.Captured] is { Total: 1 }
                }
              }
            }
            """, "shape 'Order'"),
    };

    /// <summary>The 1-based line and column of each group headed <c>Ev</c>.</summary>
    private static List<(int Line, int Column)> EvGroups(string source) =>
        [.. source.ReplaceLineEndings("\n").Split('\n')
            .Select((line, at) => (Text: line, Line: at + 1))
            .Where(line => line.Text.TrimStart() == "Ev {")
            .Select(line => (line.Line, line.Text.Length - line.Text.TrimStart().Length + 1))];

    /// <summary>
    /// A block names a union's group once (#744; Codex 4406176836): a second
    /// group of the same union emitted a second <c>Apply</c> and
    /// <c>Replay</c> over the same fact type, and the host compiler refused
    /// the C# (TRULIC0001). It is TRULIC2003 at the second group, naming
    /// where the first stands, on every host a group of facts stands on.
    /// </summary>
    [Theory]
    [InlineData("union")]
    [InlineData("shape")]
    [InlineData("entity")]
    [InlineData("decorating")]
    public void ASecondGroupOfAUnion_InOneBlock_IsTRULIC2003_AtTheSecond_NamingTheFirst(string host)
    {
        var (source, owner) = TwoGroups(host);
        var groups = EvGroups(source);
        Assert.Equal(2, groups.Count);

        var error = Assert.Single(Errors(source));

        Assert.Equal(DiagnosticCodes.DuplicateDeclaration, error.Code);
        Assert.Equal(
            $"a second group of union 'Ev' in {owner}, whose first is at {groups[0].Line}:{groups[0].Column}; "
                + "a block names a union's group once",
            error.Message);
        Assert.Equal("merge its members into the first group", error.Help);
        Assert.Equal(groups[1], (error.Location.Line, error.Location.Column));
    }

    /// <summary>
    /// The groups are one union's when their heads resolve to one
    /// declaration: the union imported by name from another module is the
    /// same union under both heads.
    /// </summary>
    [Theory]
    [InlineData("import Test.Lib { Ev }")]
    [InlineData("import Test.Lib")]
    [InlineData("import Test.Lib as L { Ev }")]
    public void TwoGroupsOfAnImportedUnion_AreOneUnionsGroups(string import)
    {
        var lib = TrulicParser.Parse("""
            module Test.Lib

            union Ev {
              Captured
              Refunded
            }
            """);
        var source = $$"""
            module Test.App

            {{import}}

            shape Ledger {
              Total: Integer

              transitions {
                init { Total: 0 }
                Ev {
                  Captured: _ => with { Total: Total + 1 }
                  Refunded: _ => unchanged
                }
                Ev {
                  Captured: _ => unchanged
                  Refunded: _ => unchanged
                }

                verify "facts" {
                  [Ev.Captured] is { Total: 1 }
                }
              }
            }
            """;
        var groups = EvGroups(source);

        var error = Assert.Single(
            SemanticAnalyzer.Analyze([lib, TrulicParser.Parse(source)]).Diagnostics,
            d => d.Severity == DiagnosticSeverity.Error && !IsOwedRow(d));

        Assert.Equal(DiagnosticCodes.DuplicateDeclaration, error.Code);
        Assert.Equal(
            $"a second group of union 'Ev' in shape 'Ledger', whose first is at {groups[0].Line}:{groups[0].Column}; "
                + "a block names a union's group once",
            error.Message);
        Assert.Equal(groups[1], (error.Location.Line, error.Location.Column));
    }

    /// <summary>
    /// A union's own block and the shape's block that decorates it are two
    /// blocks, each with its own <c>Apply</c> and <c>Replay</c> (#744, Q5):
    /// each names the union's group once, so the two groups are not one
    /// block's. An alias head is refused as such (TRULIC2004), so it never
    /// stands beside the union's own head as a second group.
    /// </summary>
    [Fact]
    public void AUnionsGroup_AndTheDecoratingShapesGroup_AreTwoBlocks_AndAnalyseClean()
    {
        Assert.Empty(Errors("""
            module Test.TwoBlocks

            union Ev {
              Captured
              Refunded
            }

            union Status {
              Draft
              Paid

              transitions {
                init Draft
                Pay: Draft => Paid
                Ev {
                  Captured: _ => Paid
                  Refunded: _ => unchanged
                }

                verify "union facts" {
                  [Ev.Captured] is Paid
                }
              }
            }

            shape Order {
              St: Status
              Total: Integer

              transitions on St {
                init { St: Draft, Total: 0 }
                Ev {
                  Captured: _ => with { Total: Total + 1 }
                  Refunded: _ => unchanged
                }

                verify "shape facts" {
                  [Ev.Captured] is { Total: 1 }
                }
              }
            }
            """));
    }

    [Fact]
    public void AnAliasHead_BesideTheUnionsHead_IsRefusedAsAnAlias_NotAsASecondGroup()
    {
        var source = Tally("SA", "type SA: Status").ReplaceOnce(
            "\n    SA {",
            "\n    Status {\n      Draft: _ => unchanged\n      Active: _ => unchanged\n    }\n    SA {");
        Assert.Contains("\n    Status {\n", source, StringComparison.Ordinal);

        var error = Assert.Single(Errors(source));

        Assert.Equal(DiagnosticCodes.TypeMismatch, error.Code);
        Assert.StartsWith("the fact group `SA` names an alias of union 'Status'", error.Message, StringComparison.Ordinal);
    }
}
