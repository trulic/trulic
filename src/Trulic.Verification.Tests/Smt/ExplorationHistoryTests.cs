using System.Numerics;
using Trulic.Compiler.Config;
using Trulic.Verification.ExplorationPolicy;
using Trulic.Verification.Smt;
using Xunit;
using static Trulic.Verification.Smt.ConjectureSampler;

namespace Trulic.Verification.Tests.Smt;

public sealed class ExplorationHistoryTests
{
    private static VerifyRun Parse(string source)
    {
        var run = VerifyRunner.RunParsed([ParsedSource.Parse("Shop.trulic", "module Test.Shop\n" + source)],
            null, null, null, null, default, execute: false);
        Assert.False(run.HasFailures, string.Join("\n", run.Diagnostics.Select(d => d.Message)));
        return run;
    }

    private static ExplorationCheck Explore(VerifyRun run, string owner, int budget = 50, bool claims = true) =>
        Assert.Single(ProjectExploration.RunProject(run, new("Test.Shop." + owner, budget, Engines: "both", Claims: claims), default));

    private const string Orders = """
        error E { Underpaid }
        union Status { Draft, Paid, Shipped }
        shape Order {
          Total: Integer
          Status: Status
          transitions on Status {
            init Draft
            Pay(amount: Integer): Draft => Paid
              check amount == Total rejects E.Underpaid
            Ship: Paid => Shipped
            verify "one" {
              Pay(Order.Small, 20) is { Status: Status.Paid }
              then Ship() is { Status: Status.Shipped }
              Pay(Order.Small, 19) rejects E.Underpaid
            }
          }
          example Small { Total: 20, Status: Status.Draft }
          example Large { Total: 40, Status: Status.Draft }
        }
        """;

    [Fact]
    public void UnderpayRetryDuplicateAndShipUseEachOrdersTotal()
    {
        var check = Explore(Parse(Orders), "Order", 128);
        var search = check.Search;
        Assert.Equal(128, search.Checked);
        Assert.Equal(366, search.Emitted);
        // The search for states runs on the evaluator alone.
        Assert.Equal(5, search.Executions - search.Emitted);
        Assert.All(search.Trials, t => Assert.Equal(ComparisonState.Agreement, t.Engines?.State));
        foreach (var (example, amount) in new[] { ("Small", 20), ("Large", 40) })
        {
            var route = Assert.Single(search.Trials, t =>
                t.Input.Values["entry"] is VariantValue { Variant: var name } && name == example &&
                t.Input.Values["steps"] is IReadOnlyList<object> steps &&
                steps.Select(s => s.ToString()).SequenceEqual([$"Pay({amount - 1})", $"Pay({amount})", $"Pay({amount})", "Ship"]));
            Assert.Equal([true, false, true, false], route.Rejections);
        }
    }

    [Fact]
    public void OnlyTheInitialStatusCanSupplyAnEntry()
    {
        var source = Orders.Replace("Total: 40, Status: Status.Draft", "Total: 40, Status: Status.Paid", StringComparison.Ordinal);
        var search = Explore(Parse(source), "Order").Search;
        Assert.Equal(SearchStop.Incomplete, search.Stop);
        Assert.Contains("example outside the initial state", search.Reason);
        Assert.All(search.Trials, t => Assert.Equal("Small", ((VariantValue)t.Input.Values["entry"]).Variant));
    }

    [Fact]
    public void AProtectedOrderHasNoDraft()
    {
        var source = "tag Secret redacts\n" + Orders.Replace("Total: Integer", "@Secret Total: Integer", StringComparison.Ordinal);
        var search = Explore(Parse(source), "Order").Search;
        Assert.True(search.Withheld);
        Assert.Null(search.HistoryDraft);
    }

    [Fact]
    public void ARejectedCreationCanRetryButCannotSupplyAState()
    {
        var check = Explore(Parse("""
            error E { Invalid }
            union Account {
              Open, Closed
              transitions {
                Start(n: Integer) {
                  init => Open when n >= 1
                  otherwise rejects E.Invalid
                }
                Close: Open => Closed
                verify "life" {
                  Start(1) == Open
                  Start(0) rejects E.Invalid
                  Close(Open) == Closed
                }
              }
            }
            """), "Account", 100);
        Assert.All(check.Search.Trials, t => Assert.Equal(ComparisonState.Agreement, t.Engines?.State));
        Assert.Contains(check.Search.Trials, t => t.Rejections is [true, false, false]);
        Assert.DoesNotContain(check.Search.Trials, t => t.Rejections is [true, ..]
            && t.Input.Values["steps"] is IReadOnlyList<object> steps && steps is [_, VariantValue { Variant: "Close" }, ..]);
    }

