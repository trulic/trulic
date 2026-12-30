# Modules: how do two files share a rule?

A shop offers free delivery for a basket of 50.00 or more. Keep the threshold in
one module. Give other modules a function that answers the question.

```trulic emit
module Shop.Delivery

private pure Minimum(): Decimal {
    return 50.00

    verify "threshold" { () == 50.00 }
}

pure ShipsFree(total: Decimal): Boolean {
    return total >= Minimum()

    verify "the threshold counts" {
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

    verify "delivery at checkout" {
        (49.99) == 4.90
        (50.00) == 0.00
    }
}
```

Run `trulic compile` in the project that contains both files. The first module
checks who qualifies. The second checks what that means for the fee.

Remove the checkout file before you replace the delivery module for another topic.

## Choose a name

- Use `import Shop.Delivery` to make its public names available.
- Use `import Shop.Delivery as Rates` and call `Rates.ShipsFree(total)` if
  another module also has a function called `ShipsFree`.
- A `private` function belongs to its module. Even an import of the whole module
  cannot give the checkout access to `Minimum()` (`TRULIC2176`).
