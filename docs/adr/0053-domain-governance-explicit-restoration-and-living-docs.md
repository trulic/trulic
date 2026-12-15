---
status: accepted
date: 2026-12-15
---

# ADR-0053: Domain Governance, Explicit Restoration, and Revision-Checked Living Documentation

Related: #1759, #1762, #1763, #1764, #1765, #1766, #1767, #1740. Extends ADR-0039 and ADR-0052.

## Context

Even after alias default guards and type-level JSON converters landed in ADR-0052, five gaps let Trulic modules or C# hosts bypass domain rules:

1. `example` fixtures compiled into production assemblies and could be read by production functions, leaking test values into runtime code (#1762).
2. A Trulic function could construct a governed record or union in any non-initial state, or mutate non-status fields of a governed record with `with` outside its `transitions` block (#1763).
3. Generated C# shapes, entities, read models, and standalone unions exposed public constructors and synthesized record copy constructors (`with`), so same-assembly or external hosts with analyzers disabled could forge unchecked records or jump straight to terminal states (#1764, #1765).
4. Boundary parsers and default JSON deserializers did not distinguish creating a new value from restoring a persisted historical value (#1765, #1766).
5. Shared multi-source arrows cited rows against every source state in the coverage matrix (#1740), and generated living documentation did not show lifecycle creation/restoration contracts, row start provenance, or whether verification evidence matched the current source revision (#1767).

## Decision

1. **Isolate `example` values from production (#1762).** Only `verify` blocks, `forall` claims, and other `example` declarations may reference an `example`; production code fails with `TRULIC2199`. Production assemblies emit no example values or helper accessors in Debug or Release; examples remain available to the editor, the verification runtime, and living documentation.
2. **Require declared creation and whole-value transitions in Trulic (#1763).** Extends ADR-0039. When a `transitions` block declares `init State`, omitting the governed field in record construction supplies `State`, while non-initial, null, or dynamic values fail with `TRULIC2200`. A governed record or union with no `init` allows no public creation (`TRULIC2201`). Any `with` edit on a governed record outside its `transitions` block fails with `TRULIC2092`; field edits that keep the state use `=> unchanged` inside an arrow.
3. **Close checked records with atomic validated `With` (#1764).** A shape or entity with `check` invariants and no `transitions` block emits with private constructors, get-only properties, value or entity identity equality, and an atomic validated `With` update returning a validation result. Unchecked writes and C# `with` copies fail to compile even in the same assembly with analyzers off.
4. **Enforce governance on C# records, read models, unions, and creation boundaries (#1765).** Governed records, read models, and standalone unions emit with private constructors and no synthesized copy constructor. Creation factories, `Parse`, `Input<T>`, and default JSON deserialization enforce declared creation rules recursively across the value graph while accepting already-valid child values without re-creating them, rejecting violations with `InvalidInitialState` or `CreationNotAllowed`.
5. **Restore persisted values only through `DomainRestorer` (#1766).** Persisted historical values bypass creation-only state restrictions while still enforcing structural, type, alias, and record invariants. Restoration is available only through an explicit `DomainRestorer` instance (direct object restoration or restored JSON options) using per-options state with zero ambient state and no public static `Restore` method on domain types. `Input<T>` always runs creation rules when parsed, even when deserialized with restored JSON options.
6. **Cite transition evidence per source state and surface revision-checked living docs (#1740, #1767).** Transition coverage attributes each verification row only to the source state that the row actually exercised, while preserving the shared outcome obligation for a multi-source arrow. Living documentation carries source and logic revision digests, withholds stale verification and mutation claims on revision mismatch, documents lifecycle creation/restoration contracts and action-by-field effects, classifies each transition row as `initial`, `demonstrated`, or `assumed`, and respects redaction across Markdown, JSON, and HTML.

## Consequences

- Breaking change for C# hosts that used `new`, C# `with`, or default `JsonSerializer.Deserialize` to load non-initial persisted records or mutate checked records directly; hosts move to `Create`, validated `With`, transitions, and `DomainRestorer`.
- Breaking change for Trulic modules that read `example` values in production functions, constructed governed types outside `init`, or used `with` on governed records outside `transitions`.
- The parse-result contract moves to version `0.8` (`InvalidInitialState`, `CreationNotAllowed`) and the doc artifact contract moves to version `0.46` (`revision`, `lifecycle`, `startKind`).

## Alternatives

| Option | Outcome |
| --- | --- |
| Public `T.Restore(...)` static method on every generated type | Rejected. Any caller can bypass creation rules without holding an explicit persistence capability. |
| Ambient `AsyncLocal` restoration mode | Rejected. Implicit context leaks across async boundaries and violates explicit dependency passing. |
| Keep C# `record` types and rely on Roslyn host analyzers | Rejected. Analyzers can be disabled or suppressed; closing constructors and removing synthesized copy constructors enforces invariants at the C# type system level. |
| Allow `with` on non-status fields of a governed record outside `transitions` | Rejected. Mutating fields such as totals or approval data outside transition guards breaks lifecycle integrity even when the status field stays unchanged. |
