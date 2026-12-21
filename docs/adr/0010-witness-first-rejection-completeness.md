---
status: accepted
date: 2026-07-15
---

# ADR-0010. A rejection needs a reachable input

A rejection behind an impossible guard can appear in the source yet never reach a caller.
A type that admits several error variants also gives no evidence that the rule can produce each one.

Use a successful row that actually reaches the rejection as a [witness](../../CONTEXT.md#verification).
One such input proves existence and saves a solver query.
Without a witness, check whether a path to the rejection admits an input.
Keep the absence of a possible path distinct from a path the verifier cannot decide.

This makes the result depend on the health of the rows as well as the rule.
A failed row cannot supply the witness.
An invalid host input that only an alias rejects belongs to the [alias's own obligation](../language-reference.md#661-contract-verification-obligations).
The function receives valid inputs.
