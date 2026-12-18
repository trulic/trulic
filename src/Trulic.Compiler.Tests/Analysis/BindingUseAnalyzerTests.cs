using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>A binding that nothing reads, and a <c>let</c> that binds a name already in scope (ADR-0057).</summary>
public sealed class BindingUseAnalyzerTests
{
    private const string Status = """
        module Test.Use

        union OrderStatus {
          Draft
          Paid
          Closed(Reason: String)
        }

        """;

    private static Diagnostic[] All(string source) =>
        [.. SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics];

    private static string[] Reports(string source) =>
        [.. All(source).Select(d => $"{d.Code} {d.Severity} {d.Location.Line}:{d.Location.Column}+{d.Length} {d.Message}")];

    // A fix that writes a case keeps the match whole: here only because another arm takes `Closed`.
    [Fact]
    public void AMisspelledCase_IsAnError_ThatNamesTheCase_AndItsFixWritesIt_WhenTheMatchStaysWhole()
    {
        var source = Status + """
            pure IsPaid(s: OrderStatus): Boolean
              verify "paid" {
                (OrderStatus.Paid) == true
              }
            {
              return match s {
                Draft => false
                Closed(_) => false
                padi => true
              }
            }
            """;

        Assert.Equal(
            ["TRULIC2202 Error 16:5+4 `padi` is never read, so it matches every `OrderStatus`; did you mean the variant `Paid`? Write `_` to match any value"],
            Reports(source));
        var fix = Assert.Single(All(source)).Fix!;
        Assert.Equal("Write `Paid`", fix.Title);
        Assert.Equal((new SourceLocation(16, 5), new SourceLocation(16, 9), "Paid"),
            Assert.Single(fix.Changes) is var change ? (change.Start, change.End, change.Replacement) : default);
    }

    // Writing `Paid` would leave `Closed` with no arm, so neither report offers a fix.
    [Theory]
    [InlineData("padi", DiagnosticCodes.UnusedPatternBinder)]
    [InlineData("paid", DiagnosticCodes.BinderSpellsCase)]
    public void AFixThatWouldLeaveACaseWithNoArm_IsWithheld(string binder, string code)
    {
        var diagnostics = All(Status + $$"""
            pure IsPaid(s: OrderStatus): Boolean
              verify "paid" {
                (OrderStatus.Paid) == true
              }
            {
              return match s {
                Draft => false
                {{binder}} => true
              }
            }
            """);
        Assert.Equal([(code, (SourceFix?)null)], diagnostics.Select(d => (d.Code, d.Fix)));
    }

    [Fact]
    public void AnUnreadBinderWhereACaseCanStand_WithNoNearCase_IsAnError_WhoseFixWritesTheWildcard()
    {
        var source = Status + """
            pure IsDraft(s: OrderStatus): Boolean
              verify "draft" {
                (OrderStatus.Draft) == true
              }
            {
              return match s {
                Draft => true
                other => false
              }
            }
            """;

        Assert.Equal(
            ["TRULIC2202 Error 15:5+5 `other` is never read, so it matches every `OrderStatus`; write a case, or `_` to match any value"],
            Reports(source));
        Assert.Equal("Write `_`", Assert.Single(All(source)).Fix!.Title);
    }

    /// <summary>A binder after a case, or over a field that has no cases, cannot be a misspelled case.</summary>
    [Fact]
    public void AnUnreadBinderThatCannotBeACase_IsAWarning()
    {
        var source = Status + """
            pure Rank(s: OrderStatus): Integer
              verify "rank" {
                (OrderStatus.Paid) == 1
              }
            {
              return match s {
                Paid p => 1
                Closed(reason) => 2
                _ => 0
              }
            }
            """;

        Assert.Equal(
            [
                "TRULIC2203 Warning 14:10+1 `p` is never read; the pattern before it matches without a name, so remove `p`",
                "TRULIC2203 Warning 15:12+6 `reason` is never read; write `_` to match without a name",
            ],
            Reports(source));
    }

    [Fact]
    public void ABindingThatOnlyAnUnreadLetReads_IsUnreadToo()
    {
        Assert.Equal(
            [
                "TRULIC2204 Warning 3:20+1 `b` is read only by `c`, which has no effect; remove the parameter, or name it `_b` to keep it",
                "TRULIC2203 Warning 8:7+1 `c` is never read; remove the `let`, or name it `_c` to keep it",
            ],
            Reports("""
                module Test.Use

                pure F(a: Integer, b: Integer): Integer
                  verify "f" {
                    (a: 1, b: 2) == 1
                  }
                {
                  let c = b * 2
                  return a
                }
                """));
    }

    [Fact]
    public void ALetWhoseValueCanReject_KeepsItsReadsLive_AndItsWarningKeepsTheEffect()
    {
        Assert.Equal(
            ["TRULIC2203 Warning 23:7+1 `v` is never read; its value can reject or emit, so name it `_v` to keep its effect"],
            Reports("""
                module Test.Use

                error ParseFault {
                  Empty
                }

                pure Parse(s: String): Integer rejects ParseFault
                  check s != "" rejects ParseFault.Empty
                  verify "parse" {
                    ("a") == 1
                    ("") rejects ParseFault.Empty
                  }
                {
                  return 1
                }

                pure Check(s: String): Integer rejects ParseFault
                  verify "check" {
                    ("a") == 0
                    ("") rejects ParseFault.Empty
                  }
                {
                  let v = Parse(s)
                  return 0
                }
                """));
    }

    [Fact]
    public void ALetThatLandsOnACheckedType_KeepsItsReadsLive()
    {
        Assert.Equal(
            ["TRULIC2203 Warning 16:7+10 `validation` is never read; its value can reject or emit, so name it `_validation` to keep its effect"],
            Reports("""
                module Test.Use

                type Positive: Integer
                  check value > 0 rejects TooSmall("positive required")
                  verify "boundary" {
                    (0) rejects TooSmall
                    (1) == 1
                  }

                pure Check(n: Integer): Integer rejects Positive.TooSmall
                  verify "accept or reject" {
                    (1) == 1
                    (0) rejects Positive.TooSmall
                  }
                {
                  let validation: Positive = n
                  return 1
                }
                """));
    }

    [Fact]
    public void AParameterThatOnlyAForallClaimNames_IsUnread()
    {
        Assert.Equal(
            ["TRULIC2204 Warning 3:15+1 `n` is never read; remove the parameter, or name it `_n` to keep it"],
            Reports("""
                module Test.Use

                pure Constant(n: Integer): Integer
                  verify "example" {
                    (0) == 1
                  }
                  verify "law" forall (n: Integer) {
                    (n) == 1
                  }
                {
                  return 1
                }
                """));
    }

    [Fact]
    public void ABinderThatOnlyAnUnreadLetReads_IsAWarning_WithNoFix()
    {
        var diagnostics = All(Status + """
            pure IsDraft(s: OrderStatus): Boolean
              verify "draft" {
                (OrderStatus.Draft) == true
                (OrderStatus.Paid) == false
              }
            {
              match s {
                Paid => return false
                draf => {
                  let ignored = draf
                  return true
                }
              }
            }
            """);
        Assert.Equal(
            [
                "TRULIC2203 Warning 16:5+4 `draf` is read only by `ignored`, which has no effect; remove it with the `let` that reads it",
                "TRULIC2203 Warning 17:11+7 `ignored` is never read; remove the `let`, or name it `_ignored` to keep it",
            ],
            diagnostics.Select(d => $"{d.Code} {d.Severity} {d.Location.Line}:{d.Location.Column}+{d.Length} {d.Message}"));
        Assert.Null(diagnostics[0].Fix);
    }

