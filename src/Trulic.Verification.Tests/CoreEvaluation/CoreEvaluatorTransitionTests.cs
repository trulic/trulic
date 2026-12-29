using System;
using System.Linq;
using Trulic.Verification.Internal;
using Xunit;
using Xunit.Abstractions;

namespace Trulic.Verification.Tests.CoreEvaluation;

/// <summary>The evaluator against the emitted C# over transitions and facts the repository's own rows do not reach: a
/// creation whose guard fails into <c>otherwise</c>, a state field moved with an update its owner checks again, a
/// capability the run gives, a fact that rejects mid-replay, and rows that fail.</summary>
public sealed class CoreEvaluatorTransitionTests(ITestOutputHelper output)
{
    [Theory]
    [InlineData("x == 0 ? E.Bad : E.Worse")]
    [InlineData("match x { 0 => E.Bad, _ => E.Worse }")]
    [InlineData("match (x, x) { (0, _) => E.Bad, (_, _) => E.Worse }")]
    public void ConditionalRejection_SelectsTheSameCaseAsEmittedCode(string rejection)
    {
        var source = $$"""
            module Test.Clause
            error E { Bad, Worse }
            union Light { Off, On }
            shape Lamp {
              State: Light
              transitions on State {
                Go(x: Integer): Off => On check x > 0 rejects {{rejection}}
                verify "checks" {
                  Go(Lamp { State: Light.Off }, 1) is { State: Light.On }
                  Go(Lamp { State: Light.Off }, 0) rejects E.Bad
                  Go(Lamp { State: Light.Off }, -1) rejects E.Worse
                  Go(Lamp { State: Light.On }, -1) rejects NotAllowed
                }
              }
            }
            """;
        var (modules, paths) = CoreEvaluatorDifferentialTests.Analyze([("lamp.trulic", source)]);
        var comparison = CoreEvaluatorParity.Compare(modules, paths, config: null);
        Assert.True(comparison.Ran && comparison.Compared == 4, comparison.Report);
        Assert.Empty(comparison.Mismatches);
        Assert.Empty(comparison.Refusals);
        var evaluator = Trulic.Compiler.CoreIr.Evaluation.CoreEvaluator.Build(modules, paths, config: null);
        var rows = CoreEvaluatorParity.Run(evaluator, filter: null, default);
        Assert.Equal(4, rows.Count);
        Assert.All(rows, row => Assert.Equal(VerificationState.Verified, row.Result!.State));
    }

    [Theory]
    [InlineData("Pick(x)")]
    [InlineData("x < -5 ? E.Worse : Pick(x)")]
    public void FunctionCallRejection_SelectsTheSameCaseAsEmittedCode(string rejection)
    {
        var source = $$"""
            module Test.Clause
            error E { Bad, Worse }
            pure Pick(x: Integer): E
            {
              return x == 0 ? E.Bad : E.Worse

              verify "errors" {
                (0) == E.Bad
                (-1) == E.Worse
              }
            }
            union Light { Off, On }
            shape Lamp {
              State: Light
              transitions on State {
                Go(x: Integer): Off => On check x > 0 rejects {{rejection}}
                verify "checks" {
                  Go(Lamp { State: Light.Off }, 1) is { State: Light.On }
                  Go(Lamp { State: Light.Off }, 0) rejects E.Bad
                  Go(Lamp { State: Light.Off }, -1) rejects E.Worse
                  Go(Lamp { State: Light.On }, -1) rejects NotAllowed
                }
              }
            }
            """;
        var (modules, paths) = CoreEvaluatorDifferentialTests.Analyze([("lamp.trulic", source)]);
        var comparison = CoreEvaluatorParity.Compare(modules, paths, config: null);
        Assert.True(comparison.Ran && comparison.Compared == 6, comparison.Report);
        Assert.Empty(comparison.Mismatches);
        Assert.Empty(comparison.Refusals);
        var evaluator = Trulic.Compiler.CoreIr.Evaluation.CoreEvaluator.Build(modules, paths, config: null);
        var rows = CoreEvaluatorParity.Run(evaluator, filter: null, default);
        Assert.Equal(6, rows.Count);
        Assert.All(rows, row => Assert.Equal(VerificationState.Verified, row.Result!.State));
    }

