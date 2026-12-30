# Failed examples: where did the answer go wrong?

A customer owes 100 and has paid 90. The balance must be 10.
Start with a passing example so you know what the policy requires.

```trulic emit
module Shop.Balance

pure Due(total: Decimal, paid: Decimal): Rational {
    let shortfall = total - paid
    return shortfall

    verify "amount left" { (total: 100.00, paid: 90.00) == 10.00 }
}
```

## Read a failed row

Save the module as `Balance.trulic`. Change only the expected amount from
`10.00` to `20.00`. Run `trulic compile`. The command fails.
Look for the row and its values. The location depends on the file layout.

```text
FAIL Balance.trulic(7,28) Due "amount left" row 1 (total = 100, paid = 90)
     expected 20
     actual   10
     values:
       shortfall = 10
```

1. Read the inputs first. Did the example supply the right total and payment?
2. Compare the first calculation with the policy. Here `shortfall` is
   already 10. The rule subtracts the payment correctly.
3. Restore `10.00` in the example and compile again. If the calculation
   had been wrong, the fix would belong in the rule.

Trulic runs a failed row again to collect the values of parameters and
local names. Give intermediate amounts meaningful names with `let`.
Use synthetic inputs. A tag that tracks private data can still leave
values visible in a trace. See `trulic guide tags`.

For a history, find the first step that disagrees before you check
later answers. For a side-by-side comparison in VS Code, see
`docs/guide/tooling/README.md`.

## When there is no failed row

| What you see | Where to start |
|---|---|
| A diagnostic with a code | Use `trulic explain` with that code, for example `trulic explain TRULIC3020`. Correct the first invalid input or expression. |
| A failed `forall` claim | Read the counterexample. Check the filter and try the input as a concrete row. See `trulic guide verification`. |
| `TRULIC3005` | Look for an outcome with no evidence. See `trulic guide coverage`. |
| `TRULIC3017` | Ask what the rule should do on the input that distinguishes the versions. See `trulic guide mutation`. |
| A replay command | Repeat the search failure before you edit the rule. See `trulic guide exploration`. |

A failed example can cause the build to skip claims on that rule.
Check those results again after the fix.
