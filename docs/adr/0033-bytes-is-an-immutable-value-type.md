---
status: accepted
date: 2026-09-04
---

# ADR-0033. Prevent writes through a byte value

A host that retains an array can change a rule's input after validation.
An extern could also write through an array argument without an obvious side effect at the call site.
Even content equality ([ADR-0020](0020-bytes-compares-by-content.md)) would then allow a value's hash to change while a collection holds it.

Use an immutable [byte value](../language-reference.md#101-the-bytes-primitive) across the host and extern boundaries.
Copy incoming buffers. Offer read-only views for consumers and a fresh copy for callers that require a writable array.
This costs a copy at the boundary but avoids a copy on every read.

The guarantee assumes use of the supported host API.
The purity gate excludes unsafe reinterpretation in externs. It cannot police arbitrary host code.
A domain that requires a particular length can express that rule as an alias check.
A universal size cap would introduce a failure unrelated to that rule.
