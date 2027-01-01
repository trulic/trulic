using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Store.Orders;
using Xunit;
using static Store.Orders.Order;

namespace Trulic.HostTesting.Tests;

public class HostCheckTests
{
    private static readonly Order Draft = OrderExamples.New;
    private static readonly Money Price = Draft.Total;
    private static readonly Money TooLittle = (Money)19.99m;

    private static readonly HostCase<Order, Command> Underpayment =
        new("an underpayment, then the price", Draft, [new Command.Pay(TooLittle), new Command.Pay(Price), new Command.Ship()]);

    private static readonly HostCase<Order, Command> Payment =
        new("payment and shipment", Draft, [new Command.Pay(Price), new Command.Ship()]);

    private static readonly HostCase<Order, Command> EarlyShipment =
        new("a shipment before the payment", Draft, [new Command.Ship(), new Command.Cancel("late")]);

    private static Task<HostReport> RunAsync(OrderHost host, params HostCase<Order, Command>[] cases) =>
        HostCheck.RunAsync(host, (order, command) => OrderTransitions.Apply(order, command), cases);

    private static async Task<string> FailureAsync(OrderHost host, params HostCase<Order, Command>[] cases) =>
        (await Assert.ThrowsAsync<HostCheckException>(() => RunAsync(host, cases))).Message;

    private static Order Paid(Order order) => OrderTransitions.Apply(order, new Command.Pay(order.Total)).Value.Result;

    [Fact]
    public async Task A_Host_That_Agrees_Passes_And_The_Report_States_What_Ran()
    {
        var report = await RunAsync(new OrderHost(), Underpayment, Payment, EarlyShipment);

        Assert.Equal("""
            Host check of Order: 3 cases agree.

            AGREES: an underpayment, then the price
              1. Pay(19.99): rejected with InvalidPayment { Expected: 20, Received: 19.99 }
              2. Pay(20): accepted
              3. Ship: accepted

            AGREES: payment and shipment
              1. Pay(20): accepted
              2. Ship: accepted

            AGREES: a shipment before the payment
              1. Ship: rejected with NotAllowed(Draft, Ship)
              2. Cancel("late"): accepted

            Compared: Id, Total, Customer, Lines, Labels, Note, Status, events, answers, rejection details.
            """, report.ToString());
    }

    [Fact]
    public async Task A_Rejected_Payment_That_The_Host_Saves_Is_Found_At_Its_Step()
    {
        // The next payment saves the right state, so the last state of the case is correct.
        var host = new OrderHost { Save = (before, command, next) => command is Command.Pay && before.Status is OrderStatus.Variants.Draft ? Paid(before) : next };

        Assert.Equal("""
            Host check of Order: 1 case agrees, 1 case differs.

            DIFFERS: an underpayment, then the price
              1. Pay(19.99): rejected with InvalidPayment { Expected: 20, Received: 19.99 }. The host differs:
                 Status: the rule has Draft, the host has Paid(20)
              Not run: 2. Pay(20), 3. Ship

            AGREES: payment and shipment
              1. Pay(20): accepted
              2. Ship: accepted

            Compared: Id, Total, Customer, Lines, Labels, Note, Status, events, answers, rejection details.
            """, await FailureAsync(host, Underpayment, Payment));
    }