    [Theory]
    [InlineData("""
        module Test.Union
        union Status {
          Draft
          Paid
          Sent
          transitions {
            init Draft
            Pay(amount: Integer): Draft => Paid
            Pay(note: String): Paid => Sent
            verify "pay" {
              Pay(Draft, 3) == Paid
              Pay(Paid, "a") == Sent
              Pay(Draft, "a") rejects NotAllowed
              Pay(Paid, 3) rejects NotAllowed
              Pay(Draft, 3) == Paid
                then Pay("a") == Sent
            }
          }
        }
        """)]
    [InlineData("""
        module Test.Entity
        union Status {
          Draft
          Paid
          Sent
        }
        entity Invoice {
          Id: String
          Status: Status
          Total: Decimal
          transitions on Status {
            init Draft
            Pay(amount: Decimal): Draft => Paid with { Total: amount }
            Pay(note: String): Paid => Sent
            verify "pay" {
              Pay(Invoice { Id: "1", Status: Status.Draft, Total: 0 }, 3) is { Status: Status.Paid, Total: 3 }
              Pay(Invoice { Id: "1", Status: Status.Paid, Total: 0 }, "a") is { Status: Status.Sent }
              Pay(Invoice { Id: "1", Status: Status.Draft, Total: 0 }, "a") rejects NotAllowed
              Pay(Invoice { Id: "1", Status: Status.Paid, Total: 0 }, 3) rejects NotAllowed
              Pay(Invoice { Id: "1", Status: Status.Draft, Total: 0 }, 3) is { Status: Status.Paid }
                then Pay("a") is { Status: Status.Sent, Total: 3 }
            }
          }
        }
        """)]
    public void ARowCallsTheOverloadThatItsInputsFit(string source)
    {
        var (modules, paths) = CoreEvaluatorDifferentialTests.Analyze([("orders.trulic", source)]);
        var comparison = CoreEvaluatorParity.Compare(modules, paths, config: null);
        Assert.True(comparison.Ran && comparison.Compared == 6, comparison.Report);
        Assert.Empty(comparison.Mismatches);
        Assert.Empty(comparison.Refusals);
        var evaluator = Trulic.Compiler.CoreIr.Evaluation.CoreEvaluator.Build(modules, paths, config: null);
        var rows = CoreEvaluatorParity.Run(evaluator, filter: null, default);
        Assert.Equal(6, rows.Count);
        Assert.All(rows, row => Assert.Equal(VerificationState.Verified, row.Result!.State));
    }

