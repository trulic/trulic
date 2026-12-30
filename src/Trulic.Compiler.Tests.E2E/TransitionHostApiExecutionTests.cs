using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.CoreIr;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;
using Trulic.Runtime;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// The host API a <c>transitions</c> block generates (#744), compiled through
/// Roslyn and RUN: a <c>Can&lt;Command&gt;</c> question per transition, the
/// nested <c>Command</c> union, <c>Apply(state, command)</c>,
/// <c>Replay(commands)</c> from <c>init</c>, and a status column's
/// <c>Parse(string)</c> and <c>Name</c>. A stateless machine is driven from a
/// queue of commands, as a host that owns the status column drives it.
/// </summary>
public class TransitionHostApiExecutionTests
{
    [Theory]
    [InlineData(" ")]
    [InlineData("\n      ")]
    public void UpdateAfterRejectionChangesTheRecordOnlyOnSuccess(string separator)
    {
        var assembly = Compile($$"""
            module Test.Clause
            error E { Bad }
            union Light { Off, On }
            shape Lamp {
              State: Light
              Total: Integer
              transitions on State {
                Go(x: Integer): Off => On check x > 0 rejects E.Bad{{separator}}with { Total: Total + x }
              }
            }
            """);
        var lamp = new Machine(assembly, "Test.Clause", "Lamp");
        var light = new Machine(assembly, "Test.Clause", "Light");
        var off = lamp.RestoreRecord(("State", light.State("Off")), ("Total", 2L));
        var on = Property(lamp.Call("Go", off, 3L), "Value");
        Assert.Equal(light.State("On"), Property(on, "State"));
        Assert.Equal(5L, Property(on, "Total"));
        var error = Property(lamp.Call("Go", off, 0L), "Error");
        Assert.Equal("Bad", Property(error, "RejectedError").GetType().Name);
    }

    [Fact]
    public void ApplyKeepsDuplicatesAndReplayReturnsOnlyTheState()
    {
        var machine = new Machine(Compile("""
            module Test.Events
            error E { Invalid }
            union Notice { Added(N: Integer), Closed }
            union State {
              Open, Shut
              transitions {
                init Open
                Add(n: Integer): Open => Shut
                  check n > 0 rejects E.Invalid
                  emits Notice.Added(n)
                  emits Notice.Added(n)
                  emits Notice.Closed
                Reset: Shut => Open
              }
            }
            """), "Test.Events", "State");
        var open = machine.State("Open");
        var shut = machine.State("Shut");
        var add = machine.Command("Add", 2L);
        Assert.True((bool)machine.Call("CanAdd", open, 2L));
        Assert.False((bool)machine.Call("CanAdd", open, 0L));
        Assert.False((bool)Property(machine.Call("Apply", open, machine.Command("Add", 0L)), "IsOk"));
        foreach (var call in new[] { machine.Call("Add", open, 2L), machine.Call("Apply", open, add) })
        {
            var outcome = Property(call, "Value");
            Assert.Equal(shut, Property(outcome, "Result"));
            var events = ((IEnumerable<IDomainEvent>)Property(outcome, "Events")).ToArray();
            Assert.Equal(["Added", "Added", "Closed"], events.Select(e => e.GetType().Name));
            Assert.Equal([2L, 2L], events.Take(2).Select(e => (long)Property(e, "N")));
        }
        var reset = Property(machine.Call("Apply", shut, machine.Command("Reset")), "Value");
        Assert.Empty((IEnumerable<IDomainEvent>)Property(reset, "Events"));
        Assert.Equal(open, Property(machine.Call("Reset", shut), "Value"));
        var commands = Array.CreateInstance(machine.Commands, 1);
        commands.SetValue(add, 0);
        Assert.Equal(shut, Property(machine.Call("Replay", commands), "Value"));
    }

    [Fact]
    public void CheckedCommandsApplyAndReplayFromCreationWithEvents()
    {
        var assembly = Compile("""
            module Test.CheckedEvents
            error E { Invalid }
            type Positive: Integer
              check value > 0 rejects E.Invalid
            union Notice { Added, Closed }
            union State {
              Open, Shut
              transitions {
                Start(n: Positive): init => Open emits Notice.Added
                Close(n: Positive): Open => Shut emits Notice.Closed
              }
            }
            """);
        var machine = new Machine(assembly, "Test.CheckedEvents", "State");
        var one = Machine.Restore(assembly.GetType("Test.CheckedEvents.Positive")!, 1L);
        var close = machine.Command("Close", one);
        var outcome = Property(machine.Call("Apply", machine.State("Open"), close), "Value");
        Assert.Equal(machine.State("Shut"), Property(outcome, "Result"));
        Assert.Equal(["Closed"], ((IEnumerable<IDomainEvent>)Property(outcome, "Events")).Select(e => e.GetType().Name));
        var replay = ReplayOf(machine, machine.Command("Start", one), close);
        Assert.Equal(machine.State("Shut"), Property(replay, "Value"));
    }

