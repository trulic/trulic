using Trulic.Compiler.Config;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Docs;
using Trulic.Verification.ExplorationPolicy;
using Trulic.Verification.Smt;
using Xunit;

namespace Trulic.Verification.Tests.Smt;

public sealed class ReachableStatesTests
{
    private static ExplorationCheck Explore(string source, string owner, string engines = "evaluator", int budget = 200)
    {
        var run = VerifyRunner.RunParsed([ParsedSource.Parse("Door.trulic", "module Door\n" + source)],
            null, null, null, null, default, execute: false);
        Assert.False(run.HasFailures, string.Join("\n", run.Diagnostics.Select(d => d.Message)));
        return Assert.Single(ProjectExploration.RunProject(run, new("Door." + owner, budget, Engines: engines), default));
    }

    // What the guide says about each state, one line for each.
    private static string[] States(ExplorationCheck check) =>
        [.. check.Search.Reach!.States.Select(state => $"{state.State}: {DocReach.Plain(state.Phrase())}")];

    private static string Summary(ExplorationCheck check) => DocReach.Plain(check.Search.Reach!.Summary());

    private const string Door = """
        union DoorState {
          Locked
          Open
        }
        error DoorError {
          NeedsBoth
        }

        """;

    private static string Lock(string first, string second, string open = "with { First: false, Second: false }") => Door + $$"""
        shape Clearing {
          State: DoorState
          First: Boolean
          Second: Boolean
          transitions on State {
            init { State: Locked, First: false, Second: false }
            ApproveFirst: Locked => unchanged
              with { {{first}} }
            ApproveSecond: Locked => unchanged
              with { {{second}} }
            Unlock: Locked => Open
              check First && Second rejects DoorError.NeedsBoth
            Relock: Open => Locked
              {{open}}
          }
        }
        """;

    [Theory]
    [InlineData("evaluator")]
    [InlineData("both")]
    public void AnApprovalThatClearsTheOtherKeepsTheDoorLocked(string engines)
    {
        var check = Explore(Lock("First: true, Second: false", "First: false, Second: true"), "Clearing", engines);

        Assert.Equal(["Locked: At the start", "Open: Cannot occur"], States(check));
        Assert.Equal("Trulic took every command and fact from every start until no new state appeared. It visited 3 distinct states in 12 steps.",
            Summary(check));
        var warning = Assert.Single(check.Diagnostics);
        Assert.Equal((DiagnosticCodes.StateCannotOccur, DiagnosticSeverity.Warning, 19), (warning.Code, warning.Severity, warning.Location.Line));
        Assert.Equal("State 'Open' in shape 'Clearing' cannot occur: no history from `init` enters it through 'Unlock'", warning.Message);
    }

    [Fact]
    public void TwoApprovalsThatStayOpenTheDoorByTheShortestHistory()
    {
        var check = Explore(Lock("First: true", "Second: true"), "Clearing");

        Assert.Equal(["Locked: At the start", "Open: After 3 steps: ApproveFirst → ApproveSecond → Unlock"], States(check));
        Assert.Equal(DocReachSearch.Complete, check.Search.Reach!.Search);
        Assert.Equal(SearchStop.Exhausted, check.Search.Stop);
        Assert.Empty(check.Diagnostics);
    }

    [Fact]
    public void AFactCanGrantTheApprovalThatNoCommandGrants()
    {
        static string Machine(string fact) => Door + $$"""
            union Notice {
              Approved
              Seen
            }
            shape Clearing {
              State: DoorState
              Ok: Boolean
              transitions on State {
                init { State: Locked, Ok: false }
                Unlock: Locked => Open
                  check Ok rejects DoorError.NeedsBoth
                Notice {
                  Approved: Locked => unchanged
                    with { Ok: {{fact}} }
                  Approved: Open => unchanged
                  Seen: _ => unchanged
                }
              }
            }
            """;

        Assert.Equal(["Locked: At the start", "Open: After 2 steps: Notice.Approved → Unlock"], States(Explore(Machine("true"), "Clearing")));
        Assert.Equal(["Locked: At the start", "Open: Cannot occur"], States(Explore(Machine("false"), "Clearing")));
    }

