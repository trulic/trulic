using Shop.Orders;

namespace Warehouse;

/// <summary>The orders that the warehouse knows, each with the revision of its last message.</summary>
public sealed class OrderStore
{
    private readonly Dictionary<OrderId, (Order Order, long Revision)> _orders = [];

    public Order? Find(OrderId id) => _orders.TryGetValue(id, out var saved) ? saved.Order : null;

    /// <summary>Saves the order unless the store holds the same or a newer revision of it.</summary>
    public bool Save(Order order, long revision)
    {
        if (_orders.TryGetValue(order.Id, out var saved) && saved.Revision >= revision)
            return false;
        _orders[order.Id] = (order, revision);
        return true;
    }
}