    [Fact]
    public void DecoratedChecksUseTheArithmeticOfEachOverload()
    {
        const string source = """
            module Test.Overloads
            error E { Bad }
            union Light {
              Off
              On
              Dim
              transitions {
                Go(x: Integer): Off => On
                Go(x: Decimal): Off => Dim
                Go(x: Rational): Off => Off
              }
            }
            shape Lamp {
              State: Light
              transitions on State {
                Go check x + 1 > 0 rejects E.Bad
              }
            }
            """;
        var parsed = TrulicParser.Parse(source);
        foreach (var bound in new[] { HirBinder.Bind(parsed, [parsed]), SemanticAnalyzer.Analyze([parsed]).Hir.Single() })
        {
            var operations = CoreLowerer.Lower(bound).DeclarationsOf<CoreShape>().Single().Transitions!.Operations;
            Assert.Equal(["Integer", "Decimal", "Rational"], operations.Select(operation =>
            {
                var condition = Assert.Single(Assert.Single(operation.Arms).Checks).Condition;
                var sum = Assert.IsType<CoreBinary>(Assert.IsType<CoreBinary>(condition).Left);
                Assert.Equal(operation.Parameters.Single().Type, sum.Left.Type);
                return sum.Left.Type!.Name.Format();
            }));
        }

        var assembly = Compile(source);
        var lamp = new Machine(assembly, "Test.Overloads", "Lamp");
        var light = new Machine(assembly, "Test.Overloads", "Light");
        var off = lamp.RestoreRecord(("State", light.State("Off")));
        object Go(object x) => lamp.Transitions.GetMethod("Go", [lamp.Owner, x.GetType()])!.Invoke(null, [off, x])!;
        Assert.Equal(light.State("On"), Property(Property(Go(0L), "Value"), "State"));
        Assert.Equal(light.State("Dim"), Property(Property(Go(-0.5m), "Value"), "State"));
        Assert.Equal(light.State("Off"), Property(Property(Go((Rational)1L), "Value"), "State"));
        foreach (var rejected in new[] { Go(-1L), Go(-1.5m), Go((Rational)(-2L)) })
            Assert.Equal("Bad", Property(Property(rejected, "Error"), "RejectedError").GetType().Name);
    }

    private const string Lifecycle = """
        module Probe.HostApi

        union FailureReason {
          Transient
          Permanent
        }

        union DeletionStatus {
          NotAttempted
          DeletionCandidate
          Deleted
          Failed
          NeedsManualDeletion

          transitions {
            init NotAttempted
            MarkForReview: NotAttempted => DeletionCandidate
            Succeed: DeletionCandidate => Deleted
            Fail(reason: FailureReason, attempts: Integer) {
              DeletionCandidate => NeedsManualDeletion when reason == Permanent || attempts >= 3
              DeletionCandidate => Failed
            }
            Retry: Failed => DeletionCandidate

            verify "path" {
              MarkForReview(NotAttempted) == DeletionCandidate
              Succeed(DeletionCandidate) == Deleted
              Fail(DeletionCandidate, FailureReason.Permanent, 1) == NeedsManualDeletion
              Fail(DeletionCandidate, FailureReason.Transient, 1) == Failed
              Retry(Failed) == DeletionCandidate
              Succeed(NotAttempted) rejects NotAllowed
            }
          }
        }
        """;

    private static readonly string[] States =
        ["NotAttempted", "DeletionCandidate", "Deleted", "Failed", "NeedsManualDeletion"];

    private sealed class Machine(Assembly assembly, string module, string owner)
    {
        public Type Owner { get; } = assembly.GetType($"{module}.{owner}")!;
        public Type Transitions { get; } = assembly.GetType($"{module}.{owner}Transitions")!;

        public object State(string name)
        {
            if (Owner.GetField(name, BindingFlags.Public | BindingFlags.Static) is { } field)
                return field.GetValue(null)!;
            return Owner.GetProperty("Case") is not null
                ? Restore(Owner, new Dictionary<string, object?> { ["case"] = name })
                : Restore(Owner, name);
        }

        public object RestoreRecord(params (string Name, object? Value)[] fields)
        {
            var dict = new Dictionary<string, object?>(StringComparer.Ordinal);
            foreach (var (k, v) in fields) dict[k] = v;
            return Restore(Owner, dict);
        }

        public static object Restore(Type type, object? raw)
        {
            var result = typeof(DomainRestorer).GetMethod(nameof(DomainRestorer.Restore))!
                .MakeGenericMethod(type).Invoke(new DomainRestorer(), [raw])!;
            Assert.True((bool)Property(result, "IsSuccess"), $"Restore<{type.Name}> failed");
            return Property(result, "Value");
        }

        public object Variant(string union, string name) =>
            Owner.Assembly.GetType($"{Owner.Namespace}.{union}")!
                .GetField(name, BindingFlags.Public | BindingFlags.Static)!.GetValue(null)!;

        public MethodInfo? Method(string name) =>
            Transitions.GetMethod(name, BindingFlags.Public | BindingFlags.Static);

        public object Call(string name, params object[] args) => Method(name)!.Invoke(null, args)!;

