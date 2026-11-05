## Problem

A project cannot set a complexity ceiling for each executable owner.

```json
{"complexity":{"max":6}}
```

The compiler does not apply this limit. Some local checks and rejection payloads also lack their complexity contribution.

Documentation summaries describe a narrower evidence domain than the canonical owner contract.

## Solution

The compiler accepts an optional project ceiling. It warns once for each owner above the ceiling. The default sets no ceiling.

```text
TRULIC3023: Function 'Demo.F' has cyclomatic complexity 7, above the configured maximum of 6.
```

The existing severity overrides control this diagnostic. The parser checks exact numeric tokens before conversion.

The shared owner descriptor supplies source identity, location and complexity. Cobertura classes and package totals use these values.

The counter includes local executable checks and rejection payloads. The independent grid checks owner populations, boundaries and threshold relations.

Canonical summaries link to the owner and entry-domain contract. The combined sources generate one baseline and documentation set.

Validation uses native Windows Release builds with normal analyzers and bounded compilation. See complexity-ceiling/validation.md for commands, counts and evidence.

Local CC review approves two reviewed rounds. Independent review approves the integration at 9f1ccc35 without findings. The single correction allowance is consumed by the F1/F3 batch.

The native gate remains incomplete. The authorized correction adds configured pass-through controls and keeps build diagnostics outside machine JSON. Audit warnings remain visible.

The correction uses separate F3 and F1 source commits. Fresh independent review approves both source changes without findings.

The original immutable dependency is approved. The numeric builder combines the benchmark correction and new main in approved immutable 010bc6a4.

The parent cherry-picks the reviewed shared F3 commit into the lower dependency. It then supplies the final immutable head.

The parent checks retained evidence, runs affected checks, and runs the final benchmark. The parent controls publication.

The local checkpoint combines the approved upper source with immutable 2be. Its normal Release builds and nine bootstrap and diagnostic tests pass.

The numeric builder owns two new identity repairs. The final gate waits for that reviewed immutable source.

Issue 1278 retains an open requirement for prior caller provenance. The acceptance audit confirms the gap and records the callee fix destination.
