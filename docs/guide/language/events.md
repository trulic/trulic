# Events: how does a read model follow a payment?

A receipt shows the sum of the payments so far. The service supplies the events
in order. The read model starts at zero and takes one event at a time.

```trulic emit
module Shop.Receipts

union PaymentEvent {
    Captured(Amount: Rational)
    Requested
}

shape Receipt {
    Paid: Rational

    transitions {
        init { Paid: 0.00 }

        PaymentEvent {
            Captured(amount): _ => with { Paid: Paid + amount }
            Requested: _ => unchanged
        }

        verify "only captures count" {
            [PaymentEvent.Requested] is { Paid: 0.00 }
            [PaymentEvent.Captured(3.00), PaymentEvent.Requested, PaymentEvent.Captured(2.00)] is {
                Paid: 5.00
            }
        }
    }
}
```

A `shape` with these transitions is a read model. The `_` stands for the whole
record. Each row starts at `init`. The second row checks that a request between
two captures leaves the first payment in the total.

Each case of the event union needs a handler. Use `=> unchanged` for a fact
that has no effect. If you remove the line for `Requested`, the build reports
`TRULIC2029`.

This model counts each capture it receives. The application must decide which
events belong to a receipt and whether a second delivery is a duplicate.
See `trulic guide transitions` for commands that can refuse a request.
