# proof-status schema changelog

The schema is `docs/spec/proof-status.schema.json`, and it describes the
sidecar `compile proof export-cache` writes. External consumers read the
committed file, and CI diffs it, so the shape is a contract.

**When the shape changes**: bump `schemaVersion` in the schema, add an entry
below, and update `ProofStatusSidecarSchemaTests` — it pins the version literal
and asserts a bijection between the schema's properties and what the writer
emits, so a change with no bump fails the build.

## 0.2

Adds `zoneDataVersion`, the bundled IANA time zone release a discharge ran
against (#795, ADR-0029). Purity closes the ambient-zone hole and not the
data-version hole, so two releases can put one payment on different days while
every rule stays `pure`. A discharged proof therefore names the data behind it.
Required, because a sidecar that omits it names nothing.

## 0.1

The shape `compile proof export-cache` has written since #207: `trulicVersion`
and a `claims` map keyed by `<module-qualified target>/<entry name>`, each claim
carrying `target`, `claimHash` and the four-state `state`.

Recorded retroactively. The artifact shipped before this file existed, so 0.1
describes what was already committed rather than a change made with it.
