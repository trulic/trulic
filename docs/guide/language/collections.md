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

pure CheapestTwo(prices: Map<String, Decimal>): List<String> {
    return prices.sort(entry => entry.Value).take(2).map(entry => entry.Key)

    verify "break ties by code" {
        (Map<String, Decimal> { }) == []
        (Map<String, Decimal> { "tea": 4.00, "cup": 4.00, "bag": 6.00 }) == ["cup", "tea"]
        (Map<String, Decimal> { "pen": 3.00, "ink": 4.00, "box": 5.00 }) == ["pen", "ink"]
    }
}

pure BasketTotal(prices: List<Decimal>): Rational {
    return prices.sum(price => price)

    verify "count repeated prices" {
        ([]) == 0
        ([1.50, 1.50, 2.00]) == 5.00
    }
}

pure ReceiptLine(codes: List<String>): String {
    if (codes.Length == 0) {
        return "empty"
    }
    return codes.reduce((line, code) => line + ", " + code)

    verify "a separator between codes" {
        ([]) == "empty"
        (["tea"]) == "tea"
        (["tea", "cup", "bag"]) == "tea, cup, bag"
    }
}

pure UniqueCodes(pages: List<List<String>>): List<String> {
    return pages.Flatten.Distinct

    verify "first occurrence across pages" {
        ([]) == []
        ([["tea", "cup"], [], ["tea", "bag"]]) == ["tea", "cup", "bag"]
    }
}

pure AllPriced(codes: List<String>, prices: Map<String, Decimal>): Boolean {
    return codes.all(code => prices.containsKey(code))

    verify "every requested code has a price" {
        ([], Map<String, Decimal> { }) == true
        (["sample"], Map<String, Decimal> { "sample": 0.00 }) == true
        (["sample", "lamp"], Map<String, Decimal> { "sample": 0.00 }) == false
    }
}
```

`filter` keeps the elements that pass the test, in order. `FirstOrNone` gives
`None` for the empty list. The last row of `FirstAvailable` catches a rule
that skips a free sample or takes the last code.

Use `match` on the option when the caller must choose what to do next.
For example, a checkout could refuse an unknown code and still accept a free
sample. See `trulic guide branching` for patterns and `trulic guide options`
for a guarded read.

## Check a whole basket

`AllPriced` asks whether every requested code occurs in the map.
`prices.containsKey(code)` tests presence, so a price of zero counts.
The first row passes because an empty basket has no missing code.
If checkout also requires an item, check `codes.Length > 0` separately.

- `codes.any(code => code == "tea")` asks whether at least one match
  exists. On an empty list it gives `false`. For this equality test,
  `codes.contains("tea")` gives the same answer.
- `codes.LastOrNone` gives the last code or `None`. It gives the same
  answer as `codes.Reverse.FirstOrNone`. Use `Reverse` when you need
  the whole list in the opposite order.

## Sort and take a page

A map visits entries in key order. `CheapestTwo` sorts them by value.
The sort keeps the original order for a tie, so cup comes before tea even
though the literal lists tea first. The last row of `CheapestTwo` shows that price
takes priority over the product code.

- `prices.Keys`, `prices.Values` and `prices.Entries` give lists in key order.
  Pass a pair to a helper as a `MapEntry<String, Decimal>`. Read `row.Key`
  and `row.Value`. For a map that can be empty, match `prices.Entries.FirstOrNone`.
- `prices.set("cup", 3.00)` inserts or replaces one price in a new map.
  `prices.remove("cup")` returns a map without that key.
- `take(2)` keeps up to two items. To read the next page, use
  `drop(2).take(2)` on the sorted list. A page past the end is empty.

For text keys in language order, see `trulic guide text`.

## Combine pages without duplicates

`Flatten` removes one list level. The second row of `UniqueCodes` gives
`["tea", "cup", "tea", "bag"]` before `Distinct` keeps the first copy
of each code. Empty pages contribute nothing. To keep duplicates across
pages, apply `Distinct` to each page before you flatten the list.

Equality depends on the element type. Two shapes must agree on every field.
Two products with the same entity identity count as one even if the price
changed. The earlier product wins. To check which price survived, compare
the prices with `products.Distinct.map(p => p.Price)`. A comparison of the
entities alone misses the difference. See `trulic guide types`.

Join two pages with `first.concat(second)` to keep every item in order.
Use `codes.indexOf("tea")` for the first zero-based position. A missing code gives `None`.
To group the codes by length, use `codes.groupBy(code => code.Length)`.
Each group keeps the input order. The map lists shorter lengths first.

## Find the missing permissions

An approver needs both `read` and `approve`. Use a set when a second grant
of the same permission makes no difference. Write the element type even
when the set is empty.

```trulic emit
module Shop.Access

pure Missing(grants: Set<String>): List<String> {
    let required = Set<String> { "read", "approve" }
    return required.except(grants).Values

    verify "which permissions does the approver still need?" {
        (Set<String> { }) == ["approve", "read"]
        (Set<String> { "read", "read" }) == ["approve"]
        (Set<String> { "approve", "read", "print" }) == []
    }
}
```

`except` removes the grants from the required permissions. `Values` gives a
list in ascending order, the same order as map keys. A C# caller sees that
order when it reads a `TrulicSet<string>` or a JSON array from a set field.

For a yes or no answer, use `required.isSubsetOf(grants)`. Test a single
permission with `grants.contains("read")`. Use `union` for all permissions
from either role and `intersect` for those the roles share.

## Pair each invoice line with a number

```trulic emit
module Shop.Invoice

pure Numbered(codes: List<String>, numbers: List<Integer>): Option<List<String>> {
    return codes.zip(numbers, (code, n) => n.Text + " " + code)

    verify "one number per line" {
        (["tea", "cup"], [3, 4]) == Some(["3 tea", "4 cup"])
        (["cup"], []) == None
        ([], []) == Some([])
    }
}

pure Numbers(count: Integer): Option<List<Integer>> {
    return List.Range(3, count)

    verify "start at three" {
        (5) == Some([3, 4, 5, 6, 7])
        (0) == Some([])
        (1000001) == None
    }
}
```

`zip` checks the lengths before it calls the selector. A missing number
cannot silently remove a line. `List.Range` takes a count. A nonpositive
count gives an empty list. An overflow or more than 1,000,000 items gives `None`.

## Choose a total or a reduction

`BasketTotal` uses `sum`. A list with no prices totals zero. A fractional
selector gives a `Rational`. Use `prices.count(p => p == 0.00)` to count
free items. To select an item by a key, use `prices.min(p => p)` or
`prices.max(p => p)`. An empty list has no minimum or maximum, so both give `None`.

`ReceiptLine` uses the first code as the start of a `reduce`. The function
handles an empty list first. Each later step receives the result so far
and the next code. For a simple separator,
`codes.join(", ")` also joins the codes. It gives empty text for an empty list.

Use `fold` when you have a starting value for every list, even an empty one.
See `trulic guide functions` for a fold with an empty string.
