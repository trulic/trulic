using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;
using Trulic.Runtime;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// Facts in a <c>transitions</c> block (#744, PR 4), compiled through Roslyn
/// and RUN: a <c>handles</c> group folds its union's variants into the state
/// through <c>Apply(state, event)</c> and <c>Replay(events)</c>, a whole
/// record is the state of a shape's block with no field, and
/// <c>init { … }</c> seeds <c>Initial</c> and <c>Replay</c> of a shape's
/// block.
/// </summary>
public class TransitionHandlesExecutionTests
{
    private const string Counter = """
        module Probe.Counter

        union CounterEvent {
          Visited
          Skipped
          Noted
        }

        shape Counter {
          Visits: Integer
          Skips: Integer

          transitions {
            init { Visits: 0, Skips: 0 }
            Reset: _ => with { Visits: 0, Skips: 0 }
            CounterEvent {
              Visited: _ => with { Visits: Visits + 1 }
              Skipped: _ => with { Skips: Skips + 1 }
              Noted: _ => unchanged
            }

            verify "visits" {
              [CounterEvent.Visited, CounterEvent.Noted, CounterEvent.Visited] is { Visits: 2, Skips: 0 }
              [CounterEvent.Skipped] is { Visits: 0, Skips: 1 }
            }
            verify "reset" {
              Reset(Counter { Visits: 3, Skips: 1 }) is { Visits: 0, Skips: 0 }
            }
          }
        }
        """;

    private sealed class Host(Assembly assembly, string module, string owner)
    {
        public Assembly Assembly { get; } = assembly;
        public Type Owner { get; } = assembly.GetType($"{module}.{owner}")!;
        public Type Transitions { get; } = assembly.GetType($"{module}.{owner}Transitions")!;

        public object Variant(string union, string name)
        {
            var type = Assembly.GetType($"{Owner.Namespace}.{union}")!;
            if (type.GetField(name, BindingFlags.Public | BindingFlags.Static) is { } field)
                return field.GetValue(null)!;
            return Restore(type, name);
        }

        public object Call(string name, params object[] args)
        {
            var method = Transitions.GetMethods(BindingFlags.Public | BindingFlags.Static)
                .Single(m => m.Name == name && m.GetParameters().Length == args.Length
                    && m.GetParameters().Zip(args).All(p => p.First.ParameterType.IsInstanceOfType(p.Second)));
            return method.Invoke(null, args)!;
        }

        public object Initial => Transitions.GetProperty("Initial", BindingFlags.Public | BindingFlags.Static)!.GetValue(null)!;

        public Array Events(string union, params string[] names)
        {
            var type = Assembly.GetType($"{Owner.Namespace}.{union}")!;
            var list = Array.CreateInstance(type, names.Length);
            for (var i = 0; i < names.Length; i++) list.SetValue(Variant(union, names[i]), i);
            return list;
        }

        /// <summary>A variant with a payload, built from its backing record or restored through DomainRestorer.</summary>
        public object Variant(string union, string name, params object[] payload)
        {
            var unionType = Assembly.GetType($"{Owner.Namespace}.{union}")!;
            var variantType = unionType.GetNestedType("Variants")!.GetNestedType(name)!;
            var publicCtor = variantType.GetConstructors(BindingFlags.Public | BindingFlags.Instance)
                .FirstOrDefault(c => c.GetParameters().Length == payload.Length);
            if (publicCtor is not null)
                return publicCtor.Invoke(payload);
            var privateCtor = variantType.GetConstructors(BindingFlags.NonPublic | BindingFlags.Instance)
                .Single(c => c.GetParameters().Length == payload.Length);
            var fields = new Dictionary<string, object?>(StringComparer.Ordinal) { ["$type"] = name };
            var parms = privateCtor.GetParameters();
            for (var i = 0; i < parms.Length; i++)
                fields[parms[i].Name!] = payload[i];
            return Restore(unionType, fields);
        }

        public static object Restore(Type type, object? raw)
        {
            var result = typeof(DomainRestorer).GetMethod(nameof(DomainRestorer.Restore))!
                .MakeGenericMethod(type).Invoke(new DomainRestorer(), [raw])!;
            Assert.True((bool)Property(result, "IsSuccess"), $"Restore<{type.Name}> failed");
            return Property(result, "Value");
        }

        public object Command(string entry, params object[] args) =>
            Activator.CreateInstance(Owner.GetNestedType("Command")!.GetNestedType(entry)!, args)!;
    }

    private static object Property(object value, string name) =>
        value.GetType().GetProperty(name)!.GetValue(value)!;

    [Fact]
    public void AReadModel_FoldsItsFacts_FromItsRecordSeed()
    {
        var host = new Host(Compile(Counter), "Probe.Counter", "Counter");

        var initial = host.Initial;
        Assert.Equal(0L, Property(initial, "Visits"));

        var visited = host.Call("Apply", initial, host.Variant("CounterEvent", "Visited"));
        Assert.Equal(host.Owner, visited.GetType());
        Assert.Equal(1L, Property(visited, "Visits"));
        // `unchanged` hands the state back.
        Assert.Same(visited, host.Call("Apply", visited, host.Variant("CounterEvent", "Noted")));

        var replayed = host.Call("Replay", host.Events("CounterEvent", "Visited", "Skipped", "Visited", "Noted"));
        Assert.Equal(2L, Property(replayed, "Visits"));
        Assert.Equal(1L, Property(replayed, "Skips"));
    }

