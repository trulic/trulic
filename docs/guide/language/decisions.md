# Business decisions: how do I turn a question into an approved example?

**Should the shop accept 20.01 for a 20.00 invoice?** The examples below
rule out 19.99 and accept 20.00. They leave two policies possible.
The shop could require the exact amount or accept any payment of at least 20.00.

## Find a generated question

```trulic emit
module Shop.Payment

pure Accepts(amount: Decimal): Boolean {
    return amount == 20.00

    verify "invoice for 20.00" {
        (19.99) == false
        (20.00) == true
    }
}
```

Run `trulic compile`. In `docs/generated/Shop.Payment.md`, find **Generated questions**.
The replay shows that `Accepts(20.01)` returned `false`.
Ask the policy owner what the shop should do before you write an expected result.

Trulic tries a few inputs near numeric limits and zero. It can miss a case.
A generated question alone cannot fail the build. It stays outside the decision log.

## Keep the question open

To track the question while you wait, replace the return statement with this line.

```trulic ignore
return amount == 20.00 [#Overpayment]
```

Put the definition after the function, outside its closing brace.

```trulic ignore
[#Overpayment]: "May a customer pay more than the invoice total?"
```

Run `trulic decisions list --open`. The question now has a name,
`Shop.Payment.Overpayment`. It stays open even when all examples pass.
Run `trulic compile` to see it in `docs/generated/DECISIONS.md`.

For a question on just one row, you can append an inline question such as
`[#"May a customer pay in instalments?"]`. Use a name when the rule and its example
need the same answer.

## Choose what the decision covers

| Scope | Marker | Where it belongs |
|---|---|---|
| A question asked once, in place | `[#"May a customer pay in instalments?"]` | On that target |
| One local target with a separate record | `[#1]` | On exactly one target in this module |
| A policy shared by several targets | `[#Overpayment]` | On each target that depends on the answer |

For example, the last day of a refund window may also depend on a time zone.
A row can carry both markers together, as in `[#Window, #1]`.
Give each a definition at module scope. A citation in a `reference`
does not count as a target.

Put the marker at the end of a row or a `return`. To review a whole
`verify` block or `forall` claim, put it before the opening brace.
A marker after a transition's last check belongs to that check.
Use braces to mark the whole transition. Inspect the target in
`trulic decisions list` before you ask for review.

## Record the answer and check it

The owner confirms that the shop requires exact payment. Replace the definition
with the answer, its date and the reason.

```trulic ignore
[#Overpayment]: "May a customer pay more than the invoice total?" {
    decision "Require the exact amount."
    date "2026-12-30"
    because "The shop cannot credit the excess."
}
```

This settles the business decision. It leaves the rule and the examples unchanged.
Add this row after the 20.00 row in the named `verify` block.

```trulic ignore
(20.01) == false [#Overpayment]
```

Run `trulic compile`. The row replaces the generated question for 20.01.
Even a failed row replaces the question, because you have supplied the expected result.
The build now checks that result.

## Review both targets

Run `trulic decisions list --needs-review`. The return statement and the row
each have a selector. Copy the selectors from your list. The line and column
can differ from this example.

1. Preview the row with `trulic decisions review Shop.Payment.Overpayment@Shop.Payment:9:9 --reviewer "River"`. Use your own name.
2. Compare the answer, the example and the observed result. A failed row cannot receive approval.
3. If you agree, repeat the command with `--confirm` and the token from the preview.
4. Repeat the review for the return statement with its own selector and token.

Run `trulic decisions show Shop.Payment.Overpayment`. Both targets should read
`Current`. The row also says `Approved`. Commit the `.decisions.json` file beside
the source file that defines the decision. A build never updates the review for you.

### Review a claim that passed on a sample

Read the claim's filter and the number of inputs each assertion received.
If the policy owner accepts that evidence, add `--accept-sampled` to the
confirmation command with the preview token. Without the flag the CLI
refuses the confirmation.
Approval records a human decision. The claim still has sampled evidence.

## See what a passing build can miss

Change `amount == 20.00` to `amount >= 20.00`. Run `trulic compile`. The approved example fails.
Then change the 20.01 row to expect `true` too. Keep both markers.

Run `trulic compile` again. All three examples pass. With the default settings,
the build warns that the rule needs review (`TRULIC4028`) and the example lost
approval (`TRULIC4031`). The decision log shows the difference.

| Approved | Current |
|---|---|
| `Accepts(20.01) == false` | `Accepts(20.01) == true` |

If the policy still requires exact payment, undo both edits. Run
`trulic decisions check` to confirm that the warnings clear. If the policy
changed, record the new answer and review the targets again.

## Share an answer across modules

If a refund rule depends on the same policy, append
`[#Shop.Payment.Overpayment]` to its return statement. No import is needed.
Keep one definition in `Shop.Payment`. The refund rule now has its own
review target. A `reference` cites a source without adding a review target.

Save the shop's payment terms in `payment-policy.md` beside `trulic.json`.
Add these lines inside the settled definition after `because`.

```trulic ignore
context "A payment settles a single invoice."
alternative "Keep the excess as credit." because "The shop has no credit ledger."
reference "payment-policy.md"
consequence "The customer must correct the amount before checkout."
```

Trulic checks the file path relative to `trulic.json`. A missing file
gives `TRULIC2234`. You can also cite a URL, a tracker ID or another
decision such as `reference [#Instalments]` when that decision exists.
Give each alternative its own reason.

## Reopen or restrict a decision

To reopen the question, remove `decision`, `date` and the answer's `because`
together. Also remove `team`, `method` and each `consequence` if present.
Keep the question, context, alternatives and references. Run
`trulic decisions list` to see which reviews need attention.

For an intentional removal or reopening, copy the pending selector and
preview `trulic decisions acknowledge <selector> --reviewer "River" --reason "Policy reopened"`.
Check the target. Repeat with `--confirm` and the preview token.
This retires the old review. A new answer needs its own review.

A shared decision inherits the strongest protection of its targets.
Mixing public and protected targets gives `TRULIC4027`. To protect the
definition directly, declare `tag Restricted redacts` and put `@Restricted`
before the definition. The generated decision log
shows the status and **Restricted decision**. Use the source to identify
the target for review. See `trulic guide tags` before you share the log.

Run `trulic decisions check` to find reviews that need attention.
To make a missing answer or a lost approval stop a build, see the CI
settings in `docs/guide/tooling/README.md`.