    [Fact]
    public void ACounterWithoutALimitStopsTheSearchAndRulesNoStateOut()
    {
        var check = Explore(Door + """
            shape Tries {
              State: DoorState
              Count: Integer
              transitions on State {
                init { State: Locked, Count: 0 }
                Try: Locked => unchanged
                  with { Count: Count + 1 }
                Unlock: Locked => Open
                  check Count < 0 rejects DoorError.NeedsBoth
              }
            }
            """, "Tries");

        Assert.Equal(["Locked: At the start", "Open: Not reached"], States(check));
        Assert.Equal("Trulic took every history of up to 10,000 steps. Longer histories are open: the search reached its limit of 20,000 steps.",
            Summary(check));
        Assert.Empty(check.Diagnostics);
    }

    [Fact]
    public void ASampleKeepsTheLongHistoryThatTheSearchFound()
    {
        var check = Explore(Door + """
            type Tally: Integer
              check value >= 0 && value <= 20 rejects DoorError.NeedsBoth
            shape Tries {
              State: DoorState
              Count: Tally
              transitions on State {
                init { State: Locked, Count: 0 }
                Try: Locked => unchanged
                  check Count.Value < 20 rejects DoorError.NeedsBoth
                  with { Count: Count.Value + 1 }
                Unlock: Locked => Open
                  check Count.Value == 20 rejects DoorError.NeedsBoth
              }
            }
            """, "Tries", "both");

        var open = check.Search.Reach!.States[1];
        Assert.Equal((DocReachAnswer.Occurs, 21, 21), (open.Answer, open.Steps, open.Route.Count));
        Assert.Equal("After 21 steps: Try → Try → Try → Try → Try → Try → … → Try → Try → Try → Try → Try → Unlock", DocReach.Plain(open.Phrase()));
    }

    private static string Payment(string finish, string pay = "with { Paid: amount }", string start = "{ State: Locked, Paid: 0, Due: 0, Note: \"\", Late: None }") => Door + $$"""
        shape Bill {
          State: DoorState
          Paid: Integer
          Due: Integer
          Note: String
          Late: Option<Integer>
          transitions on State {
            init {{start}}
            Pay(amount: Integer, due: Integer, note: String, late: Option<Integer>): Locked => unchanged
              {{pay}}
            Finish: Locked => Open
              {{finish}}
          }
        }
        """;

    private const string Large = """

        shape Tag {
          Text: String
        }
        union Mark {
          Text(Value: String)
          Blank
        }
        pure Large(n: Integer): Boolean {
          return n > 7411
          verify "small" { (1) == false }
        }
        """;

    private const string StoreAll = "with { Paid: amount, Due: due, Note: note, Late: late }";

    [Theory]
    [InlineData("")]
    [InlineData("check Late != None rejects DoorError.NeedsBoth")]
    public void AnInputThatNoRuleReadsLeavesTheSearchComplete(string finish)
    {
        var check = Explore(Payment(finish, StoreAll), "Bill");

        Assert.Equal((DocReachSearch.Complete, DocReachAnswer.Occurs), (check.Search.Reach!.Search, check.Search.Reach.Of("Open")));
        Assert.EndsWith("No rule read Pay.amount, Pay.due, Pay.note, Pay.late in these histories, so all values of each count as one.",
            Summary(check));
    }

