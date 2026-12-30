# Can a short payment release an order?

An order for $20 stays in Draft after a payment of $19.99. A second attempt for $20 succeeds. Only a paid order can ship.

In the [starter project](../getting-started/first-rule.md), replace the contents of `domain/Sample.trulic` with [Orders.trulic](../../../examples/Orders.trulic). Run `trulic compile fix` to format the copy, then `trulic compile`. The build passes.

## What if the check accepts smaller amounts?

The Money type rules out negative amounts. It still admits $19.99. Which check stops a valid amount from paying the wrong total?

Change this line in your copy. Leave the examples as they are and run `trulic compile` again.

```diff
- check amount == Total
+ check amount <= Total
```

## What fails?

The order accepts the short payment. The example expects a rejection so the next attempt can start from Draft. The later steps lose that starting point.

Undo the change and run the compiler again to check the original rule.