    [Fact]
    public void ABinderAtTheTopOfAHandlingArm_IsAnError_OnlyNearACase_AndNeverAsksForTheWildcard()
    {
        Assert.Equal(
            [
                "TRULIC2077 Error 26:10+1 Match on 'OrderError' does not cover variant 'Empty'",
                "TRULIC2202 Error 27:5+5 `empyt` is never read, so it matches every `Integer`; did you mean the kind `Empty`? Name it `_empyt` to bind every success value",
                "TRULIC2203 Warning 41:5+1 `v` is never read; `_` here also takes the error kinds, so name it `_v` to bind every success value",
            ],
            Reports("""
                module Test.Use

                error OrderError {
                  Empty
                  NotFound
                }

                pure Parse(n: Integer): Integer rejects OrderError
                  check n != 0 rejects OrderError.Empty
                  check n != 1 rejects OrderError.NotFound
                  verify "parse" {
                    (2) == 2
                    (0) rejects OrderError.Empty
                    (1) rejects OrderError.NotFound
                  }
                {
                  return n
                }

                pure Handle(n: Integer): Integer
                  verify "handle" {
                    (2) == 0
                    (1) == -1
                  }
                {
                  return match Parse(n) {
                    empyt => 0
                    NotFound => -1
                  }
                }

                pure Keep(n: Integer): Integer
                  verify "keep" {
                    (2) == 1
                    (0) == 0
                  }
                {
                  return match Parse(n) {
                    Empty => 0
                    NotFound => -1
                    v => 1
                  }
                }
                """));
    }

    private const string Handling = """
        module Test.Use

        error OrderError {
          Empty
          NotFound
        }

        union OrderStatus {
          Draft
          Paid
        }

        pure Parse(n: Integer): Integer rejects OrderError
          check n != 0 rejects OrderError.Empty
          check n != 1 rejects OrderError.NotFound
          verify "parse" {
            (2) == 2
            (0) rejects OrderError.Empty
            (1) rejects OrderError.NotFound
          }
        {
          return n
        }

        """;

    // Each match decides its own arms: a handling match inside a plain one, or a plain one inside a handling one,
    // leaves the other's binders as they are.
    [Fact]
    public void ABinderIsJudgedByItsOwnMatch_WhenMatchesNest()
    {
        Assert.Equal(
            [
                "TRULIC2203 Warning 33:7+1 `m` is never read; `_` here also takes the error kinds, so name it `_m` to bind every success value",
                "TRULIC2202 Error 35:5+5 `other` is never read, so it matches every `OrderStatus`; write a case, or `_` to match any value",
                "TRULIC2202 Error 47:7+1 `x` is never read, so it matches every `OrderStatus`; write a case, or `_` to match any value",
                "TRULIC2203 Warning 50:5+1 `v` is never read; `_` here also takes the error kinds, so name it `_v` to bind every success value",
            ],
            Reports(Handling + """
                pure Plain(n: Integer, s: OrderStatus): Integer
                  verify "plain" {
                    (2, OrderStatus.Draft) == 0
                  }
                {
                  return match s {
                    Draft => match Parse(n) {
                      Empty => 0
                      NotFound => -1
                      m => 0
                    }
                    other => 7
                  }
                }

                pure Outer(n: Integer, s: OrderStatus): Integer
                  verify "outer" {
                    (2, OrderStatus.Draft) == 1
                  }
                {
                  return match Parse(n) {
                    Empty => match s {
                      Draft => 0
                      x => 5
                    }
                    NotFound => -1
                    v => 1
                  }
                }
                """));
    }

    [Fact]
    public void ALetOverAHandlingMatch_HasNoEffect()
    {
        Assert.Equal(
            [
                "TRULIC2204 Warning 24:14+1 `s` is read only by `v`, which has no effect; remove the parameter, or name it `_s` to keep it",
                "TRULIC2203 Warning 29:7+1 `v` is never read; remove the `let`, or name it `_v` to keep it",
                "TRULIC2203 Warning 32:5+1 `n` is read only by `v`, which has no effect; remove it with the `let` that reads it",
            ],
            Reports(Handling + """
                pure Handled(s: Integer): Integer
                  verify "handled" {
                    (2) == 0
                  }
                {
                  let v = match Parse(s) {
                    Empty => 0
                    NotFound => 1
                    n => n + 1
                  }
                  return 0
                }
                """));
    }

    // A call that reaches a `check` through another call can fail.
    [Fact]
    public void ALetOverACallThatReachesACheck_KeepsItsEffect()
    {
        Assert.Equal(
            ["TRULIC2203 Warning 30:7+7 `ignored` is never read; its value can reject or emit, so name it `_ignored` to keep its effect"],
            Reports("""
                module Test.Use

                error Fault { Empty }

                pure Require(n: Integer): Integer rejects Fault
                  check n != 0 rejects Fault.Empty
                  verify "require" {
                    (0) rejects Fault.Empty
                    (1) == 1
                  }
                {
                  return n
                }

                pure Wrap(n: Integer): Integer rejects Fault
                  verify "wrap" {
                    (0) rejects Fault.Empty
                    (1) == 1
                  }
                {
                  return Require(n)
                }

                pure F(n: Integer): Integer rejects Fault
                  verify "f" {
                    (0) rejects Fault.Empty
                    (1) == 1
                  }
                {
                  let ignored = Wrap(n)
                  return 1
                }
                """));
    }

    [Fact]
    public void ALetOverACallWhoseCheckThrows_KeepsItsEffect()
    {
        Assert.Equal(
            ["TRULIC2203 Warning 21:7+7 `ignored` is never read; its value can reject or emit, so name it `_ignored` to keep its effect"],
            Reports("""
                module Test.Use

                error Fault { Empty }

                pure Require(n: Integer): Integer rejects Fault
                  check n != 0 rejects Fault.Empty
                  verify "require" {
                    (0) rejects Fault.Empty
                    (1) == 1
                  }
                {
                  return n
                }

                pure F(n: Integer): Integer rejects Fault
                  verify "f" {
                    (0) rejects Fault.Empty
                    (1) == 1
                  }
                {
                  let ignored = Require(n)
                  return 1
                }
                """));
    }

    // A repeated `let` is an error of its own (ADR-0057 item 6), so an arm that cannot match does not hide it.
    [Fact]
    public void ALetInAnArmThatCannotMatch_IsStillARebinding()
    {
        Assert.Equal(
            [DiagnosticCodes.UnreachableMatchArm, DiagnosticCodes.RepeatedBinding],
            All("""
                module Test.Use

                pure F(n: Integer): Integer
                  verify "f" {
                    (1) == 1
                  }
                {
                  match n {
                    _ => return n
                    _ => {
                      let n = 0
                      return n
                    }
                  }
                }
                """).Select(d => d.Code));
    }

    // A name that an earlier arm takes, or that a handled kind spells, is no fix: the arm it writes is redundant or
    // names the kind.
    [Fact]
    public void ACaseThatAnEarlierArmOrAKindTakes_IsNoSuggestion()
    {
        Assert.Equal(
            ["TRULIC2203 Warning 27:5+5 `emtpy` is never read; `_` here also takes the error kinds, so name it `_emtpy` to bind every success value"],
            Reports("""
                module Test.Use

                error Fault { Empty }
                union State { Empty, Full }

                pure Read(n: Integer): State rejects Fault
                  check n != 0 rejects Fault.Empty
                  verify "read" {
                    (0) rejects Fault.Empty
                    (1) == State.Empty
                    (2) == State.Full
                  }
                {
                  if (n == 1) { return State.Empty }
                  return State.Full
                }

                pure Handle(n: Integer): Integer
                  verify "handle" {
                    (0) == 0
                    (1) == 1
                    (2) == 1
                  }
                {
                  return match Read(n) {
                    Empty => 0
                    emtpy => 1
                  }
                }
                """));
    }

    [Fact]
    public void ABinderThatEverySourceOfAListBinds_IsReportedOnce_AndItsFixWritesTheWildcardInEach()
    {
        var source = """
                module Test.Use

                union State {
                  A(Value: Integer)
                  B(Value: Integer)
                  Done

                  transitions {
                    Finish {
                      [A(n), B(n)] => Done
                    }

                    verify "finish" {
                      Finish(A(1)) == Done
                      Finish(B(1)) == Done
                    }
                  }
                }
                """;
        var warning = Assert.Single(All(source));
        Assert.Equal("TRULIC2203 Warning 10:10 `n` is never read; write `_` to match without a name",
            $"{warning.Code} {warning.Severity} {warning.Location.Line}:{warning.Location.Column} {warning.Message}");
        Assert.Equal(
            ["10:10-10:11 _", "10:16-10:17 _"],
            warning.Fix!.Changes.Select(c => $"{c.Start.Line}:{c.Start.Column}-{c.End.Line}:{c.End.Column} {c.Replacement}"));
    }

