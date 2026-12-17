---
status: accepted
date: 2026-12-17
---

# ADR-0062. Explain both sides of a condition from the disclosed rule

## Context

A reader of [#1816](https://github.com/trulic/trulic/issues/1816) needs to know which price applies at exactly 20.
An author can change `>` to `>=` and leave the description unchanged.
A tool must be able to answer the same question without an English parser.

## Decision

Keep the exact condition and the identities of its outcomes.
Record a comparison only when the compiler can identify the parameter and literal directly and the disclosure policy permits the condition.
Normalize the parameter to the left. Treat a Boolean parameter and its negation as tests for true and false.

Derive both English labels from that comparison. Keep them separate from the rule and its evidence.
Use the parameter name as written. A name such as `weightKg` does not declare a unit.
Keep an unsupported expression intact. A guess from an author comment or a second parse of formatted text could contradict the compiled rule.

## Consequences

The two labels assume that a Boolean has two values and that the supported numbers have a total order.
Revisit the complement of each comparison before admitting a type with unordered or missing values.
A tool can drop the language layer and still recover the decision. A reader can inspect the expression and follow each outcome to its own evidence.
