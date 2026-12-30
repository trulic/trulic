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
                emits ReceiptEvent.Added(amount)
            Requested: _ => unchanged
        }

        verify "only captures count" {
            [PaymentEvent.Captured(3.00)] is { Paid: 3.00 }
            [PaymentEvent.Captured(3.00)] is { Paid: 3.00 } emits [ReceiptEvent.Added(3.00)]
            [PaymentEvent.Requested] is { Paid: 0.00 } emits []
            [PaymentEvent.Captured(3.00), PaymentEvent.Requested, PaymentEvent.Captured(2.00)] is {
                Paid: 5.00
            }
        }
    }
}

pure RecordPayment(amount: Rational): Rational {
    emit PaymentEvent.Requested
    emit PaymentEvent.Captured(amount)
    return amount

    verify "request before capture" {
        (3.00) == 3.00 emits [PaymentEvent.Requested, PaymentEvent.Captured(3.00)]
    }
}

union ReceiptEvent {
    Added(Amount: Rational)
    Total(Amount: Rational, Count: Integer)
}

pure PayPair(first: Rational, second: Rational): Rational {
    let a = RecordPayment(first)
    let b = RecordPayment(second)
    emit ReceiptEvent.Total { Amount: a + b, Count: 2 }
    return a + b

    verify "each request precedes its own capture" {
        (first: 3.00, second: 2.00) == 5.00 emits [
            PaymentEvent.Requested,
            PaymentEvent.Captured { Amount: 3.00 },
            PaymentEvent.Requested,
            PaymentEvent.Captured { },
            ReceiptEvent.Total { Amount: 5.00 },
        ]
    }
}
```

A `shape` with these transitions is a read model. The `_` stands for the whole
record. Each fact row starts at `init`. The last row checks that a request between
two captures leaves the first payment in the total.

Each case of the event union needs a handler. Use `=> unchanged` for a fact
that has no effect. If you remove the line for `Requested`, the build reports
`TRULIC2029`.

This model counts each capture it receives. The application must decide which
events belong to a receipt and whether a second delivery is a duplicate.
See `trulic guide transitions` for commands that can refuse a request.

## Apply a new fact or replay an old one

The first two rows supply the same capture. Both require a total of 3.00.

- Without `emits`, a fact row checks `Replay`. Use it to rebuild a receipt
  from stored facts. Replay skips the outgoing event expressions, so a
  rebuild cannot send a second notice.
- With `emits`, a fact row checks live `Apply`. The second row requires
  exactly one `ReceiptEvent.Added(3.00)`. The third uses `emits []` to
  check that a request produces no notice.

Change only the amount in the handler to `emits ReceiptEvent.Added(0.00)`.
The replay row still passes. The live row fails. Restore the amount.

In C#, `ReceiptTransitions.Apply` takes the current receipt and a fact.
Read `Result` and `Events` on the outcome. `ReceiptTransitions.Replay`
can take the full sequence from the initial state. The live row checks
the outgoing list. See `trulic guide transactions` to check delivery
to other records.

## Check what the function emits

`RecordPayment` records an immediate capture. Each `emit` adds one event.
The row checks the amount and the exact list of events in order.
Swap the two `emit` statements and run `trulic compile`. The return value
still agrees. Both `RecordPayment` and `PayPair` fail their event checks.
Restore the original order.

Write `emits []` to require silence. For a function, omit the list to check
only the return value. A call that rejects discards its events.
Exploration skips functions that emit events, so keep explicit examples.

A command puts an `emits` clause on the arrow for each event it produces.
See the two `Pay` commands in `trulic guide transitions`.

## Follow events through calls

`PayPair` calls `RecordPayment` twice. Each call adds its events at the
point of the call. The caller emits only the final total itself. The row
checks the order and number of all five events, including both requests.

| Expectation | What it checks |
|---|---|
| `PaymentEvent.Requested` | A case with no fields |
| `PaymentEvent.Captured { Amount: 3.00 }` | The first amount |
| `PaymentEvent.Captured { }` | The case alone, whatever the second amount |
| `ReceiptEvent.Total { Amount: 5.00 }` | The total, leaving `Count` unchecked |

Construction requires both fields of `Total`. An expectation may name
only the fields the policy needs. Add `Count: 2` to check the count too.

In C#, `ReceiptsFunctions.PayPair` returns `DomainOutcome<Rational>`.
Read `Result` for the amount and `Events` for the ordered list. A function
that only calls an emitting function also carries events. With `rejects`,
a `Result` wraps the outcome and a refusal supplies no events.

## Follow an event

Open `docs/generated/EVENT-FLOW.md` after the build. The links show where
a case can come from and which rules can receive it. A link alone cannot
tell you that the host delivered an event. The rows of `Receipt` supply
their own lists of facts. Test actual delivery in the host.
