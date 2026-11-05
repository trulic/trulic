## Problem

A project cannot set a complexity ceiling for each source owner.

```json
{"complexity":{"max":6}}
```

The compiler does not apply this limit. Some executable checks and rejection payloads also lack their complexity contribution.

Checked extern evidence owners appear in JSON but lack their source CC in Cobertura.

## Solution

The compiler accepts an optional project ceiling and warns once for each owner above it. The default sets no ceiling.

The existing severity overrides control the warning. Exact numeric tokens define valid configuration values.

One shared source descriptor supplies owner identity, location and CC. JSON and Cobertura use the same source CC.

Checked externs receive empty metadata classes. They add no modeled lines, outcomes, runs or hits. Their measured JSON figures stay absent.

The integration retains canonical mutation owners and recorded claim hosts. Existing measurements and migration evidence remain intact.

Focused native Release checks and whole root comparisons protect these changes. The validation ledger records commands, counts and source attribution.

The first CC extension is consumed. This integration needs independent review before the full combined native gate.

The lower 8f920 native gate passes. The df2 gate remains pending. The parent controls publication and current-head CI.

Issue 1278 retains its separate caller-provenance gap and reproduction history.

The checkpoint integrates reviewed df2, including main 77598fcc. Focused controls pass; the parent reviews the integration before the full combined gate.
