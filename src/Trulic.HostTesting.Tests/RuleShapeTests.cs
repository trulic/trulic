using System.Text.Json;
using Store.Parcels;
using Store.Reviews;
using Store.Stock;
using Trulic.Runtime;
using Xunit;

namespace Trulic.HostTesting.Tests;

/// <summary>The rules that a host can run beside a shape with a status: facts, a decorated union and a union alone.</summary>
public class RuleShapeTests
{
    /// <summary>A host that runs <paramref name="run"/> on the value that it saved.</summary>
    private sealed class Host<TState, TStep>(Func<TState, TStep, (TState, HostAnswer)> run) : IHostUnderTest<TState, TStep>
        where TState : notnull
        where TStep : notnull
    {
        private TState? _saved;

        public Func<TState, HostState<TState>>? Expose { get; init; }

        public Task ResetAsync(TState start)
        {
            _saved = start;
            return Task.CompletedTask;
        }

        public Task<HostAnswer> RunStepAsync(TStep step)
        {
            (_saved, var answer) = run(_saved!, step);
            return Task.FromResult(answer);
        }

        public Task<HostObservation<TState>> ObserveAsync() => Task.FromResult(Expose is null
            ? new HostObservation<TState>(_saved, [])
            : new HostObservation<TState>(Expose(_saved!), []));
    }

    private static T Restored<T>(string json) => new DomainRestorer().Restore<T>(JsonDocument.Parse(json).RootElement).Value;

    [Fact]
    public async Task A_Difference_At_The_Root_Names_The_Map_Without_Its_Key()
    {
        var host = new Host<TrulicMap<string, int>, int>((state, _) => (state.Set("private", 9), HostAnswer.Accepted));
        var failure = await Assert.ThrowsAsync<HostCheckException>(() => HostCheck.RunAsync(host,
            (state, step) => state.Set("private", step), [new("save", TrulicMap.Empty<string, int>(), [2])]));
        var test = GetType().GetMethod(nameof(A_Difference_At_The_Root_Names_The_Map_Without_Its_Key))!;
        var json = failure.Report.ToJson(test, GetType().Assembly);
        using var report = JsonDocument.Parse(json);
        var step = report.RootElement.GetProperty("cases")[0].GetProperty("steps")[0];
        Assert.Equal("TrulicMap", step.GetProperty("difference").GetString());
        Assert.DoesNotContain("private", json);
    }

    [Fact]
    public async Task A_Read_Model_Takes_Events_As_Steps()
    {
        HostCase<StockLevel, StockEvent>[] cases =
        [
            new("one delivery", StockLevelTransitions.Initial, [new Received(5), new Sold(6), new Sold(2), new Sold(3)]),
        ];

        static (StockLevel, HostAnswer) Projected(StockLevel level, StockEvent e) => StockLevelTransitions.Apply(level, e).Match(
            next => (next, HostAnswer.Accepted), error => (level, HostAnswer.Rejected(error)));

        var report = await HostCheck.RunAsync(new Host<StockLevel, StockEvent>(Projected), StockLevelTransitions.Apply, cases);
        Assert.Equal("""
            Host check of StockLevel: 1 case agrees.

            AGREES: one delivery
              1. Received(5): accepted
              2. Sold(6): rejected with Short(5)
              3. Sold(2): accepted
              4. Sold(3): accepted

            Compared: OnHand, SoldOut, events, answers, rejection details.
            """, report.ToString());

        // The projection forgets that the last sale empties the stock.
        var failure = await Assert.ThrowsAsync<HostCheckException>(() => HostCheck.RunAsync(
            new Host<StockLevel, StockEvent>((level, e) => Projected(level, e) is ({ OnHand: 0 }, var answer) && e is not { Case: "Received" }
                ? (Restored<StockLevel>("""{ "OnHand": 0, "SoldOut": false }"""), answer) : Projected(level, e)),
            StockLevelTransitions.Apply, cases));
        Assert.Contains("""
              4. Sold(3): accepted. The host differs:
                 SoldOut: the rule has true, the host has false
            """, failure.Message);
    }

