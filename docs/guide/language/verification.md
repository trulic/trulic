# Verification: what does a passing build establish?

It depends on the kind of evidence. Name the kind when you report a result.

| Evidence | You write | The documentation shows | It establishes |
|---|---|---|---|
| Example | a row in `verify` | `verified` | The rule gives this result for these inputs |
| Proof | `verify … forall` | `proven` | The claim holds for every input in its scope |
| Sample | the same claim, when the prover cannot decide it | `sampled(N)` | No counter-example, with N or more inputs for each assertion. N is 200 or less. It is not a proof |

`failed` comes with an input that breaks the claim. `unverified` and `refused` establish
nothing. If Trulic cannot decide a claim about a payment, the check tells you
neither that the rule accepted the payment nor that it rejected it. By default,
an `unverified` claim fails the build, and a build can pass with a `refused` one.

A claim about a result, such as `(n) <= 10`, covers the inputs that the types and the
`where` filter allow and that the rule accepts. It says nothing about an input that the
rule refuses. A claim with `never rejects` or `rejects` looks at those inputs too.

```trulic emit
module Shop.Discounts

type Money: Rational
    check value >= 0.0 rejects Negative

    verify "zero is money" {
        (0.00) == 0.00
        (-0.01) rejects Money.Negative
    }

type Percent: Integer
    check value >= 0 && value <= 100 rejects OutOfRange

    verify "both ends" {
        (0) == 0
        (100) == 100
        (-1) rejects Percent.OutOfRange
        (101) rejects Percent.OutOfRange
    }

pure Discounted(price: Money, off: Percent): Money {
    return price * (100 - off) / 100

    verify "a quarter off" { (80.00, 25) == 60.00 }
    verify "never above the price" forall (price, off) {
        (price, off) <= price
    }
    verify "a larger discount never costs more" forall (price, a: Percent, b: Percent) where a <= b {
        assert it(price, b) <= it(price, a)
    }
}

error CouponError {
    Expired
}

pure CanRedeem(daysLeft: Integer): Boolean
    rejects CouponError
    check daysLeft >= 0 rejects CouponError.Expired
{
    return true

    verify "last day" {
        (0) == true
        (-1) rejects CouponError.Expired
    }
    verify "valid through today" forall (daysLeft) where daysLeft >= 0 {
        (daysLeft) never rejects
    }
    verify "past the deadline" forall (daysLeft) where daysLeft < 0 {
        (daysLeft) rejects CouponError.Expired
    }
}

shape Offer {
    Price: Integer
}

shape Quote {
    Item: Offer
    Days: Integer
}

error QuoteError {
    BelowMinimum(Amount: Integer)
}

pure QuoteFor(amount: Integer): Quote
    rejects QuoteError
    check amount >= 1 rejects QuoteError.BelowMinimum(amount)
{
    return Quote { Item: Offer { Price: amount }, Days: 7 }

    verify "price and validity" {
        (1) is { Item: { Price: 1 }, Days: > 0 && <= 7 }
        (0) rejects QuoteError.BelowMinimum(0)
        (-2) rejects QuoteError.BelowMinimum { Amount: < 0 }
    }
}
```

## Forms of a row

| Row | Checks |
|---|---|
| `(80.00, 25) == 60.00` | the result. `!=`, `<`, `<=`, `>` and `>=` work too |
| `(price: 80.00, off: 25) == 60.00` | the same, with names. Name inputs of the same type, even in examples. Run `trulic compile fix` to add the names (`TRULIC6006`) |
| `(order) is { Status: Paid, Total: > 0.0 }` | the named fields of a record |
| `(0) rejects OrderError.Empty` | the refusal, and any content that you add in parentheses |
| `() == 5` | a function without inputs |

In a `forall` claim, `where` limits the inputs, `never rejects` says that the rule
refuses none of them, and `assert` states a law. `it` is the function under test.

## Check part of a result or a rejection

`QuoteFor` checks a price inside another record. `Item: { Price: 1 }`
and `Item.Price: 1` check the same field. Write a field once. Join its
bounds with `&&` so that `Days: > 0 && <= 7` accepts days 1 through 7.
If the offer must last exactly a week, require `Days: 7` instead.

The refusal can include the amount that the customer entered.

- `rejects QuoteError.BelowMinimum(0)` checks the case and the exact amount.
- `rejects QuoteError.BelowMinimum { Amount: < 0 }` accepts any negative
  amount. A rule that always reports −1 could pass this row.
- `rejects QuoteError.BelowMinimum` alone checks only the case.

Choose the strongest expectation the policy supports. A result pattern
checks only the fields you name.

## Check which inputs the rule accepts

