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

Local CC review approves two reviewed rounds. The correction allowance remains unused. The integration delta still requires independent review and the final native gate.

The immutable dependency is approved. The parent controls publication and the lower primary PR dependency.
