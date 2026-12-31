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

The arrows do not prove that a state can occur. The module page lists a shortest
history for each state, and `TRULIC3028` warns about one that no history enters.
See `trulic guide exploration`.

## Test a history

- `NotAllowed` is the built-in refusal of a command in a state that does not list it.
- `then` runs the next command on the state that the line before gave. `and` calls a
  function on that state and does not change it. After a refusal, the state is the one
  before it.
- Check an entity with `is { … }`. `==` compares only its identity. See
  `trulic guide traps`.

See `trulic guide machines` to choose an arrow with `when`, reject with
`otherwise rejects` and add record checks to a union’s lifecycle.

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
The transaction supplies the existing records. See `trulic guide transactions`
for a history with two orders and `trulic guide events` for replay.

A line gives a name to the content of a fact, without a type:
`Paid(at): Draft => Paid with { PaidAt: Some(at) }`.

## Which command does the row call?

A shop takes a cash amount or a number of points. Both commands have the
name `Pay`. Their parameter types select the overload.

```trulic emit
module Shop.Tender

union Notice {
    Charged(Amount: Decimal)
}

error SaleError {
    TooFewPoints
}

union Sale {
    Pending
    Paid
    Redeemed

    transitions {
        Start: init => Pending

        Pay(amount: Decimal): Pending => Paid
            emits Notice.Charged(amount)
        Pay(points: Integer): Pending => Redeemed
            check points >= 100 rejects SaleError.TooFewPoints

        verify "money and points" {
            Start() == Pending
            then Pay(100.00) == Paid emits [Notice.Charged(100.00)]
            Pay(Pending, 100) == Redeemed emits []
            Pay(Pending, 99) rejects SaleError.TooFewPoints
        }
        verify "enough points" forall (points: Integer) where points >= 100 {
            Pay(Pending, points) never rejects
            Pay(Pending, points) == Redeemed
        }
    }
}
```

`100.00` is a `Decimal`. That call pays in money and emits one charge.
`100` is an `Integer`. It redeems points and must emit no charge.
The last row checks the first amount below the limit.

If two overloads fit equally well, the build reports `TRULIC2157`.
Two aliases of `Integer` can both accept a plain number. Give a constant
the type of the parameter you want. For a `Points` parameter, declare
`const TenPoints: Points = 10` and pass `TenPoints` to the command.

## Create the first state

`Start: init => Pending` makes `Start` a creation command on the union.
`Start()` takes no previous state. The next step, `then Pay(100.00)`,
uses the state it produced. A creation command can only start a history.

Choose either creation arrows or a fixed `init Pending`. Combining both
gives `TRULIC2161`. A record with `transitions on Status` starts by
construction. Give it an initial state as in `Order` above.

`Paid` and `Redeemed` are final states. Both are reachable and neither
has an arrow to a different state. The generated `SaleTransitions.IsTerminal`
answers this question from the graph. A self-loop can still be allowed.
See `trulic guide verification` for a history that also reads a fact.

## Make a claim about a command

The claim covers the points overload in `Pending` for every integer from
100 up. `never rejects` requires the call to succeed. The next assertion
requires `Redeemed` on success. Without the first assertion a refusal
could exclude an input from the second.

Keep one command and one overload per claim. Use a separate claim for
money and a concrete row for a particular history. See `trulic guide verification`
for the scope of a claim and `trulic guide evidence` for the history.

## In C#

The build generates the class `OrderTransitions`. It has a method for each command, such
as `Pay`, and a question for each, such as `CanPay`. The application loads the order,
calls the method and saves the result. See `trulic guide host`.

For the sale, `SaleTransitions.Start().Value` gives the pending state.
After a successful call to `SaleTransitions.Pay`, read `Value.Result` for
the money overload and `Value` for the points overload. Only the money
overload returns events alongside the state.