    [Fact]
    public void AWholeRecordCommand_AppliesToTheRecord_AndIsAlwaysAllowed()
    {
        var host = new Host(Compile(Counter), "Probe.Counter", "Counter");
        var busy = Host.Restore(host.Owner, new Dictionary<string, object?> { ["Visits"] = 4L, ["Skips"] = 2L });

        Assert.True((bool)host.Call("CanReset", busy));
        var reset = host.Call("Apply", busy, host.Command("Reset"));
        Assert.True((bool)Property(reset, "IsOk"));
        Assert.Equal(0L, Property(Property(reset, "Value"), "Visits"));
        // A record is one state: no final state to ask about.
        Assert.Null(host.Transitions.GetMethod("IsTerminal"));
    }

    [Fact]
    public void AReadModelsRows_FoldEventSequences()
    {
        var rows = RunRows(Counter);

        Assert.Equal(
            [("visits", true), ("visits", true), ("reset", true)],
            rows);
    }

    private const string Profile = """
        module Probe.Profile

        error ProfileError {
          Blank
        }

        shape Profile {
          Name: String

          transitions {
            init { Name: "" }
            Rename(name: String) {
              _ => with { Name: name } when name != ""
              otherwise rejects ProfileError.Blank
            }

            verify "rename" {
              Rename(Profile { Name: "a" }, "b") is { Name: "b" }
              Rename(Profile { Name: "a" }, "") rejects ProfileError.Blank
            }
          }
        }
        """;

    [Fact]
    public void AWholeRecordCommand_FallsThroughItsGuard_ToOtherwise()
    {
        var host = new Host(Compile(Profile), "Probe.Profile", "Profile");

        var renamed = host.Call("Apply", host.Initial, host.Command("Rename", "b"));
        Assert.True((bool)Property(renamed, "IsOk"));
        Assert.Equal("b", Property(Property(renamed, "Value"), "Name"));

        var blank = host.Call("Apply", host.Initial, host.Command("Rename", ""));
        Assert.False((bool)Property(blank, "IsOk"));
        Assert.Equal("Blank", Property(Property(blank, "Error"), "Error").GetType().Name);
        Assert.Equal([("rename", true), ("rename", true)], RunRows(Profile));
    }

    private const string Ledger = """
        module Probe.Ledger

        union LedgerEvent {
          Opened
          Paid
          Closed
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
              Closed: _ => with { IsOpen: false }
            }

            verify "ledger" {
              [LedgerEvent.Opened, LedgerEvent.Paid] is { Payments: 1 }
              [LedgerEvent.Paid, LedgerEvent.Opened] rejects LedgerError.NotOpen
              [LedgerEvent.Opened, LedgerEvent.Closed] is { IsOpen: false, Payments: 0 }
            }
          }
        }
        """;

    [Fact]
    public void AFactThatRejects_ReturnsTheGroupsError_AndReplayStopsThere()
    {
        var host = new Host(Compile(Ledger), "Probe.Ledger", "Ledger");

        var paid = host.Call("Apply", host.Initial, host.Variant("LedgerEvent", "Paid"));
        Assert.False((bool)Property(paid, "IsOk"));
        Assert.Equal("NotOpen", Property(paid, "Error").GetType().Name);

        var ok = host.Call("Replay", host.Events("LedgerEvent", "Opened", "Paid", "Closed"));
        Assert.True((bool)Property(ok, "IsOk"));
        Assert.Equal(1L, Property(Property(ok, "Value"), "Payments"));

        // The first rejection is the result: the events after it never apply.
        var stopped = host.Call("Replay", host.Events("LedgerEvent", "Opened", "Closed", "Paid", "Opened", "Paid"));
        Assert.False((bool)Property(stopped, "IsOk"));
        Assert.Equal("NotOpen", Property(stopped, "Error").GetType().Name);
    }

    [Fact]
    public void ARejectingReadModelsRows_FoldThroughReplay()
    {
        Assert.Equal([("ledger", true), ("ledger", true), ("ledger", true)], RunRows(Ledger));
    }

    private const string Lamp = """
        module Probe.Lamp

        union PowerEvent {
          Surge
          Restored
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
              Surge: [Off, On] => Broken
              Surge: Broken => unchanged
              Restored: _ => unchanged
            }

            verify "power" {
              [PowerEvent.Surge] == Broken
              [PowerEvent.Surge, PowerEvent.Surge, PowerEvent.Restored] == Broken
              Toggle(Off) == On
            }
          }
        }
        """;

    [Fact]
    public void AUnionsFacts_MoveTheUnionValue_TopDownPerVariant()
    {
        var host = new Host(Compile(Lamp), "Probe.Lamp", "Lamp");
        object State(string name) => host.Variant("Lamp", name);

        Assert.Equal(State("Broken"), host.Call("Apply", State("On"), host.Variant("PowerEvent", "Surge")));
        Assert.Equal(State("Broken"), host.Call("Apply", State("Broken"), host.Variant("PowerEvent", "Surge")));
        Assert.Equal(State("On"), host.Call("Apply", State("On"), host.Variant("PowerEvent", "Restored")));
        Assert.Equal(State("Broken"), host.Call("Replay", host.Events("PowerEvent", "Restored", "Surge")));
        Assert.Equal([("power", true), ("power", true), ("power", true)], RunRows(Lamp));
    }