    [Fact]
    public async Task A_Read_Model_Starts_At_Its_Seed()
    {
        var start = StockLevelTransitions.Apply(StockLevelTransitions.Initial, new Received(1)).Value;

        var failure = await Assert.ThrowsAsync<HostCheckException>(() => HostCheck.RunAsync(
            new Host<StockLevel, StockEvent>((level, _) => (level, HostAnswer.Accepted)), StockLevelTransitions.Apply, [new("sale", start, [new Sold(1)])]));

        Assert.Contains("Start: no verdict. The case starts at another record than the 'init' of StockLevel: 'OnHand' differs. "
            + "Start at StockLevelTransitions.Initial, and reach the state with steps.", failure.Message);
    }

    [Fact]
    public async Task A_Shape_Starts_Where_The_Union_It_Decorates_Is_Created()
    {
        static Task<HostReport> RunAsync(Parcel start) => HostCheck.RunAsync(
            new Host<Parcel, Parcel.Command>((parcel, command) => ParcelTransitions.Apply(parcel, command).Match(
                next => (next, HostAnswer.Accepted), rejection => (parcel, HostAnswer.Rejected(rejection)))),
            ParcelTransitions.Apply,
            [new("delivery", start, [new Parcel.Command.Deliver(), new Parcel.Command.Deliver()])]);

        Assert.Contains("  2. Deliver: rejected with NotAllowed(Delivered, Deliver)\n", (await RunAsync(ParcelExamples.InVan)).ToString());
        Assert.Contains("Start: no verdict. The case starts at Delivered, and Parcel starts at InVan or InLocker. "
            + "Start there, and reach a later state with steps.",
            (await Assert.ThrowsAsync<HostCheckException>(() => RunAsync(ParcelExamples.Delivered))).Message);
    }

    [Fact]
    public async Task A_Union_Without_An_Entry_Gives_No_Verdict()
    {
        var failure = await Assert.ThrowsAsync<HostCheckException>(() => HostCheck.RunAsync(
            new Host<Door, Door.Command>((door, _) => (door, HostAnswer.Accepted)), DoorTransitions.Apply,
            [new("close", Restored<Door>("""{ "$type": "Open" }"""), [new Door.Command.Close()])]));

        Assert.Contains("Start: no verdict. No start of Door is known to be legal, because its transitions block has no 'init' or moves a whole generic record.", failure.Message);
    }

    /// <summary>A function takes any value, so there is no entry to start at.</summary>
    [Fact]
    public async Task A_Type_Without_Transitions_Starts_Anywhere()
    {
        var failure = await Assert.ThrowsAsync<HostCheckException>(() => HostCheck.RunAsync(
            new Host<Received, (string Label, long Count)>((received, step) => (received, HostAnswer.Accepted)),
            (received, step) => new Received(received.Count + step.Count),
            [new("two deliveries", new Received(4), [("van", 0), ("van", 2)])]));

        Assert.Contains("""
              1. ("van", 0): accepted
              2. ("van", 2): accepted. The host differs:
                 Count: the rule has 6, the host has 4
            """, failure.Message);
    }

    [Fact]
    public async Task A_Rule_Without_A_Rejection_Can_Emit_Events()
    {
        var failure = await Assert.ThrowsAsync<HostCheckException>(() => HostCheck.RunAsync(
            new Host<Received, long>((received, count) => (new Received(received.Count + count), HostAnswer.Accepted)),
            (received, count) => new DomainOutcome<Received>(
                new Received(received.Count + count), count == 0 ? [] : [Store.Orders.OrderEvent.OrderShipped(new(count))]),
            [new("two deliveries", new Received(4), [0, 2])]));

        Assert.Contains("""
              1. 0: accepted
              2. 2: accepted. The host differs:
                 events: the rule has OrderShipped(2), the host has none
            """, failure.Message);
    }