    [Theory]
    [InlineData("check Paid == 7411 rejects DoorError.NeedsBoth", "Pay.amount")]
    [InlineData("check 7411 == Paid rejects DoorError.NeedsBoth", "Pay.amount")]
    [InlineData("check Paid > 7411 rejects DoorError.NeedsBoth", "Pay.amount")]
    [InlineData("check Paid + 1 == 7411 rejects DoorError.NeedsBoth", "Pay.amount")]
    [InlineData("check Paid == Due && Paid != 0 rejects DoorError.NeedsBoth", "Pay.due")]
    [InlineData("check Note == \"open sesame\" rejects DoorError.NeedsBoth", "Pay.note")]
    [InlineData("check \"open sesame\" == Note rejects DoorError.NeedsBoth", "Pay.note")]
    [InlineData("check Note.contains(\"sesame\") rejects DoorError.NeedsBoth", "Pay.note")]
    [InlineData("check Late == Some(7411) rejects DoorError.NeedsBoth", "Pay.late")]
    [InlineData("check [1, 7411].contains(Paid) rejects DoorError.NeedsBoth", "Pay.amount")]
    [InlineData("check Large(Paid) rejects DoorError.NeedsBoth", "Pay.amount")]
    [InlineData("check Some(Note) == Some(\"open sesame\") rejects DoorError.NeedsBoth", "Pay.note")]
    [InlineData("check [\"open sesame\"] == [Note] rejects DoorError.NeedsBoth", "Pay.note")]
    [InlineData("check Map { \"key\": \"open sesame\" } == Map { \"key\": Note } rejects DoorError.NeedsBoth", "Pay.note")]
    [InlineData("check Map { \"key\": \"open sesame\" }.map(e => e) == Map { \"key\": Note }.map(e => e) rejects DoorError.NeedsBoth", "Pay.note")]
    [InlineData("check Map { \"key\": \"open sesame\" }.map(e => e).FirstOrNone == Map { \"key\": Note }.map(e => e).FirstOrNone rejects DoorError.NeedsBoth", "Pay.note")]
    [InlineData("check Map { \"open sesame\": 1 }.containsKey(Note) rejects DoorError.NeedsBoth", "Pay.note")]
    [InlineData("check [\"open sesame\", Note].Distinct.Length == 1 rejects DoorError.NeedsBoth", "Pay.note")]
    [InlineData("check [\"open sesame\", Note].sort(n => n).FirstOrNone == Some(\"open sesame\") rejects DoorError.NeedsBoth", "Pay.note")]
    [InlineData("check Tag { Text: \"open sesame\" } == Tag { Text: Note } rejects DoorError.NeedsBoth", "Pay.note")]
    [InlineData("check Mark.Text(\"open sesame\") == Mark.Text(Note) rejects DoorError.NeedsBoth", "Pay.note")]
    [InlineData("check \"<\" + Note + \">\" == \"<open sesame>\" rejects DoorError.NeedsBoth", "Pay.note")]
    [InlineData("check match Paid { 7411 => true, _ => false } rejects DoorError.NeedsBoth", "Pay.amount")]
    public void AnInputThatARuleReadsNeverRulesAStateOut(string finish, string input)
    {
        var check = Explore(Payment(finish, StoreAll) + Large, "Bill");

        Assert.Equal($"Trulic took only some histories: a rule reads {input}, which has too many values to list.", Summary(check));
        Assert.NotEqual(DocReachAnswer.CannotOccur, check.Search.Reach!.Of("Open"));
        Assert.Empty(check.Diagnostics);
    }

    [Fact]
    public void ATimeThatARuleOnlyStoresCountsAsOneValue()
    {
        static string Machine(string clause) => Door + $$"""
            shape Clearing {
              State: DoorState
              At: Option<Instant>
              transitions on State {
                using [Moment]
                init { State: Locked, At: None }
                Unlock: Locked => Open
                  {{clause}}
              }
            }
            """;

        Assert.Equal("Trulic took every command and fact from every start until no new state appeared. It visited 2 distinct states in 2 steps."
            + " No rule read Moment in these histories, so all values of it count as one.", Summary(Explore(Machine("with { At: Some(Moment) }"), "Clearing")));
        Assert.Equal("Open: After 1 step: Unlock", States(Explore(Machine("with { At: Some(Moment) }"), "Clearing"))[1]);
        var read = Explore(Machine("check Moment > \"2999-01-01T00:00:00Z\" rejects DoorError.NeedsBoth"), "Clearing");
        Assert.Equal("Trulic took only some histories: a rule reads Moment, which has too many values to list.", Summary(read));
        Assert.Equal("Open: Not reached", States(read)[1]);
    }

    [Fact]
    public void AStateWithAPayloadIsOneStateOfTheGuide()
    {
        var check = Explore("""
            union Door {
              New
              Locked(Tries: Integer)
              Open(By: String)
              Broken
              transitions {
                init New
                Fit: New => Locked(0)
                Unlock(who: String): Locked => Open(who)
                Lock: Open => Locked(0)
                Break {
                  Locked(n) => Broken when n > 2
                  Locked => unchanged
                }
              }
            }
            """, "Door");
        Assert.Equal(["New: At the start", "Locked: After 1 step: Fit", "Open: After 2 steps: Fit → Unlock(\"\")", "Broken: Cannot occur"], States(check));
    }