        /// <summary>The nested command union, which lives on the type the block governs (#744 Q5).</summary>
        public Type Commands => Owner.GetNestedType("Command")!;

        public object Command(string entry, params object[] args) =>
            Activator.CreateInstance(Commands.GetNestedType(entry)!, args)!;
    }

    private static object Property(object value, string name) =>
        value.GetType().GetProperty(name)!.GetValue(value)!;

    [Fact]
    public void NullCommandField_PrecedesNotAllowed()
    {
        var machine = new Machine(Compile(Lifecycle), "Probe.HostApi", "DeletionStatus");
        var state = machine.State("NotAttempted");
        var command = machine.Command("Fail", null!, 1L);
        var queue = Array.CreateInstance(machine.Commands, 1);
        queue.SetValue(command, 0);

        void Invalid(string name, params object[] args) =>
            Assert.IsType<ArgumentNullException>(Assert.Throws<TargetInvocationException>(() => machine.Call(name, args)).InnerException);

        Invalid("Fail", state, null!, 1L);
        Invalid("CanFail", state, null!, 1L);
        Invalid("Apply", state, command);
        Invalid("Replay", queue);
        Invalid("IsTerminal", (object)null!);
    }

    [Fact]
    public void Replay_StopsBeforeAnInvalidCommandInAList()
    {
        var machine = new Machine(Compile(Lifecycle), "Probe.HostApi", "DeletionStatus");
        var commands = Array.CreateInstance(machine.Commands, 2);
        commands.SetValue(machine.Command("Succeed"), 0);
        commands.SetValue(machine.Command("Fail", null!, 1L), 1);
        var list = typeof(TrulicList).GetMethod(nameof(TrulicList.Of))!.MakeGenericMethod(machine.Commands).Invoke(null, [commands])!;

        foreach (var stream in new object[] { commands, list })
            Assert.Equal("NotAllowed(NotAttempted, Succeed)", Property(machine.Call("Replay", stream), "Error").ToString());
    }

    [Fact]
    public void Can_AnswersWhetherTheEntryWouldSucceed_ForEveryState()
    {
        var machine = new Machine(Compile(Lifecycle), "Probe.HostApi", "DeletionStatus");
        bool Can(string entry, params object[] args) => (bool)machine.Call("Can" + entry, args);

        Assert.Equal(
            [true, false, false, false, false],
            States.Select(s => Can("MarkForReview", machine.State(s))));
        Assert.Equal(
            [false, true, false, false, false],
            States.Select(s => Can("Succeed", machine.State(s))));
        Assert.Equal(
            [false, false, false, true, false],
            States.Select(s => Can("Retry", machine.State(s))));
        var permanent = machine.Variant("FailureReason", "Permanent");
        Assert.Equal(
            [false, true, false, false, false],
            States.Select(s => Can("Fail", machine.State(s), permanent, 1L)));
        // Each question agrees with its entry on every state.
        foreach (var state in States)
        {
            Assert.Equal(
                (bool)Property(machine.Call("Succeed", machine.State(state)), "IsOk"),
                Can("Succeed", machine.State(state)));
        }
    }

    [Fact]
    public void AQueueOfCommands_DrivesTheMachine_ThroughApply()
    {
        var machine = new Machine(Compile(Lifecycle), "Probe.HostApi", "DeletionStatus");
        var queue = new Queue<object>([
            machine.Command("MarkForReview"),
            machine.Command("Fail", machine.Variant("FailureReason", "Transient"), 1L),
            machine.Command("Retry"),
            machine.Command("Succeed"),
        ]);

        var state = machine.State("NotAttempted");
        var visited = new List<string>();
        while (queue.Count > 0)
        {
            var result = machine.Call("Apply", state, queue.Dequeue());
            Assert.True((bool)Property(result, "IsOk"));
            state = Property(result, "Value");
            visited.Add(state.GetType().Name);
        }
        Assert.Equal(["DeletionCandidate", "Failed", "DeletionCandidate", "Deleted"], visited);

        // A command the state does not list is the entry's own refusal.
        var refused = machine.Call("Apply", machine.State("NotAttempted"), machine.Command("Succeed"));
        Assert.False((bool)Property(refused, "IsOk"));
        Assert.Equal("NotAllowed(NotAttempted, Succeed)", Property(refused, "Error").ToString());

        // A command record carries the transition's parameters by name.
        var fail = machine.Command("Fail", machine.Variant("FailureReason", "Permanent"), 4L);
        Assert.Equal(4L, Property(fail, "Attempts"));
        Assert.Equal(["Fail", "MarkForReview", "Retry", "Succeed"],
            machine.Commands.GetNestedTypes().Select(t => t.Name).Order());
        // The command union is the state type's, not the transitions class's.
        Assert.Null(machine.Transitions.GetNestedType("Command"));
    }

