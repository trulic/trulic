---
status: accepted
date: 2026-10-27
---

# ADR-0042. Require proof where an alias rejection cannot propagate

A rule can return an invalid alias for an input that no example tries.
A proof that assumes the result already satisfies the alias would hide exactly that error.

Require a proof at each [landing](../../CONTEXT.md#validity-and-rejection) whose rejection the rule neither handles nor carries ([ADR-0041](0041-a-landing-is-a-call-that-can-reject.md)).
Use only facts that hold on the path to the value.
A previous check can help after it succeeds. A check on another branch cannot.
Omit facts the verifier cannot model. This may require an explicit guard even for a correct rule.

## Why samples cannot substitute

One missed input can still make a generated call throw outside its contract.
An inconclusive proof therefore stops the build.
A guard, a local response and a wider rejection contract can mean different things to callers.
An automatic edit cannot choose among them.

A reachable construction that always fails deserves a diagnostic even if the contract carries the rejection.
An explicit rejection states that intent directly.
Keep the runtime check after a proof so a disagreement can expose a verification defect.

## Why an example runs instead

An example or a seed takes no input, so one run decides it. A proof could only say less.
The build computes the value or runs it, whatever the record declares: a call can break a check or throw where no field shows it.
A generic seed has no type to run with, so it needs the proof.

## Where the proof runs

The editor and `trulic compile` can ask for proof. The .NET build runs no solver ([ADR-0016](0016-verification-channels-not-dotnet-build.md)).
For a mutation, a failed obligation and a lost opportunity to prove it have different consequences ([ADR-0019](0019-mutation-analysis-native-model.md)).
