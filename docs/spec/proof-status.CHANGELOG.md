# proof-status schema changelog

The schema is `docs/spec/proof-status.schema.json`, and it describes the
sidecar `compile proof export-cache` writes. External consumers read the
committed file, and CI diffs it, so the shape is a contract.

When the shape changes:

1. Bump `schemaVersion` in `docs/spec/proof-status.schema.json`.
2. Update the schema to describe the new shape.
3. Add an entry below describing what changed and why.
4. Update `ProofStatusSidecarSchemaTests`. It pins the version literal, and it
   asserts a bijection between the schema's properties and the writer's output.
   So a change with no bump fails the build.

## 0.5

Each cached claim gains `sampledCases` (#922). The `proof` and `conjecture`
blocks are gone: a universal claim is a `verify "label" forall (...)` block,
Z3 tries it first, and the sampler tries it only when Z3 refuses. A `Verified`
state no longer says which tier answered, so the count does: null means Z3
proved the claim, and a number means the sampler held it over that many cases.
The field is required, so a sidecar that omits it says nothing about how a
claim was verified. Entry names in the claim keys now start with `forall_`.

## 0.4

No shape change. The `trulicVersion` description now says the release version,
because the local proof cache keys on the release version plus a toolchain
fingerprint (#786, ADR-0002) and the sidecar reports the release alone: it names
what a reader can install, not a local build.

## 0.3

Each cached claim gains `proofEvidence`. It is null unless the project requests
the separate unsat-core solve. A requested result records evidence per proof
obligation, or records that the solve was unavailable, so cache hits preserve
the same reports as fresh discharges (#899).

## 0.2

Adds `zoneDataVersion`, the bundled IANA time zone release a discharge ran
against (#795, ADR-0029). Purity closes the ambient-zone hole and not the
data-version hole. So two releases can put one payment on different days while
every rule stays `pure`. A discharged proof therefore names the data behind it.
It is required, because a sidecar that omits it names nothing.

## 0.1

The shape `compile proof export-cache` has written since #207: `trulicVersion`
and a `claims` map keyed by `<module-qualified target>/<entry name>`, each claim
carrying `target`, `claimHash` and the four-state `state`.

Recorded retroactively. The artifact shipped before this file existed, so 0.1
describes what was already committed rather than a change made with it.
