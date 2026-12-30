# Which order starts a shipment?

Payment 2 belongs to order 1. Capture it and check that order 1 becomes paid, one shipment starts and order 2 stays in Draft.

In the [starter project](../getting-started/first-rule.md), replace the contents of `domain/Sample.trulic` with [Fulfilment.trulic](../../../examples/Fulfilment.trulic). Run `trulic compile fix` to format the copy, then `trulic compile`. The build passes.

## What if the payment number selects the order?

Both identifiers are integers. The example gives them different values and sets up two draft orders. Change the route in the Order entity.

Change this line in your copy. Leave the examples as they are and run `trulic compile` again.

```diff
- PaymentEvent by OrderId {
+ PaymentEvent by PaymentId {
```

## What fails?

The capture now reaches order 2. Order 1 stays in Draft. A check of the payment status alone would miss the error in the order and shipment.

Undo the change and run the compiler again to check the original rule. [Follow the capture across machines](../modeling.md#follow-a-capture-across-machines).