    private const string Dashboard = """
        module Probe.Dashboard

        union OrderEvent {
          Submitted
          PaymentCaptured(Amount: Integer)
        }

        error DashboardError {
          NonPositive
        }

        shape Dashboard {
          OrdersSubmitted: Integer
          TotalPaid: Integer
          LargestPayment: Integer

          transitions {
            init { OrdersSubmitted: 0, TotalPaid: 0, LargestPayment: 0 }
            OrderEvent {
              Submitted: _ => with { OrdersSubmitted: OrdersSubmitted + 1 }
              PaymentCaptured evt {
                _ => with { TotalPaid: TotalPaid + evt.Amount, LargestPayment: evt.Amount }
                  when evt.Amount > LargestPayment
                _ => with { TotalPaid: TotalPaid + evt.Amount }
                  check evt.Amount > 0 rejects DashboardError.NonPositive
              }
            }

            verify "dashboard" {
              [OrderEvent.Submitted, OrderEvent.PaymentCaptured(5), OrderEvent.PaymentCaptured(3)] is { OrdersSubmitted: 1, TotalPaid: 8, LargestPayment: 5 }
              [OrderEvent.PaymentCaptured(4), OrderEvent.PaymentCaptured(2)] is { TotalPaid: 6, LargestPayment: 4 }
              [OrderEvent.PaymentCaptured(0)] rejects DashboardError.NonPositive
            }
          }
        }
        """;

    [Fact]
    public void AFactsBinding_ReadsThePayload_InGuardWithAndCheck()
    {
        var host = new Host(Compile(Dashboard), "Probe.Dashboard", "Dashboard");
        object Paid(long amount) => host.Variant("OrderEvent", "PaymentCaptured", amount);

        var five = host.Call("Apply", host.Initial, Paid(5));
        Assert.True((bool)Property(five, "IsOk"));
        Assert.Equal(5L, Property(Property(five, "Value"), "LargestPayment"));

        var three = host.Call("Apply", Property(five, "Value"), Paid(3));
        Assert.Equal(8L, Property(Property(three, "Value"), "TotalPaid"));
        Assert.Equal(5L, Property(Property(three, "Value"), "LargestPayment"));

        var zero = host.Call("Apply", host.Initial, Paid(0));
        Assert.False((bool)Property(zero, "IsOk"));
        // Each arm that sets fields owes a successful row that checks the
        // record; the rejected row runs neither (Codex 4403268745).
        Assert.Equal([("dashboard", true), ("dashboard", true), ("dashboard", true)], RunRows(Dashboard));
    }

    private static string Seeded(string seed) => $$"""
        module Probe.Seeded

        shape Card {
          Number: Integer
        }

        union Spot(Card) {
          Free
          Held(Amount: Integer)
          Done
        }

        union Ev {
          Tick
          Finish
        }

        shape Meter {
          Spot: Spot
          Count: Integer

          transitions on Spot {
            init { Spot: {{seed}}, Count: 0 }
            Ev {
              Tick: _ => with { Count: Count + 1 }
              Finish: [Card, Held] => Done
              Finish: _ => unchanged
            }

            verify "meter" {
              [Ev.Tick] is { Count: 1 }
              [Ev.Tick, Ev.Finish] is { Spot: Spot.Done, Count: 1 }
            }
          }
        }
        """;

    /// <summary>
    /// A field machine seeded with a case that carries a payload, or with a
    /// type case's value, starts in that case (Codex 4404134725): `Initial`
    /// holds the value, and a row of facts folds from it (from `Free`,
    /// `Finish` would keep the state).
    /// </summary>
    [Theory]
    [InlineData("Spot.Held(2)")]
    [InlineData("Held { Amount: 2 }")]
    [InlineData("Card { Number: 2 }")]
    public void AFieldMachineSeededWithAValue_FoldsFromIt(string seed)
    {
        var host = new Host(Compile(Seeded(seed)), "Probe.Seeded", "Meter");

        Assert.Equal(0L, Property(host.Initial, "Count"));
        var done = host.Call("Replay", host.Events("Ev", "Tick", "Finish"));
        Assert.Equal(host.Variant("Spot", "Done"), Property(done, "Spot"));
        Assert.Equal(1L, Property(done, "Count"));
        Assert.Equal([("meter", true), ("meter", true)], RunRows(Seeded(seed)));
    }

    /// <summary>A transition named <c>Initial</c> compiles where its block
    /// generates no <c>Initial</c> (Codex 4404134736): a union's block, and
    /// a record block with no record seed.</summary>
    [Fact]
    public void ATransitionNamedInitial_Compiles_WhereNoInitialIsGenerated()
    {
        var assembly = Compile("""
            module Probe.Initial

            union Light {
              Red
              Green

              transitions {
                init Red
                Go: Red => Green
                Initial: Green => Red
              }
            }

            shape Job {
              Id: Integer

              transitions {
                Initial: _ => with { Id: 1 }

                verify "job" {
                  Initial(Job { Id: 0 }) is { Id: 1 }
                }
              }
            }
            """);
        Assert.NotNull(assembly.GetType("Probe.Initial.JobTransitions")!.GetMethod("Initial"));
        Assert.NotNull(assembly.GetType("Probe.Initial.LightTransitions")!.GetMethod("Initial"));
    }