    [Fact]
    public async Task A_Domain_Built_Before_The_Entry_Was_Published_Gives_No_Verdict()
    {
        var failure = await Assert.ThrowsAsync<HostCheckException>(() => HostCheck.RunAsync(
            new Host<Earlier, int>((state, _) => (state, HostAnswer.Accepted)), (state, _) => state, [new("a step", new Earlier(), [1])]));

        Assert.Contains("Start: no verdict. The generated code of Earlier does not tell where its transitions start. "
            + "Build it with the Trulic version of Trulic.HostTesting.", failure.Message);
    }

    [Fact]
    public async Task A_Value_That_The_Check_Cannot_Compare_Gives_No_Verdict()
    {
        var failure = await Assert.ThrowsAsync<HostCheckException>(() => HostCheck.RunAsync(
            new Host<int[], int>((state, _) => (state, HostAnswer.Accepted)), (state, _) => state, [new("a step", [1], [1])]));

        Assert.Contains("Start: no verdict. A value has the type System.Int32[], which the check cannot compare.", failure.Message);
    }

    private static (Review, HostAnswer) Reviewed(Review review, Review.Command command) => ReviewTransitions.Apply(review, command).Match(
        next => (next, HostAnswer.Accepted), rejection => (review, HostAnswer.Rejected(rejection)));

    private static Review ReviewOf(string name) => Review.Create(Result.Ok<Member, MemberError>(Restored<Member>($$"""{ "Id": 1, "Name": "{{name}}" }""")));

    private static async Task<string> ReviewFailureAsync(
        Func<Review, Review.Command, (Review, HostAnswer)> run, params Review.Command[] steps) =>
        (await Assert.ThrowsAsync<HostCheckException>(() => HostCheck.RunAsync(
            new Host<Review, Review.Command>(run), ReviewTransitions.Apply, [new("a review", ReviewOf("Ada"), steps)]))).Message;

    /// <summary>Two members with one identity are equal, also in a stored result.</summary>
    [Fact]
    public async Task A_Stored_Result_Is_Compared_By_Its_Fields()
    {
        Assert.Equal(ReviewOf("Ada"), ReviewOf("Bo"));

        Assert.Contains("""
              1. Assign: accepted. The host differs:
                 Last.Name: the rule has "Ada", the host has "Bo"
            """, await ReviewFailureAsync((_, _) => (ReviewOf("Bo"), HostAnswer.Accepted), new Review.Command.Assign()));
        Assert.Contains("""
                 Last: the rule has Ok(Member { Id = 1, Name = "Ada" }), the host has Error(Unknown)
            """, await ReviewFailureAsync((_, _) => (Review.Create(Result.Error<Member, MemberError>(MemberError.Unknown)), HostAnswer.Accepted), new Review.Command.Assign()));
    }

    /// <summary>A rejection without an arrow holds the state, so it holds what a tag hides in the record.</summary>
    [Fact]
    public async Task A_Rejection_Does_Not_Show_A_State_That_A_Tag_Redacts()
    {
        var other = ReviewTransitions.Apply(ReviewOf("Ada"), new Review.Command.Close("of the host")).Value;

        var failure = await ReviewFailureAsync(
            (review, command) => command is Review.Command.Assign ? (review, Reviewed(other, command).Item2) : Reviewed(review, command),
            new Review.Command.Close("a test"), new Review.Command.Assign());

        Assert.Contains("""
              1. Close("a test"): accepted
              2. Assign: rejected with NotAllowed { State = <redacted>, Command = Assign }. The host differs:
                 rejection, State: the values differ, and a tag redacts them
            """, failure);
        Assert.DoesNotContain("of the host", failure);
    }

    [Fact]
    public async Task A_Start_After_The_Entry_Does_Not_Show_A_State_That_A_Tag_Redacts()
    {
        var closed = ReviewTransitions.Apply(ReviewOf("Ada"), new Review.Command.Close("a test")).Value;

        var failure = await Assert.ThrowsAsync<HostCheckException>(() => HostCheck.RunAsync(
            new Host<Review, Review.Command>(Reviewed), ReviewTransitions.Apply, [new("a review", closed, [new Review.Command.Assign()])]));

        Assert.Contains("Start: no verdict. The case starts at <redacted>, and Review starts at Open. Start there, and reach a later state with steps.", failure.Message);
        Assert.DoesNotContain("Closed", failure.Message);
    }

