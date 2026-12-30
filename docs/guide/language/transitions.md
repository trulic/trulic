# Transitions: which state changes are allowed?

A `transitions` block lists the changes that each state allows. A command that the
current state does not list is refused.

```trulic emit
module Shop.Orders

union OrderStatus {
    Draft
    Paid
    Shipped
    Cancelled(Reason: String)
}

error OrderError {
    WrongAmount(Expected: Decimal)
}

entity Order {
    Id: Uuid
    Total: Decimal
    PaidAt: Option<Instant>
    Status: OrderStatus

    transitions on Status {
        using [Moment]

        init Draft
        Pay(amount: Decimal): Draft => Paid
            check amount == Total rejects OrderError.WrongAmount(Total)
                because "A partial payment does not settle an order"
            with { PaidAt: Some(Moment) }
        Ship: Paid => Shipped
        Cancel(reason: String): [Draft, Paid] => Cancelled(reason)

        never ever Cancelled => Shipped because "A cancelled order stays in the store"

        verify "the life of an order" {
            Pay(Order.Draft, 20.00, Moment: "2026-03-01T12:00:00Z") is {
                Status: OrderStatus.Paid
                PaidAt: Some("2026-03-01T12:00:00Z")
            }
            then Ship() is { Status: OrderStatus.Shipped }
            then Cancel("too late") rejects NotAllowed
        }
        verify "refusals" {
            Pay(Order.Draft, 19.99) rejects OrderError.WrongAmount(20.00)
            Ship(Order.Draft) rejects NotAllowed
        }
        verify "a cancelled order keeps its reason" {
            Cancel(Order.Draft, "late") is { Status: OrderStatus.Cancelled("late") }
        }
    }

    example Draft {
        Id: "11111111-1111-1111-1111-111111111111"
        Total: 20.00
        PaidAt: None
        Status: OrderStatus.Draft
    }
}
```

| Part | Meaning |
|---|---|
| `transitions on Status` | The field `Status` is the state, and the rules can read the other fields. In a union, write `transitions { … }`: the union is the state |
| `init Draft` | The state in which an order starts |
| `Ship: Paid => Shipped` | A command, the state it needs and the state it gives |
| `[Draft, Paid] => …` | Several states allow the command |
| `=> unchanged` | The command is allowed, and the state stays |
| `check … rejects …` | A condition of the command |
| `with { … }` | Fields that change together with the state |
| `using [Moment]` | The commands can read the time of the call |
| `never A => B` | The build fails when an arrow goes from `A` to `B` |
| `never ever A => B` | The build fails when any chain of arrows does |

For a generic record such as `Slot<T>`, the host has no `Initial` property.
In `init { … }`, use constants or expressions that Trulic can prove safe.
Even a field that no `check` reads can cause `TRULIC3020` if it can overflow.

## Share a lifecycle

Put the arrows on the union. Each shape or entity with a `transitions on Status`
block gets the commands. Only the item needs the price to check a refund.

```trulic emit
module Shop.Returns

union ReturnStatus {
    Approved
    Refunded

    transitions {
        init Approved
        Refund: Approved => Refunded

        verify "refund" { Refund(Approved) == Refunded }
    }
}

error ReturnError {
    WrongAmount
}

shape ReturnedItem {
    Status: ReturnStatus
    Price: Integer

    transitions on Status {
        Refund(amount: Integer)
            check amount == Price rejects ReturnError.WrongAmount

        verify "full price" {
            Refund(ReturnedItem { Status: ReturnStatus.Approved, Price: 8 }, 8) is {
                Status: ReturnStatus.Refunded
            }
            Refund(ReturnedItem {
                Status: ReturnStatus.Approved
                Price: 8
            }, 7) rejects ReturnError.WrongAmount
        }
    }
}

shape ReturnSlip {
    Status: ReturnStatus
    transitions on Status { }
}
```

`Refund(item, 7)` fails if the price is 8. The empty block gives the slip
`Refund(slip)` without the amount check. Each call changes only its own record.
Omit the block if the slip only stores the status.

## Test a history

- `NotAllowed` is the built-in refusal of a command in a state that does not list it.
- `then` runs the next command on the state that the line before gave. `and` calls a
  function on that state and does not change it. After a refusal, the state is the one
  before it.
- Check an entity with `is { … }`. `==` compares only its identity. See
  `trulic guide traps`.

## Facts

A state can omit a command. Every state needs a handler for each fact.
A handler can refuse a fact with its own `check … rejects`.
Put the cases of an event union under the name of the union.

```trulic emit
module Shop.Captures

union PaymentEvent {
    Captured
}

union Payment {
    Open
    Paid

    transitions {
        init Open

        PaymentEvent {
            Captured: Open => Paid
            Captured: _ => unchanged
        }

        verify "a second capture changes nothing" {
            [PaymentEvent.Captured, PaymentEvent.Captured] == Payment.Paid
        }
    }
}
```

`_` is every state that no line above takes. A row lists the facts and gives the state
after them. These rows start from `init`. For an entity with a fact group
like this one, supply a complete record in `init { … }`.

A group such as `PaymentEvent by OrderId` selects an entity by its identity
in a transaction. If all groups use `by`, the entity can use `init Draft`.
The transaction supplies the existing records.

A line gives a name to the content of a fact, without a type:
`Paid(at): Draft => Paid with { PaidAt: Some(at) }`.

## In C#

The build generates the class `OrderTransitions`. It has a method for each command, such
as `Pay`, and a question for each, such as `CanPay`. The application loads the order,
calls the method and saves the result. See `trulic guide host`.
