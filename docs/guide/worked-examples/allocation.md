# Who gets the last cent?

Split $10 in a ratio of 1 to 2. Round the first share down to $3.33. The second recipient gets the remaining $6.67.

In the [starter project](../getting-started/first-rule.md), replace the contents of `domain/Sample.trulic` with [WeightedSettlement.trulic](../../../examples/WeightedSettlement.trulic). Run `trulic compile fix` to format the copy, then `trulic compile`. The build passes.

## Which policy should the shop use?

This example gives the remainder to the second recipient. The
[Money template](../../../patterns/money.trulic) gives an extra cent to the
largest remainder. An earlier share wins a tie. For a single cent and two
equal weights, those policies pay different people.

Choose the tie rule before you copy a template. See [domain patterns](../language/stdlib.md#start-from-a-domain-pattern)
for the currency check and the minor unit.

## Can the total stay right while both shares are wrong?

The proof checks that the two shares add up to the total. The example that splits one cent equally checks who receives the remainder.

Change this line in your copy. Leave the examples as they are and run `trulic compile` again.

```diff
- let first = entitlement rounded Floor by 0.01
+ let first = entitlement rounded HalfUp by 0.01
```

## What fails?

HalfUp gives the first recipient the cent. The second gets zero. The sum still equals one cent, so a check of the total alone would miss this change.

Undo the change and run the compiler again to check the original rule.
