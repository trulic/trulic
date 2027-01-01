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
| values in input order | `List<Order>` |
| each permission once | `Set<String>` |
| one quantity per product code | `Map<String, Integer>` |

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

pure ProductNames(product: Product): List<String> {
    let names = []
    return names.add(product.Name)

    verify "one name" { (Product.Lamp) == ["Lamp"] }
}

enum Size {
    Small as "S"
    Large as "L"
}

union Selection(Size, Product)

pure Label(selection: Selection): String {
    return match selection {
        Size size => size.Text
        Product item => item.Name
    }

    verify "a size code or a product name" {
        (Size.Small) == "S"
        (Size.Large) == "L"
        (Product.Lamp) == "Lamp"
    }
}
```

`Product.Lamp` is a value that any `verify` block can use. A `with` gives a new
record. No value changes in place. To change a field inside a list, see
`trulic guide updates`.

## Choose a code or a value with data

`Size` has a fixed set of names. The generated parser accepts `"Small"`
and `"S"` for the same member. `Size.Small.Text` gives the wire string
`"S"`. Without `as`, the member name is the wire string. Use an enum
when a client needs a code and each member stands alone.

`Stock.InStock(3)` needs a count. A union lets each case declare its own
fields. If the cases already have types, list those types as `Selection`
does. Pass `Product.Lamp` directly. The `Product item` arm gets the whole
product and can read `item.Name`. The `Size size` arm gets the enum.

An exact type match wins. If two cases would both need a conversion,
choose the case explicitly. See `trulic guide branching` for `match`.

## When does a value need a type?

In `ProductNames`, the empty list has no element to tell Trulic its type.
The call `names.add(product.Name)` supplies a `String`. The result is a
`List<String>`.

If the only use is `names.Length`, every list fits. Trulic reports
`TRULIC2121` at `[]`. Give the binding a type with
`let names: List<String> = []`. The same choice matters for an absent
value. Use `let expiry: Option<Date> = None` when nothing else gives the date type.

If a call fits two declarations, give the argument the type you intend.
See `trulic guide transitions` for two commands with the same name.
See `trulic guide inference` for record literals and ambiguous union cases.
For a safe read of a value that can be absent, see `trulic guide options`.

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

See `trulic guide aliases` to put a second check on an existing type
and decide whether the caller or the rule handles a refusal.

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

See `trulic guide arithmetic` for exact conversions, `trulic guide time`
for calendar dates, `trulic guide text` for string comparisons and
`trulic guide stdlib` for binary values.