    [Fact]
    public async Task Export_keeps_the_first_difference_and_the_gaps_without_test_values()
    {
        var test = GetType().GetMethod(nameof(Export_keeps_the_first_difference_and_the_gaps_without_test_values))!;
        var resets = 0;
        var host = new OrderHost
        {
            Reset = _ => { if (++resets == 2) throw new TimeoutException("private failure"); },
            Save = (before, command, next) => command is Command.Pay && resets == 1 ? Paid(before) : next,
            Expose = order => resets == 4 && order.Status is OrderStatus.Variants.Paid
                ? new HostState<Order>()
                : new HostState<Order>()
                    .NotExposed(o => o.Id).NotExposed(o => o.Total).NotExposed(o => o.Customer)
                    .NotExposed(o => o.Lines).NotExposed(o => o.Labels).NotExposed(o => o.Note)
                    .Case(o => o.Status, order.Status is OrderStatus.Variants.Paid ? "Paid" : "Draft"),
            Show = _ => HostEvents.NotExposed,
        };
        var refusal = new HostCase<Order, Command>("private name", Draft, [new Command.Pay(TooLittle)]);
        var failure = await Assert.ThrowsAsync<HostCheckException>(() => RunAsync(host, Underpayment, refusal, refusal, Payment, refusal));
        var app = GetType().Assembly;
        var domain = typeof(Order).Assembly;
        static string Hash(System.Reflection.Assembly file) =>
            Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(file.Location)));
        var pay = """{"module":"Store.Orders","owner":"Order","key":"Pay"}""";
        var scope = """
            "compared":["answers","rejection details","Status (case only)"],"ignored":["Id","Total","Customer","Lines","Labels","Note","events"]
            """;
        var notRun = """
            "result":"notRun","compared":[],"ignored":[],"difference":null
            """;
        var expected = $$$"""
            {
              "version":1,"test":"{{{GetType().FullName}}}.{{{test.Name}}}",
              "application":["{{{Hash(domain)}}}","{{{Hash(app)}}}"],"domain":"{{{Hash(domain)}}}",
              "cases":[
                {"result":"differs","steps":[
                  {"command":{{{pay}}},"result":"differs",{{{scope}}},"difference":"Status"},
                  {"command":{{{pay}}},{{{notRun}}}},
                  {"command":{"module":"Store.Orders","owner":"Order","key":"Ship"},{{{notRun}}}}
                ]},
                {"result":"noVerdict","steps":[{"command":{{{pay}}},{{{notRun}}}}]},
                {"result":"agrees","steps":[{"command":{{{pay}}},"result":"agrees",{{{scope}}},"difference":null}]},
                {"result":"noVerdict","steps":[
                  {"command":{{{pay}}},"result":"noVerdict","compared":[],"ignored":[],"difference":null},
                  {"command":{"module":"Store.Orders","owner":"Order","key":"Ship"},{{{notRun}}}}
                ]},
                {"result":"notRun","steps":[{"command":{{{pay}}},{{{notRun}}}}]}
              ]
            }
            """;
        var json = failure.Report.ToJson(test, app);
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(expected), JsonNode.Parse(json)), json);
        var success = (await RunAsync(host, refusal)).ToJson(test, app);
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(json)!["cases"]![2], JsonNode.Parse(success)!["cases"]![0]));
    }

    private sealed class Fixture<T>
    {
        public void Retry() { }
    }

    [Fact]
    public async Task The_export_names_the_part_without_a_payload_or_generic_type_arguments()
    {
        var test = typeof(Fixture<Order>).GetMethod(nameof(Fixture<Order>.Retry))!;
        async Task<JsonNode> Step(OrderHost host, HostCase<Order, Command> input)
        {
            var failure = await Assert.ThrowsAsync<HostCheckException>(() => RunAsync(host, input));
            var json = JsonNode.Parse(failure.Report.ToJson(test, GetType().Assembly))!;
            Assert.Equal("Trulic.HostTesting.Tests.HostCheckTests+Fixture`1.Retry", (string?)json["test"]);
            return json["cases"]![0]!["steps"]![0]!;
        }
        var rejection = await Step(new OrderHost
        {
            Answer = (_, _) => HostAnswer.Rejected(OrderError.InvalidPayment(Price, Price)),
        }, Underpayment);
        Assert.Equal("rejection.Received", (string?)rejection["difference"]);
        var name = await Step(new OrderHost { Answer = (_, _) => HostAnswer.Rejected("private") }, Underpayment);
        Assert.Equal("rejection name", (string?)name["difference"]);
        Assert.Equal("rejection name", (string?)name["compared"]![1]);
        var payload = await Step(new OrderHost
        {
            Publish = (_, _) => [new OrderEvent.Variants.OrderPaid(Draft.Id, TooLittle)],
        }, Payment);
        Assert.Equal("events[1].Amount", (string?)payload["difference"]);
        var phone = await Step(new OrderHost
        {
            Expose = order => new HostState<Order>().NotExposed(o => o.Id).NotExposed(o => o.Total)
                .NotExposed(o => o.Customer.Id).NotExposed(o => o.Customer.Name)
                .Field(o => o.Customer.Phone, order.Status is OrderStatus.Variants.Draft ? order.Customer.Phone : "private")
                .NotExposed(o => o.Lines).NotExposed(o => o.Labels).NotExposed(o => o.Note).NotExposed(o => o.Status),
        }, Payment);
        Assert.Equal("Customer.Phone", (string?)phone["difference"]);
        Assert.DoesNotContain("private", phone.ToJsonString());
        Assert.DoesNotContain(Draft.Customer.Phone, phone.ToJsonString());
    }

    [Fact]
    public async Task An_Extra_Event_And_An_Illegal_Shipment_Are_Separate_Differences()
    {
        var host = new OrderHost
        {
            Save = (before, command, next) => command is Command.Ship ? OrderTransitions.Apply(Paid(before), command) is { IsOk: true } shipped ? shipped.Value.Result : next : next,
            Answer = (command, answer) => command is Command.Ship ? HostAnswer.Accepted : answer,
            Publish = (command, events) => command is Command.Pay ? [.. events, .. events] : events,
        };

        Assert.Equal("""
            Host check of Order: 2 cases differ.

            DIFFERS: an underpayment, then the price
              1. Pay(19.99): rejected with InvalidPayment { Expected: 20, Received: 19.99 }
              2. Pay(20): accepted. The host differs:
                 events: the rule has none after event 1, the host has OrderPaid { Order: 6, Amount: 20 }
              Not run: 3. Ship

            DIFFERS: a shipment before the payment
              1. Ship: rejected with NotAllowed(Draft, Ship). The host differs:
                 answer: the rule rejects the step, the host accepts it
                 Status: the rule has Draft, the host has Shipped
              Not run: 2. Cancel("late")

            Compared: Id, Total, Customer, Lines, Labels, Note, Status, events, answers, rejection details.
            """, await FailureAsync(host, Underpayment, EarlyShipment));
    }

    [Fact]
    public async Task A_Failed_Reset_Or_Step_Gives_No_Verdict_And_The_Other_Cases_Run()
    {
        var resets = 0;
        var failure = new TimeoutException("a@b.example");
        var host = new OrderHost
        {
            Reset = _ => { if (resets++ == 0) throw failure; },
            Answer = (command, answer) => command is Command.Cancel ? throw new InvalidOperationException() : answer,
        };

        var thrown = await Assert.ThrowsAsync<HostCheckException>(() => RunAsync(host, Payment, EarlyShipment, Underpayment));

        Assert.Same(failure, thrown.InnerException);
        Assert.Equal("""
            Host check of Order: 1 case agrees, 2 without a verdict.

            NO VERDICT: payment and shipment
              Start: no verdict. ResetAsync threw System.TimeoutException.
              Not run: 1. Pay(20), 2. Ship

            NO VERDICT: a shipment before the payment
              1. Ship: rejected with NotAllowed(Draft, Ship)
              2. Cancel("late"): no verdict. RunStepAsync threw System.InvalidOperationException.

            AGREES: an underpayment, then the price
              1. Pay(19.99): rejected with InvalidPayment { Expected: 20, Received: 19.99 }
              2. Pay(20): accepted
              3. Ship: accepted

            Compared: Id, Total, Customer, Lines, Labels, Note, Status, events, answers, rejection details.
            """, thrown.Message);
    }

    [Fact]
    public async Task A_Failed_Observation_Gives_No_Verdict()
    {
        var reads = 0;
        var host = new OrderHost { Show = events => reads++ == 1 ? throw new TimeoutException() : events };

        Assert.Contains("""
              1. Pay(20): no verdict. ObserveAsync threw System.TimeoutException.
              Not run: 2. Ship
            """, await FailureAsync(host, Payment));
    }

    [Fact]
    public async Task A_Reset_That_Leaves_Old_Data_Gives_No_Verdict()
    {
        var host = new OrderHost
        {
            Expose = order => new HostState<Order>().Field(o => o, Paid(order)),
            Show = events => [.. events, new OrderEvent.Variants.OrderShipped(Draft.Id)],
        };

        Assert.Contains("""
              Start: no verdict. ResetAsync did not put the host at the start:
                 Status: the rule has Draft, the host has Paid(20)
                 events: the rule has none, the host has OrderShipped(6)
              Not run: 1. Pay(20), 2. Ship
            """, await FailureAsync(host, Payment));
    }

    [Fact]
    public async Task A_Field_That_The_Host_Does_Not_Name_Stops_The_Check()
    {
        var host = new OrderHost
        {
            Expose = order => new HostState<Order>()
                .Field(o => o.Id, order.Id)
                .Field(o => o.Total, order.Total)
                .Field(o => o.Customer.Name, order.Customer.Name)
                .Field(o => o.Lines, order.Lines)
                .Field(o => o.Labels, order.Labels)
                .Case(o => o.Status, "Draft"),
        };

        Assert.Equal("""
            Host check of Order: 1 without a verdict, 1 not run.

            NO VERDICT: payment and shipment
              Start: no verdict. The observation does not name each field. Give its value with .Field, or accept the gap:
                 .NotExposed(state => state.Customer.Id)
                 .NotExposed(state => state.Customer.Phone)
                 .NotExposed(state => state.Note)
              Not run: 1. Pay(20), 2. Ship

            NOT RUN: a shipment before the payment

            """, await FailureAsync(host, Payment, EarlyShipment));
    }

    [Fact]
    public async Task The_Report_Names_Each_Part_That_The_Author_Accepts_As_Not_Exposed()
    {
        static HostState<Order> Row(Order order) => new HostState<Order>()
            .Field(o => o.Id, order.Id)
            .Field(o => o.Total, order.Total)
            .Field(o => o.Customer.Name, order.Customer.Name)
            .NotExposed(o => o.Customer.Id)
            .NotExposed(o => o.Customer.Phone)
            .NotExposed(o => o.Lines)
            .NotExposed(o => o.Labels)
            .NotExposed(o => o.Note)
            .Case(o => o.Status, order.Status.GetType().Name);
        HostAnswer Http(Command command, HostAnswer answer) =>
            command is Command.Ship ? HostAnswer.NotExposed : answer == HostAnswer.Accepted ? answer : HostAnswer.Rejected("InvalidPayment");

        var report = await RunAsync(
            new OrderHost { Expose = Row, Answer = Http, Show = _ => HostEvents.NotExposed }, Underpayment);

        Assert.EndsWith("""
            Compared: Id, Total, Customer.Name, Status (case only), answers (2 of 3).
            Not exposed: Customer.Id, Customer.Phone, Lines, Labels, Note, events, rejection details.
            """, report.ToString());

        var host = new OrderHost
        {
            Expose = order => Row(order.Status is OrderStatus.Variants.Paid ? Draft : order),
            Answer = Http,
            Show = _ => HostEvents.NotExposed,
        };
        Assert.Contains("""
              2. Pay(20): accepted. The host differs:
                 Status: the rule has Paid, the host has Draft
              Not run: 3. Ship
            """, await FailureAsync(host, Underpayment));
    }

    [Fact]
    public async Task A_Step_After_Which_The_Host_Exposes_Nothing_Gives_No_Verdict()
    {
        var ran = 0;
        var host = new OrderHost
        {
            Save = (_, _, next) => { ran++; return next; },
            Expose = order => ran < 2 ? new HostState<Order>().Field(o => o, order) : new HostState<Order>().NotExposed(o => o),
            Answer = (_, answer) => ran < 2 ? answer : HostAnswer.NotExposed,
            Show = events => ran < 2 ? events : HostEvents.NotExposed,
        };

        // The first step and each reset show the order, and that proves nothing about the second step.
        Assert.Equal("""
            Host check of Order: 2 without a verdict.

            NO VERDICT: payment and shipment
              1. Pay(20): accepted
              2. Ship: no verdict. The host exposes no field, event or answer, so the check compared nothing.

            NO VERDICT: a shipment before the payment
              1. Ship: no verdict. The host exposes no field, event or answer, so the check compared nothing.
              Not run: 2. Cancel("late")

            Compared: Id (2 of 5), Total (2 of 5), Customer (2 of 5), Lines (2 of 5), Labels (2 of 5), Note (2 of 5), Status (2 of 5), events (2 of 5), answers (1 of 3).
            """, await FailureAsync(host, Payment, EarlyShipment));
    }

    /// <summary>The generated equality of an entity reads only its identity, so a host can save another customer name and
    /// still give an equal value.</summary>
    [Fact]
    public async Task Each_Field_Is_Compared_At_Any_Depth()
    {
        var other = Order.Parse(System.Text.Json.JsonDocument.Parse("""
            {
              "Id": 6, "Total": 20.00,
              "Customer": { "Id": 1, "Name": "Bo", "Phone": "555-0199" },
              "Lines": [{ "Sku": "A", "Count": 3 }, { "Sku": "B", "Count": 1 }],
              "Labels": { "gift": "no", "fast": "yes" },
              "Note": "call first",
              "Status": { "$type": "Draft" }
            }
            """).RootElement).Value;
        Assert.Equal(Draft, other);
        Assert.Equal(Draft.Customer, other.Customer);

        var saved = false;
        var host = new OrderHost { Save = (_, _, _) => { saved = true; return other; } };

        Assert.Contains("""
              1. Ship: rejected with NotAllowed(Draft, Ship). The host differs:
                 Customer.Name: the rule has "Ada", the host has "Bo"
                 Customer.Phone: the values differ, and a tag redacts them
                 Lines[0].Count: the rule has 2, the host has 3
                 Lines[1]: the rule has nothing, the host has Line { Sku = "B", Count = 1 }
                 Labels["gift"]: the rule has "yes", the host has "no"
                 Labels["fast"]: the rule has nothing, the host has "yes"
                 Note: the rule has None, the host has Some("call first")
            """, await FailureAsync(host, EarlyShipment));
        Assert.True(saved);
    }

    [Theory]
    [InlineData("other error", "rejection: the rule has InvalidPayment { Expected: 20, Received: 19.99 }, the host has InvalidMoney")]
    [InlineData("other amount", "rejection, Received: the rule has 19.99, the host has 20")]
    [InlineData("other name", "rejection: the rule has InvalidPayment, the host has NotAllowed")]
    [InlineData("accepted", "answer: the rule rejects the step, the host accepts it")]
    public async Task A_Wrong_Rejection_Is_A_Difference(string answer, string expected)
    {
        var host = new OrderHost
        {
            Answer = (_, given) => answer switch
            {
                "other error" => HostAnswer.Rejected(OrderError.InvalidMoney),
                "other amount" => HostAnswer.Rejected(OrderError.InvalidPayment(Price, Price)),
                "other name" => HostAnswer.Rejected("NotAllowed"),
                _ => HostAnswer.Accepted,
            },
        };

        Assert.Contains($"InvalidPayment {{ Expected: 20, Received: 19.99 }}. The host differs:\n     {expected}\n  Not run:", await FailureAsync(host, Underpayment));
    }

    [Theory]
    [InlineData("details", "answer: the rule accepts the step, the host rejects it with InvalidMoney")]
    [InlineData("name", "answer: the rule accepts the step, the host rejects it with NotAllowed")]
    [InlineData("none", "answer: the rule accepts the step, the host rejects it")]
    public async Task A_Rejection_Of_A_Legal_Step_Is_A_Difference(string answer, string expected)
    {
        var host = new OrderHost
        {
            Answer = (_, _) => answer switch
            {
                "details" => HostAnswer.Rejected(OrderError.InvalidMoney),
                "name" => HostAnswer.Rejected("NotAllowed"),
                _ => HostAnswer.Rejected(),
            },
        };

        Assert.Contains($"  1. Pay(20): accepted. The host differs:\n     {expected}\n  Not run: 2. Ship\n", await FailureAsync(host, Payment));
    }

    [Fact]
    public async Task An_Event_With_Another_Payload_Names_The_Field()
    {
        var host = new OrderHost
        {
            Publish = (command, events) => command is Command.Pay ? events.Select(_ => new OrderEvent.Variants.OrderPaid(Draft.Id, TooLittle)) : events,
        };

        Assert.Contains("""
              1. Pay(20): accepted. The host differs:
                 event 1, Amount: the rule has 20, the host has 19.99
            """, await FailureAsync(host, Payment));
    }

    [Fact]
    public async Task A_Missing_Event_Is_A_Difference()
    {
        Assert.Contains("""
              1. Pay(20): accepted. The host differs:
                 events: the rule has OrderPaid { Order: 6, Amount: 20 }, the host has none
            """, await FailureAsync(new OrderHost { Publish = (_, _) => [] }, Payment));
    }

    [Fact]
    public async Task A_Host_Without_A_Saved_State_Differs()
    {
        var host = new OrderHost { Save = (_, _, _) => null! };

        Assert.Contains("""
              1. Pay(20): accepted. The host differs:
                 Order: the rule has Order { Id = 6,
            """, await FailureAsync(host, Payment));
    }

    [Fact]
    public async Task A_Case_That_Starts_After_The_Entry_Gives_No_Verdict()
    {
        Assert.Equal("""
            Host check of Order: 1 without a verdict.

            NO VERDICT: shipment
              Start: no verdict. The case starts at Paid, and Order starts at Draft. Start there, and reach a later state with steps.
              Not run: 1. Ship

            """, await FailureAsync(new OrderHost(), new HostCase<Order, Command>("shipment", Paid(Draft), [new Command.Ship()])));
    }

    [Fact]
    public void A_State_Names_Each_Part_Once()
    {
        var state = new HostState<Order>().NotExposed(o => o.Customer.Name);

        Assert.Equal("'Customer.Name' is in 'Customer.Name', which this state already names, or holds it. Name each part once. (Parameter 'field')",
            Assert.Throws<ArgumentException>(() => state.NotExposed(o => o.Customer.Name)).Message);
        Assert.Throws<ArgumentException>(() => state.NotExposed(o => o.Customer));
        Assert.Throws<ArgumentException>(() => state.NotExposed(o => o));
        Assert.Throws<ArgumentException>(() => state.NotExposed(o => o.Total.Value));
        Assert.Throws<ArgumentException>(() => state.NotExposed(o => o.ToString()));
        Assert.Throws<ArgumentException>(() => state.Case(o => o.Total, "Money"));
        state.NotExposed(o => o.Customer.Phone);
    }

    [Fact]
    public async Task A_Check_Needs_A_Case_With_Steps()
    {
        await Assert.ThrowsAsync<ArgumentException>(() => RunAsync(new OrderHost()));
        Assert.Throws<ArgumentException>(() => new HostCase<Order, Command>("empty", Draft, []));
        Assert.Throws<ArgumentException>(() => new HostCase<Order, Command>("null", Draft, [null!]));
    }
}