    [Fact]
    public void TheFirstFailureReplaysFromEntryAndReducesTheStepsAndArguments()
    {
        var run = Parse("""
            union Status { Draft, Paid, Shipped }
            shape Order {
              Total: Integer
              Status: Status
              transitions on Status {
                init Draft
                Pay: Draft => Paid
                Ship(n: Integer): Paid => Shipped
                  with { Total: Total * 2 + n }
                verify "one" { Pay(Order.Small) is { Status: Status.Paid } }
              }
              example Small { Total: 9223372036854775807, Status: Status.Draft }
            }
            """);
        var check = Explore(run, "Order");
        Assert.Equal(Finding.Defect, check.Finding);
        var original = Assert.Single(DocWorkEntries.Searches([check], new(Engines: "both"), 42)).OriginalHistory;
        Assert.Equal(["Draft", "Paid"], original.Select(step => step.Observation.Before));
        Assert.Equal(["Paid", null], original.Select(step => step.Observation.After));
        Assert.Null(original[0].Observation.Mismatch);
        Assert.NotNull(original[1].Observation.Mismatch);
        Assert.Equal(["Test.Shop.Order.Pay", "Test.Shop.Order.Ship"], original.Select(step => step.Site?.Target));
        var saved = Assert.IsType<ReplayRecord>(ReplayRecord.Capture(run, check, "both"));
        var longer = ReplayValue.Unpack(saved.Input);
        longer["steps"] = new object[]
        {
            new VariantValue("command", "Pay", []),
            new VariantValue("command", "Pay", []),
            new VariantValue("command", "Ship", [new BigInteger(91)]),
        };
        var replay = ProjectExploration.Replay(run, saved with { Input = ReplayValue.Pack(longer) }, default);
        Assert.Equal(Reproduction.Confirmed, replay.Status);
        Assert.Equal("entry = Order.Small, steps = [command.Pay, command.Ship(0)]", ReplayValue.Display(replay.Best!.Values));
        var input = ReplayValue.Unpack(saved.Input);
        input["steps"] = new object[] { new VariantValue("command", "Ship", [BigInteger.Zero]) };
        Assert.NotEqual(Reproduction.Confirmed, ProjectExploration.Replay(run, saved with { Input = ReplayValue.Pack(input) }, default).Status);
    }

    [Theory]
    [InlineData("")]
    [InlineData("emits Notice.Added(Moves)")]
    public void FactsFoldFromTheDeclaredInitialRecord(string events)
    {
        var check = Explore(Parse($$"""
            union Movement { In, Note }
            union Notice { Added(N: Integer) }
            shape Tally {
              Moves: Integer
              transitions {
                init { Moves: 0 }
                Movement {
                  In: _ => with { Moves: Moves + 1 } {{events}}
                  Note: _ => unchanged
                }
                verify "fold" { [Movement.In, Movement.Note] is { Moves: 1 } }
              }
            }
            """), "Tally");
        Assert.Equal(30, check.Search.Checked);
        Assert.Equal(98, check.Search.Executions);
        Assert.Equal(98, check.Search.Emitted);
        // The record is the whole state, so no state has a name to report.
        Assert.Null(check.Search.Reach);
        Assert.All(check.Search.Trials, t => Assert.Equal(ComparisonState.Agreement, t.Engines?.State));
    }

    [Fact]
    public void OriginalFailureKeepsTheEventsOfAFactWithoutChecks()
    {
        var check = Explore(Parse("""
            union Movement { In }
            union Notice { Added(N: Integer) }
            shape Tally {
              Moves: Integer
              transitions {
                init { Moves: 9223372036854775806 }
                Movement {
                  In: _ => with { Moves: Moves + 1 } emits Notice.Added(Moves)
                }
                verify "fold" { [Movement.In] is { Moves: 9223372036854775807 } }
              }
            }
            """), "Tally");
        var steps = Assert.Single(DocWorkEntries.Searches([check], new(Engines: "both"), 42)).OriginalHistory;
        Assert.Equal(2, steps.Count);
        Assert.Equal(["Added(9223372036854775806)"], steps[0].Observation.Events);
        Assert.Empty(steps[1].Observation.Events);
    }

    [Fact]
    public void TheUnionStartsAtInitAndComparesBothEvents()
    {
        var check = Explore(Parse("""
            union Notice { Added(N: Integer), Closed }
            union State {
              Open, Shut
              transitions {
                init Open
                Add(n: Integer): Open => Shut
                  emits Notice.Added(n)
                  emits Notice.Closed
                Reset: Shut => Open
                verify "add" { Add(Open, 2) == Shut emits [Notice.Added(2), Notice.Closed] }
              }
            }
            """), "State");
        Assert.Equal(50, check.Search.Checked);
        Assert.All(check.Search.Trials, t => Assert.Equal(ComparisonState.Agreement, t.Engines?.State));
    }

    [Fact]
    public void UnrelatedRedactionDoesNotHideTheOrdersReport()
    {
        var run = VerifyRunner.RunParsed([
            ParsedSource.Parse("Shop.trulic", "module Test.Shop\n" + Orders),
            ParsedSource.Parse("Secret.trulic", """
                module Test.Private
                tag Secret redacts
                @Secret
                const Pin: Integer = 3333
                """)], null, null, null, null, default, execute: false);
        var search = Explore(run, "Order").Search;
        Assert.False(search.Withheld);
        Assert.Equal("""
            Pay(Order.Small, 20) == ___
            then Pay(20) == ___
            then Ship() == ___
            """, search.HistoryDraft);
    }

