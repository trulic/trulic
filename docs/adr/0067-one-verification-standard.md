---
status: accepted
date: 2026-12-18
---

# ADR-0067. One verification standard for every module

## Context

A project could pass with a row for the standard fee alone (#1884).
The same rule failed in another project because the rush fee had no evidence.
A caller can import a rule without access to the settings that produced its verdict.

## Decision

Every module must meet the [same evidence obligations](../language-reference.md#661-contract-verification-obligations) (#1052).
A project may demand more evidence or raise the severity of advice.
It cannot waive a required row, a live outcome or a surviving mutation.
An [empty assertion or confirmed defect](../language-reference.md#697-the-run-checks-z3s-answer) also stops the build.
A genuine refusal still states what the verifier could not check.
This supersedes the severity exception in [ADR-0019](0019-mutation-analysis-native-model.md).
The assumption is that authors can rely on a passing build without a separate assurance level for each dependency.

A failed or unverified `verify` row prevents measurement of its declaration.
This also fails the build, even with `verify.failOn` set to `[]`.
Otherwise a wrong example could hide a survivor.
We keep the green baseline from [ADR-0019](0019-mutation-analysis-native-model.md).
A row that already fails cannot distinguish a variant.
A subset of the rows would measure a different contract.
Other declarations keep their own results. The [CI reports](../getting-started.md#ci-reports) distinguish a skipped measurement from a survivor.

A missing outcome fails the build even when the build can measure other variants.
The build excludes edits that require that outcome and records which outcomes it excluded in the rows hash.
The editor compares the source inputs to that measurement, including caller evidence.
It cannot reconstruct the build's outcome analysis from live rows alone ([ADR-0046](0046-live-editor-mutation-evidence.md)).
A build that skips measurement replaces earlier results with that fact (#1552).

## Alternatives and consequences

Draft exemptions or named assurance levels would require rules for imports between levels.
A warning alone would still let CI accept the rush fee.
Projects that lowered these diagnostics must now supply the evidence.
A skipped build can cost another measurement on the next run.
