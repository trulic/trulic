# Functions: how does a rule compute a result or refuse?

A `pure` function reads its inputs and nothing else. It gives a value with `return` or
refuses with a rejection that its signature declares.

```trulic emit
module Shop.Invoices

shape Line {
    Price: Decimal
    Count: Integer
}

error InvoiceError {
    NoLines
    TooMany(Max: Integer)
}

const MaxLines: Integer = 3

/// The amount to pay, in whole cents.
pure Total(lines: List<Line>, discount: Decimal): Rational
    rejects InvoiceError
    check lines.Length > 0 rejects InvoiceError.NoLines
        because "An invoice without lines asks for no money"
{
    if (lines.Length > MaxLines) {
        reject InvoiceError.TooMany(MaxLines)
    }
    let gross = lines.sum(line => line.Price * line.Count)
    return gross * (1.0 - discount) rounded HalfUp to 2

    verify "adds the lines, then rounds once" {
        ([Line { Price: 0.33, Count: 5 }], 0.10) == 1.49
        ([Line { Price: 2.00, Count: 1 }, Line { Price: 1.00, Count: 2 }], 0.0) == 4.00
    }
    verify "refuses" {
        ([], 0.0) rejects InvoiceError.NoLines
        (List.Repeat(Line { Price: 1.00, Count: 1 }, 3), 0.0) == 3.00
        (List.Repeat(Line { Price: 1.00, Count: 1 }, 4), 0.0) rejects InvoiceError.TooMany(3)
    }
}
```

- `check … rejects …` states a condition on the inputs. A `reject` in the body refuses
  after a calculation. Add `because` when the reason is a policy.
- Every path ends with `return` or `reject`. A block has no implicit value.
- `verify` blocks come last in the body.
- `private pure` keeps a helper out of other modules and out of the public C# API.

## Call a function

Call by name: `Total(lines, 0.0)`, or with labels: `Total(lines, discount: 0.0)`. A
function that another module declares needs an import: `import Shop.Invoices` or
`import Shop.Invoices { Total }`.

A caller can pass refusals on in its own `rejects` clause. Both refusals
from `Total` belong to `InvoiceError`, so a caller can also handle them
with `match`.

```trulic ignore
return match Total(lines, discount) {
    NoLines => 0
    TooMany(max) => max
    total => total
}
```

The lowercase name in the last arm takes the result.
See `trulic guide rejections` to recover from one refusal, pass another
to the caller and combine errors from two declarations.

## Name the inputs

A label chooses the parameter. For example, `Total(discount: 0.0, lines: lines)`
passes the discount first. After the first label, label every remaining
argument. The arguments run once each in the order you write them.
If two calls can refuse, changing their order can change the first refusal.

A parameter that the body never reads gives `TRULIC2204`. An unused
`let` usually gives `TRULIC2203`. Check whether the expression can
refuse or emit before you remove it. Start an intentionally unused
name with an underscore, as in `_name` in `trulic guide governance`.

In a pattern, check the spelling first. A lowercase `padi` can bind a
value where you meant `Paid`. An unread name there can give `TRULIC2202`.
On a call that can refuse, a final `_` can swallow a missed refusal too.

## Carry an existing result

A field can store `Result<Integer, String>` from a host. A function
can return `List<Result<Integer, String>>` as a whole. A Trulic body has
no `Ok` or `Error` constructor for these values.

Only an `extern` can return `Result<T, E>` directly. A function with a
body that declares this return type gives `TRULIC2044`. Write the
success type and `rejects` as in `Total`. A `map` callback must handle
a refusal inside the callback. See `trulic guide rejections`.

## Numbers

The invoice totals all the lines and applies the discount before it rounds.
For exact division, rounding modes, remainders and conversion to a stored
type, see `trulic guide arithmetic`.

## Lists

`xs.Length`, `xs.FirstOrNone` and `xs.Distinct` take no argument, so they have a
capital letter and no parentheses. `xs.map(f)`, `xs.filter(f)`, `xs.any(f)`,
and `xs.sum(f)` take one lambda. To call `Fee` on each element, write
`xs.map(x => Fee(x))`. A fold takes two arguments, a starting value and a
lambda. To join strings, use `xs.fold("", (all, x) => all + x)`.
`xs.get(i)` gives an `Option`. See `trulic guide collections` for lookups and totals.