    [Fact]
    public void AClaimWithAFixedSourceChecksOnlyThatState()
    {
        var run = Parse("""
            union Status {
              Open, Paid
              transitions {
                init Open
                Pay(n: Integer): Open => Paid
                verify "one" { Pay(Open, 2) == Paid }
                verify "wrong" forall (n) where n > 0 {
                  Pay(Open, n) == Open
                }
              }
            }
            """);
        var check = Explore(run, "Status");
        Assert.Equal(Finding.Violation, check.Finding);
    }

    [Theory]
    [InlineData("1", "", true)]
    [InlineData("2", "", false)]
    [InlineData("n + 9223372036854775807 - 9223372036854775807", "where n <= 0", false)]
    [InlineData("2", "where n + 9223372036854775807 > 0", false)]
    public void AFixedSourceIncludesThePayloadOfTheReachedState(string count, string filter, bool violation)
    {
        var run = Parse($$"""
            union Status {
              Open, Hold(Count: Integer), Done
              transitions {
                init Open
                Enter: Open => Hold(1)
                Leave(n: Integer): Hold => Done
                verify "one" {
                  Enter(Open) == Hold(1)
                  then Leave(1) == Done
                }
                verify "wrong" forall (n) {{filter}} {
                  Leave(Hold({{count}}), n) == Open
                }
              }
            }
            """);
        var check = Explore(run, "Status");
        Assert.Equal(violation ? Finding.Violation : (Finding?)null, check.Finding);
        Assert.DoesNotContain("unsupported", check.Search.Reason);
    }

    [Fact]
    public void ADefectInArgumentConstructionLeavesAGap()
    {
        var run = Parse("""
            error E { Invalid }
            type Half: Integer
              check value * 2 > 0 rejects E.Invalid
              verify "one" { (1) == 1 }
            union State {
              Open, Paid
              transitions {
                init Open
                Pay(n: Half): Open => Paid
                verify "one" { Pay(Open, 1) == Paid }
              }
            }
            """);
        var check = Explore(run, "State", 128);
        Assert.Equal(SearchStop.Incomplete, check.Search.Stop);
        Assert.Contains(check.Search.Trials, t => t.Lost);
        Assert.Null(check.Finding);
    }

    [Fact]
    public void ReplayKeepsClaimsOffWhenTheRunSkippedThem()
    {
        var run = Parse("""
            union Status {
              Open, Paid, Sent
              transitions {
                init Open
                Pay(n: Integer): Open => Paid
                Send(n: Integer) {
                  Paid => Sent when n + 9223372036854775807 + 1 >= 0
                  Paid => unchanged
                }
                verify "one" { Pay(Open, 1) == Paid }
                verify "wrong" forall (state, n) { Pay(state, n) == Open }
              }
            }
            """);
        var check = Explore(run, "Status", 128, claims: false);
        Assert.Equal(Finding.Defect, check.Finding);
        var saved = Assert.IsType<ReplayRecord>(ReplayRecord.Capture(run, check, "both"));
        Assert.Equal(Reproduction.Confirmed, ProjectExploration.Replay(run, saved, default).Status);
    }

    [Fact]
    public void TheClaimReceivesTheOptionStoredByAnEarlierStep()
    {
        var run = Parse("""
            union Status { Open, Closed }
            shape Ticket {
              Status: Status
              Last: Option<Integer>
              N: Integer
              transitions on Status {
                init Open
                Set(n: Integer): Open => unchanged
                  with { Last: Some(n) }
                Close: Open => Closed
                verify "one" {
                  Set(Ticket.A, 1) is { Last: Some(1) }
                  then Close() is { Status: Status.Closed }
                }
                verify "wrong" forall (state) where state.Last == Some(0) && state.Status == Status.Open {
                  Close(state) is { N: 2 }
                }
              }
              example A { Status: Status.Open, Last: None, N: 0 }
            }
            """);
        var check = Explore(run, "Ticket", 128);
        Assert.Equal(Finding.Violation, check.Finding);
        Assert.Equal("entry = Ticket.A, steps = [command.Set(0), command.Close]", ReplayValue.Display(check.Witness!.Input.Values));
    }

    [Fact]
    public void AClaimRunsOnTheReachedStateAndItsOwnArguments()
    {
        var run = Parse("""
            union Status {
              Open, Paid
              transitions {
                init Open
                Pay(n: Integer): Open => Paid
                verify "one" { Pay(Open, 2) == Paid }
                verify "wrong" forall (state, n) where n > 0 {
                  Pay(state, n) == Open
                }
              }
            }
            """);
        var check = Explore(run, "Status");
        Assert.Equal(Finding.Violation, check.Finding);
        Assert.Null(Explore(run, "Status", claims: false).Finding);
        var saved = Assert.IsType<ReplayRecord>(ReplayRecord.Capture(run, check, "both"));
        Assert.Equal(Reproduction.Confirmed, ProjectExploration.Replay(run, saved, default).Status);
    }
}
