---
status: accepted
date: 2026-12-30
---

# ADR-0131. Separate revision replay from evidence and approval

A reviewer accepts refunds through day 30. A later revision removes that example and shortens the window.
The [decision log](0119-review-business-decisions.md) preserves the expectation but has no current observation for it.
The same example can also disappear without any change to the rule ([#78](https://github.com/trulic/trulic/issues/78)).

[Replay the rule](../language-reference.md#6107-compare-two-revisions) from two explicit source directories.
Assume that the same qualified rule and named parameters retain their business meaning.
Reconstruct each complete input under both revisions. A shared type name alone cannot establish that both still admit a draft.
Keep every expectation with its origin. Choosing the newest expectation could hide the promise under review.

Only observed differences and incomplete replay affect the exit code.
A combined verdict would make the loss of an example indistinguishable from a changed decision.
A mandatory build report would also prevent an author from checking an edit before the next build.
Use [evidence comparison](0111-compare-evidence-by-the-claim.md) and review records independently when they match the sources.
A caller that requires all three checks must inspect each result.

This assumes that the reviewer can supply both source trees. A saved guide can omit executable logic.
An approval can retain a reference to a named example whose value has since changed.
Neither can substitute for the original input.
