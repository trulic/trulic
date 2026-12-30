# Aliases: when can I pass one number as another type?

A booking needs at least one seat. One table holds at most six people.
The shop can accept a group of seven, but it cannot seat them at one table.

```trulic emit
module Shop.Seats

type Seats: Integer
    check value > 0 rejects Empty

    verify "at least one seat" {
        (0) rejects Seats.Empty
        (1) == 1
    }

type TableSize: Seats
    check value <= 6 rejects TooMany

    verify "one table" {
        (1) == 1
        (6) == 6
        (7) rejects TableSize.TooMany
    }

pure AtOneTable(count: Seats): TableSize
    rejects TableSize.TooMany
{
    return count

    verify "a group needs a second table" {
        (6) == 6
        (7) rejects TableSize.TooMany
    }
}
```

## Follow the checks

`TableSize` builds on `Seats`. Trulic checks the base first. Starting with
an integer, zero fails the first check. Seven passes the first check and
fails the second. Six passes both.

`AtOneTable` already receives a `Seats` value. Its caller has to supply
a positive count. The row for zero belongs on `Seats`. If a row of
`AtOneTable` tried zero, it would fail before the function ran.

The return type asks for a `TableSize`. Even the line `return count`
can therefore refuse. The signature tells the caller to handle
`TableSize.TooMany`. See `trulic guide rejections`.

## Find a missing check

Remove `rejects TableSize.TooMany` from the function signature and remove
the row for seven from that function only. Run `trulic compile`.
The build now needs to prove that every permitted count fits one table.
`TRULIC3020` points to `count` and gives seven as a counterexample.

Restore the clause and the row. If a rule really requires one table as
an input, take a `TableSize` instead. A caller can use that value as
`Seats` because every table size already passed the check for seats.

## Keep unrelated quantities separate

Suppose a room number also uses `Integer`. A `RoomNumber` and a `Seats`
value have a common representation. Neither builds on the other.
Comparing them directly gives `TRULIC2093`. Check which value the caller
intended before you convert either to a plain integer.

For a C# caller, `Seats.Create(0L)` gives a failed result. A cast from
that same integer throws. Use `Create` to handle a refusal in the caller.
See `trulic guide host` for the boundary and `trulic guide inference`
when several aliases could fit a value.
