# Read an order from a message

A warehouse gets orders from two queues. One queue has requests for new orders. The other has copies of orders that the order service saved. The same JSON of a paid order gives two results:

| Queue | Reader | Result |
| --- | --- | --- |
| Requests from the web shop | `Order.Parse` | Refused with `status: InvalidInitialState`. Only the `Pay` transition can make a new order `Paid`. |
| Copies from the order service | `DomainRestorer.Restore<Order>` | Saved as `Paid`, and the warehouse starts to pack. |

The contract of the queue selects the reader, and [`OrderConsumer`](Warehouse/OrderConsumer.cs) holds that choice. A field in the payload cannot select it, because then a sender could mark its own request as a saved order.

## What the C# host checks

A restored order passes all checks of [the rules](Orders/Orders.trulic). The rules cannot know three things about a message, so the host checks them:

- **Sender.** The consumer refuses a copy that did not come from the order service. The broker must set the sender, not the payload.
- **Age.** A late copy of a `Paid` order is valid, but it must not replace the `Shipped` order in the store. The store keeps the revision of each order and ignores the same or an older one.
- **Failed read.** The consumer returns the path and the code of each problem, such as `customer.email: InvalidEmail`. It leaves out the value, saves nothing and starts no job.

This sample keeps the orders in memory. In your application, save the order and the job in one database transaction. A lost connection then cannot leave one without the other. The [subscription billing sample](../subscription-billing/README.md) does so.

## Run it

From a release tag:

```bash
dotnet test samples/message-consumer/Warehouse.Tests
```

From another commit, `bash samples/test.sh` builds the Trulic packages first and runs each sample.

The tests start from [named examples](../../docs/guide/integration/README.md#157-use-examples-in-c-tests) of the rules, such as `OrderExamples.Paid`. No payment is necessary.
