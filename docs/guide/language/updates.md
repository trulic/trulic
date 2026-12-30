# Updates: how do I change one item in a record?

A shop offers gift wrap for the first item in a cart. Keep the other items
as they are. An empty cart needs no change.

```trulic emit
module Shop.Cart

shape Line {
    Code: String
    GiftWrap: Boolean
}

shape Cart {
    Items: List<Line>
}

pure WrapFirst(cart: Cart): Cart {
    return match cart.Items.get(0) {
        Some(_) => cart with { Items[0].GiftWrap: true }
        None => cart
    }

    verify "wrap only the first item" {
        (Cart { Items: [] }) == Cart { Items: [] }
        (Cart {
            Items: [Line { Code: "lamp", GiftWrap: false }, Line { Code: "book", GiftWrap: false }]
        }) == Cart {
            Items: [Line { Code: "lamp", GiftWrap: true }, Line { Code: "book", GiftWrap: false }]
        }
    }
}
```

## Read before you write

Read the first item with `cart.Items.get(0)`. The result tells you whether
the list has an item at that position. The `None` branch returns the original cart.

In the `Some` branch, `Items[0].GiftWrap` names the field to change.
The brackets select a place to update inside `with`. Use `get` for a lookup.
See `trulic guide collections` and `trulic guide branching`.

## Check what stays the same

The `with` expression gives a new cart. The original still has its old values.
The second example compares the whole shape. It catches a change to the book,
a missing item or a change to either product code.

For an entity, equality checks identity. Name the fields you need to check
with `is { … }`. See `trulic guide traps`.

## Change a field on a record with transitions

Once a record declares `transitions`, its commands and fact handlers
control the whole record. An outside `with` on a different field still
gets `TRULIC2092`. Use an arrow that keeps the status and updates the
other field.

For example, add this command inside the order block in `trulic guide transitions`.
It updates the total while the order stays in draft.

```trulic ignore
Reprice(total: Decimal): Draft => unchanged
    with { Total: total }
```

Check the price and the state together with
`Reprice(Order.Draft, 15.00) is { Total: 15.00, Status: OrderStatus.Draft }`.
A call from `Paid` must give `NotAllowed`. The target of an arrow sets the
status, so keep `Status` out of its `with` clause.