    [Fact]
    public void AStateChoosesItsStartAmongEachRecordThatPassesItsChecks()
    {
        static string Machine(string check) => Door + $$"""
            shape Clearing {
              State: DoorState
              Left: Boolean
              Right: Boolean
              {{check}}
              transitions on State {
                init Locked
                Unlock: Locked => Open
                  check Left && Right rejects DoorError.NeedsBoth
              }
            }
            """;

        Assert.Equal(["Locked: At the start, Clearing { State: DoorState.Locked, Left: false, Right: false }",
            "Open: After 1 step from Clearing { State: DoorState.Locked, Left: true, Right: true }: Unlock"], States(Explore(Machine(""), "Clearing")));
        var none = States(Explore(Machine("check !(Left && Right) rejects DoorError.NeedsBoth"), "Clearing"));
        Assert.Equal("Open: Cannot occur", none[1]);
    }

    [Fact]
    public void AMachineWhoseStartsAllFailTheirCheckSaysSo()
    {
        var check = Explore(Door + """
            shape Clearing {
              State: DoorState
              Ok: Boolean
              check State != DoorState.Locked rejects DoorError.NeedsBoth
              transitions on State {
                init Locked
                Unlock: Locked => Open
              }
            }
            """, "Clearing");
        Assert.Equal("Trulic did not look for the states that can occur: no record in the start state passes its checks.", Summary(check));
        Assert.Empty(check.Diagnostics);
    }

    [Fact]
    public void AStartWhoseCheckReadsAnInputNamesTheInput()
    {
        var check = Explore(Door + """
            shape Clearing {
              State: DoorState
              Total: Integer
              check Total > 0 rejects DoorError.NeedsBoth
              transitions on State {
                init Locked
                Unlock: Locked => Open
              }
            }
            """, "Clearing");
        Assert.Equal("Trulic did not look for the states that can occur: a rule reads Clearing.Total, which has too many values to list.", Summary(check));
    }

    [Fact]
    public void AStartThatMatchesAnExampleUsesItsName()
    {
        var check = Explore(Door + """
            shape Clearing {
              State: DoorState
              Ok: Boolean
              Note: String
              transitions on State {
                init Locked
                Unlock: Locked => Open
                  check Ok rejects DoorError.NeedsBoth
              }
              example Approved { State: DoorState.Locked, Ok: true, Note: "ready" }
              example Shut { State: DoorState.Locked, Ok: false, Note: "" }
            }
            """, "Clearing");
        Assert.Equal("Open: After 1 step from Clearing.Approved: Unlock", States(check)[1]);
        Assert.EndsWith("No rule read Clearing.Note in these histories, so all values of it count as one.", Summary(check));
    }

    [Fact]
    public void ACreationArrowIsTheFirstStep()
    {
        var check = Explore("""
            error DoorError {
              Refused
            }
            union Account {
              Active
              Frozen
              Closed
              transitions {
                Start(ok: Boolean) {
                  init => Active when ok
                  otherwise rejects DoorError.Refused
                }
                Freeze(ok: Boolean): Active => Frozen
                  check ok && !ok rejects DoorError.Refused
                Close: Active => Closed
              }
            }
            """, "Account");
        Assert.Equal(["Active: After 1 step: Start(true)", "Frozen: Cannot occur", "Closed: After 2 steps: Start(true) → Close"], States(check));
    }

    [Fact]
    public void AMachineWithoutAnEntryIsNotSearched()
    {
        var check = Explore(Door + """
            shape Clearing {
              State: DoorState
              transitions on State {
                Unlock: Locked => Open
              }
            }
            """, "Clearing");
        Assert.Equal("Trulic did not look for the states that can occur: the machine declares no init.", Summary(check));
        Assert.Equal(["Locked: Not reached", "Open: Not reached"], States(check));
        Assert.Empty(check.Diagnostics);
    }

    [Fact]
    public void ARecordThatExtendsTheMachineOfItsUnionSaysWhyItIsNotSearched()
    {
        var check = Explore("""
            union Status {
              Asked
              Paid
              transitions {
                init Asked
                Pay: Asked => Paid
              }
            }
            shape Refund {
              State: Status
              transitions on State { }
            }
            """, "Refund");
        Assert.Equal("inherited commands", check.Search.Reason);
        Assert.Equal("Trulic did not look for the states that can occur: it does not take commands from another transitions block.", Summary(check));
    }