    [Fact]
    public void Replay_FoldsFromInit_AndStopsAtTheFirstRejection()
    {
        var machine = new Machine(Compile(Lifecycle), "Probe.HostApi", "DeletionStatus");
        object Replay(params object[] commands)
        {
            var list = Array.CreateInstance(machine.Commands, commands.Length);
            for (var i = 0; i < commands.Length; i++) list.SetValue(commands[i], i);
            return machine.Call("Replay", list);
        }

        var empty = Replay();
        Assert.Equal(machine.State("NotAttempted"), Property(empty, "Value"));

        var deleted = Replay(machine.Command("MarkForReview"), machine.Command("Succeed"));
        Assert.Equal(machine.State("Deleted"), Property(deleted, "Value"));

        // The second command is refused, so the third is never applied.
        var stopped = Replay(machine.Command("MarkForReview"), machine.Command("Retry"), machine.Command("Succeed"));
        Assert.False((bool)Property(stopped, "IsOk"));
        Assert.Equal("NotAllowed(DeletionCandidate, Retry)", Property(stopped, "Error").ToString());
    }

    /// <summary>
    /// A union with type cases (#1241) that declares its graph runs the same
    /// host API: it emits as a struct, so each state is read through the
    /// value it holds, and a type case is a state no arrow here leaves. Its
    /// states carry no names alone, so it is no status column: no
    /// <c>Name</c>, and its <c>Parse</c> is its boundary parser's.
    /// </summary>
    [Fact]
    public void AUnionWithTypeCases_RunsTheHostApi()
    {
        var assembly = Compile("""
            module Probe.HostApi

            shape Card {
              Number: Integer
            }

            union Post(Card) {
              Draft
              Published
              Archived

              transitions {
                init Draft
                Publish: Draft => Published
                Archive: Published => Archived

                verify "path" {
                  Publish(Draft) == Published
                  Archive(Published) == Archived
                }
              }
            }
            """);
        var machine = new Machine(assembly, "Probe.HostApi", "Post");
        var card = Machine.Restore(machine.Owner, new Dictionary<string, object?>
        {
            ["case"] = "Card",
            ["value"] = Activator.CreateInstance(assembly.GetType("Probe.HostApi.Card")!, 3L)!,
        });

        Assert.True((bool)machine.Call("CanPublish", machine.State("Draft")));
        Assert.False((bool)machine.Call("CanPublish", machine.State("Published")));
        Assert.False((bool)machine.Call("CanPublish", card));

        var applied = machine.Call("Apply", machine.State("Draft"), machine.Command("Publish"));
        Assert.Equal(machine.State("Published"), Property(applied, "Value"));

        var commands = Array.CreateInstance(machine.Commands, 2);
        commands.SetValue(machine.Command("Publish"), 0);
        commands.SetValue(machine.Command("Archive"), 1);
        Assert.Equal(machine.State("Archived"), Property(machine.Call("Replay", commands), "Value"));

        Assert.True((bool)machine.Call("IsTerminal", machine.State("Archived")));
        Assert.False((bool)machine.Call("IsTerminal", machine.State("Draft")));
        Assert.Null(machine.Owner.GetProperty("Name"));
    }

    private const string Created = """
        module Probe.Created

        error OpenError {
          TooSmall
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
            }
          }
        }
        """;

    private static object ReplayOf(Machine machine, params object[] commands)
    {
        var list = Array.CreateInstance(machine.Commands, commands.Length);
        for (var i = 0; i < commands.Length; i++) list.SetValue(commands[i], i);
        return machine.Call("Replay", list);
    }

    [Fact]
    public void ACreationEntry_JoinsTheCommandUnion_AndReplayStartsFromIt()
    {
        var machine = new Machine(Compile(Created), "Probe.Created", "Account");

        Assert.Equal(["Close", "Freeze", "Start"], machine.Commands.GetNestedTypes().Select(t => t.Name).Order());
        var closed = ReplayOf(machine, machine.Command("Start", 10L), machine.Command("Freeze"), machine.Command("Close"));
        Assert.Equal(machine.State("Closed"), Property(closed, "Value"));

        // The creation entry's own rejection stops the fold.
        var small = ReplayOf(machine, machine.Command("Start", 5L), machine.Command("Freeze"));
        Assert.False((bool)Property(small, "IsOk"));
        Assert.Equal("TooSmall", Property(Property(small, "Error"), "RejectedError").GetType().Name);
    }

    [Fact]
    public void Replay_WhoseFirstCommandDoesNotCreate_IsNotAllowed_WithNoState()
    {
        var machine = new Machine(Compile(Created), "Probe.Created", "Account");

        var first = ReplayOf(machine, machine.Command("Freeze"));
        Assert.False((bool)Property(first, "IsOk"));
        Assert.Equal("NotAllowed(, Freeze)", Property(first, "Error").ToString());

        // Nothing was created: the fold never left `init`.
        var empty = ReplayOf(machine);
        Assert.Equal("NotAllowed(, init)", Property(empty, "Error").ToString());

        // A second creation command meets a state and is not allowed there.
        var twice = ReplayOf(machine, machine.Command("Start", 10L), machine.Command("Start", 20L));
        Assert.Equal("NotAllowed(Open, Start)", Property(twice, "Error").ToString());
    }

