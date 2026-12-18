---
status: accepted
date: 2026-07-15
amended: 2026-12-18
---

# Capabilities are required host-supplied parameters; codegen never defaults them

Codegen injected runtime defaults for omitted capabilities (`Moment` →
`UtcNow`, `CauseId` → `NewGuid()`, `Seed` → `0UL`), manufacturing
non-deterministic values inside the deterministic kernel (#452, from #414's
nullable-optional shape).

## Decision

- Generated code exposes every declared capability as a **required,
  non-nullable parameter** at the host boundary. No `??` coalescing, no
  injected default, no generated convenience overload that fills one in — any
  of those would re-introduce an ambient value one call away.
- Default policy (what "now" is, how cause ids are minted) belongs to the
  **host wrapper**, written by the host at its boundary. The usage guide
  documents this pattern.
- Inside Trulic source nothing changes: `using [...]` threads capabilities
  implicitly through the domain call graph. Only the outermost boundary is
  explicit.

The construct keeps paying its way through what plain parameters cannot do:
capabilities are non-fabricable (no Trulic expression creates a `Moment`),
transitively tracked (the pure/contextual split and "which rules depend on the
clock" in generated docs), implicitly threaded in-domain, and specially treated
by verification (frozen per verify row, arbitrary-but-fixed in proofs).

## Consequences

- Omitting a capability is now a C# compile error in the host, not a silent
  non-deterministic default.
- The Logic Hash no longer folds "active capability defaults" — it is purely
  source-derived. No cache migration needed: the proof cache key includes
  `trulicVersion`.
- A host adapter must pass each capability to the typed function
  ([ADR-0017](0017-spec-honesty-cuts-and-rejections.md#typed-net-calls-amendment-2026-12-18)).
- Post-launch, additive option if boundary ceremony hurts: a generated
  per-module capability-context record (one struct the host fills per
  request), natural to pair with a host adapter (#352). Explicitly not a
  launch item.
