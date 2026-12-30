# Collections: what if a lookup finds nothing?

A map gives each product code one price. A free sample has a price of zero.
An unknown product has no price. Keep the two answers distinct with `Option`.

```trulic emit
module Shop.Prices

pure Price(code: String): Option<Decimal> {
    let prices = Map<String, Decimal> { "lamp": 20.00, "sample": 0.00 }
    return prices.get(code)

    verify "missing and free differ" {
        ("lamp") == Some(20.00)
        ("sample") == Some(0.00)
        ("missing") == None
    }
}

pure FirstAvailable(codes: List<String>): Option<String> {
    return codes.filter(code => Price(code) != None).FirstOrNone

    verify "keep the first known code" {
        ([]) == None
        (["missing"]) == None
        (["missing", "sample", "lamp"]) == Some("sample")
    }
}
```

`filter` keeps the elements that pass the test, in order. `FirstOrNone` gives
`None` for the empty list. The last row would catch a rule that skipped a free
sample or took the last code.

Use `match` on the option when the caller must choose what to do next.
For example, a checkout could refuse an unknown code and still accept a free
sample. See `trulic guide decisions`.
