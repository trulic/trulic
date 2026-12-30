# State machines: how does a record add checks to a lifecycle?

A shop approves returns through day 14. Later returns need an inspection.
The inspector can accept a return through day 30. A refund must cover the
full price of the item.

Put the deadlines on the status union. Put the amount check on the record
that knows the price. See `trulic guide transitions` for a first command.

```trulic emit
module Shop.Returns

error ReturnError {
    TooLate
    WrongAmount
}

union ReturnStatus {
    Requested
    Approved
    Inspect
    Refunded

    transitions {
        init Requested
        Review(days: Integer) {
            Requested => Approved when days <= 14
            Requested => Inspect
        }
        Accept(days: Integer) {
            Inspect => Approved when days <= 30
            otherwise rejects ReturnError.TooLate
        }
        Refund: Approved => Refunded

        verify "review and inspection deadlines" {
            Review(Requested, 14) == Approved
            Review(Requested, 15) == Inspect
            Accept(Inspect, 30) == Approved
            Accept(Inspect, 31) rejects ReturnError.TooLate
            Accept(Requested, 31) rejects NotAllowed
            Refund(Approved) == Refunded
        }
    }
}

shape ReturnedItem {
    Status: ReturnStatus
    Price: Integer
    PaidBack: Integer

    transitions on Status {
        Refund(amount: Integer)
            check amount == Price rejects ReturnError.WrongAmount
            with { PaidBack: amount }

        verify "refund the price in full" {
            Refund(ReturnedItem { Status: ReturnStatus.Approved, Price: 8, PaidBack: 0 }, 8) is {
                Status: ReturnStatus.Refunded
                PaidBack: 8
            }
            Refund(ReturnedItem {
                Status: ReturnStatus.Approved
                Price: 8
                PaidBack: 0
            }, 7) rejects ReturnError.WrongAmount
        }
    }
}

shape ReturnSlip {
    Status: ReturnStatus
    transitions on Status { }
}
```

## Follow the arrows in order

Trulic takes the first arrow whose source matches and whose `when` is true.
For `Review`, the unguarded arrow takes every remaining request.
Day 14 goes to `Approved`. Day 15 goes to `Inspect`.

`Accept` has three possible results.

| Call | Result | Why |
|---|---|---|
| `Accept(Inspect, 30)` | `Approved` | The guard includes day 30 |
| `Accept(Inspect, 31)` | `ReturnError.TooLate` | The state matches and no guard holds |
| `Accept(Requested, 31)` | `NotAllowed` | No arrow lists this state |

Close each state's chain with an unguarded arrow or end the command with
`otherwise rejects`. Remove `Requested => Inspect` and run `trulic compile`.
`TRULIC2097` names the state that has no answer when its guard fails.
Restore the arrow below the guard. If it comes first, it takes every request.

## Add a check to a shared command

Keep `init` and the arrows on the union. Each shape or entity with a
`transitions on Status` block gets the commands. Set the status when
you construct the record.

`ReturnedItem` inherits `Review` and `Accept` and adds a price check to
`Refund`. The empty block on `ReturnSlip` gives it `Refund(slip)` without
an amount. Each call changes only its own record. Omit the block if a
record only stores the status.

For `Refund(item, 8)`, the union first checks whether the state permits a refund.
Only then does the shape compare the amount with `Price`. On success the
new record has both the new status and the new `PaidBack` value.

If both declarations take parameters for a command, pass the record first,
then the union's arguments, then the shape's. Use the same error union for
both sets of checks. Test the deadlines once on the union and the extra
check and update on the shape.
