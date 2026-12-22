using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using Trulic.Cli.Commands;
using Xunit;

namespace Trulic.Cli.Tests;

[Collection("CliConsole")]
public sealed class FlowHistoryTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("flow-history-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private (int Exit, string Output) Compile(string source, params string[] args)
    {
        File.WriteAllText(Path.Combine(_root, "trulic.json"), """{"docs":{"formats":["markdown","json","html"]}}""");
        File.WriteAllText(Path.Combine(_root, "Test.trulic"), source);
        return CliCommandHarness.RunIn<CompileCommand>(_root, "compile", args);
    }

    private string Page(string name) => File.ReadAllText(Path.Combine(_root, "docs", "generated", name));

    private const string Shop = """
        module Shop
        union PaymentEvent { Captured(OrderId: Integer, PaymentId: Integer) }
        union OrderEvent { Paid(OrderId: Integer), Cancelled(OrderId: Integer) }
        union PayState { Authorized, Captured }
        union OrderState { Draft, Paid, Cancelled }
        union ShipState { Pending, Sent }

        entity Payment {
          Id: Integer
          OrderId: Integer
          Status: PayState
          transitions on Status {
            Capture: Authorized => Captured
              emits PaymentEvent.Captured { OrderId: OrderId, PaymentId: Id }
            verify "capture" {
              Capture(Payment { Id: 2, OrderId: 1, Status: PayState.Authorized }) is { Status: PayState.Captured } emits [PaymentEvent.Captured { OrderId: 1, PaymentId: 2 }]
                given [Order { Id: 1, Status: OrderState.Draft }, Order { Id: 2, Status: OrderState.Draft }]
                expect [Order { Id: 1, Status: OrderState.Paid }, Order { Id: 2, Status: OrderState.Draft }, Shipment { OrderId: 1, Status: ShipState.Pending }]
            }
          }
        }

        entity Order {
          Id: Integer
          Status: OrderState
          transitions on Status {
            PaymentEvent by OrderId {
              Captured: Draft => Paid
                emits OrderEvent.Paid(Id)
              Captured: _ => unchanged
            }
          }
        }

        entity Shipment(OrderId) {
          OrderId: Integer
          Status: ShipState
          transitions on Status {
            OrderEvent by OrderId {
              Paid: init => Pending
              Paid: _ => unchanged
              Cancelled: init => unchanged
              Cancelled: _ => unchanged
            }
          }
        }
        """;

    [Fact]
    public void TheHistoryUsesTheLiveRouteAndChangesWhenTheKeyChanges()
    {
        var result = Compile(Shop);
        Assert.True(result.Exit == 0, result.Output);
        var page = Page("EVENT-FLOW.md");
        Assert.Equal("""
            ## Observed histories

            Each history checks one example. It does not prove a rule for every transaction.

            ### Shop.Payment.Capture — capture

            Result: verified

            - Given `Order { Id: 1, Status: OrderState.Draft }`
            - Given `Order { Id: 2, Status: OrderState.Draft }`
            - `Shop.PaymentEvent.Captured → Shop.Order(1)`
            - `Shop.OrderEvent.Paid → Shop.Shipment(1)`
            - Expect `Order { Id: 1, Status: OrderState.Paid }`
            - Expect `Order { Id: 2, Status: OrderState.Draft }`
            - Expect `Shipment { OrderId: 1, Status: ShipState.Pending }`
            """, page[page.IndexOf("## Observed histories", StringComparison.Ordinal)..].TrimEnd());
        Assert.Contains("Shop.Shipment(1)", Page("index.html"));
        Assert.DoesNotContain("State 'Pending'", result.Output);
        var flows = Page("FLOWS.md");
        Assert.Equal("""
            sequenceDiagram
                participant H as Host
                participant m0 as Shop.Payment
                participant m1 as Shop.Order
                participant m2 as Shop.Shipment
                H->>m0: "Capture"
                m0-->>m1: Shop.PaymentEvent.Captured
                m1-->>m2: Shop.OrderEvent.Paid
            """, flows.Split("```mermaid\n", StringSplitOptions.None)[1].Split("```")[0].TrimEnd());
        Assert.Contains("`init => Pending`", flows);
        Assert.Contains("](FLOWS.md)", Page("README.md"));
        Assert.Contains("#flows", Page("index.html"));
        using var docs = JsonDocument.Parse(Page("docs.json"));
        var paid = docs.RootElement.GetProperty("events").EnumerateArray().Single(e => e.GetProperty("case").GetString() == "Paid");
        var emitter = Assert.Single(paid.GetProperty("emitters").EnumerateArray());
        Assert.Equal("Shop.PaymentEvent.Captured", emitter.GetProperty("on").GetString());
        Assert.False(emitter.TryGetProperty("by", out _));
        Assert.Equal("OrderId", Assert.Single(paid.GetProperty("handlers").EnumerateArray()).GetProperty("by").GetString());
        var assertion = docs.RootElement.GetProperty("modules")[0].GetProperty("entities")[0]
            .GetProperty("transitionGraph").GetProperty("verifications")[0].GetProperty("assertions")[0];
        var deliveries = assertion.GetProperty("flow").GetProperty("deliveries").EnumerateArray();
        Assert.Equal(["Shop.Payment/Shop.PaymentEvent.Captured/Shop.Order/1", "Shop.Order/Shop.OrderEvent.Paid/Shop.Shipment/1"],
            deliveries.Select(d => string.Join("/", new[] { "sender", "event", "recipient", "key" }.Select(k => d.GetProperty(k).GetString()))));

        result = Compile(Shop.Replace("PaymentEvent by OrderId", "PaymentEvent by PaymentId", StringComparison.Ordinal));
        Assert.Equal(1, result.Exit);
        Assert.Contains("Wrong state for Shop.Order(1)", result.Output);
        Assert.Contains("Shop.PaymentEvent.Captured → Shop.Order(2)", result.Output);
        Assert.Contains("Shop.OrderEvent.Paid → Shop.Shipment(2)", result.Output);
        Assert.Contains("by `PaymentId`", Page("EVENT-FLOW.md"));
        Assert.Contains("Wrong state for Shop.Order(1)", Page("EVENT-FLOW.md"));
    }

    [Fact]
    public void TheSubjectCanChangeAgainOnlyWhenTheHistorySaysSo()
    {
        const string payment = "Payment { Id: 2, OrderId: 1, Status: PayState.Authorized }";
        var source = Shop.Replace("    verify", "    PaymentEvent by PaymentId {\n      Captured: Captured => Authorized\n      Captured: _ => unchanged\n    }\n    verify", StringComparison.Ordinal);
        var wrong = Compile(source);
        Assert.Equal(1, wrong.Exit);
        Assert.Contains("Wrong final state for Shop.Payment(2)", wrong.Output);
        var correct = Compile(source.Replace("expect [", $"expect [{payment}, ", StringComparison.Ordinal));
        Assert.True(correct.Exit == 0, correct.Output);
        var duplicate = Compile(Shop.Replace("given [", $"given [{payment}, ", StringComparison.Ordinal));
        Assert.Equal(1, duplicate.Exit);
        Assert.Contains("Duplicate subject identity", duplicate.Output);
    }

    [Theory]
    [InlineData("Date", "Year", "")]
    [InlineData("Wrapped", "Year", "shape Stamp { Year: Integer }\ntype Wrapped: Stamp")]
    public void AKeyMustBeAFieldOnTheHeldValue(string type, string key, string declarations)
    {
        var source = $$"""
            module Calendar
            {{declarations}}
            union Tick({{type}})
            union Phase { Ready }
            entity Entry {
              Id: Integer
              Status: Phase
              transitions on Status {
                Tick by {{key}} {
                  {{type}}: init => Ready
                  {{type}}: _ => unchanged
                }
              }
            }
            """;
        var result = Compile(source);
        Assert.Equal(1, result.Exit);
        Assert.Contains("TRULIC2006", result.Output);
        Assert.Contains($"The key 'Tick.{type}.{key}' must name a field", result.Output);
        Assert.DoesNotContain("TRULIC0001", result.Output);
    }

    [Fact]
    public void AFixtureMustBeAnEntityWithoutAnAliasWrapper()
    {
        var source = Shop.Replace("module Shop", "module Shop\ntype Alias: Order", StringComparison.Ordinal)
            .Replace("given [Order { Id: 1, Status: OrderState.Draft }", "given [Alias(Order { Id: 1, Status: OrderState.Draft })", StringComparison.Ordinal);
        var result = Compile(source);
        Assert.Equal(1, result.Exit);
        Assert.Contains("TRULIC2006", result.Output);
        Assert.Contains("project entity", result.Output);
    }

    [Fact]
    public void ATypeCaseSuppliesTheKeyFromItsRecord()
    {
        var source = Shop.Replace("union PaymentEvent { Captured(OrderId: Integer, PaymentId: Integer) }",
                "shape Captured { OrderId: Integer, PaymentId: Integer }\nunion PaymentEvent(Captured)", StringComparison.Ordinal)
            .Replace("PaymentEvent.Captured {", "PaymentEvent.Captured(Captured {", StringComparison.Ordinal)
            .Replace("PaymentId: Id }", "PaymentId: Id })", StringComparison.Ordinal)
            .Replace("PaymentId: 2 }", "PaymentId: 2 })", StringComparison.Ordinal);
        var result = Compile(source);
        Assert.True(result.Exit == 0, result.Output);
        Assert.Contains("Shop.Order(1)", Page("FLOWS.md"));
    }

    [Fact]
    public void ASupersededFactArrowAddsNoDelivery()
    {
        var result = Compile(Shop.Replace("Captured: _ => unchanged",
            "Captured: _ => unchanged\n      Captured: Paid => Cancelled\n        emits OrderEvent.Cancelled(Id)", StringComparison.Ordinal));
        Assert.Contains("TRULIC2049", result.Output);
        var page = Page("FLOWS.md");
        Assert.Contains("Shop.OrderEvent.Paid", page);
        Assert.DoesNotContain("Shop.OrderEvent.Cancelled", page);
    }

    [Fact]
    public void AFactMustEmitAnEventUnion()
    {
        var result = Compile(Shop.Replace("emits OrderEvent.Paid(Id)", "emits Id", StringComparison.Ordinal));
        Assert.Equal(1, result.Exit);
        Assert.Contains("TRULIC2189", result.Output);
        Assert.DoesNotContain("TRULIC0001", result.Output);
    }

    [Fact]
    public void AHostSuppliedSequenceCanCheckTheEventsOfEveryLiveStep()
    {
        const string source = """
            module Store
            union Counted { Count(N: Integer) }
            union Notice { Added(N: Integer) }
            shape Counter {
              N: Integer
              transitions {
                init { N: 0 }
                Counted {
                  Count c: _ => with { N: c.N }
                    emits Notice.Added(c.N)
                }
                verify "live" {
                  [Counted.Count(2), Counted.Count(3)] is { N: 3 } emits [Notice.Added(2), Notice.Added(3)]
                }
              }
            }
            """;
        var result = Compile(source);
        Assert.True(result.Exit == 0, result.Output);
        var wrong = Compile(source.Replace("Notice.Added(2), Notice.Added(3)", "Notice.Added(3), Notice.Added(2)", StringComparison.Ordinal));
        Assert.Equal(1, wrong.Exit);
        Assert.Contains("FAIL", wrong.Output);
    }

    [Fact]
    public void AProtectedKeyStaysHiddenAcrossTheWholeRoute()
    {
        var source = Shop.Replace("module Shop", "module Shop\ntag Secret propagates redacts", StringComparison.Ordinal)
            .Replace("  OrderId: Integer\n  Status: PayState", "  @Secret OrderId: Integer\n  Status: PayState", StringComparison.Ordinal)
            .Replace(": 1,", ": 918274,", StringComparison.Ordinal);
        foreach (var (key, exit) in new[] { ("OrderId", 0), ("PaymentId", 1) })
        {
            var result = Compile(source.Replace("PaymentEvent by OrderId", $"PaymentEvent by {key}", StringComparison.Ordinal));
            Assert.Equal(exit, result.Exit);
            Assert.DoesNotContain("918274", result.Output);
            foreach (var name in new[] { "FLOWS.md", "EVENT-FLOW.md", "Shop.md", "docs.json", "index.html" })
                Assert.DoesNotContain("918274", Page(name));
            Assert.Contains("Shop.Order([redacted])", Page("FLOWS.md"));
        }
    }

    [Fact]
    public void AllPartsOfTheIdentitySelectTheRecipient()
    {
        var source = Shop.Replace("entity Order {", "entity Order(Id, Store) {\n  Store: Integer", StringComparison.Ordinal)
            .Replace("PaymentEvent by OrderId", "PaymentEvent by OrderId, PaymentId", StringComparison.Ordinal)
            .Replace("Order { Id: 2,", "Order { Id: 1, Store: 3,", StringComparison.Ordinal)
            .Replace("Order { Id: 1, Status", "Order { Id: 1, Store: 2, Status", StringComparison.Ordinal);
        var result = Compile(source);
        Assert.True(result.Exit == 0, result.Output);
        Assert.Contains("Shop.Order((1, 2))", Page("FLOWS.md"));
    }

    [Theory]
    [InlineData("emits OrderEvent.Paid(Id)", "emits OrderEvent.Cancelled(Id)", "Missing Shop.Shipment(1)")]
    [InlineData("Order { Id: 1, Status: OrderState.Draft }, ", "", "Missing recipient")]
    [InlineData(", Shipment { OrderId: 1, Status: ShipState.Pending }", "", "Unexpected Shop.Shipment(1)")]
    public void TheHistoryChecksTheWholeSetOfRecipients(string before, string after, string failure)
    {
        var result = Compile(Shop.Replace(before, after, StringComparison.Ordinal));
        Assert.Equal(1, result.Exit);
        Assert.Contains(failure, result.Output);
        Assert.Contains(failure, Page("EVENT-FLOW.md"));
    }

    [Theory]
    [InlineData("PaymentEvent by OrderId", "PaymentEvent by Other", "PaymentEvent.Captured.Other")]
    [InlineData("PaymentEvent by OrderId", "PaymentEvent by OrderId, PaymentId", "Order(Id)")]
    [InlineData("PaymentId: Integer", "PaymentId: String", "must have type 'Integer'")]
    [InlineData("given [Order", "given [42, Order", "project entity")]
    public void TheCompilerChecksKeysAndParticipants(string before, string after, string reason)
    {
        var source = Shop.Replace(before, after, StringComparison.Ordinal);
        if (after == "PaymentId: String")
            source = source.Replace("PaymentEvent by OrderId", "PaymentEvent by PaymentId", StringComparison.Ordinal);
        var result = Compile(source);
        Assert.Equal(1, result.Exit);
        Assert.Contains("TRULIC2006", result.Output);
        Assert.Contains(reason, result.Output);
        Assert.DoesNotContain("TRULIC0001", result.Output);
    }
}