    [Fact]
    public void AStatusColumn_RoundTrips_ThroughNameAndParse()
    {
        var machine = new Machine(Compile(Lifecycle), "Probe.HostApi", "DeletionStatus");
        var parse = machine.Owner.GetMethod("Parse", BindingFlags.Public | BindingFlags.Static, [typeof(string)])!;

        foreach (var name in States)
        {
            var state = machine.State(name);
            Assert.Equal(name, Property(state, "Name"));
            var parsed = parse.Invoke(null, [name])!;
            if (name == "NotAttempted")
            {
                Assert.True((bool)Property(parsed, "IsSuccess"));
                Assert.Equal(state, Property(parsed, "Value"));
            }
            else
            {
                Assert.False((bool)Property(parsed, "IsSuccess"));
                var initErr = Assert.Single((IEnumerable<ParseError>)Property(parsed, "Errors"));
                Assert.Equal("InvalidInitialState", initErr.Code);
            }
            Assert.Equal(state, Machine.Restore(machine.Owner, name));
        }

        var unknown = parse.Invoke(null, ["Archived"])!;
        Assert.False((bool)Property(unknown, "IsSuccess"));
        var error = Assert.Single((IEnumerable<ParseError>)Property(unknown, "Errors"));
        Assert.Equal("UnknownUnionTag", error.Code);
    }

    [Fact]
    public void WithoutInit_NoReplayIsGenerated_ButApplyIs()
    {
        var machine = new Machine(Compile("""
            module Probe.NoInit

            union Light {
              Red
              Green

              transitions {
                Go: Red => Green
                Stop: Green => Red
              }
            }
            """), "Probe.NoInit", "Light");

        Assert.Null(machine.Method("Replay"));
        Assert.NotNull(machine.Method("Apply"));
        Assert.Equal(machine.State("Green"), Property(machine.Call("Apply", machine.State("Red"), machine.Command("Go")), "Value"));
    }

    [Fact]
    public void AFieldMachine_AsksWithItsChecks_AndAppliesCommandsToTheRecord()
    {
        var assembly = Compile("""
            module Probe.FieldHost

            error OrderError {
              WrongAmount
            }

            union OrderStatus {
              Draft
              Paid
              Shipped
            }

            shape Order {
              Status: OrderStatus
              Total: Integer
              PaidAmount: Integer

              transitions on Status {
                Pay(amount: Integer): Draft => Paid
                  check amount == Total rejects OrderError.WrongAmount
                  with { PaidAmount: amount }
                Ship: Paid => Shipped

                verify "pay" {
                  Pay(Order { Status: OrderStatus.Draft, Total: 5, PaidAmount: 0 }, 5) is { Status: OrderStatus.Paid, PaidAmount: 5 }
                  Pay(Order { Status: OrderStatus.Draft, Total: 5, PaidAmount: 0 }, 4) rejects OrderError.WrongAmount
                }
              }
            }
            """);
        var machine = new Machine(assembly, "Probe.FieldHost", "Order");
        var status = assembly.GetType("Probe.FieldHost.OrderStatus")!;
        object Status(string name) => status.GetField(name, BindingFlags.Public | BindingFlags.Static)!.GetValue(null)!;
        var order = machine.RestoreRecord(("Status", Status("Draft")), ("Total", 5L), ("PaidAmount", 0L));

        // `Can` is true exactly when the entry succeeds: the check counts.
        Assert.True((bool)machine.Call("CanPay", order, 5L));
        Assert.False((bool)machine.Call("CanPay", order, 4L));
        Assert.False((bool)machine.Call("CanShip", order));

        var paid = Property(machine.Call("Apply", order, machine.Command("Pay", 5L)), "Value");
        Assert.Equal(Status("Paid"), Property(paid, "Status"));
        Assert.Equal(5L, Property(paid, "PaidAmount"));

        // A field machine has no seed for a whole record, so no `Replay`.
        Assert.Null(machine.Method("Replay"));
        // The governed union is a status column.
        Assert.Equal("Paid", Property(Status("Paid"), "Name"));
    }

    private const string Decorated = """
        module Probe.Decorated

        error OrderError {
          WrongAmount
          BadStamp
        }

        union OrderStatus {
          Draft
          Paid
          Shipped

          transitions {
            Pay(at: Integer): Draft => Paid
              check at > 0 rejects OrderError.BadStamp
            Ship: Paid => Shipped

            verify "lifecycle" {
              Pay(Draft, 1) == Paid
              Pay(Draft, 0) rejects OrderError.BadStamp
              Ship(Paid) == Shipped
            }
          }
        }

        shape Order {
          Status: OrderStatus
          Total: Integer
          PaidAmount: Integer

          transitions on Status {
            Pay(amount: Integer)
              check amount == Total rejects OrderError.WrongAmount
              with { PaidAmount: amount }

            verify "pay" {
              Pay(Order { Status: OrderStatus.Draft, Total: 5, PaidAmount: 0 }, 1, 5) is { Status: OrderStatus.Paid, PaidAmount: 5 }
              Pay(Order { Status: OrderStatus.Draft, Total: 5, PaidAmount: 0 }, 1, 4) rejects OrderError.WrongAmount
            }
          }
        }

        entity Receipt {
          Id: Uuid
          Stage: OrderStatus
          transitions on Stage { }
        }
        """;