    [Fact]
    public void AProtectedMachineShowsNoHistoryAndNoCount()
    {
        var check = Explore("tag Secret redacts\n" + Lock("First: true", "Second: true").Replace("  First: Boolean", "  @Secret First: Boolean", StringComparison.Ordinal),
            "Clearing");
        Assert.Equal(["Locked: Occurs", "Open: Occurs"], States(check));
        Assert.Equal("Trulic took every command and fact from every start until no new state appeared.", Summary(check));
        Assert.All(check.Search.Reach!.States, state => Assert.Empty(state.Route));
    }

    [Fact]
    public void TwoFactsWithOneNameKeepTheirOwnValues()
    {
        var check = Explore(Door + """
            type Bit: Integer
              check value >= 0 && value <= 1 rejects DoorError.NeedsBoth
            union First {
              Set(Amount: Bit)
            }
            union Second {
              Set(Amount: Integer)
            }
            shape Clearing {
              State: DoorState
              Low: Boolean
              Ok: Boolean
              transitions on State {
                init { State: Locked, Low: false, Ok: false }
                First {
                  Set evt: _ => unchanged
                    with { Low: evt.Amount.Value == 1 }
                }
                Second {
                  Set evt: _ => unchanged
                    with { Ok: evt.Amount == 7411 }
                }
                Unlock: Locked => Open
                  check Ok rejects DoorError.NeedsBoth
              }
            }
            """, "Clearing");

        Assert.Equal("Trulic took only some histories: a rule reads Second.Set.Amount, which has too many values to list.", Summary(check));
        Assert.Equal("Open: Not reached", States(check)[1]);
        Assert.Empty(check.Diagnostics);
    }

    [Fact]
    public void AnInputIsOnlyCountedAsOneWhenItsOwnCheckAdmitsAValue()
    {
        var check = Explore(Door + """
            shape Pass {
              Note: String
              check ["magic"].contains(Note) rejects DoorError.NeedsBoth
            }
            shape Clearing {
              State: DoorState
              transitions on State {
                init { State: Locked }
                Unlock(pass: Pass): Locked => Open
              }
            }
            """, "Clearing");

        Assert.Equal("""Open: After 1 step: Unlock(Pass { Note: "magic" })""", States(check)[1]);
        Assert.EndsWith("No rule read Unlock.pass in these histories, so all values of it count as one.", Summary(check));
    }

    [Fact]
    public void AStartIsOnlyLeftOutWhenItsOwnCheckRefusesEachValue()
    {
        var check = Explore(Door + """
            shape Clearing {
              State: DoorState
              Ok: Boolean
              Note: String
              check !Ok || ["magic"].contains(Note) rejects DoorError.NeedsBoth
              transitions on State {
                init Locked
                Unlock: Locked => Open
                  check Ok rejects DoorError.NeedsBoth
              }
            }
            """, "Clearing");

        Assert.Equal("Trulic took only some histories: a rule reads Clearing.Note, which has too many values to list.", Summary(check));
        Assert.Equal("Open: Not reached", States(check)[1]);
        Assert.Empty(check.Diagnostics);
    }

    [Fact]
    public void AListWithoutALimitStopsTheSearchBeforeItsStatesOrReplaysAreLarge()
    {
        var check = Explore(Door + """
            shape Tries {
              State: DoorState
              Log: List<Boolean>
              transitions on State {
                init { State: Locked, Log: [] }
                Try: Locked => unchanged
                  with { Log: Log.add(true) }
                Unlock: Locked => Open
                  check Log.sum((held) => held ? 1 : 0) < 0 rejects DoorError.NeedsBoth
              }
            }
            """, "Tries");

        Assert.Equal((DocReachSearch.Bounded, DocReachAnswer.NotReached), (check.Search.Reach!.Search, check.Search.Reach.Of("Open")));
        Assert.InRange(check.Search.Reach.CompleteSteps!.Value, 500, 3_000);
        // The rule takes one more turn for each item. That is no new path, so the search repeats few histories.
        Assert.InRange(check.Search.Executions, 1_000, 10_000);
        Assert.EndsWith("Longer histories are open: the search reached its limit, because the steps, the inputs or the states of this machine are large.", Summary(check));
    }

