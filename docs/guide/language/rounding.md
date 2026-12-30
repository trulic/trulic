# Rounding: how much cash changes hands at a tie?

The shop takes cash in multiples of five cents. At an exact tie it
chooses the even number of five-cent pieces. The same rule applies to refunds.

```trulic emit
module Shop.Cash

pure Tender(amount: Decimal): Rational {
    return amount rounded HalfEven by 0.05

    verify "nearest five cents" {
        (1.024) == 1.00
        (1.025) == 1.00
        (1.026) == 1.05
        (1.075) == 1.10
        (-1.025) == -1.00
        (-1.075) == -1.10
    }
}
```

## Count the increments

`1.025` is halfway between 20 and 21 pieces. Twenty is even, so the
customer pays 1.00. At `1.075` the choices are 21 and 22 pieces. This
time the customer pays 1.10. The last two examples check refunds.

Try `HalfUp` instead. The examples for `1.025` and `-1.025` now fail.
That policy chooses 1.05 and −1.05. Restore `HalfEven`.

| Nearest mode | 1.025 | 1.075 | −1.025 | −1.075 |
|---|---|---|---|---|
| `HalfEven` | 1.00 | 1.10 | −1.00 | −1.10 |
| `HalfUp` | 1.05 | 1.10 | −1.05 | −1.10 |
| `HalfDown` | 1.00 | 1.05 | −1.00 | −1.05 |

The modes agree just below and above the tie. Keep those rows too.
They catch a rule that always rounds in one direction. For a refund of
−1.024, `Floor` gives −1.05 and `Ceiling` gives −1.00. `Truncate` moves
toward zero and `Away` moves away from zero for either sign.

## Choose where the policy applies

- `rounded HalfEven to 2` selects hundredths. A price of 1.03 stays 1.03.
- `rounded HalfEven by 0.05` selects five-cent amounts. The same price becomes 1.05.

Apply the cash rule to the total if the shop settles once per receipt.
Two items at 1.03 total 2.06, payable as 2.05. Rounding each item first
would charge 2.10. Write a row that distinguishes the two policies.

The rounded result is still a `Rational`. Convert it to a storage type
only after you know it fits. See `trulic guide arithmetic` for exact
division and `trulic guide mutation` for changes that a tie can detect.