    [Fact]
    public void ADecoratedUnion_KeepsItsQuestions_AndNoProducer()
    {
        // #744 Q5, AC5: once a shape decorates the union's graph, the union
        // answers `Can` and `IsTerminal`, and nothing outside the assembly
        // can produce one of its states through it.
        var union = new Machine(Compile(Decorated), "Probe.Decorated", "OrderStatus");

        Assert.True((bool)union.Call("CanPay", union.State("Draft"), 1L));
        Assert.False((bool)union.Call("CanPay", union.State("Draft"), 0L));
        Assert.False((bool)union.Call("CanShip", union.State("Draft")));
        Assert.True((bool)union.Call("IsTerminal", union.State("Shipped")));

        Assert.Null(union.Method("Pay"));
        Assert.Null(union.Method("Ship"));
        var pay = union.Transitions.GetMethod("Pay", BindingFlags.NonPublic | BindingFlags.Static)!;
        Assert.True(pay.IsAssembly);
        Assert.Null(union.Method("Apply"));
        Assert.Null(union.Method("Replay"));
        Assert.Null(union.Owner.GetNestedType("Command"));
    }

    [Fact]
    public void ShapeAndEntityShareTheUnionCheckAndKeepSeparateCommands()
    {
        var assembly = Compile(Decorated);
        var machine = new Machine(assembly, "Probe.Decorated", "Order");
        var status = new Machine(assembly, "Probe.Decorated", "OrderStatus");
        var order = machine.RestoreRecord(("Status", status.State("Draft")), ("Total", 5L), ("PaidAmount", 0L));

        var receipts = new Machine(assembly, "Probe.Decorated", "Receipt");
        var id = Guid.NewGuid();
        var receipt = receipts.RestoreRecord(("Id", id), ("Stage", status.State("Draft")));
        var refused = receipts.Call("Pay", receipt, 0L);
        Assert.Equal("BadStamp", Property(Property(refused, "Error"), "RejectedError").GetType().Name);
        var settled = Property(receipts.Call("Apply", receipt, receipts.Command("Pay", 1L)), "Value");
        Assert.Equal(status.State("Paid"), Property(settled, "Stage"));
        Assert.Equal(id, Property(settled, "Id"));

        // `at` is the union's, `amount` the shape's: both checks count.
        Assert.True((bool)machine.Call("CanPay", order, 1L, 5L));
        Assert.False((bool)machine.Call("CanPay", order, 0L, 5L));
        Assert.False((bool)machine.Call("CanPay", order, 1L, 4L));
        Assert.False((bool)machine.Call("CanShip", order));

        var stamp = machine.Call("Pay", order, 0L, 5L);
        Assert.Equal("BadStamp", Property(Property(stamp, "Error"), "RejectedError").GetType().Name);
        var amount = machine.Call("Pay", order, 1L, 4L);
        Assert.Equal("WrongAmount", Property(Property(amount, "Error"), "RejectedError").GetType().Name);

        var paid = Property(machine.Call("Apply", order, machine.Command("Pay", 1L, 5L)), "Value");
        Assert.Equal(status.State("Paid"), Property(paid, "Status"));
        Assert.Equal(5L, Property(paid, "PaidAmount"));
        var shipped = Property(machine.Call("Apply", paid, machine.Command("Ship")), "Value");
        Assert.Equal(status.State("Shipped"), Property(shipped, "Status"));

        Assert.Equal(["Pay", "Ship"], machine.Commands.GetNestedTypes().Select(t => t.Name).Order());
        Assert.Equal(1L, Property(machine.Command("Pay", 1L, 5L), "At"));
        // A field machine has no seed for a whole record, so no `Replay`.
        Assert.Null(machine.Method("Replay"));
    }

    [Fact]
    public void TheIssuesExample_ShapeClausesRejectTheShapesErrorUnion_WhenTheUnionRejectsNothing()
    {
        // #744 F2, the issue's example (with Decimal for Money): the union owns the graph and rejects
        // nothing; the shape's clauses reject its own error union. Its rows
        // run.
        const string source = """
            module Probe.IssueExample

            error OrderError {
              WrongAmount
            }

            union OrderStatus {
              Draft
              Paid
              Shipped

              transitions {
                init Draft
                Pay: Draft => Paid
                Ship: Paid => Shipped

                verify "lifecycle" {
                  Pay(Draft) == Paid
                  Ship(Paid) == Shipped
                }
              }
            }

            shape Order {
              Status: OrderStatus
              Total: Decimal
              PaidAmount: Decimal

              transitions on Status {
                Pay(amount: Decimal)
                  check amount == Total rejects OrderError.WrongAmount
                  with { PaidAmount: amount }

                verify "pay" {
                  Pay(Order { Status: OrderStatus.Draft, Total: 5.00, PaidAmount: 0.00 }, 5.00) is { Status: OrderStatus.Paid, PaidAmount: 5.00 }
                  Pay(Order { Status: OrderStatus.Draft, Total: 5.00, PaidAmount: 0.00 }, 4.00) rejects OrderError.WrongAmount
                }
              }
            }

            error InvoiceError { MissingReference }

            shape Invoice {
              Status: OrderStatus

              transitions on Status {
                Pay(reference: Integer)
                  check reference > 0 rejects InvoiceError.MissingReference

                verify "reference" {
                  Pay(Invoice { Status: OrderStatus.Draft }, 1) is { Status: OrderStatus.Paid }
                  Pay(Invoice { Status: OrderStatus.Draft }, 0) rejects InvoiceError.MissingReference
                }
              }
            }
            """;
        var rows = RunRows(source);
        Assert.Equal(["lifecycle", "lifecycle", "pay", "pay", "reference", "reference"], rows.Select(row => row.Block).Order());
        Assert.All(rows, row => Assert.True(row.Passed, row.Block));
    }