    // A read in an arm that cannot match never runs, so the binder is a catch-all; a fix would leave that read
    // undefined, so none is offered.
    [Fact]
    public void ABinderReadOnlyInAnArmThatCannotMatch_IsUnread_WithNoFix()
    {
        var diagnostics = All("""
            module Test.Use

            union State { Draft, Paid }

            pure Keep(s: State): Integer
              verify "keep" {
                (State.Draft) == 1
              }
            {
              return match s {
                padi => match 0 {
                  _ => 1
                  _ => padi == State.Paid ? 1 : 2
                }
              }
            }
            """);
        Assert.Equal(
            [
                "TRULIC2049 Warning 13:7",
                "TRULIC2202 Error 11:5 `padi` is read only in an arm that cannot match, so it matches every `State`; did you mean the variant `Paid`? Write `_` to match any value",
            ],
            diagnostics.Select(d => d.Code == DiagnosticCodes.UnreachableMatchArm
                ? $"{d.Code} {d.Severity} {d.Location.Line}:{d.Location.Column}"
                : $"{d.Code} {d.Severity} {d.Location.Line}:{d.Location.Column} {d.Message}"));
        Assert.Null(diagnostics[1].Fix);
    }

    [Fact]
    public void ASuggestedNameThatTheDeclarationSpells_GetsASuffix()
    {
        var warning = Assert.Single(All("""
            module Test.Use

            error Fault { Empty }

            pure Read(n: Integer): Integer rejects Fault
              check n != 0 rejects Fault.Empty
              verify "read" {
                (0) rejects Fault.Empty
                (2) == 2
              }
            {
              return n
            }

            pure Handle(n: Integer, _v: Integer): Integer
              verify "handle" {
                (0, 7) == 0
                (2, 7) == 7
              }
            {
              return match Read(n) {
                Empty => 0
                v => _v
              }
            }
            """), d => d.Code == DiagnosticCodes.UnusedBinding);
        Assert.Equal("`v` is never read; `_` here also takes the error kinds, so name it `_v2` to bind every success value", warning.Message);
        Assert.Equal("Write `_v2`", warning.Fix?.Title);
    }

    // Writing a case that an earlier pattern names can repeat that pattern, so no fix writes it; at the top of a
    // handling arm only a fresh `_name` matches the other success values.
    [Fact]
    public void ACaseThatAnEarlierArmTakes_IsNeverWrittenByAFix()
    {
        var diagnostics = All("""
            module Test.Use

            enum State { Draft, Paid }

            pure Name(s: State): Integer
              verify "draft" {
                (State.Draft) == 1
              }
            {
              return match s {
                Draft => 1
                darft => 2
              }
            }

            pure Spelled(s: State): Integer
              verify "draft" {
                (State.Draft) == 1
              }
            {
              return match s {
                Draft => 1
                draft => 2
              }
            }

            union Outcome {
              Wrap(Value: State)
              Other
            }

            pure Nested(o: Outcome): Integer
              verify "other" {
                (Outcome.Other) == 3
              }
            {
              return match o {
                Wrap(Draft) => 1
                Wrap(draft) => 2
                Other => 3
              }
            }

            pure Row(s: State): Integer
              verify "draft" {
                (State.Draft) == 1
              }
            {
              return table (s) {
                (Draft) => 1
                (draft) => 2
              }
            }

            error Fault { Empty }

            union Read { Draft, Paid }

            pure Load(n: Integer): Read rejects Fault
              check n != 0 rejects Fault.Empty
              verify "load" {
                (0) rejects Fault.Empty
                (1) == Read.Draft
                (2) == Read.Paid
              }
            {
              if (n == 1) { return Read.Draft }
              return Read.Paid
            }

            pure Handled(n: Integer): Integer
              verify "handled" {
                (0) == 3
                (1) == 1
                (2) == 2
              }
            {
              return match Load(n) {
                Draft => 1
                draft => 2
                Empty => 3
              }
            }
            """);
        Assert.Equal(
            [
                "TRULIC2202 Error 12:5 `darft` is never read, so it matches every `State`; write a case, or `_` to match any value | Write `_`",
                "TRULIC2190 Error 23:5 `draft` binds the value, so it matches every `State`; the member is `Draft`. An earlier arm takes `Draft`, so write `_` to match the rest, or rename `draft` to keep the binding. | ",
                "TRULIC2190 Error 39:10 `draft` binds the value, so it matches every `State`; the member is `Draft`. Write `Draft` to match the member, or rename `draft` to keep the binding. | ",
                "TRULIC2190 Error 51:6 `draft` binds the value, so it matches every `State`; the member is `Draft`. Write `Draft` to match the member, or rename `draft` to keep the binding. | ",
                "TRULIC2190 Error 80:5 `draft` binds the value, so it matches every `Read`; the variant is `Draft`. An earlier arm takes `Draft`, so name it `_draft` to bind the other success values. | ",
            ],
            diagnostics.Select(d => $"{d.Code} {d.Severity} {d.Location.Line}:{d.Location.Column} {d.Message} | {d.Fix?.Title}"));
    }

    // A handling match takes what its subject declares, not a rejection that escapes from what the subject calls.
    [Fact]
    public void AHandlingMatchOverACallThatEscapes_KeepsItsEffect()
    {
        Assert.Equal(
            [
                "TRULIC2203 Warning 42:7+7 `ignored` is never read; its value can reject or emit, so name it `_ignored` to keep its effect",
                "TRULIC2203 Warning 51:7+7 `ignored` is never read; its value can reject or emit, so name it `_ignored` to keep its effect",
                "TRULIC2190 Error 65:5+3 `one` binds the success value; the kind of `Fault` is `One`. An earlier arm takes `One`, so rename `one` to keep the binding.",
            ],
            Reports("""
                module Test.Use

                type Positive: Integer check value > 0 rejects NonPositive("Value must be positive")

                error Fault { One }

                pure Require(n: Integer): Positive
                  verify "require" {
                    (1) == 1
                  }
                {
                  return n
                }

                pure Inner(n: Integer): Integer rejects Fault
                  check n != 1 rejects Fault.One
                  verify "inner" {
                    (1) rejects Fault.One
                    (2) == 2
                  }
                {
                  return Require(n).Value
                }

                pure Mid(n: Integer): Integer
                  verify "mid" {
                    (1) == 0
                    (2) == 2
                  }
                {
                  return match Inner(n) {
                    One => 0
                    v => v
                  }
                }

                pure F(n: Integer): Integer
                  verify "f" {
                    (2) == 1
                  }
                {
                  let ignored = Mid(n)
                  return 1
                }

                pure G(n: Integer): Integer
                  verify "g" {
                    (2) == 1
                  }
                {
                  let ignored = match Inner(n) {
                    One => 0
                    v => v
                  }
                  return 1
                }

                pure H(n: Integer): Integer
                  verify "h" {
                    (2) == 0
                  }
                {
                  return match Inner(n) {
                    One => 0
                    one => 1
                  }
                }
                """));
    }

    // A function passes on only the rejections it declares, so a handling match over it takes them all.
    [Fact]
    public void AHandlingMatchOverACallThatPassesOnADeclaredRejection_HasNoEffect()
    {
        Assert.Equal(
            [
                "TRULIC2204 Warning 24:12+1 `m` is read only by `ignored`, which has no effect; remove the parameter, or name it `_m` to keep it",
                "TRULIC2203 Warning 29:7+7 `ignored` is never read; remove the `let`, or name it `_ignored` to keep it",
                "TRULIC2203 Warning 31:5+1 `v` is read only by `ignored`, which has no effect; remove it with the `let` that reads it",
            ],
            Reports("""
                module Test.Use

                error Fault { Bad }

                pure Inner(n: Integer): Integer rejects Fault
                  check n != 1 rejects Fault.Bad
                  verify "inner" {
                    (1) rejects Fault.Bad
                    (2) == 2
                  }
                {
                  return n
                }

                pure Mid(n: Integer): Integer rejects Fault
                  verify "mid" {
                    (1) rejects Fault.Bad
                    (2) == 3
                  }
                {
                  return Inner(n) + 1
                }

                pure Outer(m: Integer): Integer
                  verify "outer" {
                    (3) == 1
                  }
                {
                  let ignored = match Mid(m) {
                    Bad => 0
                    v => v
                  }
                  return 1
                }
                """));
    }

