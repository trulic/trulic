---
status: accepted
date: 2026-12-17
---

# ADR-0061. Evidence for individual examples

Extends [ADR-0053](0053-domain-governance-explicit-restoration-and-living-docs.md) for [#1752](https://github.com/trulic/trulic/issues/1752).

## Context

A block can fail when only one example fails. A reader who follows a citation needs the result of that example.
The same title can occur in two declarations. A change to an expectation can leave the Logic Hash intact.
A comment can move the source position of an assertion.

## Decision

Require the source digest of the verification inputs for evidence that depends on source positions.
Withhold evidence if the digest differs or is absent. Keep the outcome of the current build visible.
Check each workspace member before the workspace combines the pages.

Use the qualified target, entry and source position to identify one concrete row within that revision.
An absent or ambiguous answer cannot certify the row. A block result alone supports only the block.
An independent example keeps its own result when the build fails.

Separate the written expectation from the outcome of the subject call.
A trace can include calls from the inputs, the subject and the expectation.
If the trace cannot isolate one subject, report the execution outcome as unknown.
Show a returned literal only if the disclosed rule and the recorded return agree.

## Consequences

The Logic Hash still supports reuse of verification work. The documentation requires the current source positions even when a previous proof remains valid.
This assumes the verifier associates reused results with the current source before it supplies them.

Copying diagnostic text into the documentation could expose protected values.
The literal restriction leaves some results without a displayed value, including computed records.
The assertion and its verdict remain available. Neither execution nor coverage alone establishes the assertion.
