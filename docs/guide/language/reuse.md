# Reuse: how can two types share a rule?

Use a trait when a rule needs the same field on different records. Use a
type parameter when a record must keep the original type of a value.

```trulic emit
module Shop.Postage

trait Weighed {
    Grams: Integer
}

shape Letter : Weighed {
    Grams: Integer
}

shape Parcel : Weighed {
    PackedWeight: Integer

    implement Weighed {
        Grams = PackedWeight
    }
}

shape Label<T> {
    Item: T
    Stamp: String
}

pure Stamp(item: Weighed): String {
    return item.Grams > 500 ? "large" : "small"

    verify "one limit for both records" {
        (Letter { Grams: 500 }) == "small"
        (Parcel { PackedWeight: 501 }) == "large"
    }
}

pure PrintLabel(parcel: Parcel): Label<Parcel> {
    return Label<Parcel> { Item: parcel, Stamp: Stamp(parcel) }

    verify "the label keeps the parcel" {
        (Parcel { PackedWeight: 600 }) is { Item: { PackedWeight: 600 }, Stamp: "large" }
    }
}
```

`Stamp` reads `Grams` from either record. The letter supplies the field directly.
The parcel maps its packed weight to the field with `implement`.

`Label<Parcel>` keeps the parcel, so a caller can still read `PackedWeight`
on the item. The example checks the weight as well as the stamp.
