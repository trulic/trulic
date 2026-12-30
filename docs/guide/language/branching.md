# Branching: how does a rule choose between cases?

- Choose between two values with `condition ? a : b`. See the fee in `trulic guide modules`.
- Use `if` when a condition controls a block of statements. See the refusal in `trulic guide functions`.
- Use `match` for a decision table. Trulic tests the rows from the top. The first row that fits gives the result.

```trulic emit
module Shop.Shipping

union Region {
    Domestic
    Abroad(Zone: Integer)
}

error ShippingError {
    TooHeavy(Max: Integer)
}

/// The shipping fee for a parcel, by region and weight.
pure Fee(region: Region, grams: Integer): Decimal
    rejects ShippingError
{
    return match (region, grams) {
        (_, > 20000) => reject ShippingError.TooHeavy(20000)
        (Domestic, <= 1000) => 4.90
        (Domestic, _) => 9.90
        (Abroad(1), _) => 14.90
        (_, _) => 29.90
    }

    verify "each row, on both sides of its limit" {
        (Region.Domestic, 1000) == 4.90
        (Region.Domestic, 1001) == 9.90
        (Region.Domestic, 20000) == 9.90
        (Region.Domestic, 20001) rejects ShippingError.TooHeavy(20000)
        (Region.Abroad(1), 20000) == 14.90
        (Region.Abroad(1), 20001) rejects ShippingError.TooHeavy(20000)
        (Region.Abroad(2), 20000) == 29.90
    }
}
```

A `match` chooses a result. To record why the shop charges a fee,
see `trulic guide decisions`.

## Patterns

| Pattern | Fits |
|---|---|
| `_` | every value |
| `90`, `"SE"`, `true`, `-1` | that value |
| `> 20000`, `<= 1000` | a number on that side of a constant |
| `Domestic` | that case of a union or an enum. A capital letter names a case |
| `Abroad(1)`, `Abroad { Zone: 1 }` | that case with that content |
| `Some(day)`, `None` | an `Option` with a value, or without one |
| `n` | every value, and gives it a name. A lowercase name tests nothing |
| `n when n > 0 && n < 4` | what the condition accepts, in a `match` on one input |

- When you construct or unpack a case with two or more fields, name each
  field. A positional form gives `TRULIC2067`. See `trulic guide rejections`
  for a pattern that ignores one of the fields.
- With one input, write `match grams { … }` and no parentheses around a pattern.
- With several inputs, each input is a name or a field, such as `order.Total`. Give a
  calculation a name with `let` first.
- A row can end with `reject` where the `match` is the whole `return` or `let`.

## What the build checks

- **Every input has a row.** In a `match` on one union without a `when`, a missing case is
  `TRULIC2077`, and the message names the case. With a `when`, a number or several
  inputs, the build must prove that no input is left over. Without that proof it reports
  an error. `TRULIC3027` shows an input without a row when the build finds one, as in
  `no arm matches kg = 20`. A last row with `_` closes the table. Leave it out for a union,
  and the build then finds each `match` that a new case needs.
- **Every row has an input.** The build fails when it proves that no input reaches a row.
  Some rows that the rows above hide give only a warning.
  After `let zip = order.Zip`, the build checks rows for `zip` with the same limits as
  for the field. Use `trulic compile --verbose` to see which checks the verifier refused.
- **Every row that an input can select has evidence.** An example or a `forall` claim must
  reach it, or the build reports `TRULIC3005`. `trulic compile fix` can add an example
  with `___` for the result. Write the result that the rule requires.

Test the limit itself. A parcel of 1,000 grams costs 4.90 on the domestic route.
Examples at 999 and 1,001 grams alone miss a change from `<=` to `<`.
See `trulic guide mutation`.
