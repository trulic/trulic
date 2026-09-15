# ADR-0034: Collation is a capability, not a table

**Status:** Accepted

## Context

Linguistic text order depends on locale data. A pure rule cannot read a host table and remain machine-independent.

The host ICU resolves Swedish, English, pinyin, and stroke orders. The available data can differ by host and version.

## Decision

`Collation` is a closed contextual capability. A contextual rule declares `using [Collation]` and calls `sort(key, Collation)`.

The host supplies a required `Trulic.Runtime.Collation`. A verify row can supply a BCP 47 identifier. An omitted row value uses `Collation.Ordinal`.

The proof tier refuses a collated sort because it has no pinned host table. Mutation analysis removes the capability argument to test the linguistic dependency.

The one-argument `sort(key)` keeps the Unicode code-point order from [ADR-0032](0032-string-orders-by-code-point.md).

## Consequences

Analysis validates an identifier against the current host ICU data. A moved precompiled manifest can encounter different host data and retains a runtime refusal.

`Collation.From` lets a host supply its own stable comparer for one invocation. Trulic does not bundle ICU or promise cross-host linguistic reproducibility.

`Collation.For` returns a caller-owned value that the caller disposes. Generated rows and compiler services dispose each temporary value at the row or analysis scope.

`Collation.From` does not own the supplied comparer. Disposing its wrapper ends wrapper use and leaves the comparer under host ownership. `Collation.Ordinal` is shared, so disposing it has no effect.

## Alternatives

A bundled ICU payload would pin verification data but would add a distribution and update policy. This change leaves that work outside the language core.

An ordinary `Collation` parameter would let pure rules hide a host table in domain data. The type checker refuses that shape.