    private const string Booking = """
        module Probe.Booking

        union LockResult {
          Locked(Id: Integer)
          LockFailed
        }

        union Booking {
          AwaitingFlightLock
          AwaitingHotel(LockId: Integer)
          Failed

          transitions {
            init AwaitingFlightLock
            LockResult {
              Locked lock: AwaitingFlightLock => AwaitingHotel(lock.Id)
              Locked relock {
                AwaitingHotel => AwaitingHotel(relock.Id) when relock.Id > 0
                _ => unchanged
              }
              LockFailed {
                AwaitingFlightLock => Failed
                _ => unchanged
              }
            }

            verify "lock" {
              [LockResult.Locked(7)] == AwaitingHotel(7)
              [LockResult.Locked(7), LockResult.Locked(9)] == AwaitingHotel(9)
              [LockResult.Locked(7), LockResult.Locked(0)] == AwaitingHotel(7)
              [LockResult.LockFailed] == Failed
            }
          }
        }
        """;

    [Fact]
    public void AFactsBinding_BuildsTheTargetsPayload_AndEachMemberBindsItsOwnName()
    {
        var host = new Host(Compile(Booking), "Probe.Booking", "Booking");
        var first = host.Call("Apply", host.Variant("Booking", "AwaitingFlightLock"), host.Variant("LockResult", "Locked", 7L));
        Assert.Equal(host.Variant("Booking", "AwaitingHotel", 7L), first);
        var second = host.Call("Apply", first, host.Variant("LockResult", "Locked", 9L));
        Assert.Equal(host.Variant("Booking", "AwaitingHotel", 9L), second);
        Assert.Equal(
            [("lock", true), ("lock", true), ("lock", true), ("lock", true)],
            RunRows(Booking));
    }

    private const string Order = """
        module Probe.Order

        union OrderStatus {
          Draft
          Paid
          Shipped
        }

        union OrderEvent {
          PaymentCaptured
          Dispatched
        }

        shape Order {
          Status: OrderStatus
          Payments: Integer

          transitions on Status {
            init { Status: Draft, Payments: 0 }
            Pay: Draft => Paid
              with { Payments: Payments + 1 }
            Ship: Paid => Shipped
            OrderEvent {
              PaymentCaptured {
                Draft => Paid
                  with { Payments: Payments + 1 }
                [Paid, Shipped] => unchanged
              }
              Dispatched {
                Paid => Shipped
                [Draft, Shipped] => unchanged
              }
            }

            verify "pay" {
              Pay(Order { Status: OrderStatus.Draft, Payments: 0 }) is { Status: OrderStatus.Paid, Payments: 1 }
            }
            verify "facts" {
              [OrderEvent.PaymentCaptured] is { Status: OrderStatus.Paid, Payments: 1 }
              [OrderEvent.PaymentCaptured, OrderEvent.Dispatched] is { Status: OrderStatus.Shipped, Payments: 1 }
            }
          }
        }
        """;

    [Fact]
    public void AFieldMachineWithARecordSeed_ReplaysCommands_AndEvents()
    {
        var host = new Host(Compile(Order), "Probe.Order", "Order");
        object Status(string name) => host.Variant("OrderStatus", name);

        Assert.Equal(Status("Draft"), Property(host.Initial, "Status"));

        var commands = Array.CreateInstance(host.Owner.GetNestedType("Command")!, 2);
        commands.SetValue(host.Command("Pay"), 0);
        commands.SetValue(host.Command("Ship"), 1);
        var shipped = host.Call("Replay", commands);
        Assert.True((bool)Property(shipped, "IsOk"));
        Assert.Equal(Status("Shipped"), Property(Property(shipped, "Value"), "Status"));
        Assert.Equal(1L, Property(Property(shipped, "Value"), "Payments"));

        var folded = host.Call("Replay", host.Events("OrderEvent", "PaymentCaptured", "Dispatched", "PaymentCaptured"));
        Assert.Equal(Status("Shipped"), Property(folded, "Status"));
        Assert.Equal(1L, Property(folded, "Payments"));
    }

    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    public void AFieldMachineWithAStateSeed_HasNoReplay(string lineEnding)
    {
        // Without a record there is nothing to fold a row of facts from, so
        // the block keeps its commands only.
        var order = Order.ReplaceLineEndings(lineEnding);
        var handles = order.IndexOf("    OrderEvent {", StringComparison.Ordinal);
        var rows = order.IndexOf("    verify \"pay\"", StringComparison.Ordinal);
        var facts = order.IndexOf("    verify \"facts\"", StringComparison.Ordinal);
        var source = (order[..handles] + order[rows..facts] + order[order.LastIndexOf("  }", StringComparison.Ordinal)..])
            .Replace("init { Status: Draft, Payments: 0 }", "init Draft", StringComparison.Ordinal);
        var host = new Host(Compile(source), "Probe.Order", "Order");

        Assert.Null(host.Transitions.GetMethod("Replay"));
        Assert.Null(host.Transitions.GetProperty("Initial"));
        Assert.Contains(host.Transitions.GetMethods(), m => m.Name == "Apply");
        Assert.Equal([("pay", true)], RunRows(source));
    }

