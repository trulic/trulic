# Which orders ship free?

An order for ZIP code 10001 ships free at $100. Below that amount, the fee is $8. Other ZIP codes have their own rates.

In the [starter project](../getting-started/first-rule.md), replace the contents of `domain/Sample.trulic` with [Core.trulic](https://trulic.io/examples/Core.trulic). Run `trulic compile fix` to format the copy, then `trulic compile`. The build passes.

To make the same file offline, start with `module Examples.Core`. Copy the `Money` and `ZipCode` types from `examples/Shared.trulic`, then `ShippingFee` from `examples/Core.trulic`. Include their `verify` blocks.

## Does the threshold include $100?

The first row that matches wins. The $120 order takes the free rate with either comparison. What about the $100 order?

Change this line in your copy. Leave the examples as they are and run `trulic compile` again.

```diff
- ("10001", >= 100.00) => 0.00
+ ("10001", > 100.00) => 0.00
```

## What fails?

The $100 order now falls through to the next row for 10001. The module includes the checks for Money and ZipCode so you can run it on its own.

Undo the change and run the compiler again to check the original rule.