    // A `check` predicate runs on every call, so a throw from a call in it escapes a handling match.
    [Fact]
    public void ALetOverACallWhoseCheckCallsAnEscapingFunction_KeepsItsEffect()
    {
        Assert.Equal(
            [
                "TRULIC2203 Warning 30:7+7 `ignored` is never read; its value can reject or emit, so name it `_ignored` to keep its effect",
            ],
            Reports("""
                module Test.Use

                type Positive: Integer check value > 0 rejects NonPositive("Value must be positive")

                error Fault { One }

                pure Require(n: Integer): Positive
                  verify "require" {
                    (1) == 1
                  }
                {
                  return n
                }

                pure Inner(n: Integer): Integer rejects Fault
                  check Require(n).Value != 1 rejects Fault.One
                  verify "inner" {
                    (1) rejects Fault.One
                    (2) == 2
                  }
                {
                  return n
                }

                pure F(n: Integer): Integer
                  verify "f" {
                    (2) == 3
                  }
                {
                  let ignored = match Inner(n) {
                    One => 0
                    value => value
                  }
                  return 3
                }
                """));
    }

    // A landing rejects through the clause that takes it, and throws past one that does not.
    [Fact]
    public void ALandingEscapes_OnlyWhenTheRejectsClauseDoesNotTakeIt()
    {
        Assert.Equal(
            [
                "TRULIC2204 Warning 26:8+1 `n` is read only by `ignored`, which has no effect; remove the parameter, or name it `_n` to keep it",
                "TRULIC2203 Warning 31:7+7 `ignored` is never read; remove the `let`, or name it `_ignored` to keep it",
                "TRULIC2203 Warning 33:5+5 `value` is read only by `ignored`, which has no effect; remove it with the `let` that reads it",
                "TRULIC2203 Warning 43:7+7 `ignored` is never read; its value can reject or emit, so name it `_ignored` to keep its effect",
            ],
            Reports("""
                module Test.Use

                error Fault { Bad }

                type Positive: Integer check value > 0 rejects NonPositive("Value must be positive")

                pure Taken(n: Integer): Positive rejects Positive.NonPositive
                  verify "taken" {
                    (0) rejects Positive.NonPositive
                    (1) == 1
                  }
                {
                  return n
                }

                pure Thrown(n: Integer): Positive rejects Fault
                  check n != 5 rejects Fault.Bad
                  verify "thrown" {
                    (5) rejects Fault.Bad
                    (1) == 1
                  }
                {
                  return n
                }

                pure F(n: Integer): Integer
                  verify "f" {
                    (1) == 3
                  }
                {
                  let ignored = match Taken(n) {
                    Positive.NonPositive => 0
                    value => value.Value
                  }
                  return 3
                }

                pure G(n: Integer): Integer
                  verify "g" {
                    (1) == 3
                  }
                {
                  let ignored = match Thrown(n) {
                    Bad => 0
                    value => value.Value
                  }
                  return 3
                }
                """));
    }

    [Fact]
    public void ALetOverACallWhoseThrowIsInAnArmThatCannotMatch_HasNoEffect()
    {
        Assert.Equal(
            [
                "TRULIC2049 Warning 20:5+1 Match arm 2 is unreachable because arm 1 is a wildcard (_) that matches all values",
                "TRULIC2204 Warning 24:8+1 `n` is read only by `ignored`, which has no effect; remove the parameter, or name it `_n` to keep it",
                "TRULIC2203 Warning 29:7+7 `ignored` is never read; remove the `let`, or name it `_ignored` to keep it",
            ],
            Reports("""
                module Test.Use

                type Positive: Integer check value > 0 rejects NonPositive("Value must be positive")

                pure Require(n: Integer): Positive
                  verify "require" {
                    (1) == 1
                  }
                {
                  return n
                }

                pure Mid(n: Integer): Integer
                  verify "mid" {
                    (1) == 1
                  }
                {
                  return match n {
                    _ => n
                    _ => Require(n).Value
                  }
                }

                pure F(n: Integer): Integer
                  verify "f" {
                    (1) == 1
                  }
                {
                  let ignored = Mid(n)
                  return 1
                }
                """));
    }

    [Fact]
    public void AnEarlierSomeOrNone_KeepsTheFixFromRepeatingIt()
    {
        var diagnostics = All("""
            module Test.Use

            pure F(x: Option<Integer>): Integer
              verify "f" {
                (Some(1)) == 1
              }
            {
              return match x {
                Some(_) => 1
                smoe => 0
              }
            }

            pure G(x: Option<Integer>): Integer
              verify "g" {
                (None) == 0
              }
            {
              return match x {
                None => 0
                none => 1
              }
            }
            """);
        Assert.Equal(
            [
                "TRULIC2202 Error 10:5 `smoe` is never read, so it matches every `Option<Integer>`; write a case, or `_` to match any value | Write `_`",
                "TRULIC2190 Error 21:5 `none` binds the value, so it matches every `Option<Integer>`; the case is `None`. An earlier arm takes `None`, so write `_` to match the rest, or rename `none` to keep the binding. | ",
            ],
            diagnostics.Select(d => $"{d.Code} {d.Severity} {d.Location.Line}:{d.Location.Column} {d.Message} | {d.Fix?.Title}"));
    }

    // A function emits only through an `emit` or a call that can run; a constructor is no call to an emitter.
    [Fact]
    public void ALetOverACallWhoseEmitIsInAnArmThatCannotMatch_HasNoEffect()
    {
        Assert.Equal(
            [
                "TRULIC2049 Warning 21:5+1 Match arm 2 is unreachable because arm 1 is a wildcard (_) that matches all values",
                "TRULIC2203 Warning 62:7+6 `direct` is never read; remove the `let`, or name it `_direct` to keep it",
                "TRULIC2203 Warning 63:7+7 `relayed` is never read; remove the `let`, or name it `_relayed` to keep it",
                "TRULIC2203 Warning 64:7+4 `kept` is never read; its value can reject or emit, so name it `_kept` to keep its effect",
            ],
            Reports("""
                module Test.Use

                union Event {
                  Logged(Value: Integer)
                }

                union Answer {
                  Number(Value: Integer)
                }

                contextual Mid(n: Integer): Answer
                  using [Moment]
                  verify "mid" {
                    (1, Moment: "2026-01-20T12:00:00Z") == Answer.Number(1)
                  }
                {
                  match n {
                    _ => {
                      return Answer.Number(n)
                    }
                    _ => {
                      emit Event.Logged { Value: n }
                      return Answer.Number(2)
                    }
                  }
                }

                contextual Relay(n: Integer): Answer
                  using [Moment]
                  verify "relay" {
                    (1, Moment: "2026-01-20T12:00:00Z") == Answer.Number(1)
                  }
                {
                  return Mid(n)
                }

                contextual Live(n: Integer): Integer
                  using [Moment]
                  verify "live" {
                    (1, Moment: "2026-01-20T12:00:00Z") == 1
                  }
                {
                  emit Event.Logged { Value: n }
                  return n
                }

                contextual LiveRelay(n: Integer): Integer
                  using [Moment]
                  verify "live relay" {
                    (1, Moment: "2026-01-20T12:00:00Z") == 1
                  }
                {
                  return Live(n)
                }

                contextual F(n: Integer): Integer
                  using [Moment]
                  verify "f" {
                    (1, Moment: "2026-01-20T12:00:00Z") == 1
                  }
                {
                  let direct = Mid(n)
                  let relayed = Relay(n)
                  let kept = LiveRelay(n)
                  return 1
                }
                """));
    }