    // A row of facts that names the state it folds from (#744): `is`, `==`
    // and `rejects` all fold through `Replay(state, events)`, a union block
    // from the state itself, a field machine from its seed record with the
    // governed field set to it. A union block needs no seed for such a row.
    private const string Refunds = """
        module Probe.Refunds

        error RefundError {
          TooLate
        }

        union Ev {
          Refund
          Expire
        }

        union OrderStatus {
          Draft
          Paid
          Refunded
          Closed

          transitions {
            Pay: Draft => Paid
            Close: Paid => Closed
            Ev {
              Refund {
                Paid => Refunded
                Closed => unchanged
                  check false rejects RefundError.TooLate
                _ => unchanged
              }
              Expire: _ => unchanged
            }

            verify "refund" {
              Pay(Draft) is Paid
              Close(Paid) is Closed
              [Ev.Refund] from Paid is Refunded
              [Ev.Expire, Ev.Refund] from OrderStatus.Paid == Refunded
              [Ev.Refund] from Closed rejects RefundError.TooLate
              [Ev.Refund] from Draft == Draft
            }
          }
        }

        union Phase {
          Open
          Settled
          Returned
        }

        shape Order {
          Status: Phase
          Refunds: Integer

          transitions on Status {
            init { Status: Open, Refunds: 0 }
            Settle: Open => Settled
            Ev {
              Refund {
                Settled => Returned with { Refunds: Refunds + 1 }
                _ => unchanged
              }
              Expire: _ => unchanged
            }

            verify "order" {
              Settle(Order { Status: Phase.Open, Refunds: 0 }) is { Status: Phase.Settled }
              [Ev.Expire] is { Status: Phase.Open }
              [Ev.Refund, Ev.Refund] from Settled is { Status: Phase.Returned, Refunds: 1 }
            }
          }
        }
        """;

    [Fact]
    public void ARowFromAState_FoldsFromThatState_InEachExpectationForm()
    {
        Assert.Equal(
            [("refund", true), ("refund", true), ("refund", true), ("refund", true), ("refund", true), ("refund", true),
             ("order", true), ("order", true), ("order", true)],
            RunRows(Refunds));

        // The row checks the fold: a wrong state fails at run time.
        var wrong = Refunds.Replace("[Ev.Refund] from Paid is Refunded", "[Ev.Refund] from Paid is Paid", StringComparison.Ordinal);
        Assert.Contains(("refund", false), RunRows(wrong));
        var wrongField = Refunds.Replace("Refunds: 1 }", "Refunds: 2 }", StringComparison.Ordinal);
        Assert.Contains(("order", false), RunRows(wrongField));
    }

    /// <summary>
    /// Facts over a union with type cases (#744 with #1241, D8): the union
    /// emits as a struct that holds its case, so a fact's arm reads each
    /// state through the value it holds, as an entry's does, on the union's
    /// own block and on a shape field it types. A value a type case holds is
    /// no listed state; only a fact's <c>_</c> arm takes it.
    /// </summary>
    private const string TypeCaseStates = """
        module Probe.TypeCaseStates

        shape Card {
          Number: Integer
        }

        union Ev {
          Go
          Stop
        }

        union St(Card) {
          Idle
          Running

          transitions {
            init Idle
            Start: Idle => Running
            Ev {
              Go: Idle => Running
              Go: _ => unchanged
              Stop: Running => Idle
              Stop: _ => unchanged
            }

            verify "facts" {
              [Ev.Go] == Running
              [Ev.Go, Ev.Stop] == Idle
              [Ev.Stop] from Running is Idle
            }
          }
        }

        union Stage(Card) {
          Open
          Closed
        }

        shape Ticket {
          State: Stage
          Closes: Integer

          transitions on State {
            init { State: Open, Closes: 0 }
            Ev {
              Stop: Open => Closed with { Closes: Closes + 1 }
              Stop: _ => unchanged
              Go: _ => unchanged
            }

            verify "ticket" {
              [Ev.Stop, Ev.Stop] is { State: Stage.Closed, Closes: 1 }
            }
          }
        }
        """;

    [Fact]
    public void FactsOverAUnionWithTypeCases_ReadEachStateThroughItsValue()
    {
        Assert.Equal(
            [("facts", true), ("facts", true), ("facts", true), ("ticket", true)],
            RunRows(TypeCaseStates));
    }

    /// <summary>
    /// A union's type cases in a block (#744 with #1241, D8): a type case is
    /// a fact member named by its type, bound to the value it holds, and a
    /// row writes that value as itself; and a type case is a state, named by
    /// its type in a source and entered by a value of its type. A command
    /// with no arrow from it is <c>NotAllowed</c>, and a fact takes it.
    /// </summary>
    private const string TypeCases = """
        module Probe.TypeCases

        shape Card {
          Number: Integer
        }

        union Ev(Card) {
          Stop
        }

        shape Tally {
          Total: Integer

          transitions {
            init { Total: 0 }
            Ev {
              Card c: _ => with { Total: Total + c.Number }
              Stop: _ => unchanged
            }

            verify "tally" {
              [Card { Number: 2 }, Ev.Stop, Card { Number: 3 }] is { Total: 5 }
            }
          }
        }

        union Signal {
          Go
          Halt
        }

        union Net(Card) {
          Settled
        }

        union St(Card) {
          Idle
          Running

          transitions {
            init Idle
            Start: Idle => Running
            Park(c: Card): Running => c
            Resume: Card => Idle
            Signal {
              Go: Idle => Running
              Go: _ => unchanged
              Halt: Card => Idle
              Halt: _ => unchanged
            }
            Net {
              Card c: Running => Idle when c.Number > 0
              Card: _ => unchanged
              Settled: _ => unchanged
            }

            verify "moves" {
              Start(Idle) == Running
              Park(Running, Card { Number: 1 }) == Card { Number: 1 }
              Resume(Card { Number: 1 }) == Idle
              Resume(Idle) rejects NotAllowed
              Start(Card { Number: 1 }) rejects NotAllowed
              [Signal.Go] == Running
              [Signal.Halt] from Running is Running
            }

            // Two groups: a type case's value names the group whose union holds it.
            verify "network" {
              [Card { Number: 2 }] from Running == Idle
              [Card { Number: 0 }] from Running == Running
            }
          }
        }
        """;