A coupon is valid through its last day. The first claim on `CanRedeem`
requires success for every nonnegative number of days left. The second
requires the specific refusal `CouponError.Expired` for every negative value.

Try two edits together. Change `(0) == true` to `(1) == true` in the coupon
example. Change only the check to `daysLeft > 0`. Keep both claims.

Run `trulic compile`. Both examples pass. The first claim fails with
`daysLeft = 0`. A claim about the returned Boolean alone would leave
that refusal unchecked. Undo both edits.

The same distinction applies to commands. See `trulic guide transitions`
for a claim that checks both success and the resulting state.

## Mix commands, observations and facts

A locker holds a parcel until the door closes. The shop must retain the
collection code when the sensor reports that fact.

```trulic emit
module Shop.Lockers

union Sensor {
    Shut
}

union Locker {
    Vacant
    Held(Code: Integer)
    Collected(Code: Integer)

    transitions {
        init Vacant
        Reserve(code: Integer): Vacant => Held(code)
        Sensor {
            Shut: Held(code) => Collected(code)
            Shut: _ => unchanged
        }

        verify "the door closes after pickup" {
            Reserve(Vacant, 42) == Held(42)
            and IsHeld() == true
            then [Sensor.Shut] == Collected(42)
            and IsHeld() == false
        }
    }
}

pure IsHeld(locker: Locker): Boolean {
    return match locker {
        Held(_) => true
        _ => false
    }

    verify "only while held" {
        (Locker.Held(42)) == true
        (Locker.Vacant) == false
    }
}
```

`Reserve` sets the state to `Held(42)`. The first `and IsHeld()` passes
that state to the query. The answer is a Boolean. The locker stays held.

`then [Sensor.Shut]` starts from that same locker. The source pattern
`Held(code)` binds the stored code, so `Collected(code)` keeps it. The
second query reads the collected state. Without `then` a new list of facts
would start from `init Vacant`.

Use `then` for a change and `and` for an observation. An expected refusal
keeps the previous state. If a creation command fails, there is no state
to continue from. See `trulic guide transitions` for a creation row.

## Which inputs can a sample cover?

If a shopper declines an offer, the cart must keep its limit, even when it has no limit.
Trulic can try both `None` and `Some(amount)` when the prover refuses the claim.

Add this rule to a module. The build reports `TRULIC3006` for “keep the old limit”.
The claim held for the inputs that Trulic tried.

```trulic ignore
pure CartLimit(current: Option<Integer>, offer: Option<Integer>, apply: Boolean): Option<Integer> {
    if (apply) {
        return offer
    }
    return current

    verify "accept the offer" { (current: Some(5), offer: Some(3), apply: true) == Some(3) }
    verify "keep the old limit" forall (current, offer) {
        (current, offer, false) == current
    }
}
```

The sampler can also try the cases of a union, even inside a record.
If one case holds a type it cannot draw, such as a raw `String`, it refuses the whole input.
Keep examples for the cases that matter. A sample can miss one.

## Check the assumptions of a proof

Look at the discount claim that compares `a` and `b`. Its filter puts
the two rates in order. A proof only covers inputs that meet that filter.

If no input meets the assumptions, the build reports `TRULIC3025`.
Check the types, the filter and the rule's checks together. To inspect
which assumptions a proof used, see `docs/guide/tooling/README.md`.

## What the build requires

- a row with a result for each public function (`TRULIC3001`)
- a row for each rejection that a function can give (`TRULIC3002`)
- a row or a claim that takes each branch that an input can reach (`TRULIC3005`)
- a row or a claim that notices each small change to the rule (`TRULIC3017`). See
  `trulic guide mutation`

A `___` marks a value that you still owe. The build stays red until you write it.

## What else did Trulic try?

Exploration tries extra inputs with the original rule. Run `trulic compile --explore`
to see the results and limits. See `trulic guide exploration` to repeat a
failure or search for locker histories. Mutation analysis changes the rule
to see which edits the examples and claims detect.

The guide can list **Discovered limits**, such as “every result is at most 490”. Trulic
proved them for the current rule, and nobody requires them. An edit can move one and the
build still passes. If the policy requires the limit, write it as a claim.

## What the build cannot tell you

A rule and its examples can agree on the wrong policy. A **Generated question**
shows what the rule does for an extra input. Ask the owner what it should do.
See `trulic guide decisions` to record the question, check the answer and
find out when an example loses approval.

Prefer a proof for a statement about all inputs. When the build reports a sample, the
message says what the prover could not read. A limit with `where` or `check` often
brings the proof back.

See `trulic guide evidence` to follow a result back to its example and
`trulic guide documentation` to find the requirement that the example checks.

For a failed example see `trulic guide failures`. For lines, branches
and cyclomatic complexity see `trulic guide coverage`.
