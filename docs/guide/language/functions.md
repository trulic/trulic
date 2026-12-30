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

A caller declares the rejections of the function in its own `rejects` clause, or it
handles them with a `match`:

```trulic ignore
return match Total(lines, discount) {
    NoLines => 0
    TooMany(max) => max
    total => total
}
```

The lowercase name in the last arm takes the result.

## Numbers

`/` gives an exact `Rational`, so `1 / 3 * 3` is `1`. The build refuses a divisor that
can be zero. Guard the whole divisor with a check such as `check parts != 0 rejects …`.
For `10 / (gate ? left : right)`, check `(gate ? left : right) != 0`.

Write the rounding rule explicitly. Use
`rounded HalfUp to 2` for cents, or `rounded HalfUp by 0.05`. To get back to a stored
type, round and then use `.toDecimalExact()` or `.toIntegerExact()`.

`Integer` arithmetic that leaves 64 bits throws. A conversion throws when the value does
not fit the stored type. Set a limit with a type or a `check`.

## Lists

`xs.Length`, `xs.FirstOrNone` and `xs.Distinct` take no argument, so they have a
capital letter and no parentheses. `xs.map(f)`, `xs.filter(f)`, `xs.any(f)`,
and `xs.sum(f)` take one lambda. To call `Fee` on each element, write
`xs.map(x => Fee(x))`. A fold takes two arguments, a starting value and a
lambda. To join strings, use `xs.fold("", (all, x) => all + x)`.
`xs.get(i)` gives an `Option`.
