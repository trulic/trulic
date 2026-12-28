---
status: accepted
date: 2026-12-20
---

# ADR-0086. Leave the result of an editor draft to the author

A change to a fee threshold can expose a useful input of 20.
If the editor also copies the current fee into the expected result, the implementation supplies its own specification.
The new row could detect a later change yet preserve today's mistake.

A reader can copy a draft from the guide as easily as from the editor. In both places, offer the input with a blank result, such as `(20) == ___`.
For a surviving mutation, first establish that a completed row can distinguish the variant ([ADR-0019](0019-mutation-analysis-native-model.md)).
A blank remains an error in the editor and CLI. It earns no evidence until the author supplies the answer.
A client-specific placeholder with an accepted default would reintroduce the guess.

## Limits on automatic edits

Use a declared step for boundary examples.
A decimal amount alone does not imply a cent grid.
Withhold protected inputs ([ADR-0077](0077-a-protected-decision-protects-the-inputs-of-its-function.md)).
Name missing cases explicitly because a catch-all would also accept future cases.
Preserve the order of arguments when adding labels ([ADR-0083](0083-bind-call-arguments-by-name.md)).

A client may apply an edit without a version check.
Offer edits only after analysis has caught up with the current document.
A plausible completion from older text cannot justify a change at an obsolete position.
