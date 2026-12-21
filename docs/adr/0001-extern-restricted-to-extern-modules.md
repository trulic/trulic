---
status: accepted
date: 2026-05-26
---

# ADR-0001. Keep domain primitives in extern modules

A business rule can depend on a primitive such as a text encoding that Trulic cannot express.
An unrestricted call into C# would also let a rule read a file or the clock without a declared input.

Confine these primitives to [extern modules](../language-reference.md#extern-functions).
A library can then supply the implementation and expose its assumptions for review ([ADR-0005](0005-extern-host-implemented-not-host-callable.md)).
An application that needs the current time must make that dependency visible through a [capability](../../CONTEXT.md#functions-and-capabilities) ([ADR-0011](0011-capabilities-required-host-supplied.md)).
