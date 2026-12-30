# Can a discount leave nothing to pay?

A 100% discount gives a quote of zero. Zero must be a valid amount of money.

In the [starter project](../getting-started/first-rule.md), replace the contents of `domain/Sample.trulic` with [Orders.trulic](../../../examples/Orders.trulic). Run `trulic compile fix` to format the copy, then `trulic compile`. The build passes.

The quote leaves the order unchanged. The separate `Pay` command still checks the original total.

## What breaks if every amount must be positive?

The two discount examples use 0% and 10%. Try a stricter check on Money. Can AmountDue still promise a valid result for every allowed discount?

Change this line in your copy. Leave the examples as they are and run `trulic compile` again.

```diff
- check value >= 0.0 rejects OrderError.InvalidMoney
+ check value > 0.0 rejects OrderError.InvalidMoney
```

## What fails?

The compiler finds a discount of 1, or 100%. That makes the amount due zero. The stricter check would rule out a result that the discount policy allows.

Undo the change and run the compiler again to check the original rule.
