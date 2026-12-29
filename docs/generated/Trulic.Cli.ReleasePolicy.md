# Module: Trulic.Cli.ReleasePolicy

[Source file](../../src/Trulic.Cli/ReleasePolicy.trulic)

_Project: `src/Trulic.Cli`_

## Rationale

> A release record says that one package holds the rules that a set of docs
> gives evidence for. It exists only when both come from the same inputs.

## Guarantees

- a record needs every input · `VerdictOf` · proven

## Scenarios

- the first reason · `VerdictOf` · verified

**Evidence in this build** · source `0976947662a9`

- **Build:** passed
- **Examples:** 8 passed ([VerdictOf](Trulic.Cli.ReleasePolicy.md#/declarations/function/566572646963744f66) 8)
- **Claims about all inputs:** 1 proven: [VerdictOf “a record needs every input”](Trulic.Cli.ReleasePolicy.md#/functions/VerdictOf/forall/1) `forall (evidence, shared) where !(evidence.Passed && evidence.Present && evidence.Unchanged && shared.Toolchain && shared.Sources && shared.Settings && shared.Implementation)`
- **Outcomes:** 14 of 14 with passing evidence (14 by examples: [VerdictOf](Trulic.Cli.ReleasePolicy.md#/declarations/function/566572646963744f66) 14)
- **Would we notice a change?** [22 changes](Trulic.Cli.ReleasePolicy.md#/evidence) · 22 detected
- **Assumptions and limits:** none listed in the trust report

## Functions

<a id="/declarations/function/566572646963744f66"></a>

### `pure VerdictOf`(evidence: [Evidence](Trulic.Cli.ReleasePolicy.md#/declarations/shape/45766964656e6365), shared: [Shared](Trulic.Cli.ReleasePolicy.md#/declarations/shape/536861726564)): [Verdict](Trulic.Cli.ReleasePolicy.md#/declarations/enum/56657264696374)

The first reason against a record, in the order that an author corrects them.
Docs without evidence have nothing to compare. Another toolchain can read the
same files as other files, and settings compare only between builds of the same
files.

**Rule:**

<details><summary>Source</summary>

```trulic
{
    if (!evidence.Passed) {
        return Verdict.FailedBuild
    }
    if (!evidence.Present) {
        return Verdict.NoEvidence
    }
    if (!evidence.Unchanged) {
        return Verdict.ChangedDocs
    }
    if (!shared.Toolchain) {
        return Verdict.OtherToolchain
    }
    if (!shared.Sources) {
        return Verdict.OtherSources
    }
    if (!shared.Settings) {
        return Verdict.OtherSettings
    }
    if (!shared.Implementation) {
        return Verdict.OtherImplementation
    }
    return Verdict.Accepted
}
```

</details>

**Reads constants:** [Trulic.Cli.ReleasePolicy.Complete](Trulic.Cli.ReleasePolicy.md#/declarations/const/436f6d706c657465), [Trulic.Cli.ReleasePolicy.Same](Trulic.Cli.ReleasePolicy.md#/declarations/const/53616d65)

**Verified behaviors:**

- **the first reason** _[verified]_ — listed examples checked
  - <a id="/functions/VerdictOf/verify/1/row/1"></a>`(Complete, Same)` == Verdict.Accepted — inferred: `Complete: Evidence`, `Same: Shared` _[verified]_ — returned a value
  - <a id="/functions/VerdictOf/verify/1/row/2"></a>`(Complete with { Passed: false, Present: false }, Same)` == Verdict.FailedBuild — inferred: `Complete with { Passed: false, Present: false }: Evidence`, `Same: Shared` _[verified]_ — returned a value
  - <a id="/functions/VerdictOf/verify/1/row/3"></a>`(Complete with { Present: false, Unchanged: false }, Same)` == Verdict.NoEvidence — inferred: `Complete with { Present: false, Unchanged: false }: Evidence`, `Same: Shared` _[verified]_ — returned a value
  - <a id="/functions/VerdictOf/verify/1/row/4"></a>`(Complete with { Unchanged: false }, Same with { Toolchain: false })` == Verdict.ChangedDocs — inferred: `Complete with { Unchanged: false }: Evidence`, `Same with { Toolchain: false }: Shared` _[verified]_ — returned a value
  - <a id="/functions/VerdictOf/verify/1/row/5"></a>`(Complete, Same with { Toolchain: false, Sources: false })` == Verdict.OtherToolchain — inferred: `Complete: Evidence`, `Same with { Toolchain: false, Sources: false }: Shared` _[verified]_ — returned a value
  - <a id="/functions/VerdictOf/verify/1/row/6"></a>`(Complete, Same with { Sources: false, Settings: false })` == Verdict.OtherSources — inferred: `Complete: Evidence`, `Same with { Sources: false, Settings: false }: Shared` _[verified]_ — returned a value
  - <a id="/functions/VerdictOf/verify/1/row/7"></a>`(Complete, Same with { Settings: false, Implementation: false })` == Verdict.OtherSettings — inferred: `Complete: Evidence`, `Same with { Settings: false, Implementation: false }: Shared` _[verified]_ — returned a value
  - <a id="/functions/VerdictOf/verify/1/row/8"></a>`(Complete, Same with { Implementation: false })` == Verdict.OtherImplementation — inferred: `Complete: Evidence`, `Same with { Implementation: false }: Shared` _[verified]_ — returned a value

**Claims about all inputs:**

- <a id="/functions/VerdictOf/forall/1"></a>**a record needs every input** _[proven]_ — proved for every input in the stated scope; value comparisons assume applicable preconditions — `forall (evidence, shared) where !(evidence.Passed && evidence.Present && evidence.Unchanged && shared.Toolchain && shared.Sources && shared.Settings && shared.Implementation)`
  - `(evidence, shared)` != Verdict.Accepted — inferred: `evidence: Evidence`, `shared: Shared`

**Evidence:** 14 outcomes · 14 by rows · CC 8

**Mutation:** 22 changes · 22 caught by examples

- `if (!evidence.Passed) { … } -> (removed)` (occurrence 1) caught by `Trulic.Cli.ReleasePolicy.VerdictOf` ["the first reason", row 2](Trulic.Cli.ReleasePolicy.md#/functions/VerdictOf/verify/1/row/2)
- `!evidence.Passed -> evidence.Passed` (occurrence 1) caught by `Trulic.Cli.ReleasePolicy.VerdictOf` ["the first reason", row 1](Trulic.Cli.ReleasePolicy.md#/functions/VerdictOf/verify/1/row/1), `Trulic.Cli.ReleasePolicy.VerdictOf` ["the first reason", row 2](Trulic.Cli.ReleasePolicy.md#/functions/VerdictOf/verify/1/row/2), `Trulic.Cli.ReleasePolicy.VerdictOf` ["the first reason", row 3](Trulic.Cli.ReleasePolicy.md#/functions/VerdictOf/verify/1/row/3), `Trulic.Cli.ReleasePolicy.VerdictOf` ["the first reason", row 4](Trulic.Cli.ReleasePolicy.md#/functions/VerdictOf/verify/1/row/4), `Trulic.Cli.ReleasePolicy.VerdictOf` ["the first reason", row 5](Trulic.Cli.ReleasePolicy.md#/functions/VerdictOf/verify/1/row/5), `Trulic.Cli.ReleasePolicy.VerdictOf` ["the first reason", row 6](Trulic.Cli.ReleasePolicy.md#/functions/VerdictOf/verify/1/row/6), `Trulic.Cli.ReleasePolicy.VerdictOf` ["the first reason", row 7](Trulic.Cli.ReleasePolicy.md#/functions/VerdictOf/verify/1/row/7), `Trulic.Cli.ReleasePolicy.VerdictOf` ["the first reason", row 8](Trulic.Cli.ReleasePolicy.md#/functions/VerdictOf/verify/1/row/8)
- `Verdict.FailedBuild -> Verdict.NoEvidence` (occurrence 1) caught by `Trulic.Cli.ReleasePolicy.VerdictOf` ["the first reason", row 2](Trulic.Cli.ReleasePolicy.md#/functions/VerdictOf/verify/1/row/2)
- `if (!evidence.Present) { … } -> (removed)` (occurrence 1) caught by `Trulic.Cli.ReleasePolicy.VerdictOf` ["the first reason", row 3](Trulic.Cli.ReleasePolicy.md#/functions/VerdictOf/verify/1/row/3)
- `!evidence.Present -> evidence.Present` (occurrence 1) caught by `Trulic.Cli.ReleasePolicy.VerdictOf` ["the first reason", row 1](Trulic.Cli.ReleasePolicy.md#/functions/VerdictOf/verify/1/row/1), `Trulic.Cli.ReleasePolicy.VerdictOf` ["the first reason", row 3](Trulic.Cli.ReleasePolicy.md#/functions/VerdictOf/verify/1/row/3), `Trulic.Cli.ReleasePolicy.VerdictOf` ["the first reason", row 4](Trulic.Cli.ReleasePolicy.md#/functions/VerdictOf/verify/1/row/4), `Trulic.Cli.ReleasePolicy.VerdictOf` ["the first reason", row 5](Trulic.Cli.ReleasePolicy.md#/functions/VerdictOf/verify/1/row/5), `Trulic.Cli.ReleasePolicy.VerdictOf` ["the first reason", row 6](Trulic.Cli.ReleasePolicy.md#/functions/VerdictOf/verify/1/row/6), `Trulic.Cli.ReleasePolicy.VerdictOf` ["the first reason", row 7](Trulic.Cli.ReleasePolicy.md#/functions/VerdictOf/verify/1/row/7), `Trulic.Cli.ReleasePolicy.VerdictOf` ["the first reason", row 8](Trulic.Cli.ReleasePolicy.md#/functions/VerdictOf/verify/1/row/8)
- `Verdict.NoEvidence -> Verdict.ChangedDocs` (occurrence 1) caught by `Trulic.Cli.ReleasePolicy.VerdictOf` ["the first reason", row 3](Trulic.Cli.ReleasePolicy.md#/functions/VerdictOf/verify/1/row/3)
- `if (!evidence.Unchanged) { … } -> (removed)` (occurrence 1) caught by `Trulic.Cli.ReleasePolicy.VerdictOf` ["the first reason", row 4](Trulic.Cli.ReleasePolicy.md#/functions/VerdictOf/verify/1/row/4)
- `!evidence.Unchanged -> evidence.Unchanged` (occurrence 1) caught by `Trulic.Cli.ReleasePolicy.VerdictOf` ["the first reason", row 1](Trulic.Cli.ReleasePolicy.md#/functions/VerdictOf/verify/1/row/1), `Trulic.Cli.ReleasePolicy.VerdictOf` ["the first reason", row 4](Trulic.Cli.ReleasePolicy.md#/functions/VerdictOf/verify/1/row/4), `Trulic.Cli.ReleasePolicy.VerdictOf` ["the first reason", row 5](Trulic.Cli.ReleasePolicy.md#/functions/VerdictOf/verify/1/row/5), `Trulic.Cli.ReleasePolicy.VerdictOf` ["the first reason", row 6](Trulic.Cli.ReleasePolicy.md#/functions/VerdictOf/verify/1/row/6), `Trulic.Cli.ReleasePolicy.VerdictOf` ["the first reason", row 7](Trulic.Cli.ReleasePolicy.md#/functions/VerdictOf/verify/1/row/7), `Trulic.Cli.ReleasePolicy.VerdictOf` ["the first reason", row 8](Trulic.Cli.ReleasePolicy.md#/functions/VerdictOf/verify/1/row/8)
- `Verdict.ChangedDocs -> Verdict.OtherToolchain` (occurrence 1) caught by `Trulic.Cli.ReleasePolicy.VerdictOf` ["the first reason", row 4](Trulic.Cli.ReleasePolicy.md#/functions/VerdictOf/verify/1/row/4)
- `if (!shared.Toolchain) { … } -> (removed)` (occurrence 1) caught by `Trulic.Cli.ReleasePolicy.VerdictOf` ["the first reason", row 5](Trulic.Cli.ReleasePolicy.md#/functions/VerdictOf/verify/1/row/5)
- `!shared.Toolchain -> shared.Toolchain` (occurrence 1) caught by `Trulic.Cli.ReleasePolicy.VerdictOf` ["the first reason", row 1](Trulic.Cli.ReleasePolicy.md#/functions/VerdictOf/verify/1/row/1), `Trulic.Cli.ReleasePolicy.VerdictOf` ["the first reason", row 5](Trulic.Cli.ReleasePolicy.md#/functions/VerdictOf/verify/1/row/5), `Trulic.Cli.ReleasePolicy.VerdictOf` ["the first reason", row 6](Trulic.Cli.ReleasePolicy.md#/functions/VerdictOf/verify/1/row/6), `Trulic.Cli.ReleasePolicy.VerdictOf` ["the first reason", row 7](Trulic.Cli.ReleasePolicy.md#/functions/VerdictOf/verify/1/row/7), `Trulic.Cli.ReleasePolicy.VerdictOf` ["the first reason", row 8](Trulic.Cli.ReleasePolicy.md#/functions/VerdictOf/verify/1/row/8)
- `Verdict.OtherToolchain -> Verdict.OtherSources` (occurrence 1) caught by `Trulic.Cli.ReleasePolicy.VerdictOf` ["the first reason", row 5](Trulic.Cli.ReleasePolicy.md#/functions/VerdictOf/verify/1/row/5)
- `if (!shared.Sources) { … } -> (removed)` (occurrence 1) caught by `Trulic.Cli.ReleasePolicy.VerdictOf` ["the first reason", row 6](Trulic.Cli.ReleasePolicy.md#/functions/VerdictOf/verify/1/row/6)
- `!shared.Sources -> shared.Sources` (occurrence 1) caught by `Trulic.Cli.ReleasePolicy.VerdictOf` ["the first reason", row 1](Trulic.Cli.ReleasePolicy.md#/functions/VerdictOf/verify/1/row/1), `Trulic.Cli.ReleasePolicy.VerdictOf` ["the first reason", row 6](Trulic.Cli.ReleasePolicy.md#/functions/VerdictOf/verify/1/row/6), `Trulic.Cli.ReleasePolicy.VerdictOf` ["the first reason", row 7](Trulic.Cli.ReleasePolicy.md#/functions/VerdictOf/verify/1/row/7), `Trulic.Cli.ReleasePolicy.VerdictOf` ["the first reason", row 8](Trulic.Cli.ReleasePolicy.md#/functions/VerdictOf/verify/1/row/8)
- `Verdict.OtherSources -> Verdict.OtherSettings` (occurrence 1) caught by `Trulic.Cli.ReleasePolicy.VerdictOf` ["the first reason", row 6](Trulic.Cli.ReleasePolicy.md#/functions/VerdictOf/verify/1/row/6)
- `if (!shared.Settings) { … } -> (removed)` (occurrence 1) caught by `Trulic.Cli.ReleasePolicy.VerdictOf` ["the first reason", row 7](Trulic.Cli.ReleasePolicy.md#/functions/VerdictOf/verify/1/row/7)
- `!shared.Settings -> shared.Settings` (occurrence 1) caught by `Trulic.Cli.ReleasePolicy.VerdictOf` ["the first reason", row 1](Trulic.Cli.ReleasePolicy.md#/functions/VerdictOf/verify/1/row/1), `Trulic.Cli.ReleasePolicy.VerdictOf` ["the first reason", row 7](Trulic.Cli.ReleasePolicy.md#/functions/VerdictOf/verify/1/row/7), `Trulic.Cli.ReleasePolicy.VerdictOf` ["the first reason", row 8](Trulic.Cli.ReleasePolicy.md#/functions/VerdictOf/verify/1/row/8)
- `Verdict.OtherSettings -> Verdict.OtherImplementation` (occurrence 1) caught by `Trulic.Cli.ReleasePolicy.VerdictOf` ["the first reason", row 7](Trulic.Cli.ReleasePolicy.md#/functions/VerdictOf/verify/1/row/7)
- `if (!shared.Implementation) { … } -> (removed)` (occurrence 1) caught by `Trulic.Cli.ReleasePolicy.VerdictOf` ["the first reason", row 8](Trulic.Cli.ReleasePolicy.md#/functions/VerdictOf/verify/1/row/8)
- `!shared.Implementation -> shared.Implementation` (occurrence 1) caught by `Trulic.Cli.ReleasePolicy.VerdictOf` ["the first reason", row 1](Trulic.Cli.ReleasePolicy.md#/functions/VerdictOf/verify/1/row/1), `Trulic.Cli.ReleasePolicy.VerdictOf` ["the first reason", row 8](Trulic.Cli.ReleasePolicy.md#/functions/VerdictOf/verify/1/row/8)
- `Verdict.OtherImplementation -> Verdict.Accepted` (occurrence 1) caught by `Trulic.Cli.ReleasePolicy.VerdictOf` ["the first reason", row 8](Trulic.Cli.ReleasePolicy.md#/functions/VerdictOf/verify/1/row/8)
- `Verdict.Accepted -> Verdict.FailedBuild` (occurrence 1) caught by `Trulic.Cli.ReleasePolicy.VerdictOf` ["the first reason", row 1](Trulic.Cli.ReleasePolicy.md#/functions/VerdictOf/verify/1/row/1)

## Constants

<a id="/declarations/const/436f6d706c657465"></a>

### `Complete`

**Type:** [Evidence](Trulic.Cli.ReleasePolicy.md#/declarations/shape/45766964656e6365)

**Defined as:** `Evidence { Passed: true, Present: true, Unchanged: true }`

<a id="/declarations/const/53616d65"></a>

### `Same`

**Type:** [Shared](Trulic.Cli.ReleasePolicy.md#/declarations/shape/536861726564)

**Defined as:** `Shared { Toolchain: true, Sources: true, Settings: true, Implementation: true }`

## Enums

<a id="/declarations/enum/56657264696374"></a>

### `Verdict`

Whether a package gets a release record, and the reason when it gets none.

| Member | Value | Wire string | Description |
|---|---|---|---|
| `Accepted` | 0 | `Accepted` | — |
| `FailedBuild` | 1 | `FailedBuild` | The build that wrote the docs failed. |
| `NoEvidence` | 2 | `NoEvidence` | That build ran no claims, or ran them on other sources. |
| `ChangedDocs` | 3 | `ChangedDocs` | A page is missing, or is not one that the build wrote. |
| `OtherToolchain` | 4 | `OtherToolchain` | — |
| `OtherSources` | 5 | `OtherSources` | — |
| `OtherSettings` | 6 | `OtherSettings` | — |
| `OtherImplementation` | 7 | `OtherImplementation` | Other C# code behind an `impl` clause. |

## Shapes

<a id="/declarations/shape/45766964656e6365"></a>

### `Evidence`

What the docs hold from the build that wrote them.

| Field | Type |
|-------|------|
| `Passed` | `Boolean` |
| `Present` | `Boolean` |
| `Unchanged` | `Boolean` |

<a id="/declarations/shape/536861726564"></a>

### `Shared`

The inputs that the package shares with the evidence.

| Field | Type |
|-------|------|
| `Toolchain` | `Boolean` |
| `Sources` | `Boolean` |
| `Settings` | `Boolean` |
| `Implementation` | `Boolean` |

## Verification work

- `Trulic.Cli.ReleasePolicy.VerdictOf` at 82:3 · proven. Independent check confirms the solver result on the inputs it checked. Sample attempts 200, excluded 1, lost 0. Completed checks per assertion #1 = 199. Evaluator calls 199, reused observations 0.
- `Trulic.Cli.ReleasePolicy.VerdictOf` arguments · routine check · reached the input budget. Population 128 before admission. Distinct inputs 71 of 71, checked 71, excluded 0, lost 0. Evaluator calls 71. Evaluator only. Sources Example 8, Boundary 23, Draw 54. Independent draws 7. Generator 4, seed 42.
- `Trulic.Cli.ReleasePolicy.VerdictOf` claim at 82:3, assertion 1 bindings · proof control on prior inputs only · checked only the available bindings. Population 128 before admission. Distinct inputs 71 of 71, checked 70, excluded 1, lost 0. Evaluator calls 70. Evaluator only. Sources Example 8, Boundary 23, Draw 54. Independent draws 0. Generator 4, seed 42.
- Exploration · questions 2, failures 0, unresolved 1.
- Inputs from the budget 71. Evaluator calls 141, emitted calls 0, reused observations 0.
- Engine agreements 0, shared defects 0, disagreements 0. Lost inputs 0.
- Claim samples 1 · evaluator calls 199, reused observations 0.

Exploration does not prove a claim. Counts exclude fresh confirmation, reduction and draft comparisons. One input can have several sources.

<a id="/evidence"></a>

## Module evidence

**Evidence:** 14 outcomes · 14 by rows · CC 8

**Mutation:** 22 changes · 22 caught by examples

## Trust

No trust entries.