    internal const string Fixture = """
        module Probe.Transitions

        error OpenError {
          TooSmall
          Over(Limit: Integer)
        }

        union Account {
          Open
          Frozen
          Closed

          transitions {
            Start(deposit: Integer) {
              init => Open when deposit >= 10
              otherwise rejects OpenError.TooSmall
            }
            Freeze: Open => Frozen
            Close: [Open, Frozen] => Closed

            verify "life" {
              Start(10) == Open
              Start(5) rejects OpenError.TooSmall
              Freeze(Open) == Frozen
              Close(Frozen) == Closed
              Close(Closed) rejects NotAllowed
              Freeze(Frozen) == Frozen
              Start(10) == Closed
            }
          }
        }

        union TicketStatus {
          Waiting
          Taken(Owner: String)
          Finished
        }

        entity Ticket {
          Id: String
          Count: Integer
          Status: TicketStatus
          Seen: Option<Instant>

          check Count <= 5 rejects OpenError.Over { Limit: 5 }

          transitions on Status {
            using [Moment]

            Take(owner: String): Waiting => Taken(owner)
              check Count < 3 rejects OpenError.Over { Limit: 3 }
              with { Count: Count + 1, Seen: Some(Moment) }

            Finish: Taken => Finished
              with { Count: Count + 4 }

            verify "taking" {
              Take(Ticket { Id: "t-1", Count: 0, Status: TicketStatus.Waiting, Seen: None }, "ann") is { Status: TicketStatus.Taken("ann"), Count: 1 }
              Take(Ticket { Id: "t-1", Count: 3, Status: TicketStatus.Waiting, Seen: None }, "ann") rejects OpenError.Over
              Finish(Ticket { Id: "t-1", Count: 0, Status: TicketStatus.Waiting, Seen: None }) rejects NotAllowed
              Finish(Ticket { Id: "t-1", Count: 0, Status: TicketStatus.Waiting, Seen: None }) is { Count: 0 }
              Finish(Ticket { Id: "t-1", Count: 2, Status: TicketStatus.Taken("bo"), Seen: None }) is { Count: 6 }
              Take(Ticket { Id: "t-1", Count: 0, Status: TicketStatus.Waiting, Seen: None }, "ann") rejects NotAllowed
            }
          }
        }

        union Movement {
          In(Amount: Integer)
          Out(Amount: Integer)
          Note
        }

        error TallyError {
          Overdrawn(Short: Integer)
        }

        shape Tally {
          Total: Integer
          Moves: Integer

          transitions {
            init { Total: 0, Moves: 0 }

            Movement {
              In m: _ => with { Total: Total + m.Amount, Moves: Moves + 1 }
              Out m: _ => with { Total: Total - m.Amount, Moves: Moves + 1 }
                check Total >= m.Amount rejects TallyError.Overdrawn { Short: m.Amount - Total }
              Note: _ => unchanged
            }

            verify "folds" {
              [Movement.In { Amount: 5 }, Movement.Note, Movement.Out { Amount: 2 }] is { Total: 3, Moves: 2 }
              [Movement.Out { Amount: 2 }, Movement.In { Amount: 5 }] rejects TallyError.Overdrawn
              [Movement.In { Amount: 1 }] is { Total: 2 }
              [Movement.Out { Amount: 4 }] is { Total: 0 }
            }
          }
        }
        """;

    [Fact]
    public void TransitionsAndFacts_GiveTheEmittedEvidence_IncludingRowsThatFail()
    {
        var (modules, paths) = CoreEvaluatorDifferentialTests.Analyze([("probe-transitions.trulic", Fixture)]);
        var comparison = CoreEvaluatorParity.Compare(modules, paths, config: null);
        output.WriteLine(comparison.Report);
        Assert.True(comparison.Ran, comparison.Report);
        Assert.True(comparison.Mismatches.Count == 0, comparison.Report);
        Assert.True(comparison.Refusals.Count == 0, comparison.Report);
        Assert.True(comparison.Compared == comparison.Emitted, comparison.Report);

        // The rows reach what the comparison has to see: passes and failures on each kind of method.
        var evaluator = Trulic.Compiler.CoreIr.Evaluation.CoreEvaluator.Build(modules, paths, config: null);
        var results = CoreEvaluatorParity.Run(evaluator, filter: null, default).Select(row => row.Result!).ToList();
        Assert.Contains(results, result => result.TargetFunction == "Probe.Transitions.Account" && result.State == VerificationState.Failed);
        Assert.Contains(results, result => result.TargetFunction == "Probe.Transitions.Ticket" && result.State == VerificationState.Failed);
        Assert.Contains(results, result => result.TargetFunction == "Probe.Transitions.Tally" && result.State == VerificationState.Failed);
        Assert.Contains(results, result => result.TargetFunction == "Probe.Transitions.Ticket" && result.State == VerificationState.Unverified);
    }
}
