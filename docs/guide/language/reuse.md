# Reuse: how can two types share a rule? How do I count every package in a tree?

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

entity Label<T> {
    Id: Integer
    Item: T
    Stamp: String

    example Small: Label<Parcel> { Id: 2, Item: Parcel { PackedWeight: 300 }, Stamp: "small" }
}

pure Stamp(item: Weighed): String {
    return item.Grams > 500 ? "large" : "small"

    verify "one limit for both records" {
        (Letter { Grams: 500 }) == "small"
        (Parcel { PackedWeight: 501 }) == "large"
    }
}

pure PrintLabel(id: Integer, parcel: Parcel): Label<Parcel> {
    return Label<Parcel> { Id: id, Item: parcel, Stamp: Stamp(parcel) }

    verify "the label keeps the parcel" {
        (1, Parcel { PackedWeight: 600 }) is { Id: 1, Item: { PackedWeight: 600 }, Stamp: "large" }
    }
}

union Dispatch<T> {
    Waiting
    Sent(Item: T)
}

pure Send(label: Label<Parcel>): Dispatch<Parcel> {
    return Sent(label.Item)

    verify "send the labelled item" {
        (Label.Small) == Dispatch<Parcel>.Sent(Parcel { PackedWeight: 300 })
    }
}

shape Package {
    Code: String
    Parts: List<Package>
}

pure PartCodes(box: Package): List<String> {
    return box.Parts.map(part => part.Code)

    verify "immediate contents only" {
        (Package { Code: "A", Parts: [] }) == []
        (Package { Code: "B", Parts: [Package { Code: "A", Parts: [] }] }) == ["A"]
    }
}

pure Count(box: Package): Integer {
    return fold box {
        Package { Parts: counts } => 1 + counts.sum(n => n)
    }

    verify "count the box too" {
        (Package { Code: "A", Parts: [] }) == 1
        (Package {
            Code: "C"
            Parts: [Package { Code: "B", Parts: [Package { Code: "A", Parts: [] }] }]
        }) == 3
    }
}
```

`Stamp` reads `Grams` from either record. The letter supplies the field directly.
The parcel maps its packed weight to the field with `implement`.

`Label<Parcel>` keeps the parcel, so a caller can still read `PackedWeight`
on the item. The example checks the weight as well as the stamp.

## Keep the type through dispatch

`Label<T>` is an entity. Its identity is `Id`. A label for a parcel keeps
the parcel's fields, even though a letter could also have a label.
`Dispatch<T>` is a union. `Waiting` carries nothing and `Sent` carries
the item of type `T`. The result of `Send` fixes that type as `Parcel`.

A shape can take a type parameter too. Keep functions concrete. For
example, `PrintLabel` takes a `Parcel`. Use a trait for a rule such as
`Stamp` that needs to read a field on several types.

## Give an example one concrete type

`example Small: Label<Parcel>` fixes the type of `Item`. Remove
`: Label<Parcel>` and compile to see `TRULIC2145`. Restore it and use
`Label.Small` in a row. A `Label<Letter>` parameter cannot accept it.

Use examples as test data. A function body cannot read `Label.Small`
(`TRULIC2199`). A record's checks apply to its examples even when no
row reads them. For an entity, check the fields you need with `is`.
See `trulic guide traps`.

## Read the trait in C#

The build generates `IWeighed`. Both `Letter` and `Parcel` implement it.
Read `Grams` through that interface to get 300 for a parcel whose
`PackedWeight` is 300. The application can use the same contract even
when the records choose different field names.

## Model a package inside another package

`Package` can contain smaller packages. The list can be empty, so
the first example describes a leaf. The second puts one leaf in a box.
Use `PartCodes` for the immediate contents. Use `return fold` to count
packages at every level. Trulic starts at the leaves. Each box gets
a list of the counts for its parts. An empty list sums to zero, so
a leaf counts as one. Box C contains B, which contains A. The result is three.

Write one arm per case in a pure function. A child of the same type
gives one result. A list gives a list of results. An optional child
gives `Some(result)` or `None`. Other fields keep their values.
Check the input before the fold if the rule can reject.

The input must be a finite tree. Functions still cannot call themselves.
A sample can find a box that breaks a claim. It cannot prove the claim
at every depth.
