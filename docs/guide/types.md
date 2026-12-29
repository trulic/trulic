# Types: which type fits a value?

| The value is | Declare |
|---|---|
| a number or a text with a limit | `type Quantity: Integer check value > 0 rejects NotPositive` |
| one case of a closed set | `union Stock { InStock(Count: Integer), SoldOut }` |
| one of two types | `union Contact(String, Integer)` |
| one name of a closed set, with the text a client sends | `enum Size { Small as "S", Large as "L" }` |
| a record that its fields define | `shape Address { Street: String, City: String }` |
| a record that stays the same thing while its fields change | `entity Order { Id: Uuid, Total: Money }` |
| a reason to refuse | `error OrderError { Empty, TooMany(Max: Integer) }` |
| absent at times | `Option<Date>`, with the cases `Some(day)` and `None` |
| several values | `List<Order>` or `Map<String, Integer>` |

```trulic emit
module Shop.Catalog

type Money: Decimal
    check value >= 0.0 rejects Negative("a price is zero or more")

    verify "zero is a price" {
        (0.00) == 0.00
        (-0.01) rejects Money.Negative
    }

union Stock {
    InStock(Count: Integer)
    SoldOut
}

entity Product {
    Id: Uuid
    Name: String
    Price: Money
    Stock: Stock

    example Lamp {
        Id: "11111111-1111-1111-1111-111111111111"
        Name: "Lamp"
        Price: 20.00
        Stock: Stock.InStock(3)
    }
}

pure Reprice(product: Product, price: Money): Product {
    return product with { Price: price }

    verify "the price changes, and the name stays" {
        (Product.Lamp, 25.00) is { Price: 25.00, Name: "Lamp" }
    }
}
```

`Product.Lamp` is a value that any `verify` block can use. A `with` gives a new
record. No value changes in place.

## Checks run where a value enters the type

A `Money` always passes its check. The check runs where a plain number becomes a
`Money`: an argument, a field, a `return`, `let price: Money = …` or `Money(amount)`.
When the build cannot prove that the check holds there, it reports `TRULIC3020`. A
function that can pass the refusal on declares it: `rejects Money.Negative`. Run
`trulic explain TRULIC3020` for the other corrections.

A `shape` or an `entity` can check its fields together. In a `shape Period`, write
`check From <= Until rejects PeriodError.EndsFirst` after the fields. Test it with the
rows of a function that builds a `Period`.

`Money` and `type Weight: Decimal` do not mix, although both hold a `Decimal`.

## Equality

Two shapes are equal when all fields are equal. Two entities are equal when their
identity is equal, whatever the other fields hold. The identity is the field `Id` or
`<Name>Id`, or the fields that the declaration names: `entity Seat(Row, Number)`.

## Built-in types

- **Numbers.** `Integer` has 64 bits. `Decimal` stores up to 28 decimal places.
  `Rational` is exact, and each division gives one. There is no floating point.
- **Time.** `Instant` is a point in time. `Date`, `Time` and `LocalDateTime` name no
  zone. `Duration` is a fixed length, and `CalendarDuration` counts months and days.
- **Other.** `Boolean`, `String`, `Bytes` and `Uuid`. There is no `null`.

Write a time or an identifier as text where its type is known: `"2026-03-01"` for a
`Date`, `"2026-03-01T12:00:00Z"` for an `Instant`, `"PT24H"` for a `Duration`.
