# Type inference: when do I need to name the type?

A packing rule starts with an empty list and adds a parcel. Trulic can
infer the list element from that later call. A record literal needs a type
at the point where you build it.

```trulic emit
module Shop.Packing

shape Parcel {
    Code: String
}

pure Pack(code: String): List<Parcel> {
    let parcels = []
    let item: Parcel = { Code: code }
    return parcels.add(item)

    verify "one parcel" { ("A") == [Parcel { Code: "A" }] }
}

pure ReadCode(parcel: Parcel): String {
    return parcel.Code

    verify "a record in an argument" { ({ Code: "A" }) == "A" }
}

type OrderCode: String

type ParcelCode: String

union TrackingKey(OrderCode, ParcelCode)

pure KeyOf(code: String): TrackingKey {
    return TrackingKey.ParcelCode(code)

    verify "choose the parcel code" { ("A") == TrackingKey.ParcelCode("A") }
}
```

## Follow the type through the rule

1. `let parcels = []` gives no element type. The argument to
   `parcels.add(item)` tells Trulic that the list holds parcels.
2. `let item: Parcel = { Code: code }` supplies the type at the brace.
   You can also write `let item = Parcel { Code: code }`.
3. The row for `ReadCode` can omit `Parcel`. The parameter already names
   the type of the input.

Remove `: Parcel` after `item`. A later use cannot choose the record type
for `{ Code: code }`. The compiler reports `TRULIC2157` at the brace.
The empty list can then lose its element type too (`TRULIC2121`).
Restore the type on `item` first.

If the only use of a list is its length, write `let parcels: List<Parcel> = []`.
For an absent code with no other clue, use `let code: Option<String> = None`.

In a `forall` claim, a name like `price` can take its type from a
parameter of the same name. A different name can take its type from
the argument position in a row. If no use fixes the type (`TRULIC3009`),
write it explicitly. See `trulic guide verification` for `a: Percent`.

## Choose a union case

An order and a parcel can both have code “A”. The text alone cannot tell
a tracking service which one to look up.

In `KeyOf`, replace the return line with `return code`. Run `trulic compile`.
Both aliases accept a string. Neither case is itself `String`, so the build
reports `TRULIC2168`. Restore `TrackingKey.ParcelCode(code)`. The row
checks the case as well as the text.

An exact type match wins over a conversion. See `trulic guide types` for
cases with different types and `trulic guide transitions` for overloads.