    [Fact]
    public void ATypeCase_IsAFactMember_AndAState()
    {
        Assert.Equal(
            [("tally", true), ("moves", true), ("moves", true), ("moves", true), ("moves", true), ("moves", true),
             ("moves", true), ("moves", true), ("network", true), ("network", true)],
            RunRows(TypeCases));

        // The held value takes the fact: Apply reads it through the union's value.
        var host = new Host(Compile(TypeCases), "Probe.TypeCases", "Tally");
        var card = Activator.CreateInstance(host.Assembly.GetType("Probe.TypeCases.Card")!, 4L)!;
        var ev = Activator.CreateInstance(host.Assembly.GetType("Probe.TypeCases.Ev")!, card)!;
        var tally = host.Call("Apply", host.Initial, ev);
        Assert.Equal(4L, Property(tally, "Total"));
    }

    /// <summary>
    /// A type case bound in a head and in a source, each way the grammar
    /// spells it (#744 with #1241, D8 and D16; Codex 4405584912): a scalar
    /// case whole (<c>Positive p</c>, whose check lets the arrow divide by
    /// it), a record case by its field (<c>Card { Number: n }</c>) and a list
    /// case whole. Each row folds through Apply, which reads each value.
    /// </summary>
    private const string TypeCaseBinders = """
        module Probe.TypeCaseBinders

        type Positive: Integer
          check value > 0 rejects InvalidPositive("must be positive")

        shape Card {
          Number: Positive
        }

        union Ev(Positive, Card, List<Positive>) {
          Tick
        }

        shape Tally {
          Total: Rational

          transitions {
            init { Total: 0.0 }
            Ev {
              Positive p: _ => with { Total: Total + 100 / p }
              Card { Number: n }: _ => with { Total: Total + n }
              List<Positive> xs: _ => with { Total: Total + xs.Length }
              Tick: _ => unchanged
            }

            verify "tally" {
              [Card { Number: 2 }, Ev.Tick, Card { Number: 3 }] is { Total: 5.0 }
              [Positive(4)] is { Total: 25.0 }
              [[Positive(1), Positive(2)]] is { Total: 2.0 }
            }
          }
        }

        union St(Card) {
          Idle
          Running

          transitions {
            init Idle
            Start: Idle => Running
            Park(c: Card): Running => c
            Resume {
              Card { Number: n } => Idle when n < 3
              Card => Running
            }

            verify "moves" {
              Start(Idle) == Running
              Park(Running, Card { Number: 1 }) == Card { Number: 1 }
              Resume(Card { Number: 2 }) == Idle
              Resume(Card { Number: 3 }) == Running
            }
          }
        }
        """;

    [Fact]
    public void ATypeCaseBoundInAHeadOrASource_FoldsThroughWhatItHolds()
    {
        Assert.Equal(
            [("tally", true), ("tally", true), ("tally", true),
             ("moves", true), ("moves", true), ("moves", true), ("moves", true)],
            RunRows(TypeCaseBinders));
    }

    /// <summary>
    /// Type cases whose values name no variant (#744 with #1241, D8; Codex
    /// on c90d0c02): a list and a primitive, written in a row as themselves
    /// (<c>[1, 2, 3]</c>, <c>2</c>). The row takes the case the value enters,
    /// a first such value names the group whose union holds its type, and
    /// the fold reads each through the union's value.
    /// </summary>
    private const string UnspelledTypeCases = """
        module Probe.Unspelled

        union Ev(List<Integer>) {
          Stop
        }

        shape Tally {
          Total: Integer

          transitions {
            init { Total: 0 }
            Ev {
              List<Integer> xs: _ => with { Total: Total + xs.Length }
              Stop: _ => unchanged
            }

            verify "tally" {
              [[1, 2, 3], Ev.Stop, [4]] is { Total: 4 }
            }
          }
        }

        union Signal {
          Go
        }

        union Net(Integer) {
          Settled
        }

        union St {
          Idle
          Running

          transitions {
            init Idle
            Signal {
              Go: Idle => Running
              Go: _ => unchanged
            }
            Net {
              Integer n: Running => Idle when n > 0
              Integer: _ => unchanged
              Settled: _ => unchanged
            }

            verify "network" {
              [Signal.Go] == Running
              [2] from Running == Idle
              [0] from Running == Running
              [0, Net.Settled] == Idle
            }
          }
        }
        """;

    [Fact]
    public void TypeCaseValues_ThatNameNoVariant_TakeTheirCaseInARow()
    {
        Assert.Equal(
            [("tally", true), ("network", true), ("network", true), ("network", true), ("network", true)],
            RunRows(UnspelledTypeCases));
    }

