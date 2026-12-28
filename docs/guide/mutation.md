# Mutation: why does the build ask for another example?

All examples can pass while the rule has a gap. Here nothing says what a parcel of
exactly 20 kg costs:

```trulic ignore
pure ParcelFee(kg: Integer): Integer {
    return kg > 20 ? 12 : 5

    verify "light and heavy" {
        (5) == 5
        (30) == 12
    }
}
```

The build makes one small change to the rule, such as `>=` for `>`, and runs the
examples again. When all of them still pass, nothing pins that part of the rule, and
the build fails:

```text
ERR TRULIC3017 Parcels.trulic(4,12): Indistinguishable mutation variant of
'Shop.Parcels.ParcelFee': `>` -> `>=` — 2 oracle row(s) ran and passed. An input tells it
apart (kg = 20): add the row `(20) == ___` to a verify block of `ParcelFee`, and state
the result the rule requires.
```

## Correct it

1. Read the input in the message. Here it is 20.
2. Find the fee for 20 kg in the policy, not in the output of the rule. When the policy
   does not say, ask its owner. That question is what the build found.
3. Write the row. The editor can add it with `___` for the result, and
   `trulic compile fix` leaves it to you.

```trulic emit
module Shop.Parcels

/// The fee for a parcel. Up to and including 20 kg is a light parcel.
pure ParcelFee(kg: Integer): Integer {
    return kg > 20 ? 12 : 5

    verify "light and heavy" {
        (20) == 5
        (21) == 12
    }
}
```

The two rows at the limit do more than the two rows far from it.

## Which rows notice a change

| The rule has | Write a row |
|---|---|
| a limit, such as `kg > 20` | at the limit, and one step past it |
| `a && b` | where only `a` is false, and where only `b` is false |
| two checks | where both fail, to show which one answers |
| a rounding | where the modes differ, such as at half a cent |
| two inputs of one type | with two different values, to notice an exchange |
| a `with` that sets a field | that names the field in `is { … }` |

A `forall` claim can notice a change too.

## What the result means

The last lines of the build count the changes and the survivors. A survivor is a change
that nothing noticed. No setting lowers the error. When the build proves that a change
makes no difference, it asks for no row. It can also leave out an exchange of two rows
or checks when it finds no input that the order decides. `trulic compile -v` counts
those.

A build without survivors covers the changes that it measured. They are small changes to
the code that is there, so it cannot find a missing part of the rule, and it does not
show that the behaviour is right. See `trulic guide traps` and
`trulic guide verification`.

`trulic compile --update-baseline` writes the results to `mutation-baseline.json`.
Commit the file, and later builds measure only the rules that changed.
