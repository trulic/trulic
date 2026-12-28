# TRULIC3020: a value may fail the checks of its type

A value lands in a constrained type where the type is declared: a `return`, an
argument, a field, an annotated `let` or `Quantity(value)`. The type's checks run
there. When the function declares no rejection for a failed check, Trulic must
prove that no check can fail. This error says that the proof failed. The message
gives an input that fails, or the fact that Trulic does not read.

Here `stock - asked` is `-1` for `asked = 1` and `stock = 0`:

```trulic fails TRULIC3020
module Shop.Stock

type Quantity: Integer
  check value >= 0 rejects BelowZero

  verify "zero is a quantity" {
    (0) == 0
    (-1) rejects Quantity.BelowZero
  }

pure Left(stock: Quantity, asked: Quantity): Quantity {
  return stock - asked

  verify "the rest stays" {
    (stock: 5, asked: 2) == 3
  }
}
```

Decide first whether the caller must know about the failing input.

## The value always satisfies the type

State the rule that makes it so. The contract of the function stays the same, and
each caller still gets a value. Here a request for more than the stock takes all
of it:

```trulic emit
module Shop.CappedStock

type Quantity: Integer
  check value >= 0 rejects BelowZero

  verify "zero is a quantity" {
    (0) == 0
    (-1) rejects Quantity.BelowZero
  }

pure Left(stock: Quantity, asked: Quantity): Quantity {
  return asked <= stock ? stock - asked : 0

  verify "the rest stays" {
    (stock: 5, asked: 2) == 3
    (stock: 2, asked: 2) == 0
    (stock: 2, asked: 5) == 0
  }
}
```

## The function can reject the input

Declare the rejection. It becomes part of the contract, so each caller must handle
it or declare it too. Here a request for more than the stock is refused:

```trulic emit
module Shop.RefusedStock

type Quantity: Integer
  check value >= 0 rejects BelowZero

  verify "zero is a quantity" {
    (0) == 0
    (-1) rejects Quantity.BelowZero
  }

pure Left(stock: Quantity, asked: Quantity): Quantity
  rejects Quantity.BelowZero
{
  return stock - asked

  verify "the stock covers the request" {
    (stock: 5, asked: 2) == 3
    (stock: 2, asked: 5) rejects Quantity.BelowZero
  }
}
```

The editor writes this correction, and one that handles the rejection in the
function with `match Quantity(stock - asked)`. No setting lowers the error.
