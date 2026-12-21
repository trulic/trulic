---
status: accepted
date: 2026-12-20
---

# ADR-0078. A list lookup returns an option

An order can have fewer items than a rule expects.
A bound in one proof protects only the inputs of that claim.
A different caller can still ask for a missing position.

Use `items.get(i)` for a [lookup](../language-reference.md#312-collection-operations-multi-paradigm).
The author can handle absence or pass the option to the caller.
An automatic unwrap would preserve the risk of a defect.
A default value or a rejection would introduce a business rule the author never chose.

A list update promises to change an existing position.
A missing position breaks that promise and remains a defect ([ADR-0009](0009-defects-throw-verified-means-defect-free.md)).
Reconsider direct reads only if the compiler can establish bounds at each use for every caller.