    [Fact]
    public void TheDecoratingShape_AnswersIsTerminal_AsItsUnionDoes()
    {
        // #744 F5: `Found` is entered, but no route from `init` reaches it.
        var assembly = Compile("""
            module Probe.Terminal

            union OrderStatus {
              Draft
              Paid
              Lost
              Found

              transitions {
                init Draft
                Pay: Draft => Paid
                Recover: Lost => Found
              }
            }

            shape Order {
              Status: OrderStatus

              transitions on Status { }
            }
            """);
        var union = new Machine(assembly, "Probe.Terminal", "OrderStatus");
        var shape = new Machine(assembly, "Probe.Terminal", "Order");
        bool ShapeIsTerminal(string state) =>
            (bool)shape.Call("IsTerminal", shape.RestoreRecord(("Status", union.State(state))));
        foreach (var state in new[] { "Draft", "Paid", "Lost", "Found" })
            Assert.Equal((bool)union.Call("IsTerminal", union.State(state)), ShapeIsTerminal(state));
        Assert.False(ShapeIsTerminal("Found"));
        Assert.True(ShapeIsTerminal("Paid"));
    }

    [Fact]
    public void ADecoratingShapeInAnotherModule_RunsTheUnionsGuard_ThroughTheUnionsEntry()
    {
        // Recheck F1, probe G: the union's guard calls `Big`, a function of
        // the union's module the shape's module does not import. The shape's
        // entry asks the union's internal entry for the move, then applies
        // its own clauses; its rows, and a row through the union's own
        // `rejects`, run.
        var assembly = CompileModules(
            """
            module Cross.Lifecycle

            error StampError {
              BadStamp
            }

            pure Big(n: Integer): Boolean
            {
              return n > 9

              verify "big" {
                (10) == true
                (9) == false
              }
            }

            union OrderStatus {
              Draft
              Paid
              Shipped

              transitions {
                Pay(at: Integer) {
                  Draft => Shipped when Big(at)
                  Draft => Paid
                }
                Ship(at: Integer): Paid => Shipped
                  check at > 0 rejects StampError.BadStamp

                verify "lifecycle" {
                  Pay(Draft, 10) == Shipped
                  Pay(Draft, 1) == Paid
                  Ship(Paid, 1) == Shipped
                  Ship(Paid, 0) rejects StampError.BadStamp
                }
              }
            }
            """,
            """
            module Cross.Order

            import Cross.Lifecycle { OrderStatus, StampError }

            shape Order {
              Status: OrderStatus
              PaidAmount: Integer

              transitions on Status {
                Pay(amount: Integer)
                  with { PaidAmount: amount }

                verify "pay" {
                  Pay(Order { Status: OrderStatus.Draft, PaidAmount: 0 }, 1, 5) is { Status: OrderStatus.Paid, PaidAmount: 5 }
                  Pay(Order { Status: OrderStatus.Draft, PaidAmount: 0 }, 10, 5) is { Status: OrderStatus.Shipped, PaidAmount: 5 }
                  Ship(Order { Status: OrderStatus.Paid, PaidAmount: 5 }, 0) rejects StampError.BadStamp
                  Ship(Order { Status: OrderStatus.Draft, PaidAmount: 5 }, 1) rejects NotAllowed
                }
              }
            }
            """);
        var rows = EmittedManifest.EntriesIn(assembly)
            .Select(entry =>
            {
                var result = Trulic.Verification.VerificationExecutor.RunSingle(entry);
                return (entry.Block, Passed: result.State == Trulic.Verification.VerificationState.Verified);
            })
            .ToList();
        Assert.Contains(rows, row => row.Block == "pay");
        Assert.All(rows, row => Assert.True(row.Passed, row.Block));

        var machine = new Machine(assembly, "Cross.Order", "Order");
        var status = new Machine(assembly, "Cross.Lifecycle", "OrderStatus");
        var order = machine.RestoreRecord(("Status", status.State("Draft")), ("PaidAmount", 0L));
        Assert.Equal(status.State("Shipped"), Property(Property(machine.Call("Pay", order, 10L, 5L), "Value"), "Status"));
        Assert.True((bool)machine.Call("CanPay", order, 1L, 5L));
        Assert.False((bool)machine.Call("CanShip", order, 1L));
    }

