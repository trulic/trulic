---
status: accepted
date: 2026-05-28
---

# ADR-0003. Check the rules a module implies

A rule can satisfy every example yet omit the fee at exactly 20 kg.
A type can have checks that no value satisfies. A transition can break a check that held before it ran.
These questions arise from the declarations themselves. An author should not have to restate each one as a universal claim.

Derive verification conditions from the module. Use the same proof rules as for [authored claims](../language-reference.md#692-discharge).
Separate encoders could disagree about arithmetic, rejection paths or which inputs the tool can represent.
Keep a counterexample with the condition and point to the source that needs a correction.

## What counts as evidence

Use an executed witness where one input suffices ([ADR-0010](0010-witness-first-rejection-completeness.md)).
A sample cannot justify an assumption about all callers.
Module checks do not take a callee's universal claims as axioms.
Otherwise the verdict would depend on the exact claim and the evidence that supports it across edits.

For [decision coverage](../language-reference.md#473-semantics--tooling-guarantees), one uncovered input proves a gap.
An inconclusive answer leaves coverage uncertain and supplies no witness.
Require a fallback in that case. A mandatory fallback on every decision would hide omitted cases.
Keep an arm if its removal would invalidate a proof, even when no admitted input can take it.
That arm earns no execution credit.

Use the transition graph for `never` claims ([ADR-0039](0039-transitions-on-the-state-type-never-claims-and-a-block-owned-refusal.md)).

## Structural short-circuit on invariant preservation

A transition preserves a check if it leaves every field the check reads unchanged.
This shortcut requires knowledge of every field the check reads. A call can obscure that dependence.
A missed shortcut costs a solver query. A mistaken shortcut could certify an invalid state.

## Tier classification

The cost of a condition helps the editor schedule it ([ADR-0004](0004-live-verification-lsp-integration.md)).
A change in priority must never change the meaning of the check.
