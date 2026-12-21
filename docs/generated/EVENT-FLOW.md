# Event flow

Functions can emit events directly or through calls. A rejection discards the events. The host supplies events to each fact group. A handler can leave the state unchanged.

| Event case | Functions | Fact groups |
|---|---|---|
| [Examples.EventsAndProjections.OrderEvent.InventoryReserved](Examples.EventsAndProjections.md#/declarations/union/4f726465724576656e74) | Host supplied | [Examples.EventsAndProjections.CustomerDashboard](Examples.EventsAndProjections.md#/declarations/shape/437573746f6d657244617368626f617264), [Examples.EventsAndProjections.PaymentLedger](Examples.EventsAndProjections.md#/declarations/shape/5061796d656e744c6564676572) |
| [Examples.EventsAndProjections.OrderEvent.OrderSubmitted](Examples.EventsAndProjections.md#/declarations/union/4f726465724576656e74) | [Examples.EventsAndProjections.SubmitOrder](Examples.EventsAndProjections.md#/declarations/function/5375626d69744f72646572) | [Examples.EventsAndProjections.CustomerDashboard](Examples.EventsAndProjections.md#/declarations/shape/437573746f6d657244617368626f617264), [Examples.EventsAndProjections.PaymentLedger](Examples.EventsAndProjections.md#/declarations/shape/5061796d656e744c6564676572) |
| [Examples.EventsAndProjections.OrderEvent.PaymentCaptured](Examples.EventsAndProjections.md#/declarations/union/4f726465724576656e74) | Host supplied | [Examples.EventsAndProjections.CustomerDashboard](Examples.EventsAndProjections.md#/declarations/shape/437573746f6d657244617368626f617264), [Examples.EventsAndProjections.PaymentLedger](Examples.EventsAndProjections.md#/declarations/shape/5061796d656e744c6564676572) |

## System diagram

```mermaid
flowchart LR
    e0(["Examples.EventsAndProjections.OrderEvent.InventoryReserved"])
    host["Host"]
    host --> e0
    n0["Examples.EventsAndProjections.CustomerDashboard"]
    e0 --> n0
    n1["Examples.EventsAndProjections.PaymentLedger"]
    e0 --> n1
    e1(["Examples.EventsAndProjections.OrderEvent.OrderSubmitted"])
    n2["Examples.EventsAndProjections.SubmitOrder"]
    n2 --> e1
    e1 --> n0
    e1 --> n1
    e2(["Examples.EventsAndProjections.OrderEvent.PaymentCaptured"])
    host --> e2
    e2 --> n0
    e2 --> n1
```
