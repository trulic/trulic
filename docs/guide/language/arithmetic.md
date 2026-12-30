# Arithmetic: when should I round a share?

Three guests split a bill of 10.00. The exact share is one third of the
bill. The first guest pays 3.33. If each guest paid that amount, the
shop would receive only 9.99.

```trulic emit
module Shop.Shares

error SplitError {
    NoGuests
}

pure FirstShare(total: Decimal, guests: Integer): Rational
    rejects SplitError
    check guests > 0 rejects SplitError.NoGuests
{
    return total / guests rounded HalfUp to 2

    verify "round the share once" {
        (10.00, 3) == 3.33
        (0.25, 2) == 0.13
        (0.24, 2) == 0.12
        (1.00, 0) rejects SplitError.NoGuests
    }
}
```

## Keep the exact value until the payment

`/` gives a `Rational`. For example, `1 / 3 * 3` is `1`. Keep the share
exact until the policy calls for a payable amount. The rule above sets
only the first payment. An allocation rule also needs to say who pays
the remaining cent.

The Money template in `patterns/money.trulic` gives the first guest
the extra cent in a tie. Its `AllocateEvenly` row for 10.00 checks
3.34, 3.33 and 3.33. See `trulic guide stdlib` for how to use the template.

The build must establish that the divisor cannot be zero (`TRULIC2053`).
The check also rules out a negative guest count. For a calculated divisor
such as `10 / (gate ? left : right)`, guard the whole calculation with
`(gate ? left : right) != 0`.

## Choose the increment and the tie rule

Use `rounded HalfUp to 2` for cents or `rounded HalfUp by 0.05` for
multiples of five cents. The second row tests a tie. Half of 0.25 is
exactly 0.125. The third row checks an amount already on the cent grid.

| Mode | How it chooses |
|---|---|
| `HalfUp` | Nearest, with ties away from zero |
| `HalfDown` | Nearest, with ties toward zero |
| `HalfEven` | Nearest, with ties to the even multiple of the increment |
| `Floor` or `Ceiling` | Down or up respectively, even for a negative amount |
| `Truncate` or `Away` | Toward zero or away from zero respectively |

Try `HalfEven` in place of `HalfUp`. The 0.25 row now fails because
the share rounds to 0.12. Restore the policy after the experiment.

## Choose a stored value

Rounding gives a `Rational`. Use `.toDecimalExact()` or `.toIntegerExact()`
afterward if the result must fit a stored type. Neither operation rounds.
An inexact conversion or a value outside the range causes a defect.
An `Integer` calculation can also overflow before a later division.
See `trulic guide traps`.

For an integer remainder, `(-7).mod(3)` gives `2`, a position in a cycle
of three. `(-7).rem(3)` gives `-1`, as in C#. Keep the parentheses.
In `-7.mod(3)`, the minus applies to the result.

For a cash increment, try `trulic guide rounding`. It checks both
directions of a tie, negative refunds and a receipt where the timing
of the rounding changes the amount due.