    // `Cases.Answer.Number` constructs a case, even where an import alias makes `Answer.Number` name a function.
    [Fact]
    public void ACaseConstruction_IsNoCallToAFunctionOfTheSameSpelling()
    {
        var diagnostics = SemanticAnalyzer.Analyze([
            TrulicParser.Parse("""
                module Test.Cases

                union Answer {
                  Number(Value: Integer)
                }
                """),
            TrulicParser.Parse("""
                module Test.Events

                error Fault { Zero }

                pure Number(n: Integer): Integer rejects Fault
                  check n != 0 rejects Fault.Zero
                  verify "checked" {
                    (2) == 2
                    (0) rejects Fault.Zero
                  }
                {
                  return n
                }
                """),
            TrulicParser.Parse("""
                module Test.Use

                import Test.Cases { Answer }
                import Test.Events as Answer

                pure Mid(n: Integer): Answer
                  verify "wraps" {
                    (0) == Cases.Answer.Number(0)
                  }
                {
                  return Cases.Answer.Number(n)
                }

                pure Caller(n: Integer): Integer
                  verify "caller" {
                    (0) == 1
                  }
                {
                  let ignored = Mid(n)
                  return 1
                }
                """),
        ]).Diagnostics;
        Assert.Equal(
            [
                "TRULIC2204 Warning 14:13 `n` is read only by `ignored`, which has no effect; remove the parameter, or name it `_n` to keep it",
                "TRULIC2203 Warning 19:7 `ignored` is never read; remove the `let`, or name it `_ignored` to keep it",
            ],
            diagnostics.Select(d => $"{d.Code} {d.Severity} {d.Location.Line}:{d.Location.Column} {d.Message}"));
    }

    // A head that is both an import spelling of a module and a type: `Answer.Number(n)` reads neither, whether or not
    // the function rejects, and whether the case has one field or is a type case.
    [Theory]
    [InlineData("union Answer {\n  Number(Value: Integer)\n}", "pure Number(n: Integer): Integer rejects Fault\n  check n != 0 rejects Fault.Zero\n  verify \"checked\" {\n    (2) == 2\n    (0) rejects Fault.Zero\n  }\n{\n  return n\n}")]
    [InlineData("union Answer {\n  Number(Value: Integer)\n}", "pure Number(n: Integer): Integer\n  verify \"plain\" { (2) == 2 }\n{\n  return n\n}")]
    [InlineData("type Number: Integer\n\nunion Answer(Number, String)", "pure Number(n: Integer): Integer\n  verify \"plain\" { (2) == 2 }\n{\n  return n\n}")]
    public void AHeadThatIsAnImportAndAType_HasTwoReadings(string cases, string function)
    {
        var diagnostics = SemanticAnalyzer.Analyze([
            TrulicParser.Parse("module Test.Cases\n\n" + cases + "\n"),
            TrulicParser.Parse("module Test.Events\n\nerror Fault { Zero }\n\n" + function + "\n"),
            TrulicParser.Parse("""
                module Test.Use

                import Test.Cases { Answer }
                import Test.Events as Answer

                pure Mid(n: Integer): Answer
                  verify "wraps" {
                    (0) == Answer.Number(0)
                  }
                {
                  return Answer.Number(n)
                }
                """),
        ]).Diagnostics;
        const string message = "'Answer.Number' has two readings: the case 'Number' of the type 'Answer', and the "
            + "function 'Number' of the module 'Test.Events', which 'Answer' names as an import spelling. Write "
            + "'Cases.Answer.Number' for the case or 'Test.Events.Number' for the function, or rename the import or the type.";
        Assert.Equal(
            [$"TRULIC2130 8:12 {message}", $"TRULIC2130 11:10 {message}"],
            diagnostics.Where(d => d.Code == DiagnosticCodes.ColorColorCallAmbiguity)
                .OrderBy(d => d.Location.Line)
                .Select(d => $"{d.Code} {d.Location.Line}:{d.Location.Column} {d.Message}"));
    }

    // The module's own name is a spelling of the module, so a type of that name gives a call two readings.
    [Fact]
    public void AModuleNameThatIsAlsoAType_HasTwoReadings()
    {
        var diagnostics = SemanticAnalyzer.Analyze([
            TrulicParser.Parse("""
                module Answer

                union Answer {
                  Number(Value: Integer)
                }

                pure Number(n: Integer): Integer
                  verify "number" { (2) == 2 }
                {
                  return n
                }

                pure Mid(n: Integer): Integer
                  verify "mid" { (2) == 2 }
                {
                  return Answer.Number(n)
                }
                """),
        ]).Diagnostics;
        Assert.Equal(
            ["TRULIC2130 16:10 'Answer.Number' has two readings: the case 'Number' of the type 'Answer', and the "
                + "function 'Number' of the module 'Answer', which is the module's own name. Write 'Answer.Answer.Number' "
                + "for the case or 'Number' for the function, or rename the module or the type."],
            diagnostics.Where(d => d.Code == DiagnosticCodes.ColorColorCallAmbiguity)
                .Select(d => $"{d.Code} {d.Location.Line}:{d.Location.Column} {d.Message}"));
    }

    // A spelling that is also a type would have two readings too, so the message offers the module's path.
    [Fact]
    public void TheSpellingThatTwoReadingsSuggest_IsNotAType()
    {
        var diagnostics = SemanticAnalyzer.Analyze([
            TrulicParser.Parse("module Test.Cases\n\nunion Answer {\n  Number(Value: Integer)\n}\n"),
            TrulicParser.Parse("""
                module Test.Events

                pure Number(n: Integer): Integer
                  verify "number" { (2) == 2 }
                {
                  return n
                }
                """),
            TrulicParser.Parse("""
                module Test.Use

                import Test.Cases { Answer }
                import Test.Events as Answer

                union Events {
                  Number(Value: Integer)
                }

                pure Mid(n: Integer): Integer
                  verify "calls" { (2) == 2 }
                {
                  return Answer.Number(n)
                }
                """),
        ]).Diagnostics;
        Assert.Equal(
            ["TRULIC2130 13:10 'Answer.Number' has two readings: the case 'Number' of the type 'Answer', and the "
                + "function 'Number' of the module 'Test.Events', which 'Answer' names as an import spelling. Write "
                + "'Cases.Answer.Number' for the case or 'Test.Events.Number' for the function, or rename the import "
                + "or the type."],
            diagnostics.Where(d => d.Code == DiagnosticCodes.ColorColorCallAmbiguity)
                .Select(d => $"{d.Code} {d.Location.Line}:{d.Location.Column} {d.Message}"));
    }

    // `Cases.Answer` spells the imported type `Answer` and the full path of the module `Cases.Answer`.
    [Fact]
    public void AQualifiedHeadThatIsAModuleAndAType_HasTwoReadings()
    {
        var diagnostics = SemanticAnalyzer.Analyze([
            TrulicParser.Parse("module Test.Cases\n\nunion Answer {\n  Number(Value: Integer)\n}\n"),
            TrulicParser.Parse("""
                module Cases.Answer

                pure Number(n: Integer): Integer
                  verify "number" { (2) == 2 }
                {
                  return n
                }
                """),
            TrulicParser.Parse("""
                module Test.Use

                import Test.Cases { Answer }
                import Cases.Answer as Other

                pure Mid(n: Integer): Answer
                  verify "calls" { (2) == Test.Cases.Answer.Number(2) }
                {
                  return Cases.Answer.Number(n)
                }
                """),
        ]).Diagnostics;
        Assert.Equal(
            ["TRULIC2130 9:10 'Cases.Answer.Number' has two readings: the case 'Number' of the type 'Cases.Answer', and "
                + "the function 'Number' of the module 'Cases.Answer', which 'Cases.Answer' names as an import spelling. "
                + "Write 'Test.Cases.Answer.Number' for the case or 'Other.Number' for the function, or rename the import "
                + "or the type."],
            diagnostics.Where(d => d.Code == DiagnosticCodes.ColorColorCallAmbiguity)
                .Select(d => $"{d.Code} {d.Location.Line}:{d.Location.Column} {d.Message}"));
    }

