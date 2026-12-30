# Transactions: how does one payment change the right order?

Payment 2 pays order 1. Order 2 must stay open. Check all three records
in one example so that a mistake in the delivery key cannot pass unnoticed.

```trulic emit
module Shop.Settlement

union CaptureEvent {
    Captured(OrderId: Integer)
}

union PaymentState {
    Pending
    Captured
}

union OrderState {
    Open
    Paid
}

entity Payment {
    Id: Integer
    OrderId: Integer
    Status: PaymentState

    example PendingPayment { Id: 2, OrderId: 1, Status: PaymentState.Pending }

    transitions on Status {
        init Pending
        Capture: Pending => Captured
            emits CaptureEvent.Captured(OrderId)

        verify "pay only the linked order" {
            Capture(Payment.PendingPayment) is { Status: PaymentState.Captured } emits [
                CaptureEvent.Captured(1),
            ]
                given [
                    Order { Id: 1, Status: OrderState.Open },
                    Order { Id: 2, Status: OrderState.Open },
                ]
                expect [
                    Order { Id: 1, Status: OrderState.Paid },
                    Order { Id: 2, Status: OrderState.Open },
                ]
        }
    }
}

entity Order {
    Id: Integer
    Status: OrderState

    example First { Id: 1, Status: OrderState.Open }

    transitions on Status {
        init Open
        CaptureEvent by OrderId {
            Captured: Open => Paid
            Captured: _ => unchanged
        }
    }
}
```

## Read the history

1. `Capture` changes the payment. The row checks its status and the exact
   events that the command emits directly.
2. `given` supplies the other records before delivery. Leave the payment
   out of this list. The command already supplies it.
3. `CaptureEvent by OrderId` sends the fact to the order whose `Id` equals
   the event's `OrderId`. A second capture for a paid order changes nothing.
4. `expect` checks the final fields by identity, in any order. Include
   unchanged orders and any new records. If delivery changes the payment
   again, include its final state too.

Run `trulic compile`. Then change `Captured(OrderId)` to `Captured(Id)`
on the command only. The delivery trace leads to order 2. The row reports
the wrong state for order 1. Restore the command.

Now remove order 1 from `given` alone. The result is `Missing recipient`.
The `_` arrow covers an existing order only. A matching `init` arrow can
create a missing recipient. Use `init => unchanged` if absence is allowed
and nothing should be created. Restore order 1.

## Commit once in C#

Use this adapter with the module above. The host supplies the payment,
the other records from the same snapshot and a method to save the batch.

```csharp
using System;
using System.Collections.Generic;
using Shop.Settlement;
using Shop.Settlement.__Trulic;

public static class Checkout
{
    public static Flow.RunResult Capture(
        Payment payment, IEnumerable<Order> orders, Action<Flow.Batch> commit)
    {
        var command = PaymentTransitions.Capture(payment);
        return Flow.Run(orders, command, commit);
    }
}
```

`Flow.Run` delivers events in order. Each recipient sees earlier changes.
New events go to the end of the queue. Duplicate events stay in the queue.
Look for `Flow` under the first module in qualified name order with a
keyed group or a transaction history. Referenced projects have separate queues.

On success, `commit` receives `batch.Instances` and `batch.Events` once.
In one database transaction, check the versions you read, save the records
and store any events for publication. Roll back that transaction if a write
or version check fails. Publish only after the database commits.

A rejection, a missing required recipient or exhaustion of the delivery
limit stops the run before `commit`. The default limit is 1024 deliveries.
For the result of `Checkout.Capture`, read `result.Failure` and use
`Flow.Describe(result)` to trace the attempt.
The host owns storage and concurrency. The row checks this history within
one project. Test the database transaction separately.

See `trulic guide events` to rebuild state from facts already on file.
