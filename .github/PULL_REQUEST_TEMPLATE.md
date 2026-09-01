<!--
Thanks for the PR. Keep this template short and skip sections that don't apply
— the goal is to give reviewers the context they need without forcing prose
where the diff already speaks.

Write the whole body in ASD-STE100 Simplified Technical English: active voice,
present tense, one instruction per sentence, one word for one meaning, no `-ing`
word used as a verb, no noun cluster longer than three words, and keep the
articles. AGENTS.md ("Pull requests") states the rule.
-->

## Problem

<!--
What is wrong today, and why it matters. Show it in Trulic — the module that
fails, or that gives the wrong result:

```trulic
pure AddItem(order: Order, item: LineItem): Order
  rejects ItemLimitError
  verify "Item limit rejects" {
    (Order.Full, LineItem.Standard) rejects ItemLimitError.TooManyItems { Current: 11, Max: 10 }
  }
{
  return order with { Items: order.Items.add(item) };
}
```
-->

## Solution

<!--
What the change does. Show the same module after the change, and the `verify`
block or the diagnostic that moves.
-->

## Linked issues

<!--
- Closes #N — for issues this PR resolves end-to-end
- Refs #N    — for issues this PR partially addresses or references
-->

## Test plan

<!--
What you ran locally to convince yourself this works:
- [ ] `dotnet test src/Trulic.Compiler.Tests` clean
- [ ] `dotnet test src/Trulic.Compiler.Tests.E2E` clean
- [ ] Manual smoke test (describe if relevant)
- [ ] Generated docs regenerated where applicable (`docs/generated/` is in sync)
-->

## Notes for reviewers

<!--
Anything reviewers should focus on: design trade-offs, deferred follow-ups,
known limitations, non-obvious cross-cutting effects, or "I'm not sure about X
— would value your opinion."
-->
