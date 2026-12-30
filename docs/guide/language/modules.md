# Modules: how do two files share a rule?

A shop offers free delivery for a basket of 50.00 or more. Keep the threshold in
one module. Give other modules a function that answers the question.

```trulic emit
module Shop.Delivery

rationale {
    The shop pays for delivery on orders of 50.00 or more.
}

private const Minimum: Decimal = 50.00

/// Use the total after discounts.
pure ShipsFree(total: Decimal): Boolean {
    return total >= Minimum

    verify "the threshold counts" fulfills("delivery-minimum") {
        (49.99) == false
        (50.00) == true
    }
}
```

## Call it from a second file

Start the second file with `module Shop.Checkout`. Put
`import Shop.Delivery { ShipsFree }` after that line. Add this function to the file.

```trulic ignore
pure Fee(total: Decimal): Decimal {
    return ShipsFree(total) ? 0.00 : 4.90

    verify "delivery at checkout" fulfills("delivery-minimum") {
        (49.99) == 4.90
        (50.00) == 0.00
    }
}
```

Run `trulic compile` in the project that contains both files. The first module
checks who qualifies. The second checks what that means for the fee.

## Choose a name

- Use `import Shop.Delivery` to make its public names available.
- Use `import Shop.Delivery as Rates` and call `Rates.ShipsFree(total)` if
  another module also has a function called `ShipsFree`.
- A `private` constant, function or type belongs to its module. Even an import
  of the whole module cannot give checkout access to `Minimum` (`TRULIC2176`).
- A public function can use a private type inside its body. If the type
  appears in its parameters, result or rejection contract, the compiler
  reports `TRULIC2177`.

## Keep a threshold in one place

Read `Minimum` without parentheses. The build computes its value once,
even if no rule reads it. To share the number itself, remove `private`
and import `Minimum`. Keep it private when callers need only `ShipsFree`.

A constant can use other constants and pure functions. For example, replace
`50.00` in the declaration with `BaseRate` and add `private const BaseRate: Decimal = 50.00`.
If `BaseRate` in turn reads `Minimum`, the build reports a cycle (`TRULIC2210`).
A value that needs the clock or lets a rejection escape cannot be a constant
(`TRULIC2211`).

## Trace the requirement across modules

Both blocks have `fulfills("delivery-minimum")` after the title. Find that ID
in `docs/generated/REQUIREMENTS.md`. It groups the result for the delivery
threshold with the result for the fee at checkout.

Use `rationale` for the policy behind the module and `///` for the meaning of
one declaration. Read both in `docs/generated/Shop.Delivery.md`. If the policy
still needs an answer, see `trulic guide decisions`.

Remove the checkout file before you replace the delivery module for another topic.

## Import a module whose name comes from its folder

With folder names enabled, use the whole name from `trulic map`.
For example, `module Delivery` in `domain/billing/Delivery.trulic` with
root `domain` and prefix `Shop` gives `Shop.billing.Delivery`.
A C# namespace prefix alone changes no import. For setup and the effect
of a move, see `docs/guide/getting-started/README.md`.
