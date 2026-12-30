# Capabilities: how does a rule read the clock?

It does not. The application reads the clock and passes the time in. A `contextual`
function names what it needs in `using`:

```trulic emit
module Shop.Offers

shape Offer {
    Price: Decimal
    ValidUntil: Instant

    example Spring {
        Price: 9.00
        ValidUntil: "2026-03-01T12:00:00Z"
    }
}

error OfferError {
    Expired
}

/// The price of an offer that is still valid.
contextual Accept(offer: Offer): Decimal
    rejects OfferError
    using [Moment]
{
    if (Moment > offer.ValidUntil) {
        reject OfferError.Expired
    }
    return offer.Price

    verify "the last moment counts" {
        (Offer.Spring, Moment: "2026-03-01T12:00:00Z") == 9.00
        (Offer.Spring, Moment: "2026-03-01T12:00:01Z") rejects OfferError.Expired
    }
}

shape Acceptance {
    Request: Uuid
    At: Instant
}

contextual Stamp(): Acceptance
    using [Moment, CauseId]
{
    return Acceptance { Request: CauseId, At: Moment }

    verify "keep the request that caused the call" {
        (Moment: "2026-03-01T10:00:00Z", CauseId: "22222222-2222-2222-2222-222222222222") is {
            Request: "22222222-2222-2222-2222-222222222222"
            At: "2026-03-01T10:00:00Z"
        }
    }
}
```

There are three capabilities:

| Name | Type in a rule | Type in C# | Use |
|---|---|---|---|
| `Moment` | `Instant` | `DateTimeOffset` | The time of the call. It stays the same during the call |
| `CauseId` | `Uuid` | `Guid` | The identifier of the request that caused the call |
| `Collation` | `Collation` | `Trulic.Runtime.Collation` | The order of a language: `names.sort(name => name, Collation)` |

- A row supplies a capability with its label, such as `Moment: "…"`. Without the label,
  `Moment` is `2026-01-01T00:00:00Z`. Write the label when the result depends on it.
- A function that calls a contextual function needs the same capability in its own
  `using`. A `pure` function cannot make the call (`TRULIC2119`).
- A `transitions` block has its own `using` line. See `trulic guide transitions`.
- In C#, each capability is a parameter after the others:
  `OffersFunctions.Accept(offer, clock.GetUtcNow())`.

## Keep a request and its time together

`Stamp` records the cause and the time of one acceptance. Give the same
`CauseId` to calls that belong to the same request. The application chooses
that identifier. The rule cannot create a fresh one. Test the fields of the
result so a rule that drops the identifier fails the example.

An omitted `CauseId` in a row defaults to `00000000-0000-0000-0000-000000000001`.
Set it explicitly when you compare two requests. For the other capability,
see `trulic guide text`. Its directory puts the same names in two different
orders with and without a Swedish `Collation`.

A clock reading gives one instant. To apply a calendar rule in a customer's
zone, see `trulic guide time`.

## Facts from outside

No capability reads a database, calls a service or gives a random number. The
application finds the fact, and the rule decides on it:

```trulic ignore
pure Register(email: Email, emailIsFree: Boolean): Customer
    rejects CustomerError
    check emailIsFree rejects CustomerError.EmailTaken
```

The rule and its reason stay in Trulic, and a row tests each answer without a database.
