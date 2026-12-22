# Event flow

A rejection discards the events. The queue delivers events to keyed groups in name order. The host supplies the other groups.

| Event case | Emitted by | Fact groups |
|---|---|---|
| [Commerce.Fulfilment.OrderEvent.Cancelled](Commerce.Fulfilment.md#/declarations/union/4f726465724576656e74) | Host supplied | [Commerce.Fulfilment.Shipment](Commerce.Fulfilment.md#/declarations/entity/536869706d656e74) by `OrderId` |
| [Commerce.Fulfilment.OrderEvent.Paid](Commerce.Fulfilment.md#/declarations/union/4f726465724576656e74) | [Commerce.Fulfilment.Order](Commerce.Fulfilment.md#/declarations/entity/4f72646572) | [Commerce.Fulfilment.Shipment](Commerce.Fulfilment.md#/declarations/entity/536869706d656e74) by `OrderId` |
| [Commerce.Fulfilment.PaymentEvent.Captured](Commerce.Fulfilment.md#/declarations/union/5061796d656e744576656e74) | [Commerce.Fulfilment.Payment.Capture](Commerce.Fulfilment.md#/declarations/entity/5061796d656e74) | [Commerce.Fulfilment.Order](Commerce.Fulfilment.md#/declarations/entity/4f72646572) by `OrderId` |
| [Examples.EventsAndProjections.OrderEvent.InventoryReserved](Examples.EventsAndProjections.md#/declarations/union/4f726465724576656e74) | Host supplied | [Examples.EventsAndProjections.CustomerDashboard](Examples.EventsAndProjections.md#/declarations/shape/437573746f6d657244617368626f617264) (host supplied), [Examples.EventsAndProjections.PaymentLedger](Examples.EventsAndProjections.md#/declarations/shape/5061796d656e744c6564676572) (host supplied) |
| [Examples.EventsAndProjections.OrderEvent.OrderSubmitted](Examples.EventsAndProjections.md#/declarations/union/4f726465724576656e74) | [Examples.EventsAndProjections.SubmitOrder](Examples.EventsAndProjections.md#/declarations/function/5375626d69744f72646572) | [Examples.EventsAndProjections.CustomerDashboard](Examples.EventsAndProjections.md#/declarations/shape/437573746f6d657244617368626f617264) (host supplied), [Examples.EventsAndProjections.PaymentLedger](Examples.EventsAndProjections.md#/declarations/shape/5061796d656e744c6564676572) (host supplied) |
| [Examples.EventsAndProjections.OrderEvent.PaymentCaptured](Examples.EventsAndProjections.md#/declarations/union/4f726465724576656e74) | Host supplied | [Examples.EventsAndProjections.CustomerDashboard](Examples.EventsAndProjections.md#/declarations/shape/437573746f6d657244617368626f617264) (host supplied), [Examples.EventsAndProjections.PaymentLedger](Examples.EventsAndProjections.md#/declarations/shape/5061796d656e744c6564676572) (host supplied) |

## System diagram

```mermaid
flowchart LR
    e0(["Commerce.Fulfilment.OrderEvent.Cancelled"])
    host["Host"]
    host --> e0
    n0["Commerce.Fulfilment.Shipment"]
    e0 --> n0
    e1(["Commerce.Fulfilment.OrderEvent.Paid"])
    n1["Commerce.Fulfilment.Order"]
    n1 --> e1
    e1 --> n0
    e2(["Commerce.Fulfilment.PaymentEvent.Captured"])
    n2["Commerce.Fulfilment.Payment.Capture"]
    n2 --> e2
    n3["Commerce.Fulfilment.Order"]
    e2 --> n3
    e3(["Examples.EventsAndProjections.OrderEvent.InventoryReserved"])
    host --> e3
    n4["Examples.EventsAndProjections.CustomerDashboard"]
    e3 --> n4
    n5["Examples.EventsAndProjections.PaymentLedger"]
    e3 --> n5
    e4(["Examples.EventsAndProjections.OrderEvent.OrderSubmitted"])
    n6["Examples.EventsAndProjections.SubmitOrder"]
    n6 --> e4
    e4 --> n4
    e4 --> n5
    e5(["Examples.EventsAndProjections.OrderEvent.PaymentCaptured"])
    host --> e5
    e5 --> n4
    e5 --> n5
```

## Observed histories

Each history checks one example. It does not prove a rule for every transaction.

### Commerce.Fulfilment.Payment.Capture — a capture pays only its order and starts one shipment

Result: verified

- Given `Order { Id: 1, Status: OrderState.Draft }`
- Given `Order { Id: 2, Status: OrderState.Draft }`
- `Commerce.Fulfilment.PaymentEvent.Captured → Commerce.Fulfilment.Order(1)`
- `Commerce.Fulfilment.OrderEvent.Paid → Commerce.Fulfilment.Shipment(1)`
- Expect `Order { Id: 1, Status: OrderState.Paid }`
- Expect `Order { Id: 2, Status: OrderState.Draft }`
- Expect `Shipment { OrderId: 1, Status: ShipState.Pending }`
