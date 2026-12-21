---
status: accepted
date: 2026-12-18
---

# ADR-0073. Put a function's verification last inside its body

A long sequence of examples can separate a signature from its rule.
A detached example can also attach to a different function when an author moves code.

Put [verification blocks](../language-reference.md#61-the-verify-block) after the statements, inside the function braces.
The rule follows its signature. An edit that moves the whole function takes its evidence with it.
An extern has no body, so its blocks follow its signature.

The blocks belong to the declaration. They never execute as statements or read the function's local variables.
Keep them out of the executable Logic Hash so an example edit does not masquerade as a rule change.
A separate evidence hash still needs that edit ([ADR-0019](0019-mutation-analysis-native-model.md)).

This assumes that the parser can distinguish a verification from a statement.
A block moved by itself into another function can still change its subject ([ADR-0012](0012-verify-subject-keyword-and-expectation-binder.md)).