    /// <summary>
    /// A fact's head and an arrow's source are patterns (#744 with #1241,
    /// D16), run: a positional head and a destructured one bind payload
    /// fields, a type case's head its value, and a source binds the state it
    /// leaves, by name, by position or by field, for the guard, the target
    /// and the checks; a source list binds one name in each state.
    /// </summary>
    private const string Patterns = """
        module Probe.Patterns

        shape Chargeback {
          Amount: Integer
        }

        union Pay(Chargeback) {
          Captured(Amount: Integer)
          Adjusted(Amount: Integer, Reason: String)
          Voided
        }

        shape Ledger {
          Total: Integer
          Count: Integer

          transitions {
            init { Total: 0, Count: 0 }
            Pay {
              Captured(amount): _ => with { Total: Total + amount }
              Adjusted { Amount: a, Reason: _ }: _ => with { Total: Total + a, Count: Count + 1 }
              Chargeback cb: _ => with { Total: Total - cb.Amount }
              Voided: _ => with { Total: 0 }
            }

            verify "ledger" {
              [Pay.Captured(5), Pay.Adjusted { Amount: 2, Reason: "fee" }, Chargeback { Amount: 3 }] is { Total: 4, Count: 1 }
              [Pay.Captured(5), Pay.Voided] is { Total: 0, Count: 0 }
            }
          }
        }

        union Desk {
          Opened(Guest: Integer)
          Tick
        }

        error RoomError {
          Late
          Empty
        }

        union Room {
          Free
          Hold(Until: Integer)
          Booked(Guest: Integer)
          Staying(Guest: Integer)

          transitions {
            init Free
            Reserve(until: Integer): Free => Hold(until)
            Confirm(guest: Integer, now: Integer) {
              Hold h => Booked(guest) when h.Until >= now
              otherwise rejects RoomError.Late
            }
            Arrive: Booked(g) => Staying(g)
            Leave {
              [Booked(g), Staying { Guest: g }] => Free when g > 0
              otherwise rejects RoomError.Empty
            }
            Desk {
              Opened(guest): Free => Booked(guest)
              Opened(guest): Booked(g) => Staying(g) when g == guest
              Opened: _ => unchanged
              Tick: Hold { Until: u } => Free when u < 3
              Tick: _ => unchanged
            }

            verify "rooms" {
              Reserve(Free, 10) == Hold(10)
              Confirm(Hold(10), 7, 5) == Booked(7)
              Confirm(Hold(10), 7, 11) rejects RoomError.Late
              Confirm(Free, 7, 1) rejects NotAllowed
              Arrive(Booked(7)) == Staying(7)
              Leave(Staying(7)) == Free
              Leave(Booked(7)) == Free
              Leave(Booked(0)) rejects RoomError.Empty
              [Desk.Opened(4)] == Booked(4)
              [Desk.Opened(4), Desk.Opened(4)] == Staying(4)
              [Desk.Tick] from Hold(2) == Free
              [Desk.Tick] from Hold(5) == Hold(5)
            }
          }
        }
        """;

    [Fact]
    public void HeadsAndSources_BindWhatTheirPatternsMatch()
    {
        Assert.Equal(
            [("ledger", true), ("ledger", true),
             ("rooms", true), ("rooms", true), ("rooms", true), ("rooms", true), ("rooms", true), ("rooms", true),
             ("rooms", true), ("rooms", true), ("rooms", true), ("rooms", true), ("rooms", true), ("rooms", true)],
            RunRows(Patterns));

        // A positional head reads the payload field it binds. `Pay` holds a
        // type case, so its inline case is built by the union's factory.
        var host = new Host(Compile(Patterns), "Probe.Patterns", "Ledger");
        var captured = host.Assembly.GetType("Probe.Patterns.Pay")!
            .GetMethod("Captured", BindingFlags.Public | BindingFlags.Static)!.Invoke(null, [6L])!;
        var ledger = host.Call("Apply", host.Initial, captured);
        Assert.Equal(6L, Property(ledger, "Total"));
    }

    /// <summary>
    /// A target written as a case's record literal (#744; local review N5),
    /// the form <c>compile fix</c> writes for a two-field positional one, run:
    /// bare and qualified, on a command's arrow and on a fact's.
    /// </summary>
    private const string RecordLiteralTargets = """
        module Probe.RecordTargets

        union Ev {
          Extend(Nights: Integer)
        }

        union Room {
          Free
          Booking(Rid: Integer)
          Checking(Rid: Integer, Nights: Integer)

          transitions {
            init Free
            Book(rid: Integer): Free => Booking(rid)
            Check(n: Integer): Booking(rid) => Checking { Rid: rid, Nights: n }
            Again(n: Integer): Booking(rid) => Room.Checking { Rid: rid, Nights: n + 1 }
            Leave: Checking { Rid: _, Nights: _ } => Free
            Ev {
              Extend(more): Checking { Rid: r, Nights: n } => Checking { Rid: r, Nights: n + more }
              Extend: _ => unchanged
            }

            verify "room" {
              Check(Booking(7), 2) == Checking { Rid: 7, Nights: 2 }
              Again(Booking(7), 2) == Checking { Rid: 7, Nights: 3 }
              [Ev.Extend(4)] from Checking { Rid: 7, Nights: 2 } is Checking { Rid: 7, Nights: 6 }
            }
          }
        }
        """;

    [Fact]
    public void ARecordLiteralTarget_EntersItsCase()
    {
        Assert.Equal([("room", true), ("room", true), ("room", true)], RunRows(RecordLiteralTargets));
    }