    [Fact]
    public void ALimitBeforeTheFirstFullStepIsTheReasonForTheSample()
    {
        static string Command(string name, int code) => $$"""
                {{name}}(code: Code): Locked => Open
                  check code.Value == {{code}} rejects DoorError.NeedsBoth
            """;
        var check = Explore(Door + $$"""
            type Code: Integer
              check value >= 0 && value <= 6999 rejects DoorError.NeedsBoth
            shape Clearing {
              State: DoorState
              transitions on State {
                init { State: Locked }
            {{Command("A", 1)}}
            {{Command("B", 2)}}
            {{Command("C", 3)}}
              }
            }
            """, "Clearing");

        Assert.Equal("Trulic took only some histories: the search reached its limit of 20,000 steps.", Summary(check));
        Assert.Equal("Open: After 1 step: A(1)", States(check)[1]);
    }

    [Fact]
    public void AFaultOnTheBranchesOfASuccessfulStepIsADefect()
    {
        var check = Explore(Door + """
            shape Tries {
              State: DoorState
              Log: List<Boolean>
              Total: Integer
              transitions on State {
                init { State: Locked, Log: [], Total: 0 }
                Try: Locked => unchanged
                  check Log.Length < 4 rejects DoorError.NeedsBoth
                  with { Log: Log.add(true) }
                Unlock: Locked => Open
                  with { Total: Log.sum((held) => held ? 1 : 0) * 5000000000000000000 }
              }
            }
            """, "Tries");

        Assert.Equal(Finding.Defect, check.Finding);
        Assert.Equal("ArithmeticOverflow", ProjectExploration.Failure(check.Witness!));
    }

    [Fact]
    public void AFaultInTheStartIsADefectAndEndsTheSearch()
    {
        var check = Explore(Door + """
            shape Clearing {
              State: DoorState
              Count: Integer
              transitions on State {
                init { State: Locked, Count: [5000000000000000000, 5000000000000000000].sum((each) => each) }
                Unlock: Locked => Open
              }
            }
            """, "Clearing");

        Assert.Equal(Finding.Defect, check.Finding);
        Assert.Equal("ArithmeticOverflow", ProjectExploration.Failure(check.Witness!));
        Assert.Equal("Trulic did not look for the states that can occur: the start state could not be built.", Summary(check));
        Assert.Empty(check.Diagnostics);
    }

    [Fact]
    public void AHistoryThatCannotRunAgainRulesNoStateOut()
    {
        var check = Explore(Door + """
            enum Key { Card, Pin }
            shape Inner { Key: Key }
            shape Middle { Inner: Inner }
            shape Outer { Middle: Middle }
            shape Box { Outer: Outer }
            shape Clearing {
              State: DoorState
              Box: Box
              transitions on State {
                init { State: Locked, Box: Box { Outer: Outer { Middle: Middle { Inner: Inner { Key: Key.Card } } } } }
                Set(box: Box): Locked => unchanged
                  with { Box: box }
                Unlock: Locked => Open
                  check Box.Outer.Middle.Inner.Key == Key.Pin rejects DoorError.NeedsBoth
              }
            }
            """, "Clearing");

        Assert.Equal("Trulic took only some histories: it could not repeat a history with the same result.", Summary(check));
        Assert.Equal(["Locked: At the start", "Open: Not reached"], States(check));
    }

    [Fact]
    public void ATooLargeNumberOfStartsIsTheReasonForNoSearch()
    {
        var check = Explore(Door + $$"""
            shape Clearing {
              State: DoorState
              {{string.Join("\n  ", Enumerable.Range(1, 14).Select(i => $"Key{i}: Boolean"))}}
              transitions on State {
                init Locked
                Unlock: Locked => Open
              }
            }
            """, "Clearing");

        Assert.Equal("Trulic did not look for the states that can occur: Clearing has more than 10,000 combinations of values.", Summary(check));
    }

    [Fact]
    public void OneStoredValueComparedWithItselfIsStillRead()
    {
        // Two calls can store different values, so `First < Second` can hold.
        var check = Explore(Door + """
            type Num: Integer
              check value >= 0 rejects DoorError.NeedsBoth
            shape Pair {
              State: DoorState
              First: Option<Num>
              Second: Option<Num>
              transitions on State {
                init { State: Locked, First: None, Second: None }
                Set(n: Num): Locked => unchanged
                  with { First: Some(n), Second: First }
                Unlock: Locked => Open
                  check Second != None && First < Second rejects DoorError.NeedsBoth
              }
            }
            """, "Pair");

        Assert.Equal("Trulic took only some histories: a rule reads Set.n, which has too many values to list.", Summary(check));
        Assert.DoesNotContain(States(check), state => state.Contains("cannot occur", StringComparison.OrdinalIgnoreCase));
    }
}
