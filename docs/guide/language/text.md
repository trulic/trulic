# Text: which name comes first?

A directory needs an initial for each name and an order for the names.
The initial depends on how the language maps letters to capitals. The
order depends on how a reader expects to find them.

```trulic emit
module Shop.Directory

pure Initial(name: String, locale: Locale): String {
    return name.Trim.slice(0, 1).toUpper(locale)

    verify "one code point before the case change" {
        ("  ida", Locale.Invariant) == "I"
        ("  ida", Locale.Turkic) == "İ"
        ("😀 Shop", Locale.Invariant) == "😀"
        ("ßeta", Locale.Invariant) == "ß"
        (" ", Locale.Invariant) == ""
    }
}

contextual Directory(names: List<String>): List<String>
    using [Collation]
{
    return names.sort(name => name, Collation)

    verify "Swedish and ordinal order" {
        (["Åsa", "Äsa", "Zoe"], Collation: "sv-SE") == ["Zoe", "Åsa", "Äsa"]
        (["Åsa", "Äsa", "Zoe"]) == ["Zoe", "Äsa", "Åsa"]
    }
}

pure NameParts(line: String): List<String> {
    return line.replace("|", ",").split(",")

    verify "keep missing names in place" {
        ("Ada|,Bo") == ["Ada", "", "Bo"]
        ("Ada|Bo|") == ["Ada", "Bo", ""]
    }
}

pure IsStaff(code: String): Boolean {
    return code.startsWith("S-") && code.endsWith("-HQ")

    verify "both parts matter" {
        ("S-12-HQ") == true
        ("s-12-HQ") == false
        ("S-12-hq") == false
    }
}
```

## Count and compare characters

`Trim` removes whitespace at both ends. `slice(0, 1)` takes at most one
Unicode code point. It gives the empty string for a blank name. Like
`Length`, it counts the face in the third row as one. A visible character
can contain several code points.

Pass the locale to `toUpper` or `toLower`. The first two rows show why
the choice matters. The uppercase mapping keeps `ß`. A rule that must
treat `straße` and `STRASSE` as equal needs a separate policy.
`equalsIgnoringCase` compares the invariant uppercase forms.

## Recognize a code

`IsStaff` requires both the prefix `"S-"` and the suffix `"-HQ"`.
The two negative rows change the case at opposite ends. Both checks
are ordinal. A directory's sort order has no effect on them.

Use `code.contains("-")` to look anywhere. An empty search string
matches even an empty value. `code.Reverse` turns `"S-12"` into
`"21-S"`. It reverses code points. A combining mark can move away
from its letter, so keep names in their original order.

Use `code.indexOf("-")` to find the first dash. The position starts at zero
and counts code points. No match gives `None`. An empty search matches at zero.

Each of `IsAsciiDigit`, `IsAsciiLetter`, `IsAsciiLetterOrDigit` and
`IsAsciiHexDigit` tests exactly one character. For a nonempty string of
digits, use `code.Length > 0 && code.all(c => c.IsAsciiDigit)`.

## Read a number without rounding

`Integer.tryParse("+12")` gives `Some(12)`. `Decimal.tryParse("-2.50")`
gives `Some(-2.50)`. Write an optional sign and ASCII digits. A decimal
can also have a dot followed by digits. Spaces, grouping, exponents,
overflow and values that need rounding give `None`.

## Preserve empty fields

`NameParts` accepts two separators. `replace("|", ",")` changes each
vertical bar to a comma. `split(",")` keeps empty fields, even the last
one. The blank between Ada and Bo still has a position.

Replacement runs from left to right without overlap.
`"aaa".replace("aa", "b")` gives `"ba"`. An empty search string leaves
the input unchanged. An empty separator gives a list with the input as
its only element.

## Normalize input and format values

Source literals and the generated `Parse` and `ParseInput` methods use
Unicode normalization form C (NFC). A precomposed é and an e followed
by a combining acute accent enter as the same value. A host that calls
a constructor directly must normalize its own input. Concatenation,
`replace` and `join` can produce decomposed text again.

Use `.Text` to include a value in a string. For an integer `count` of 2,
`"Names: " + count.Text` gives `"Names: 2"`. The host's culture cannot
change that result. A date uses `YYYY-MM-DD` and a Boolean gives `true`
or `false`. For an enum's wire string, see `trulic guide types`.

## Choose a sort order

Without a collation, comparisons and text keys use Unicode code point
order. In that order Ä comes before Å. A Swedish reader expects Å before Ä.
Both rows use the same names, so they check the choice of order.

A `contextual` function declares `using [Collation]`. The host supplies
the order and the rule passes it to `sort`. A row can name a language
with `Collation: "sv-SE"`. Omission uses code point order.
The language order depends on the host's collation data. A host without
that language can refuse the identifier. A proof cannot establish the
order from those tables.

See `trulic guide capabilities` for the other inputs the host supplies.
