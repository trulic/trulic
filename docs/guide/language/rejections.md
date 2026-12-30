# Rejections: how can a caller handle one refusal and pass on another?

The warehouse normally reserves the full quantity. A second checkout
allows a smaller reservation when stock runs short. Both refuse an empty
request. The second checkout also checks the customer account.

```trulic emit
module Shop.Reservations

type Stock: Integer
    check value >= 0 rejects Negative

    verify "stock cannot be negative" {
        (0) == 0
        (-1) rejects Stock.Negative
    }

error StockError {
    Empty
    Shortage(Requested: Integer, Available: Integer)
}

error AccountError {
    Suspended
}

pure Reserve(requested: Integer, available: Stock): Integer
    rejects StockError
    check requested > 0 rejects StockError.Empty
    check requested <= available
        rejects StockError.Shortage { Requested: requested, Available: available }
{
    return requested

    verify "only reserve available stock" {
        (requested: 2, available: 2) == 2
        (requested: 0, available: 2) rejects StockError.Empty
        (requested: 3, available: 2) rejects StockError.Shortage {
            Requested: 3
            Available: 2
        }
    }
}

pure ReserveUpTo(requested: Integer, available: Stock, suspended: Boolean): Integer
    rejects StockError.Empty | AccountError.Suspended
    check !suspended rejects AccountError.Suspended
{
    return match Reserve(requested, available) {
        Shortage { Requested: _, Available: left } => left
        Empty => reject StockError.Empty
        count => count
    }

    verify "accept a partial reservation" {
        (requested: 1, available: 2, suspended: false) == 1
        (requested: 3, available: 2, suspended: false) == 2
        (requested: 1, available: 0, suspended: false) == 0
        (requested: 0, available: 2, suspended: false) rejects StockError.Empty
        (requested: 1, available: 2, suspended: true) rejects AccountError.Suspended
    }
}
```

## Read the contract from the caller

`Reserve` can return a count or either case of `StockError`. The stock
type already rules out a negative supply. The two checks in `Reserve`
test the request against zero and the available quantity.

`ReserveUpTo` checks the account first. It then uses `match` on the call.

- `Shortage` supplies the available quantity as a successful answer. The
  row with zero stock still succeeds with zero. A pattern for two fields
  must name both. The `_` ignores the request.
- `Empty` passes the refusal on with `reject`.
- `count` receives a successful result. A final `_` would also catch any
  refusal that the earlier arms missed.

Remove the `Empty` arm and run `trulic compile`. `TRULIC2077` names the
missing case. The declared refusal now has no use (`TRULIC3003`).
Restore the arm.

## Combine refusals

The `|` in `rejects StockError.Empty | AccountError.Suspended` lists
exactly what the second checkout can refuse. A caller that passes on both
can declare the same pair. A caller that omits one gets `TRULIC2028` if
its own rejection contract does not cover the call.

Handle the shortage at the call to `Reserve`. Once a function's `rejects`
clause names more than one owner, a `match` on its call sees only the
success value. The refusals pass to the caller.

In C#, `ReservationsFunctions.ReserveUpTo` returns
`Result<long, ReservationsFunctions.ReserveUpToRejection>`. Inspect the
error on failure to distinguish `StockError` from `AccountError`.

A refusal is a business outcome. An overflow is a defect. See
`trulic guide exploration` to find one and `trulic guide verification`
to check the fields of a refusal.