    [Fact]
    public void AShapeDecoratingAGenericUnionInstance_TakesTheInstancesParameterTypes()
    {
        // Codex E1: `Content: Box<Integer>` decorates `Box<T>`. The union's
        // `v: T` is `v: Integer` on the shape, and the shape's entry calls
        // the union's entry at that instance.
        var assembly = Compile("""
            module Probe.GenericDecorated

            union Box<T> {
              Empty
              Full(V: T)

              transitions {
                Make: init => Empty
                Fill(v: T): Empty => Full(v)
                Clear: Full => Empty
              }
            }

            shape Crate {
              Content: Box<Integer>
              Count: Integer

              transitions on Content {
                Fill(n: Integer)
                  with { Count: n }

                verify "fill" {
                  Fill(Crate { Content: Box.Empty, Count: 0 }, 7, 1) is { Count: 1 }
                }
              }
            }
            """);
        Assert.All(EmittedManifest.EntriesIn(assembly), entry =>
        {
            var result = Trulic.Verification.VerificationExecutor.RunSingle(entry);
            Assert.Equal(Trulic.Verification.VerificationState.Verified, result.State);
        });

        var crate = assembly.GetType("Probe.GenericDecorated.Crate")!;
        var fill = assembly.GetType("Probe.GenericDecorated.CrateTransitions")!
            .GetMethod("Fill", BindingFlags.Public | BindingFlags.Static)!;
        Assert.Equal([crate, typeof(long), typeof(long)], fill.GetParameters().Select(p => p.ParameterType));

        var make = assembly.GetType("Probe.GenericDecorated.BoxTransitions")!
            .GetMethod("Make", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)!
            .MakeGenericMethod(typeof(long));
        var empty = Property(make.Invoke(null, [])!, "Value");
        var filled = Property(fill.Invoke(null, [Machine.Restore(crate, new Dictionary<string, object?> { ["Content"] = empty, ["Count"] = 0L }), 7L, 2L])!, "Value");
        Assert.Equal(2L, Property(filled, "Count"));
        Assert.Equal(7L, Property(Property(filled, "Content"), "V"));
    }

    [Fact]
    public void ADecoratingShape_OverAnOverloadedTransition_CallsTheOverloadItTakes()
    {
        // Codex E4: the union's `Go(x)` comes before `Go(x, y)`. The shape's
        // two-parameter `Go` passes both on, to the union's `Go(x, y)`.
        var assembly = Compile("""
            module Probe.Overloaded

            union Light {
              Off
              On
              Dim

              transitions {
                Go(x: Integer): Off => On
                Go(x: Integer, y: Integer): Off => Dim
              }
            }

            shape Lamp {
              State: Light

              transitions on State { }
            }
            """);
        var lamp = new Machine(assembly, "Probe.Overloaded", "Lamp");
        var light = new Machine(assembly, "Probe.Overloaded", "Light");
        var off = lamp.RestoreRecord(("State", light.State("Off")));
        object Go(params object[] args) =>
            Property(lamp.Transitions.GetMethod("Go", [lamp.Owner, .. args.Select(a => a.GetType())])!
                .Invoke(null, [off, .. args])!, "Value");

        Assert.Equal(light.State("On"), Property(Go(1L), "State"));
        Assert.Equal(light.State("Dim"), Property(Go(1L, 2L), "State"));
    }

    private static Assembly CompileModules(params string[] sources)
    {
        var modules = sources.Select(source => TrulicParser.Parse(source)).ToList();
        var analysis = SemanticAnalyzer.Analyze(modules);
        var errors = analysis.Diagnostics
            .Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error)
            .ToList();
        Assert.True(errors.Count == 0,
            "Semantic analysis reported errors:\n" + string.Join("\n", errors.Select(d => $"  {d.Code} {d.Location.Line},{d.Location.Column}: {d.Message}")));

        var emitted = CodeGenPipeline.EmitProject(
            analysis.Modules, [.. modules.Select((m, i) => $"Module{i}.trulic")], config: null).ToList();
        var compilation = CSharpCompilation.Create(
            "TransitionHostApi_" + Guid.NewGuid().ToString("N"),
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        using var pe = new MemoryStream();
        RoslynCompilationAssert.EmitOrFail(compilation, pe, emitted, "transition host API");
        return Assembly.Load(pe.ToArray());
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
            "Semantic analysis reported errors:\n" + string.Join("\n", errors.Select(d => $"  {d.Code}: {d.Message}")));

        var emitted = CodeGenPipeline.EmitProject(analysis.Modules, ["Probe.trulic"], config: null).ToList();
        var compilation = CSharpCompilation.Create(
            "TransitionHostApi_" + Guid.NewGuid().ToString("N"),
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        using var pe = new MemoryStream();
        RoslynCompilationAssert.EmitOrFail(compilation, pe, emitted, "transition host API");
        return Assembly.Load(pe.ToArray());
    }
}