    /// <summary>
    /// Each member of a fact group, and each arrow of a command, is its own
    /// scope, so siblings may bind one name in different shapes (#744; Codex
    /// 4397022536, recheck R4 of 7b3bf025, repros a2 and a2e): a whole
    /// binding beside a positional head of the same variant, beside a
    /// sibling's source binder, and a command's arrows binding one name by
    /// position, by field and whole. Each name is the arm's own. The whole
    /// binding was declared once for the variant's case, and the sibling's
    /// pattern declared it again (CS0136).
    /// </summary>
    private const string SiblingScopes = """
        module Probe.Siblings

        union Ev {
          Captured(Amount: Integer)
        }

        shape Ledger {
          Total: Integer

          transitions {
            init { Total: 0 }
            Ev {
              Captured c: _ => with { Total: c.Amount + 100 } when c.Amount > 10
              Captured(c): _ => with { Total: c }
            }

            verify "ledger" {
              [Ev.Captured(20)] is { Total: 120 }
              [Ev.Captured(5)] is { Total: 5 }
            }
          }
        }

        union Pay {
          Open
          Paid
          Small

          transitions {
            init Open
            Ev {
              Captured c: Open => Paid when c.Amount > 5
              Captured(c): Open => Small when c > 0
              Captured: _ => unchanged
            }

            verify "pay" {
              [Ev.Captured(9)] == Paid
              [Ev.Captured(2)] == Small
              [Ev.Captured(0)] == Open
            }
          }
        }

        union Lot {
          Empty
          Parked(Until: Integer)
          Done

          transitions {
            init Empty
            Ev {
              Captured c: Empty => Done when c.Amount > 0
              Captured(x): Parked(c) => Done when x > c
              Captured: _ => unchanged
            }

            verify "lot" {
              [Ev.Captured(1)] == Done
              [Ev.Captured(0)] == Empty
              [Ev.Captured(5)] from Parked(3) == Done
              [Ev.Captured(2)] from Parked(3) == Parked(3)
            }
          }
        }

        union Room {
          Free
          Hold(Until: Integer)
          Booked(Guest: Integer)
          Staying(Guest: Integer)

          transitions {
            init Free
            Settle(n: Integer) {
              Hold(c) => Booked(c + n)
              Booked { Guest: c } => Staying(c + n)
              Staying c => Booked(c.Guest)
            }

            verify "room" {
              Settle(Hold(1), 2) == Booked(3)
              Settle(Booked(4), 1) == Staying(5)
              Settle(Staying(6), 0) == Booked(6)
            }
          }
        }
        """;

    [Fact]
    public void SiblingMembersAndArrows_MayBindOneNameInDifferentShapes()
    {
        Assert.Equal(
            [("ledger", true), ("ledger", true),
             ("pay", true), ("pay", true), ("pay", true),
             ("lot", true), ("lot", true), ("lot", true), ("lot", true),
             ("room", true), ("room", true), ("room", true)],
            RunRows(SiblingScopes));
    }

    /// <summary>
    /// A union's own block (#744; Codex 4397704936 on d6450973): an arm
    /// binder of a guard that reuses a fact's binding or an entry's
    /// parameter is renamed in the emitted C#, as on a shape or entity, so
    /// the union's machine compiles (no CS0136) and the guard reads the arm.
    /// </summary>
    private const string UnionShadows = """
        module Probe.UnionShadows

        union Reading {
          Captured(Amount: Integer)
          Skipped
        }

        union Gauge {
          Off
          On

          transitions {
            init Off
            Bump(n: Option<Integer>) {
              Off => On
                when match n {
                  Some(n) => n > 0
                  None => false
                }
              Off => Off
            }
            Reading {
              Captured c {
                Off => On
                  when match Reading.Captured(c.Amount) {
                    Captured(c) => c > 0
                    _ => false
                  }
                _ => unchanged
              }
              Skipped: _ => unchanged
            }

            verify "bump" {
              Bump(Off, Some(1)) == On
              Bump(Off, Some(0)) == Off
            }
            verify "reading" {
              [Reading.Captured(2)] == On
              [Reading.Captured(0)] == Off
            }
          }
        }
        """;

    [Fact]
    public void AUnionsGuard_MayRebindAFactsOrAnEntrysName_InAMatchArm()
    {
        Assert.Equal(
            [("bump", true), ("bump", true), ("reading", true), ("reading", true)],
            RunRows(UnionShadows));
    }

    private static List<(string Block, bool Passed)> RunRows(string source) =>
        EmittedManifest.EntriesIn(Compile(source))
            .Select(entry =>
            {
                var result = Trulic.Verification.VerificationExecutor.RunSingle(entry);
                return (entry.Block, result.State == Trulic.Verification.VerificationState.Verified);
            })
            .ToList();

    private static Assembly Compile(string source)
    {
        var module = TrulicParser.Parse(source);
        var analysis = SemanticAnalyzer.Analyze([module]);
        var errors = analysis.Diagnostics
            .Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error)
            .ToList();
        Assert.True(errors.Count == 0,
            "Semantic analysis reported errors:\n" + string.Join("\n", errors.Select(d => $"  {d.Code} {d.Location.Line},{d.Location.Column}: {d.Message}")));

        var emitted = CodeGenPipeline.EmitProject(analysis.Modules, ["Probe.trulic"], config: null).ToList();
        var compilation = CSharpCompilation.Create(
            "TransitionHandles_" + Guid.NewGuid().ToString("N"),
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        using var pe = new MemoryStream();
        RoslynCompilationAssert.EmitOrFail(compilation, pe, emitted, "transition handles");
        return Assembly.Load(pe.ToArray());
    }
}
