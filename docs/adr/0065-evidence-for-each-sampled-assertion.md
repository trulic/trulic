---
status: accepted
date: 2026-12-18
---

# ADR-0065. Require evidence for each sampled assertion

## Context

A claim missed a contradiction at the input its own example checked (#1870).
A change to the claim label left a narrow Decimal interval without a sample (#1851).
The default build still passed. One assertion could also supply all the evidence for its siblings.

## Decision

After a proof refusal, a completed sample must reach each authored assertion at least once.
A counterexample or a defect still fails the claim.
Otherwise, an assertion with no accepted case leaves the claim unverified.
This amends [ADR-0002](0002-unified-verification-runtime.md#four-state-model).
An unsupported generator remains a refusal. A finite search cannot establish an empty domain.

Each assertion can admit different inputs. Report the lowest count as the guarantee common to all assertions.
A total would overstate the evidence for a less frequent assertion.
A requirement for one shared input would rule out assertions with disjoint domains.

Try direct example inputs and written comparison boundaries within the sample budget.
A claim about a transition takes its examples from the rows of its block that call the same transition (#1933).
Run the claim with its own checks and capabilities. The example supplies no verdict.
For a transition, the claim also keeps its own state, guards and filter.
Include these inputs and their dependencies in the cache key.
Keep the random seed independent of example edits so that a new example does not change all the random draws.

## Consequences

The default build fails when a supported sample misses an assertion.
An author can add an example that reaches it or review the domain.
The fixed budget limits cost. Selected inputs leave fewer random draws, and a sample can still miss a defect.
[Section 6.10](../language-reference.md#610-sampling-when-z3-refuses) defines the limits.
