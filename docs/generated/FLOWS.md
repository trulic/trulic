# Flows

The tables show possible steps. Each diagram shows the deliveries in one example. An example cannot prove that every transaction follows that route.

The host supplies a snapshot and commits the states and events together. Each event goes to keyed groups in qualified name order. New events go to the back of the queue. A rejection, a required recipient that is absent or the delivery limit stops the transaction without a commit.

Only `init` can handle an absent recipient. `_` matches an existing instance. See [Event flow](EVENT-FLOW.md) for all sources and recipients.

## `Commerce.Fulfilment.Payment.Capture`

| Machine | Takes | Change | Emits | Checks |
|---|---|---|---|---|
| [Commerce.Fulfilment.Payment](Commerce.Fulfilment.md#/declarations/entity/5061796d656e74) | `Capture` | `Authorized => Captured` | `PaymentEvent.Captured { OrderId: OrderId, PaymentId: Id }` | None |
| [Commerce.Fulfilment.Order](Commerce.Fulfilment.md#/declarations/entity/4f72646572) | `Commerce.Fulfilment.PaymentEvent.Captured by OrderId` | `Draft => Paid emits OrderEvent.Paid` | `OrderEvent.Paid(Id)` | None |
| [Commerce.Fulfilment.Order](Commerce.Fulfilment.md#/declarations/entity/4f72646572) | `Commerce.Fulfilment.PaymentEvent.Captured by OrderId` | `_ => unchanged` | None | None |
| [Commerce.Fulfilment.Order](Commerce.Fulfilment.md#/declarations/entity/4f72646572) | `Commerce.Fulfilment.PaymentEvent.Captured by OrderId` | `Missing recipient stops delivery` | None | None |
| [Commerce.Fulfilment.Shipment](Commerce.Fulfilment.md#/declarations/entity/536869706d656e74) | `Commerce.Fulfilment.OrderEvent.Paid by OrderId` | `init => Pending` | None | None |
| [Commerce.Fulfilment.Shipment](Commerce.Fulfilment.md#/declarations/entity/536869706d656e74) | `Commerce.Fulfilment.OrderEvent.Paid by OrderId` | `_ => unchanged` | None | None |

The command is unavailable from `Captured`.

### a capture pays only its order and starts one shipment — verified

```mermaid
sequenceDiagram
    participant H as Host
    participant m0 as Commerce.Fulfilment.Payment
    participant m1 as Commerce.Fulfilment.Order
    participant m2 as Commerce.Fulfilment.Shipment
    H->>m0: "Capture"
    m0-->>m1: Commerce.Fulfilment.PaymentEvent.Captured
    m1-->>m2: Commerce.Fulfilment.OrderEvent.Paid
```
- Given `Order { Id: 1, Status: OrderState.Draft }`
- Given `Order { Id: 2, Status: OrderState.Draft }`
- `Commerce.Fulfilment.PaymentEvent.Captured → Commerce.Fulfilment.Order(1)`
- `Commerce.Fulfilment.OrderEvent.Paid → Commerce.Fulfilment.Shipment(1)`
- Expect `Order { Id: 1, Status: OrderState.Paid }`
- Expect `Order { Id: 2, Status: OrderState.Draft }`
- Expect `Shipment { OrderId: 1, Status: ShipState.Pending }`
