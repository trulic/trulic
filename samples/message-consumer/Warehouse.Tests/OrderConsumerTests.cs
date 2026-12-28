using System.Text.Json;
using Shop.Orders;
using Xunit;

namespace Warehouse.Tests;

public sealed class OrderConsumerTests
{
    private readonly OrderStore _store = new();
    private readonly List<WarehouseJob> _jobs = [];
    private readonly OrderConsumer _requests;
    private readonly OrderConsumer _copies;

    public OrderConsumerTests()
    {
        _requests = OrderConsumer.ForRequests(_store, (_, job) => _jobs.Add(job));
        _copies = OrderConsumer.ForCopies(_store, (_, job) => _jobs.Add(job));
    }

    private static readonly string Paid = JsonSerializer.Serialize(OrderExamples.Paid);
    private static readonly string Shipped = JsonSerializer.Serialize(OrderTransitions.Ship(OrderExamples.Paid, "box-9").Value);

    [Fact]
    public void ARequestCreatesAnOrder()
    {
        Assert.Equal(Outcome.Saved, _requests.Handle(new("web-shop", 1, JsonSerializer.Serialize(OrderExamples.New))).Outcome);

        Expect(OrderExamples.New, WarehouseJob.ReserveStock);
    }

    [Fact]
    public void ThePaidOrderThatACopyMayHold_IsNoValidRequest()
    {
        var request = _requests.Handle(new("web-shop", 1, Paid));

        Assert.Equal((Outcome.Refused, "status: InvalidInitialState"), (request.Outcome, Assert.Single(request.Problems)));
        Expect(null);

        Assert.Equal(Outcome.Saved, _copies.Handle(new("order-service", 1, Paid)).Outcome);
        Expect(OrderExamples.Paid, WarehouseJob.PackOrder);
    }

    [Fact]
    public void ALateCopy_DoesNotReplaceANewerOrder()
    {
        _copies.Handle(new("order-service", 3, Shipped));

        Assert.Equal(Outcome.Stale, _copies.Handle(new("order-service", 2, Paid)).Outcome);
        Assert.Equal(Outcome.Stale, _copies.Handle(new("order-service", 3, Shipped)).Outcome);

        Expect(OrderTransitions.Ship(OrderExamples.Paid, "box-9").Value, WarehouseJob.CloseOrder);
    }

    [Fact]
    public void ACopyFromAnotherSender_IsRefused()
    {
        Assert.Equal(["sender: UnknownSender"], _copies.Handle(new("web-shop", 1, Paid)).Problems);

        Expect(null);
    }

    [Theory]
    [InlineData("\"Paid\"", "\"Refunded\"", "status: UnknownUnionTag")]
    [InlineData("a@example.com", "ann", "customer.email: InvalidEmail")]
    [InlineData("}", "", "payload: InvalidJson")]
    public void AFailedRead_GivesThePathAndTheCode_AndStartsNoJob(string valid, string invalid, string problem)
    {
        var reply = _copies.Handle(new("order-service", 1, Paid.Replace(valid, invalid)));

        Assert.Equal((Outcome.Refused, problem), (reply.Outcome, Assert.Single(reply.Problems)));
        Expect(null);
    }

    private void Expect(Order? saved, params WarehouseJob[] jobs)
    {
        // An entity equals another one with the same identity, so the test compares the whole text.
        Assert.Equal(saved?.ToString(), _store.Find(OrderExamples.Paid.Id)?.ToString());
        Assert.Equal(jobs, _jobs);
    }
}