    // The import spelled `X` does not list `Fault`, so `X.Fault` names no type, and the message offers `Admitted`.
    [Fact]
    public void TheCaseSpellingThatTwoReadingsSuggest_IsAdmittedByItsImport()
    {
        var diagnostics = SemanticAnalyzer.Analyze([
            TrulicParser.Parse("module Test.VeryLongName\n\nerror Fault {\n  Bad(Value: Integer)\n}\n\nenum Other {\n  One\n}\n"),
            TrulicParser.Parse("""
                module Test.Functions

                pure Bad(n: Integer): Integer
                  verify "bad" { (2) == 2 }
                {
                  return n
                }
                """),
            TrulicParser.Parse("""
                module Test.Use

                import Test.VeryLongName as X { Other }
                import Test.VeryLongName as Admitted { Fault }
                import Test.Functions as Fault

                pure Pick(n: Integer): Integer rejects Fault
                  check n != 0 rejects Fault.Bad(n)
                  verify "rows" {
                    (1) == 1
                    (0) rejects Fault.Bad(0)
                  }
                {
                  return n
                }
                """),
        ]).Diagnostics;
        Assert.Equal(
            ["TRULIC2130 8:24 'Fault.Bad' has two readings: the case 'Bad' of the type 'Fault', and the function 'Bad' "
                + "of the module 'Test.Functions', which 'Fault' names as an import spelling. Write 'Admitted.Fault.Bad' "
                + "for the case or 'Test.Functions.Bad' for the function, or rename the import or the type."],
            diagnostics.Where(d => d.Code == DiagnosticCodes.ColorColorCallAmbiguity)
                .Select(d => $"{d.Code} {d.Location.Line}:{d.Location.Column} {d.Message}"));
    }

    // The import spelled `Ev` does not list `Number`, so `Ev.Number` names no function, and the message offers `Events`.
    [Fact]
    public void TheFunctionSpellingThatTwoReadingsSuggest_BringsTheFunction()
    {
        var diagnostics = SemanticAnalyzer.Analyze([
            TrulicParser.Parse("module Test.Cases\n\nunion Answer {\n  Number(Value: Integer)\n}\n"),
            TrulicParser.Parse("""
                module Test.Events

                pure Number(n: Integer): Integer
                  verify "number" { (2) == 2 }
                {
                  return n
                }

                pure Other(n: Integer): Integer
                  verify "other" { (2) == 2 }
                {
                  return n
                }
                """),
            TrulicParser.Parse("""
                module Test.Use

                import Test.Cases { Answer }
                import Test.Events as Ev { Other }
                import Test.Events as Answer

                pure Mid(n: Integer): Answer
                  verify "calls" { (2) == Cases.Answer.Number(2) }
                {
                  return Answer.Number(n)
                }
                """),
        ]).Diagnostics;
        Assert.Equal(
            ["TRULIC2130 10:10 'Answer.Number' has two readings: the case 'Number' of the type 'Answer', and the "
                + "function 'Number' of the module 'Test.Events', which 'Answer' names as an import spelling. Write "
                + "'Cases.Answer.Number' for the case or 'Test.Events.Number' for the function, or rename the import "
                + "or the type."],
            diagnostics.Where(d => d.Code == DiagnosticCodes.ColorColorCallAmbiguity)
                .Select(d => $"{d.Code} {d.Location.Line}:{d.Location.Column} {d.Message}"));
    }

    // `Cases` is also an enum with the member `Answer`, so `Cases.Answer.Number` reads that member.
    [Fact]
    public void TheCaseSpellingThatTwoReadingsSuggest_IsNotAMemberOfAType()
    {
        var diagnostics = SemanticAnalyzer.Analyze([
            TrulicParser.Parse("module Test.Cases\n\nunion Answer {\n  Number(Value: Integer)\n}\n"),
            TrulicParser.Parse("""
                module Test.Events

                pure Number(n: Integer): Integer
                  verify "number" { (2) == 2 }
                {
                  return n
                }
                """),
            TrulicParser.Parse("""
                module Test.Use

                import Test.Cases { Answer }
                import Test.Events as Answer

                enum Cases {
                  Answer
                }

                pure Mid(n: Integer): Answer
                  verify "calls" { (2) == Test.Cases.Answer.Number(2) }
                {
                  return Answer.Number(n)
                }
                """),
        ]).Diagnostics;
        Assert.Equal(
            ["TRULIC2130 13:10 'Answer.Number' has two readings: the case 'Number' of the type 'Answer', and the "
                + "function 'Number' of the module 'Test.Events', which 'Answer' names as an import spelling. Write "
                + "'Test.Cases.Answer.Number' for the case or 'Test.Events.Number' for the function, or rename the import "
                + "or the type."],
            diagnostics.Where(d => d.Code == DiagnosticCodes.ColorColorCallAmbiguity)
                .Select(d => $"{d.Code} {d.Location.Line}:{d.Location.Column} {d.Message}"));
    }

    // In the shape's check, the fields `Cases` and `Events` shadow those import spellings, so the message offers the paths.
    [Fact]
    public void TheSpellingsThatTwoReadingsSuggest_AreNotShadowedByAField()
    {
        var diagnostics = SemanticAnalyzer.Analyze([
            TrulicParser.Parse("module Lib.Cases\n\nunion Answer {\n  Number(Value: Integer)\n}\n"),
            TrulicParser.Parse("""
                module Lib.Events

                import Lib.Cases { Answer }

                pure Number(n: Integer): Answer
                  verify "number" { (2) == Answer.Number(2) }
                {
                  return Answer.Number(n)
                }
                """),
            TrulicParser.Parse("""
                module Use

                import Lib.Cases { Answer }
                import Lib.Events as Answer

                error Fault {
                  Bad
                }

                shape Item {
                  Cases: Integer
                  Events: Integer
                  check Answer.Number(Cases) == Lib.Cases.Answer.Number(Events) rejects Fault.Bad
                }
                """),
        ]).Diagnostics;
        Assert.Equal(
            ["TRULIC2130 13:9 'Answer.Number' has two readings: the case 'Number' of the type 'Answer', and the "
                + "function 'Number' of the module 'Lib.Events', which 'Answer' names as an import spelling. Write "
                + "'Lib.Cases.Answer.Number' for the case or 'Lib.Events.Number' for the function, or rename the import "
                + "or the type."],
            diagnostics.Where(d => d.Code == DiagnosticCodes.ColorColorCallAmbiguity)
                .Select(d => $"{d.Code} {d.Location.Line}:{d.Location.Column} {d.Message}"));
    }

    // `Cases.Variants` is an imported alias of `Answer`, not the holder of the cases, and also a module.
    [Fact]
    public void AnAliasNamedVariantsThatIsAlsoAModule_HasTwoReadings()
    {
        var diagnostics = SemanticAnalyzer.Analyze([
            TrulicParser.Parse("module Lib.Cases\n\nunion Answer {\n  Number(Value: Integer)\n}\n\ntype Variants: Answer\n"),
            TrulicParser.Parse("""
                module Cases.Variants

                import Lib.Cases { Answer }

                pure Number(_n: Integer): Answer
                  verify "function" { (2) == Answer.Number(10) }
                {
                  return Answer.Number(10)
                }
                """),
            TrulicParser.Parse("""
                module Use

                import Lib.Cases { Answer, Variants }
                import Cases.Variants as Functions

                pure Pick(n: Integer): Answer
                  verify "pick" { (2) == Lib.Cases.Answer.Number(2) }
                {
                  return Cases.Variants.Number(n)
                }
                """),
        ]).Diagnostics;
        Assert.Equal(
            ["TRULIC2130 9:10 'Cases.Variants.Number' has two readings: the case 'Number' of the type 'Cases.Variants', "
                + "and the function 'Number' of the module 'Cases.Variants', which 'Cases.Variants' names as an import "
                + "spelling. Write 'Cases.Answer.Number' for the case or 'Functions.Number' for the function, or rename "
                + "the import or the type."],
            diagnostics.Where(d => d.Code == DiagnosticCodes.ColorColorCallAmbiguity)
                .Select(d => $"{d.Code} {d.Location.Line}:{d.Location.Column} {d.Message}"));
    }

