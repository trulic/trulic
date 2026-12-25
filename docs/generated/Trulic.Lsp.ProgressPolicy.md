# Module: Trulic.Lsp.ProgressPolicy

[Source file](../../src/Trulic.Lsp/ProgressPolicy.trulic)

_Project: `src/Trulic.Lsp`_

## Rationale

> When the language server trusts a running build's mutation progress
> snapshot. The editor's progress and the "measuring now" hover call the
> function generated from this module.

## Scenarios

- process and age · `MutationProgressIsLive` · verified

**Evidence in this build** · source `9def99fe9c8a`

- **Build:** passed
- **Examples:** 4 passed ([MutationProgressIsLive](Trulic.Lsp.ProgressPolicy.md#/declarations/function/4d75746174696f6e50726f677265737349734c697665) 4)
- **Forall claims:** none
- **Outcomes:** no decision
- **Mutations:** [2 variants](Trulic.Lsp.ProgressPolicy.md#/evidence) · 2 detected
- **Trust:** none

## Verification work

- `Trulic.Lsp.ProgressPolicy.MutationProgressIsLive` arguments · routine check · reached the input budget. Distinct inputs 864 of 864, checked 864, excluded 0, lost 0. Evaluator calls 864. Evaluator only. Sources Example 4, Boundary 14, Draw 864. Independent draws 86. Generator 4, seed 42.
- Exploration · questions 1, failures 0, unresolved 1.
- Inputs from the budget 864. Evaluator calls 864, emitted calls 0, reused observations 0.
- Engine agreements 0, shared defects 0, disagreements 0. Lost inputs 0.

Exploration does not prove a claim. Counts exclude fresh confirmation, reduction and draft comparisons. One input can have several sources.

## Functions

<a id="/declarations/function/4d75746174696f6e50726f677265737349734c697665"></a>

### `pure MutationProgressIsLive`(processRunning: `Boolean`, secondsSinceUpdate: `Integer`): `Boolean`

Whether a build's mutation progress snapshot still describes a running
build. The build rewrites it at least every 5 seconds, so a snapshot
30 seconds old, or one whose process is gone, is left from a build
that crashed or was killed.

**Rule:** `processRunning && secondsSinceUpdate <= 30`

**Verified behaviors:**

- **process and age** _[verified]_ — listed examples checked
  - `(processRunning: true, secondsSinceUpdate: 0)` == true _[verified]_ — returned a value
  - <a id="/functions/MutationProgressIsLive/verify/1/row/2"></a>`(processRunning: true, secondsSinceUpdate: 30)` == true _[verified]_ — returned a value
  - <a id="/functions/MutationProgressIsLive/verify/1/row/3"></a>`(processRunning: true, secondsSinceUpdate: 31)` == false _[verified]_ — returned a value
  - <a id="/functions/MutationProgressIsLive/verify/1/row/4"></a>`(processRunning: false, secondsSinceUpdate: 0)` == false _[verified]_ — returned a value

**Evidence:** no decision · CC 1

**Mutation:** 2 variants · 2 by rows

- `&& -> ||` (occurrence 1) caught by `Trulic.Lsp.ProgressPolicy.MutationProgressIsLive` ["process and age", row 3](Trulic.Lsp.ProgressPolicy.md#/functions/MutationProgressIsLive/verify/1/row/3), `Trulic.Lsp.ProgressPolicy.MutationProgressIsLive` ["process and age", row 4](Trulic.Lsp.ProgressPolicy.md#/functions/MutationProgressIsLive/verify/1/row/4)
- `<= -> <` (occurrence 1) caught by `Trulic.Lsp.ProgressPolicy.MutationProgressIsLive` ["process and age", row 2](Trulic.Lsp.ProgressPolicy.md#/functions/MutationProgressIsLive/verify/1/row/2)

<a id="/evidence"></a>

## Module evidence

**Evidence:** no decision · CC 1

**Mutation:** 2 variants · 2 by rows

## Trust

No trust entries.