    [Fact]
    public async Task A_Stored_Result_Without_A_Value_Is_A_Difference()
    {
        var ran = false;
        var host = new Host<Review, Review.Command>((review, command) => { ran = true; return Reviewed(review, command); })
        {
            Expose = review => new HostState<Review>().Field(r => r.Last, ran ? default : review.Last).Field(r => r.Status, review.Status),
        };

        var failure = await Assert.ThrowsAsync<HostCheckException>(() => HostCheck.RunAsync(host, ReviewTransitions.Apply,
            [new("a review", Review.Create(Result.Error<Member, MemberError>(MemberError.Unknown)), [new Review.Command.Assign()])]));

        Assert.Contains("Last: the rule has Error(Unknown), the host has Uninitialized", failure.Message);
    }

    [Fact]
    public async Task A_Generic_Machine_Starts_At_Its_Entry()
    {
        static Result<Box<long>, TransitionRejection<Box<long>, NoRejection>> Rule(Box<long> box, long content) =>
            content == 0 ? BoxTransitions.Clear(box) : BoxTransitions.Fill(box, content);
        static Task<HostReport> RunAsync(Box<long> start) => HostCheck.RunAsync(
            new Host<Box<long>, long>((box, content) => Rule(box, content).Match(
                next => (next, HostAnswer.Accepted), rejection => (box, HostAnswer.Rejected(rejection)))),
            Rule, [new("a box", start, [0, 2])]);

        Assert.Contains("  2. 2: accepted\n", (await RunAsync(Box<long>.Empty)).ToString());
        Assert.Contains("Start: no verdict. The case starts at Filled, and Box starts at Empty. Start there, and reach a later state with steps.",
            (await Assert.ThrowsAsync<HostCheckException>(() => RunAsync(BoxTransitions.Fill(Box<long>.Empty, 2L).Value))).Message);
    }

    private record Command(long Count);

    private sealed record TimedCommand(long Count, int Hour) : Command(Count);

    private sealed record Labelled(long Count)
    {
        public void Deconstruct(out long count, out string label) => (count, label) = (Count, "van");
    }

    [Fact]
    public async Task A_Step_Can_Be_Any_Record_Of_The_Test()
    {
        var report = await HostCheck.RunAsync(
            new Host<Received, object>((received, _) => (received, HostAnswer.Accepted)), (received, _) => received,
            [new("steps", new Received(4), [new TimedCommand(2, 9), new Labelled(3)])]);

        Assert.Contains("""
              1. TimedCommand { Count: 2, Hour: 9 }: accepted
              2. Labelled { Count = 3 }: accepted
            """, report.ToString());
    }

    /// <summary>The equality of a C# record around an entity reads only the identity of the entity.</summary>
    [Fact]
    public async Task A_Record_Of_The_Test_Is_No_State()
    {
        var failure = await Assert.ThrowsAsync<HostCheckException>(() => HostCheck.RunAsync(
            new Host<Command, int>((state, _) => (state, HostAnswer.Accepted)), (state, _) => state, [new("a step", new Command(1), [1])]));

        Assert.Contains("Start: no verdict. A value has the type Trulic.HostTesting.Tests.RuleShapeTests+Command, which the check cannot compare.", failure.Message);
    }

    [Fact]
    public async Task A_Rule_That_Throws_Gives_No_Verdict()
    {
        var thrown = new InvalidOperationException();
        var failure = await Assert.ThrowsAsync<HostCheckException>(() => HostCheck.RunAsync(
            new Host<Received, Sold>((received, _) => (received, HostAnswer.Accepted)),
            Received (_, _) => throw thrown,
            [new("a defect", new Received(4), [new Sold(1)])]));

        Assert.Contains("  1. Sold(1): no verdict. The rule threw System.InvalidOperationException.", failure.Message);
        Assert.Same(thrown, failure.InnerException);
    }
}

[Trulic.Runtime.Internal.TrulicGenerated]
internal sealed record Earlier;

[Trulic.Runtime.Internal.TrulicGenerated]
internal static class EarlierTransitions;