    // `Cases.Answer.Variants` spells the holder of the cases of `Answer`, and also the module of that name.
    [Fact]
    public void AHolderHeadThatIsAlsoAModule_HasTwoReadings()
    {
        var diagnostics = SemanticAnalyzer.Analyze([
            TrulicParser.Parse("module Test.Cases\n\nunion Answer {\n  Number(Value: Integer)\n}\n"),
            TrulicParser.Parse("""
                module Cases.Answer.Variants

                pure Number(n: Integer): Integer
                  verify "number" { (2) == 2 }
                {
                  return n
                }
                """),
            TrulicParser.Parse("""
                module Test.Use

                import Test.Cases { Answer }
                import Cases.Answer.Variants as Events

                pure Mid(n: Integer): Answer
                  verify "calls" { (2) == Answer.Number(2) }
                {
                  return Cases.Answer.Variants.Number(n)
                }
                """),
        ]).Diagnostics;
        Assert.Equal(
            ["TRULIC2130 9:10 'Cases.Answer.Variants.Number' has two readings: the case 'Number' of the type "
                + "'Cases.Answer', and the function 'Number' of the module 'Cases.Answer.Variants', which "
                + "'Cases.Answer.Variants' names as an import spelling. Write 'Cases.Answer.Number' for the case or "
                + "'Events.Number' for the function, or rename the import or the type."],
            diagnostics.Where(d => d.Code == DiagnosticCodes.ColorColorCallAmbiguity)
                .Select(d => $"{d.Code} {d.Location.Line}:{d.Location.Column} {d.Message}"));
    }

    // A case of a generic union takes `T` from the slot, so a spelling of the case alone may not compile.
    [Fact]
    public void TheMessageForAGenericUnion_SuggestsNoCaseSpelling()
    {
        var diagnostics = SemanticAnalyzer.Analyze([
            TrulicParser.Parse("module Test.Cases\n\nunion Inner<T> {\n  Number(Value: Option<T>)\n}\n"),
            TrulicParser.Parse("""
                module Test.Events

                pure Number(_value: Option<String>): Integer
                  verify "number" { (None) == 2 }
                {
                  return 2
                }
                """),
            TrulicParser.Parse("""
                module Test.Use

                import Test.Cases { Inner }
                import Test.Events as Answer

                type Answer: Inner<String>

                pure Mid(): Answer
                  verify "calls" { () == Inner<String>.Number(None) }
                {
                  let number = Answer.Number(None)
                  return number
                }
                """),
        ]).Diagnostics;
        Assert.Equal(
            ["TRULIC2130 11:16 'Answer.Number' has two readings: the case 'Number' of the type 'Answer', and the "
                + "function 'Number' of the module 'Test.Events', which 'Answer' names as an import spelling. Write "
                + "'Test.Events.Number' for the function, or rename the import or the type."],
            diagnostics.Where(d => d.Code == DiagnosticCodes.ColorColorCallAmbiguity)
                .Select(d => $"{d.Code} {d.Location.Line}:{d.Location.Column} {d.Message}"));
    }

    // `Answer` is a local alias of the imported `Inner`, and `Test.Cases` also declares a union `Answer`.
    [Fact]
    public void TheCaseSpellingThatTwoReadingsSuggest_NamesTheUnionOfTheCase()
    {
        var diagnostics = SemanticAnalyzer.Analyze([
            TrulicParser.Parse("module Test.Cases\n\nunion Inner {\n  Number(Value: Integer)\n}\n\nunion Answer {\n  Number(Value: Integer)\n}\n"),
            TrulicParser.Parse("""
                module Test.Events

                pure Number(n: Integer): Integer
                  verify "number" { (2) == 2 }
                {
                  return n
                }
                """),
            TrulicParser.Parse("""
                module Test.Use

                import Test.Cases { Inner }
                import Test.Events as Answer

                type Answer: Inner

                pure Mid(n: Integer): Answer
                  verify "calls" { (2) == Cases.Inner.Number(2) }
                {
                  return Answer.Number(n)
                }
                """),
        ]).Diagnostics;
        Assert.Equal(
            ["TRULIC2130 11:10 'Answer.Number' has two readings: the case 'Number' of the type 'Answer', and the "
                + "function 'Number' of the module 'Test.Events', which 'Answer' names as an import spelling. Write "
                + "'Cases.Inner.Number' for the case or 'Test.Events.Number' for the function, or rename the import "
                + "or the type."],
            diagnostics.Where(d => d.Code == DiagnosticCodes.ColorColorCallAmbiguity)
                .Select(d => $"{d.Code} {d.Location.Line}:{d.Location.Column} {d.Message}"));
    }

    // Two imports share the spelling `Answer`, and only one of them declares the function.
    [Fact]
    public void AHeadThatTwoImportsShare_HasTwoReadings()
    {
        var diagnostics = SemanticAnalyzer.Analyze([
            TrulicParser.Parse("module Test.Cases\n\nunion Answer {\n  Number(Value: Integer)\n}\n"),
            TrulicParser.Parse("""
                module One.Answer

                pure Number(n: Integer): Integer
                  verify "number" { (2) == 2 }
                {
                  return n
                }
                """),
            TrulicParser.Parse("module Two.Answer\n\nenum Other { A, B }\n"),
            TrulicParser.Parse("""
                module Test.Use

                import Test.Cases { Answer }
                import One.Answer
                import Two.Answer

                pure Mid(n: Integer): Integer
                  verify "calls" { (2) == 2 }
                {
                  return Answer.Number(n)
                }
                """),
        ]).Diagnostics;
        Assert.Equal(
            ["TRULIC2130 10:10 'Answer.Number' has two readings: the case 'Number' of the type 'Answer', and the "
                + "function 'Number' of the module 'One.Answer', which 'Answer' names as an import spelling. Write "
                + "'Cases.Answer.Number' for the case or 'One.Answer.Number' for the function, or rename the import "
                + "or the type."],
            diagnostics.Select(d => $"{d.Code} {d.Location.Line}:{d.Location.Column} {d.Message}"));
    }

    // The type cannot read these paths as a call with one argument (ADR-0013), so the function is the only reading.
    // Type arguments on the head name the type, and a `rejects` row names a rejection.
    [Theory]
    [InlineData("enum Answer { Number, Other }", "Mid(): Answer", "() == Answer.Number", "Answer.Number")]
    [InlineData("union Answer {\n  Number\n  Other(Value: Integer)\n}", "Mid(): Answer", "() == Answer.Number", "Answer.Number")]
    [InlineData("union Answer {\n  Number(A: Integer, B: Integer)\n}", "Mid(n: Integer): Integer", "(1) == 1", "Answer.Number(n)")]
    [InlineData("union Answer {\n  Pair(Value: Integer)\n}", "Mid(n: Integer): Integer", "(1) == 1", "Answer.Pair(n, true)")]
    [InlineData("error Answer {\n  Number(Value: Integer)\n}", "Mid(n: Integer): Integer rejects Answer\n  check n != 0 rejects Answer.Number { Value: n }", "(1) == 1\n    (0) rejects Answer.Number(0)", "n")]
    [InlineData("error Answer {\n  Number(Value: Integer)\n}", "Mid(n: Integer): Integer rejects Answer\n  check n != 0 rejects Answer.Number { Value: n }", "(1) == 1\n    (0) rejects (Answer.Number(0))", "n")]
    [InlineData("union Answer<T> {\n  Number(Value: T)\n}", "Mid(n: Integer): Answer<Integer>", "(2) == Answer<Integer>.Number(2)", "Answer<Integer>.Number(n)")]
    public void AHeadThatIsAnImportAndAType_HasOneReading_WhenTheTypeCannotTakeTheCall(
        string type, string signature, string row, string body)
    {
        var diagnostics = SemanticAnalyzer.Analyze([
            TrulicParser.Parse("module Test.Cases\n\n" + type + "\n"),
            TrulicParser.Parse("""
                module Test.Events

                pure Number(n: Integer): Integer
                  verify "number" { (2) == 2 }
                {
                  return n
                }

                pure Pair(a: Integer, b: Boolean): Integer
                  verify "pair" { (2, true) == 2 }
                {
                  return match b {
                    true => a
                    false => 0
                  }
                }
                """),
            TrulicParser.Parse($$"""
                module Test.Use

                import Test.Cases { Answer }
                import Test.Events as Answer

                pure {{signature}}
                  verify "one" { {{row}} }
                {
                  return {{body}}
                }
                """),
        ]).Diagnostics;
        Assert.Equal([], diagnostics.Select(d => $"{d.Code} {d.Location.Line}:{d.Location.Column} {d.Message}"));
    }

