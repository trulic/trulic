using System.Text.Json;
using Shop.Orders;
using Trulic.Runtime;

namespace Warehouse;

/// <summary>A message from the broker. The broker sets the sender and the revision, and the payload holds the order.</summary>
public sealed record Delivery(string Sender, long Revision, string Payload);

public enum Outcome
{
    Saved,
    Stale,
    Refused,
}

public sealed record Reply(Outcome Outcome, params IReadOnlyList<string> Problems);

/// <summary>Saves the order of a message and starts the job for it. The contract of the queue selects how the consumer
/// reads an order. A payload cannot select it.</summary>
public sealed class OrderConsumer
{
    private readonly string _sender;
    private readonly Func<JsonElement, ParseResult<Order>> _read;
    private readonly OrderStore _store;
    private readonly Action<OrderId, WarehouseJob> _start;

    private OrderConsumer(
        string sender, Func<JsonElement, ParseResult<Order>> read, OrderStore store, Action<OrderId, WarehouseJob> start) =>
        (_sender, _read, _store, _start) = (sender, read, store, start);

    /// <summary>The queue with requests for new orders. The reader accepts an order only in its initial state.</summary>
    public static OrderConsumer ForRequests(OrderStore store, Action<OrderId, WarehouseJob> start) =>
        new("web-shop", static payload => Order.Parse(payload), store, start);

    /// <summary>The queue with copies of the orders that the order service saved. The reader accepts each valid state.</summary>
    public static OrderConsumer ForCopies(OrderStore store, Action<OrderId, WarehouseJob> start)
    {
        var restorer = new DomainRestorer();
        return new("order-service", payload => restorer.Restore<Order>(payload), store, start);
    }

    public Reply Handle(Delivery delivery)
    {
        // A valid state says nothing about who sent it.
        if (delivery.Sender != _sender)
            return new Reply(Outcome.Refused, "sender: UnknownSender");

        ParseResult<Order> read;
        try
        {
            using var payload = JsonDocument.Parse(delivery.Payload);
            read = _read(payload.RootElement);
        }
        catch (JsonException)
        {
            return new Reply(Outcome.Refused, "payload: InvalidJson");
        }

        // The path and the code are safe to log. The value can be personal data.
        if (!read.IsSuccess)
            return new Reply(Outcome.Refused, [.. read.Errors.Select(error => $"{error.Path}: {error.Code}")]);

        // An older copy is as valid as a newer one. Only its revision shows that it is late.
        var order = read.Value;
        if (!_store.Save(order, delivery.Revision))
            return new Reply(Outcome.Stale);

        _start(order.Id, OrdersFunctions.JobFor(order));
        return new Reply(Outcome.Saved);
    }
}
