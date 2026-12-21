---
status: accepted
date: 2026-07-15
---

# ADR-0011. The host supplies every declared capability

If an omitted clock argument reads the system clock, two calls with the same visible inputs can disagree.
An optional cause identifier that generates a fresh value has the same problem.

Require the host to supply each [capability](../language-reference.md#21-function-kinds-and-capabilities).
The host can choose a policy once per request.
Within Trulic, the declaration shows which rules depend on that policy and lets the compiler check the entire call path.
A plain parameter alone would let a helper substitute a value without declaring that dependency.

This costs the host an explicit argument.
A verification can use a fixed default to reproduce a case. That default has no authority over a live request.
