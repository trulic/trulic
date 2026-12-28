# TRULIC3017 — Which case did the checks miss?

Trulic tries a small change on a copy of the rule. The checks did not detect that change.
This part of the build is called mutation analysis.

The examples at 10 and 30 kg still pass if the bulk rate starts at 20 kg.

```trulic fails TRULIC3017
module Shop.Rates

pure Fee(kg: Integer): Integer {
    return kg > 20 ? 12 : 5

    verify "rates" {
        (10) == 5
        (30) == 12
    }
}
```

Ask the policy owner which fee applies at exactly 20 kg. Here the owner confirms
that only parcels over 20 kg cost 12. The additional example catches the change.

```trulic emit
module Shop.ConfirmedRates

pure Fee(kg: Integer): Integer {
    return kg > 20 ? 12 : 5

    verify "rates" {
        (10) == 5
        (20) == 5
        (30) == 12
    }
}
```

- If the message gives an input, check what the policy requires there. Correct the rule if necessary.
- If the message offers a draft such as `(20) == ___`, supply the expected result or rejection.
- If the comparison remains open, inspect the change and the reason. The two versions might agree on every input.
- If the message withholds a protected input, choose an example that you can safely record.

Run `trulic compile` again. See `trulic guide mutation` for the parcel example.
