# Traps: which mistakes are common?

## A row that passes and checks too little

An entity is equal to another one with the same identity. This `Pay` changes nothing,
and its row passes, because `Order.Draft` and `Order.Paid` have the same `Id`:

```trulic ignore
pure Pay(order: Order): Order {
    return order

    verify "a draft becomes paid" { (Order.Draft) == Order.Paid }
}
```

Name the field that you mean. With `is { … }`, the same mistake fails the build:

```trulic emit
module Shop.Payments

union OrderStatus {
    Draft
    Paid
}

entity Order {
    Id: Uuid
    Status: OrderStatus

    example Draft {
        Id: "11111111-1111-1111-1111-111111111111"
        Status: OrderStatus.Draft
    }
}

pure Pay(order: Order): Order {
    return order with { Status: OrderStatus.Paid }

    verify "a draft becomes paid" { (Order.Draft) is { Status: OrderStatus.Paid } }
}
```

An entity stays the same thing while its fields change, so a list can find the order by
its identity after a payment. Use a `shape` when the fields are the value.

Two more rows of this kind:

- **A result copied from the output.** It agrees with the rule, whatever the rule does.
  Take the result from the policy.
- **The same value for two inputs.** `(5.0, 5.0) == 0.0` holds for `revenue - cost` and
  for `cost - revenue`. Use two different values.

## Habits from other languages

| You write | Write in Trulic |
|---|---|
| `draft => 1` in a `match` | `Draft => 1`. A lowercase name takes every value |
| `> 5 && < 10 => 1` in a `match` | `n when n > 5 && n < 10 => 1` |
| `return if (a) { 1 } else { 2 }` | `return a ? 1 : 2` |
| a last line without `return` | `return total` |
| `x = x + 1`, `while`, a function that calls itself | `let` with a new name, `xs.map(f)`, `xs.fold(start, f)` |
| `order.Fee()` | `Fee(order)` |
| `Line(price, 1)` for a record | `Line { Price: price, Count: 1 }` |
| `xs[0]` | `xs.get(0)` or `xs.FirstOrNone`. Both give an `Option` |
| `xs.length()` | `xs.Length` |
| `null` | `None` in an `Option<T>` |
| `day ?? today` | `match day { Some(d) => d, None => today }` |
| `double`, `int`, `DateTime` | `Decimal` or `Rational`, `Integer`, `Instant` |
| `"Items: " + count` | `"Items: " + count.Text` |
| `n / 2` as an `Integer` | `(n / 2 rounded Floor to 0).toIntegerExact()` |
| `"2026-03-01T12:00:00"` as an `Instant` | `"2026-03-01T12:00:00Z"` |
| the current time in a `pure` function | `contextual … using [Moment]` |
| `verify` before the body | `verify` after the last statement |

The build refuses each form on the left.

## A check tested in the wrong place

`Quantity` refuses `0`, so a row of `Fee` with the quantity `0` never runs `Fee`
(`TRULIC2173`). Put that row in the `verify` block of `Quantity`.

## A number without a limit

The examples of `n * 2` can pass, and the build still fails with `ArithmeticOverflow`.
It also tries inputs that you did not write, and an `Integer` has 64 bits. Give the
input a type with a limit on both sides, such as
`check value >= 0 && value <= 1000 rejects OutOfRange`, or make the input a `Rational`.

## A green `dotnet build`

`dotnet build` generates the C# and runs no example. `trulic compile` is the command
that checks the rules. Run it before you commit, and in CI.