    [Fact]
    public void ALetOverACallInAnArmThatCannotMatch_HasNoEffect()
    {
        Assert.Equal(
            [
                "TRULIC2049 Warning 20:5+1 Match arm 2 is unreachable because arm 1 is a wildcard (_) that matches all values",
                "TRULIC2204 Warning 13:8+1 `n` is read only by `ignored`, which has no effect; remove the parameter, or name it `_n` to keep it",
                "TRULIC2203 Warning 18:7+7 `ignored` is never read; remove the `let`, or name it `_ignored` to keep it",
            ],
            Reports("""
                module Test.Use

                type Positive: Integer check value > 0 rejects NonPositive("Value must be positive")

                pure Require(n: Integer): Positive
                  verify "require" {
                    (1) == 1
                  }
                {
                  return n
                }

                pure F(n: Integer): Integer
                  verify "f" {
                    (1) == 1
                  }
                {
                  let ignored = match n {
                    _ => n
                    _ => Require(n).Value
                  }
                  return 1
                }
                """));
    }

    // A binder in an arm or a row that cannot match is not reported again, whatever the pattern around it.
    [Theory]
    [InlineData("match s {\n    _ => true\n    (other) => false\n  }", DiagnosticCodes.UnreachableMatchArm)]
    [InlineData("match s {\n    _ => true\n    _ => match s {\n      other => false\n    }\n  }", DiagnosticCodes.UnreachableMatchArm)]
    [InlineData("match s {\n    _ => true\n    draft => false\n  }", DiagnosticCodes.UnreachableMatchArm)]
    [InlineData("table (s) {\n    (_) => true\n    (padi) => false\n  }", DiagnosticCodes.UnreachableTableRow)]
    public void ABinderInAnArmThatCannotMatch_GetsOnlyTheReachabilityReport(string body, string code)
    {
        var diagnostics = All(Status + $$"""
            pure F(s: OrderStatus): Boolean
              verify "yes" {
                (OrderStatus.Draft) == true
              }
            {
              return {{body}}
            }
            """);
        Assert.Equal([code], diagnostics.Select(d => d.Code));
    }

    // A transition source or a fact head binds a payload; writing a case there is TRULIC1014.
    private static readonly string[] BindOnly =
    [
        """
        module Test.Use

        enum Detail { Low, High }

        union State {
          A(Value: Detail)
          B

          transitions {
            Finish {
              A(lwo) => B
            }

            verify "finish" {
              Finish(A(Detail.Low)) == B
            }
          }
        }
        """,
        """
        module Test.Use

        enum Detail { Low, High }

        union Ev {
          Tagged(Value: Detail)
        }

        union Status {
          Draft
          Paid
        }

        shape Order {
          Status: Status

          transitions on Status {
            init { Status: Draft }

            Ev {
              Tagged(lwo) {
                Draft => Paid
                _ => unchanged
              }
            }

            verify "rows" {
              [Ev.Tagged(Detail.Low)] is { Status: Paid }
            }
          }
        }
        """,
    ];

    [Theory]
    [InlineData(0, "11:9")]
    [InlineData(1, "21:14")]
    public void ABinderWhereNoCaseCanStand_IsAWarning_WhoseFixWritesTheWildcard(int source, string at)
    {
        var warning = Assert.Single(All(BindOnly[source]));
        Assert.Equal($"TRULIC2203 Warning {at} `lwo` is never read; write `_` to match without a name",
            $"{warning.Code} {warning.Severity} {warning.Location.Line}:{warning.Location.Column} {warning.Message}");
        Assert.Equal("Write `_`", warning.Fix?.Title);
    }

    [Fact]
    public void ANameThatStartsWithAnUnderscore_OptsOut()
    {
        Assert.Empty(Reports(Status + """
            pure F(s: OrderStatus, _unused: Integer): Integer
              verify "f" {
                (OrderStatus.Draft, 1) == 0
              }
            {
              let _kept = 1
              return match s {
                Closed(_reason) => 1
                _ => 0
              }
            }
            """));
    }

    [Theory]
    [InlineData("let n = n + 1", "`n` is already bound by the parameter `n`")]
    [InlineData("let m = n\n  let m = m + 1", "`m` is already bound by the `let` at 8:7")]
    [InlineData("let n = [1].sum(n => n)", "`n` is already bound by the parameter `n`")]
    public void ALetThatBindsANameInScope_IsAnError_ThatNamesTheEarlierBinding(string lets, string bound)
    {
        var source = $$"""
            module Test.Use

            pure F(n: Integer): Integer
              verify "f" {
                (1) == 2
              }
            {
              {{lets}}
              return n
            }
            """;

        var error = Assert.Single(All(source), d => d.Code == DiagnosticCodes.RepeatedBinding);
        Assert.Equal(DiagnosticSeverity.Error, error.Severity);
        Assert.Equal($"{bound}; a `let` cannot bind a name that is in scope, so give this value its own name", error.Message);
    }

    [Fact]
    public void ALetThatBindsAPatternsName_IsAnError_ThatNamesThePattern()
    {
        var error = Assert.Single(All(Status + """
            pure F(s: OrderStatus): Integer
              verify "f" {
                (OrderStatus.Closed("x")) == 1
              }
            {
              return match s {
                Closed(r) => {
                  let r = r.Length
                  return r
                }
                _ => 0
              }
            }
            """), d => d.Code == DiagnosticCodes.RepeatedBinding);
        Assert.Equal("`r` is already bound by the pattern at 14:12; a `let` cannot bind a name that is in scope, so give this value its own name", error.Message);
    }

    /// <summary>An arrow reads a fact head's binder, and a source's, as a parameter of its root; that read is the
    /// binder's.</summary>
    [Fact]
    public void ABinderThatAnArrowReads_IsRead()
    {
        Assert.Empty(Reports("""
            module Test.Use

            union Ev {
              Captured(Amount: Integer)
            }

            union Status {
              Draft
              Held(Amount: Integer)
              Authorized(Amount: Integer)
              Paid
            }

            shape Order {
              Status: Status
              Last: Integer

              transitions on Status {
                init { Status: Draft, Last: 0 }

                Release: Held(amount) => Paid with { Last: amount }
                Settle: [Held(n), Authorized { Amount: n }] => Paid with { Last: n }

                Ev {
                  Captured c {
                    Draft => Held(c.Amount)
                    _ => unchanged
                  }
                }

                verify "rows" {
                  [Ev.Captured(5)] is { Status: Held(5) }
                }
              }
            }
            """).Where(r => r.Contains("TRULIC22", System.StringComparison.Ordinal)));
    }

    // A fix that writes the case over a binder that the arm reads would leave the read undefined.
    [Theory]
    [InlineData("draft => draft == OrderStatus.Draft", null)]
    [InlineData("Paid => false\n    Closed(_) => false\n    draft => true", "Write `Draft`")]
    public void ABinderThatSpellsACase_IsAnError_WhoseFixWritesTheCase_OnlyWhenNothingReadsIt(string arms, string? fix)
    {
        var source = Status + $$"""
            pure IsDraft(s: OrderStatus): Boolean
              verify "draft" {
                (OrderStatus.Draft) == true
              }
            {
              return match s {
                {{arms}}
              }
            }
            """;

        var error = Assert.Single(All(source));
        Assert.Equal((DiagnosticCodes.BinderSpellsCase, DiagnosticSeverity.Error, 5),
            (error.Code, error.Severity, error.Length));
        Assert.Equal(fix, error.Fix?.Title);
    }
}
