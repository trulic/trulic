# Mutation testing: would the checks notice a mutation?

A parcel costs 5 up to 20 kg and 12 above it. Both examples pass.
Which example checks the fee at exactly 20 kg?

```trulic ignore
pure ParcelFee(kg: Integer): Integer {
    return kg > 20 ? 12 : 5

    verify "light and heavy" {
        (10) == 5
        (30) == 12
    }
}
```

Mutation analysis tries one small change on a copy of the rule. If the bulk
rate starts at 20 kg, both examples still pass. The build fails.

```text
ERR TRULIC3017 Parcels.trulic(4,12): The checks missed a change to 'Shop.Parcels.ParcelFee':
`>` -> `>=` — Examples that reached the change and passed: 2. The versions differ (kg = 20): ask the policy owner
for the expected result. Add `(20) == ___` to a verify block of `ParcelFee`.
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
        (10) == 5
        (20) == 5
        (30) == 12
    }
}
```

Only the new example detects the change. Run `trulic explain TRULIC3017` for other cases.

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

## Read the evidence for one change

Open `docs/generated/Shop.Parcels.md` after the passing build.
Under **Mutation**, follow the change from `>` to `>=` to the row for 20.
A link to a row means it passed on the original and failed on the changed
copy. A suggested row for a survivor
supplies no evidence until you state the expected result and run it.

If the solver cannot decide whether a change matters, Trulic can try
inputs on both versions. Agreement on those inputs can leave the
comparison unresolved. Look under **Verification work** for the limits.
For a rule that emits events, check the event list as well as the result.
For a rounding rule, try `trulic guide rounding`.

See `trulic guide exploration` for fuzzing and `trulic guide coverage`
for a rule with full coverage and a missed change. To keep a measurement
across builds, see `docs/guide/tooling/README.md`.
