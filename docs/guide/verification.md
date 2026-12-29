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

## What the build requires

- a row with a result for each public function (`TRULIC3001`)
- a row for each rejection that a function can give (`TRULIC3002`)
- a row or a claim that takes each branch that an input can reach (`TRULIC3005`)
- a row or a claim that notices each small change to the rule (`TRULIC3017`). See
  `trulic guide mutation`

A `___` marks a value that you still owe. The build stays red until you write it.

## What else did Trulic try?

Exploration tries extra inputs with the original rule. Run `trulic compile --explore`
to see the results and limits. Mutation analysis tries small changes to the rule
to see which ones the examples and claims detect.

## Which cases need a business answer?

The guide can ask a **Generated question** beside the examples. Should a payment of
20.01 settle a draft for 20.00? The replay shows what the rule does. Ask the owner
what it should do. Write the answer in a named `verify` block. That example replaces
the question even if the example fails. A question alone cannot fail the build.

## What it cannot tell

The build compares the rule with the results that you wrote. When both follow the same
wrong policy, it passes. Work out each expected result from the policy, before you run
the rule. When the policy does not decide a case, ask its owner.
Put a question such as `[#"Does the last day count?"]` after the example row.
The decision log keeps that question open even when the row passes.
Run `trulic decisions list --open` to find these questions. After settlement,
`trulic decisions list --needs-review` shows which targets need a review.
A reviewer approves an example with `trulic decisions review`. If a later edit changes
the rule and that example together, the build passes with the warning `TRULIC4031`,
and the log shows the approved case beside the new one.
Use `trulic decisions check` to check the decisions without a guide or a Git checkout.

Prefer a proof for a statement about all inputs. When the build reports a sample, the
message says what the prover could not read. A limit with `where` or `check` often
brings the proof back.
