---
status: accepted
date: 2026-09-15
---

# ADR-0035. Bind an optional proof export to one build

An auditor can need the exact query behind a proven claim.
A cached verdict cannot reproduce that query. A directory of old proofs can also survive an edit that leaves the claim only sampled.

Generate [proof artifacts](../language-reference.md#695-checked-proof-artifacts) on request from a fresh solve.
Export only a claim that remains proven after the runtime check.
The export covers the primary query. The separate defect check, samples and module checks remain outside its scope.
A successful export does not strengthen the original verdict.

## Trust in the check

Inspect the log against the typed assumptions of the query and require a derivation of the empty clause.
Keep numeric comparisons exact. An unfamiliar transformation cannot justify acceptance.
Z3 checks its own proof and can invoke a solver for a theory step.
This supplies no independent theorem prover.

Run inspection and checking separately. The inspection callback can disable the checker.
A worker can also exit successfully before the checker returns.
Require explicit confirmation after the call completes.
These extra runs explain why export has an explicit cost and failure result.

## Publication

Publish one [manifest](../spec/proof-manifest.schema.json) for the entire build.
A checked claim can coexist with a build failure elsewhere.
Record both results and identify the source, toolchain, assumptions and files.
The query itself can contain sensitive data even when the manifest contains only digests.

Use an exclusive writer and an atomic rename on the same volume.
Invalidate the previous current manifest before the run. A partial replacement could combine claims from two builds.
Retain separate build directories so readers can finish an earlier run.
This costs disk space and requires readers to select the build the command identified.
