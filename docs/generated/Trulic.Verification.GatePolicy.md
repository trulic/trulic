# Module: Trulic.Verification.GatePolicy

[Source file](../../src/Trulic.Verification/GatePolicy.trulic)

_Project: `src/Trulic.Verification`_

## Scenarios

- a failed build cannot write a baseline · `BeforeUpdate` · verified
- an unfinished example cannot judge a change · `Unmeasured` · verified
- an explicit update can replace unreadable evidence · `BeforeMeasurement` · verified
- only a callable subject can supply a draft row · `Guidance` · verified
- protected inputs stay out of draft rows · `DraftFor` · verified
- direction needs a visible input and edit · `CanDirect` · verified

**Evidence in this build** · source `561451ec5a8d`

- **Build:** passed
- **Examples:** 32 passed ([BeforeUpdate](Trulic.Verification.GatePolicy.md#/declarations/function/4265666f7265557064617465) 4, [Unmeasured](Trulic.Verification.GatePolicy.md#/declarations/function/556e6d65617375726564) 4, [BeforeMeasurement](Trulic.Verification.GatePolicy.md#/declarations/function/4265666f72654d6561737572656d656e74) 5, [Guidance](Trulic.Verification.GatePolicy.md#/declarations/function/47756964616e6365) 9, [DraftFor](Trulic.Verification.GatePolicy.md#/declarations/function/4472616674466f72) 6, [CanDirect](Trulic.Verification.GatePolicy.md#/declarations/function/43616e446972656374) 4)
- **Claims about all inputs:** none
- **Outcomes:** 44 of 44 with passing evidence (44 by examples: [BeforeUpdate](Trulic.Verification.GatePolicy.md#/declarations/function/4265666f7265557064617465) 8, [BeforeMeasurement](Trulic.Verification.GatePolicy.md#/declarations/function/4265666f72654d6561737572656d656e74) 10, [Guidance](Trulic.Verification.GatePolicy.md#/declarations/function/47756964616e6365) 16, [DraftFor](Trulic.Verification.GatePolicy.md#/declarations/function/4472616674466f72) 10)
- **Would we notice a change?** [64 changes](Trulic.Verification.GatePolicy.md#/evidence) · 61 detected · 3 equivalent
- **Assumptions and limits:** none listed in the trust report

## Private

Only this module uses these declarations: another module cannot import them, and the host cannot call or name them.

<a id="/declarations/enum/557064617465"></a>

### `private enum Update`

| Member | Value | Wire string |
|---|---|---|
| `Skip` | 0 | `Skip` |
| `CheckRows` | 1 | `CheckRows` |
| `Fail` | 2 | `Fail` |

<a id="/declarations/enum/507265666c69676874"></a>

### `private enum Preflight`

| Member | Value | Wire string |
|---|---|---|
| `ReadError` | 0 | `ReadError` |
| `Retired` | 1 | `Retired` |
| `Skip` | 2 | `Skip` |
| `Run` | 3 | `Run` |

<a id="/declarations/enum/48696e74"></a>

### `private enum Hint`

| Member | Value | Wire string |
|---|---|---|
| `Input` | 0 | `Input` |
| `Comparison` | 1 | `Comparison` |
| `Refusal` | 2 | `Refusal` |
| `Disproof` | 3 | `Disproof` |
| `Unsupported` | 4 | `Unsupported` |

<a id="/declarations/enum/4472616674"></a>

### `private enum Draft`

| Member | Value | Wire string |
|---|---|---|
| `Hidden` | 0 | `Hidden` |
| `SampleWithRow` | 1 | `SampleWithRow` |
| `SampleWithoutRow` | 2 | `SampleWithoutRow` |
| `ProofWithRow` | 3 | `ProofWithRow` |
| `ProofWithoutRow` | 4 | `ProofWithoutRow` |
| `NoWitness` | 5 | `NoWitness` |

<a id="/declarations/function/4265666f7265557064617465"></a>

### `private pure BeforeUpdate`(update: `Boolean`, errors: `Boolean`, failing: `Boolean`): [Update](Trulic.Verification.GatePolicy.md#/declarations/enum/557064617465)

**Rule:** conditional

| when | result | shown by |
|---|---|---|
| update is false (`!update`) | `Update.Skip` | ["a failed build cannot write a baseline", row 1](Trulic.Verification.GatePolicy.md#/functions/BeforeUpdate/verify/1/row/1) |
| update is true | `errors \|\| failing ? Update.Fail : Update.CheckRows` | ["a failed build cannot write a baseline", row 2](Trulic.Verification.GatePolicy.md#/functions/BeforeUpdate/verify/1/row/2), ["a failed build cannot write a baseline", row 3](Trulic.Verification.GatePolicy.md#/functions/BeforeUpdate/verify/1/row/3), ["a failed build cannot write a baseline", row 4](Trulic.Verification.GatePolicy.md#/functions/BeforeUpdate/verify/1/row/4) |

**Verified behaviors:**

- **a failed build cannot write a baseline** _[verified]_ — listed examples checked
  - <a id="/functions/BeforeUpdate/verify/1/row/1"></a>`(update: false, errors: true, failing: true)` == Update.Skip _[verified]_ — returned a value
  - <a id="/functions/BeforeUpdate/verify/1/row/2"></a>`(update: true, errors: true, failing: false)` == Update.Fail _[verified]_ — returned a value
  - <a id="/functions/BeforeUpdate/verify/1/row/3"></a>`(update: true, errors: false, failing: true)` == Update.Fail _[verified]_ — returned a value
  - <a id="/functions/BeforeUpdate/verify/1/row/4"></a>`(update: true, errors: false, failing: false)` == Update.CheckRows _[verified]_ — returned a value

**Evidence:** 8 outcomes · 8 by rows · CC 4

**Mutation:** 8 changes · 7 caught by examples · 1 proved equivalent

- `(update: Boolean, errors: Boolean) -> (errors: Boolean, update: Boolean)` (occurrence 1) caught by `Trulic.Verification.GatePolicy.BeforeUpdate` ["a failed build cannot write a baseline", row 1](Trulic.Verification.GatePolicy.md#/functions/BeforeUpdate/verify/1/row/1), `Trulic.Verification.GatePolicy.BeforeUpdate` ["a failed build cannot write a baseline", row 3](Trulic.Verification.GatePolicy.md#/functions/BeforeUpdate/verify/1/row/3), `Trulic.Verification.GatePolicy.BeforeUpdate` ["a failed build cannot write a baseline", row 4](Trulic.Verification.GatePolicy.md#/functions/BeforeUpdate/verify/1/row/4)
- `if (!update) { … } -> (removed)` (occurrence 1) caught by `Trulic.Verification.GatePolicy.BeforeUpdate` ["a failed build cannot write a baseline", row 1](Trulic.Verification.GatePolicy.md#/functions/BeforeUpdate/verify/1/row/1)
- `!update -> update` (occurrence 1) caught by `Trulic.Verification.GatePolicy.BeforeUpdate` ["a failed build cannot write a baseline", row 1](Trulic.Verification.GatePolicy.md#/functions/BeforeUpdate/verify/1/row/1), `Trulic.Verification.GatePolicy.BeforeUpdate` ["a failed build cannot write a baseline", row 2](Trulic.Verification.GatePolicy.md#/functions/BeforeUpdate/verify/1/row/2), `Trulic.Verification.GatePolicy.BeforeUpdate` ["a failed build cannot write a baseline", row 3](Trulic.Verification.GatePolicy.md#/functions/BeforeUpdate/verify/1/row/3), `Trulic.Verification.GatePolicy.BeforeUpdate` ["a failed build cannot write a baseline", row 4](Trulic.Verification.GatePolicy.md#/functions/BeforeUpdate/verify/1/row/4)
- `Update.Skip -> Update.CheckRows` (occurrence 1) caught by `Trulic.Verification.GatePolicy.BeforeUpdate` ["a failed build cannot write a baseline", row 1](Trulic.Verification.GatePolicy.md#/functions/BeforeUpdate/verify/1/row/1)
- `|| -> &&` (occurrence 1) caught by `Trulic.Verification.GatePolicy.BeforeUpdate` ["a failed build cannot write a baseline", row 2](Trulic.Verification.GatePolicy.md#/functions/BeforeUpdate/verify/1/row/2), `Trulic.Verification.GatePolicy.BeforeUpdate` ["a failed build cannot write a baseline", row 3](Trulic.Verification.GatePolicy.md#/functions/BeforeUpdate/verify/1/row/3)
- `Update.Fail -> Update.Skip` (occurrence 1) caught by `Trulic.Verification.GatePolicy.BeforeUpdate` ["a failed build cannot write a baseline", row 2](Trulic.Verification.GatePolicy.md#/functions/BeforeUpdate/verify/1/row/2), `Trulic.Verification.GatePolicy.BeforeUpdate` ["a failed build cannot write a baseline", row 3](Trulic.Verification.GatePolicy.md#/functions/BeforeUpdate/verify/1/row/3)
- `Update.CheckRows -> Update.Fail` (occurrence 1) caught by `Trulic.Verification.GatePolicy.BeforeUpdate` ["a failed build cannot write a baseline", row 4](Trulic.Verification.GatePolicy.md#/functions/BeforeUpdate/verify/1/row/4)

<a id="/declarations/function/556e6d65617375726564"></a>

### `private pure Unmeasured`(failed: `Boolean`, unverified: `Boolean`, example: `Boolean`): `Boolean`

**Rule:** `failed || unverified && example`

**Verified behaviors:**

- **an unfinished example cannot judge a change** _[verified]_ — listed examples checked
  - <a id="/functions/Unmeasured/verify/1/row/1"></a>`(failed: true, unverified: false, example: false)` == true _[verified]_ — returned a value
  - <a id="/functions/Unmeasured/verify/1/row/2"></a>`(failed: false, unverified: true, example: true)` == true _[verified]_ — returned a value
  - <a id="/functions/Unmeasured/verify/1/row/3"></a>`(failed: false, unverified: true, example: false)` == false _[verified]_ — returned a value
  - <a id="/functions/Unmeasured/verify/1/row/4"></a>`(failed: false, unverified: false, example: true)` == false _[verified]_ — returned a value

**Evidence:** no branch outcomes to cover · CC 1

**Mutation:** 4 changes · 3 caught by examples · 1 proved equivalent

- `(failed: Boolean, unverified: Boolean) -> (unverified: Boolean, failed: Boolean)` (occurrence 1) caught by `Trulic.Verification.GatePolicy.Unmeasured` ["an unfinished example cannot judge a change", row 1](Trulic.Verification.GatePolicy.md#/functions/Unmeasured/verify/1/row/1), `Trulic.Verification.GatePolicy.Unmeasured` ["an unfinished example cannot judge a change", row 3](Trulic.Verification.GatePolicy.md#/functions/Unmeasured/verify/1/row/3)
- `|| -> &&` (occurrence 1) caught by `Trulic.Verification.GatePolicy.Unmeasured` ["an unfinished example cannot judge a change", row 1](Trulic.Verification.GatePolicy.md#/functions/Unmeasured/verify/1/row/1), `Trulic.Verification.GatePolicy.Unmeasured` ["an unfinished example cannot judge a change", row 2](Trulic.Verification.GatePolicy.md#/functions/Unmeasured/verify/1/row/2)
- `&& -> ||` (occurrence 1) caught by `Trulic.Verification.GatePolicy.Unmeasured` ["an unfinished example cannot judge a change", row 3](Trulic.Verification.GatePolicy.md#/functions/Unmeasured/verify/1/row/3), `Trulic.Verification.GatePolicy.Unmeasured` ["an unfinished example cannot judge a change", row 4](Trulic.Verification.GatePolicy.md#/functions/Unmeasured/verify/1/row/4)

<a id="/declarations/function/4265666f72654d6561737572656d656e74"></a>

### `private pure BeforeMeasurement`(update: `Boolean`, unreadable: `Boolean`, retired: `Boolean`, errors: `Boolean`): [Preflight](Trulic.Verification.GatePolicy.md#/declarations/enum/507265666c69676874)

**Rule:** conditional

| when | result | shown by |
|---|---|---|
| `!update && unreadable` | `retired ? Preflight.Retired : Preflight.ReadError` | ["an explicit update can replace unreadable evidence", row 1](Trulic.Verification.GatePolicy.md#/functions/BeforeMeasurement/verify/1/row/1), ["an explicit update can replace unreadable evidence", row 2](Trulic.Verification.GatePolicy.md#/functions/BeforeMeasurement/verify/1/row/2) |
| _otherwise_ | `errors ? Preflight.Skip : Preflight.Run` | ["an explicit update can replace unreadable evidence", row 3](Trulic.Verification.GatePolicy.md#/functions/BeforeMeasurement/verify/1/row/3), ["an explicit update can replace unreadable evidence", row 4](Trulic.Verification.GatePolicy.md#/functions/BeforeMeasurement/verify/1/row/4), ["an explicit update can replace unreadable evidence", row 5](Trulic.Verification.GatePolicy.md#/functions/BeforeMeasurement/verify/1/row/5) |

**Verified behaviors:**

- **an explicit update can replace unreadable evidence** _[verified]_ — listed examples checked
  - <a id="/functions/BeforeMeasurement/verify/1/row/1"></a>`(update: false, unreadable: true, retired: true, errors: true)` == Preflight.Retired _[verified]_ — returned a value
  - <a id="/functions/BeforeMeasurement/verify/1/row/2"></a>`(update: false, unreadable: true, retired: false, errors: false)` == Preflight.ReadError _[verified]_ — returned a value
  - <a id="/functions/BeforeMeasurement/verify/1/row/3"></a>`(update: true, unreadable: true, retired: true, errors: false)` == Preflight.Run _[verified]_ — returned a value
  - <a id="/functions/BeforeMeasurement/verify/1/row/4"></a>`(update: false, unreadable: false, retired: false, errors: true)` == Preflight.Skip _[verified]_ — returned a value
  - <a id="/functions/BeforeMeasurement/verify/1/row/5"></a>`(update: false, unreadable: false, retired: false, errors: false)` == Preflight.Run _[verified]_ — returned a value

**Evidence:** 10 outcomes · 10 by rows · CC 5

**Mutation:** 12 changes · 12 caught by examples

- `(update: Boolean, unreadable: Boolean) -> (unreadable: Boolean, update: Boolean)` (occurrence 1) caught by `Trulic.Verification.GatePolicy.BeforeMeasurement` ["an explicit update can replace unreadable evidence", row 1](Trulic.Verification.GatePolicy.md#/functions/BeforeMeasurement/verify/1/row/1), `Trulic.Verification.GatePolicy.BeforeMeasurement` ["an explicit update can replace unreadable evidence", row 2](Trulic.Verification.GatePolicy.md#/functions/BeforeMeasurement/verify/1/row/2)
- `(unreadable: Boolean, retired: Boolean) -> (retired: Boolean, unreadable: Boolean)` (occurrence 1) caught by `Trulic.Verification.GatePolicy.BeforeMeasurement` ["an explicit update can replace unreadable evidence", row 2](Trulic.Verification.GatePolicy.md#/functions/BeforeMeasurement/verify/1/row/2)
- `(retired: Boolean, errors: Boolean) -> (errors: Boolean, retired: Boolean)` (occurrence 1) caught by `Trulic.Verification.GatePolicy.BeforeMeasurement` ["an explicit update can replace unreadable evidence", row 3](Trulic.Verification.GatePolicy.md#/functions/BeforeMeasurement/verify/1/row/3), `Trulic.Verification.GatePolicy.BeforeMeasurement` ["an explicit update can replace unreadable evidence", row 4](Trulic.Verification.GatePolicy.md#/functions/BeforeMeasurement/verify/1/row/4)
- `if (!update && unreadable) { … } -> (removed)` (occurrence 1) caught by `Trulic.Verification.GatePolicy.BeforeMeasurement` ["an explicit update can replace unreadable evidence", row 1](Trulic.Verification.GatePolicy.md#/functions/BeforeMeasurement/verify/1/row/1), `Trulic.Verification.GatePolicy.BeforeMeasurement` ["an explicit update can replace unreadable evidence", row 2](Trulic.Verification.GatePolicy.md#/functions/BeforeMeasurement/verify/1/row/2)
- `&& -> ||` (occurrence 1) caught by `Trulic.Verification.GatePolicy.BeforeMeasurement` ["an explicit update can replace unreadable evidence", row 3](Trulic.Verification.GatePolicy.md#/functions/BeforeMeasurement/verify/1/row/3), `Trulic.Verification.GatePolicy.BeforeMeasurement` ["an explicit update can replace unreadable evidence", row 4](Trulic.Verification.GatePolicy.md#/functions/BeforeMeasurement/verify/1/row/4), `Trulic.Verification.GatePolicy.BeforeMeasurement` ["an explicit update can replace unreadable evidence", row 5](Trulic.Verification.GatePolicy.md#/functions/BeforeMeasurement/verify/1/row/5)
- `!update -> update` (occurrence 1) caught by `Trulic.Verification.GatePolicy.BeforeMeasurement` ["an explicit update can replace unreadable evidence", row 1](Trulic.Verification.GatePolicy.md#/functions/BeforeMeasurement/verify/1/row/1), `Trulic.Verification.GatePolicy.BeforeMeasurement` ["an explicit update can replace unreadable evidence", row 2](Trulic.Verification.GatePolicy.md#/functions/BeforeMeasurement/verify/1/row/2), `Trulic.Verification.GatePolicy.BeforeMeasurement` ["an explicit update can replace unreadable evidence", row 3](Trulic.Verification.GatePolicy.md#/functions/BeforeMeasurement/verify/1/row/3)
- `retired ? … -> !retired ? …` (occurrence 1) caught by `Trulic.Verification.GatePolicy.BeforeMeasurement` ["an explicit update can replace unreadable evidence", row 1](Trulic.Verification.GatePolicy.md#/functions/BeforeMeasurement/verify/1/row/1), `Trulic.Verification.GatePolicy.BeforeMeasurement` ["an explicit update can replace unreadable evidence", row 2](Trulic.Verification.GatePolicy.md#/functions/BeforeMeasurement/verify/1/row/2)
- `Preflight.Retired -> Preflight.Skip` (occurrence 1) caught by `Trulic.Verification.GatePolicy.BeforeMeasurement` ["an explicit update can replace unreadable evidence", row 1](Trulic.Verification.GatePolicy.md#/functions/BeforeMeasurement/verify/1/row/1)
- `Preflight.ReadError -> Preflight.Retired` (occurrence 1) caught by `Trulic.Verification.GatePolicy.BeforeMeasurement` ["an explicit update can replace unreadable evidence", row 2](Trulic.Verification.GatePolicy.md#/functions/BeforeMeasurement/verify/1/row/2)
- `errors ? … -> !errors ? …` (occurrence 1) caught by `Trulic.Verification.GatePolicy.BeforeMeasurement` ["an explicit update can replace unreadable evidence", row 3](Trulic.Verification.GatePolicy.md#/functions/BeforeMeasurement/verify/1/row/3), `Trulic.Verification.GatePolicy.BeforeMeasurement` ["an explicit update can replace unreadable evidence", row 4](Trulic.Verification.GatePolicy.md#/functions/BeforeMeasurement/verify/1/row/4), `Trulic.Verification.GatePolicy.BeforeMeasurement` ["an explicit update can replace unreadable evidence", row 5](Trulic.Verification.GatePolicy.md#/functions/BeforeMeasurement/verify/1/row/5)
- `Preflight.Skip -> Preflight.Run` (occurrence 1) caught by `Trulic.Verification.GatePolicy.BeforeMeasurement` ["an explicit update can replace unreadable evidence", row 4](Trulic.Verification.GatePolicy.md#/functions/BeforeMeasurement/verify/1/row/4)
- `Preflight.Run -> Preflight.ReadError` (occurrence 1) caught by `Trulic.Verification.GatePolicy.BeforeMeasurement` ["an explicit update can replace unreadable evidence", row 3](Trulic.Verification.GatePolicy.md#/functions/BeforeMeasurement/verify/1/row/3), `Trulic.Verification.GatePolicy.BeforeMeasurement` ["an explicit update can replace unreadable evidence", row 5](Trulic.Verification.GatePolicy.md#/functions/BeforeMeasurement/verify/1/row/5)

<a id="/declarations/function/47756964616e6365"></a>

### `private pure Guidance`(refused: `Boolean`, witness: `Boolean`, callable: `Boolean`, comparison: `Boolean`, outcomes: `Boolean`, disproved: `Boolean`): [Hint](Trulic.Verification.GatePolicy.md#/declarations/enum/48696e74)

**Rule:**

<details><summary>Source</summary>

```trulic
{
    if (refused && witness && !callable) {
        return Hint.Input
    }
    if (comparison) {
        return outcomes ? Hint.Comparison : Hint.Refusal
    }
    if (disproved) {
        return Hint.Disproof
    }
    return refused ? Hint.Refusal : Hint.Unsupported
}
```

</details>

**Verified behaviors:**

- **only a callable subject can supply a draft row** _[verified]_ — listed examples checked
  - <a id="/functions/Guidance/verify/1/row/1"></a>`(refused: true, witness: true, callable: false, comparison: true, outcomes: true, disproved: false)` == Hint.Input _[verified]_ — returned a value
  - <a id="/functions/Guidance/verify/1/row/2"></a>`(refused: false, witness: true, callable: false, comparison: true, outcomes: true, disproved: false)` == Hint.Comparison _[verified]_ — returned a value
  - <a id="/functions/Guidance/verify/1/row/3"></a>`(refused: true, witness: false, callable: false, comparison: true, outcomes: true, disproved: false)` == Hint.Comparison _[verified]_ — returned a value
  - <a id="/functions/Guidance/verify/1/row/4"></a>`(refused: true, witness: true, callable: true, comparison: true, outcomes: false, disproved: false)` == Hint.Refusal _[verified]_ — returned a value
  - <a id="/functions/Guidance/verify/1/row/5"></a>`(refused: false, witness: true, callable: true, comparison: false, outcomes: false, disproved: true)` == Hint.Disproof _[verified]_ — returned a value
  - <a id="/functions/Guidance/verify/1/row/6"></a>`(refused: true, witness: true, callable: true, comparison: false, outcomes: false, disproved: false)` == Hint.Refusal _[verified]_ — returned a value
  - <a id="/functions/Guidance/verify/1/row/7"></a>`(refused: false, witness: false, callable: true, comparison: false, outcomes: false, disproved: false)` == Hint.Unsupported _[verified]_ — returned a value
  - <a id="/functions/Guidance/verify/1/row/8"></a>`(refused: true, witness: false, callable: true, comparison: false, outcomes: true, disproved: false)` == Hint.Refusal _[verified]_ — returned a value
  - <a id="/functions/Guidance/verify/1/row/9"></a>`(refused: false, witness: false, callable: true, comparison: false, outcomes: true, disproved: false)` == Hint.Unsupported _[verified]_ — returned a value

**Evidence:** 16 outcomes · 16 by rows · CC 8

**Mutation:** 19 changes · 19 caught by examples

- `(refused: Boolean, witness: Boolean) -> (witness: Boolean, refused: Boolean)` (occurrence 1) caught by `Trulic.Verification.GatePolicy.Guidance` ["only a callable subject can supply a draft row", row 8](Trulic.Verification.GatePolicy.md#/functions/Guidance/verify/1/row/8)
- `(witness: Boolean, callable: Boolean) -> (callable: Boolean, witness: Boolean)` (occurrence 1) caught by `Trulic.Verification.GatePolicy.Guidance` ["only a callable subject can supply a draft row", row 1](Trulic.Verification.GatePolicy.md#/functions/Guidance/verify/1/row/1), `Trulic.Verification.GatePolicy.Guidance` ["only a callable subject can supply a draft row", row 8](Trulic.Verification.GatePolicy.md#/functions/Guidance/verify/1/row/8)
- `(callable: Boolean, comparison: Boolean) -> (comparison: Boolean, callable: Boolean)` (occurrence 1) caught by `Trulic.Verification.GatePolicy.Guidance` ["only a callable subject can supply a draft row", row 1](Trulic.Verification.GatePolicy.md#/functions/Guidance/verify/1/row/1), `Trulic.Verification.GatePolicy.Guidance` ["only a callable subject can supply a draft row", row 2](Trulic.Verification.GatePolicy.md#/functions/Guidance/verify/1/row/2), `Trulic.Verification.GatePolicy.Guidance` ["only a callable subject can supply a draft row", row 3](Trulic.Verification.GatePolicy.md#/functions/Guidance/verify/1/row/3), `Trulic.Verification.GatePolicy.Guidance` ["only a callable subject can supply a draft row", row 5](Trulic.Verification.GatePolicy.md#/functions/Guidance/verify/1/row/5), `Trulic.Verification.GatePolicy.Guidance` ["only a callable subject can supply a draft row", row 6](Trulic.Verification.GatePolicy.md#/functions/Guidance/verify/1/row/6), `Trulic.Verification.GatePolicy.Guidance` ["only a callable subject can supply a draft row", row 7](Trulic.Verification.GatePolicy.md#/functions/Guidance/verify/1/row/7), `Trulic.Verification.GatePolicy.Guidance` ["only a callable subject can supply a draft row", row 8](Trulic.Verification.GatePolicy.md#/functions/Guidance/verify/1/row/8), `Trulic.Verification.GatePolicy.Guidance` ["only a callable subject can supply a draft row", row 9](Trulic.Verification.GatePolicy.md#/functions/Guidance/verify/1/row/9)
- `(comparison: Boolean, outcomes: Boolean) -> (outcomes: Boolean, comparison: Boolean)` (occurrence 1) caught by `Trulic.Verification.GatePolicy.Guidance` ["only a callable subject can supply a draft row", row 9](Trulic.Verification.GatePolicy.md#/functions/Guidance/verify/1/row/9)
- `(outcomes: Boolean, disproved: Boolean) -> (disproved: Boolean, outcomes: Boolean)` (occurrence 1) caught by `Trulic.Verification.GatePolicy.Guidance` ["only a callable subject can supply a draft row", row 2](Trulic.Verification.GatePolicy.md#/functions/Guidance/verify/1/row/2), `Trulic.Verification.GatePolicy.Guidance` ["only a callable subject can supply a draft row", row 3](Trulic.Verification.GatePolicy.md#/functions/Guidance/verify/1/row/3), `Trulic.Verification.GatePolicy.Guidance` ["only a callable subject can supply a draft row", row 5](Trulic.Verification.GatePolicy.md#/functions/Guidance/verify/1/row/5), `Trulic.Verification.GatePolicy.Guidance` ["only a callable subject can supply a draft row", row 8](Trulic.Verification.GatePolicy.md#/functions/Guidance/verify/1/row/8), `Trulic.Verification.GatePolicy.Guidance` ["only a callable subject can supply a draft row", row 9](Trulic.Verification.GatePolicy.md#/functions/Guidance/verify/1/row/9)
- `if (refused && witness && !callable) { … } -> (removed)` (occurrence 1) caught by `Trulic.Verification.GatePolicy.Guidance` ["only a callable subject can supply a draft row", row 1](Trulic.Verification.GatePolicy.md#/functions/Guidance/verify/1/row/1)
- `&& -> ||` (occurrence 1) caught by `Trulic.Verification.GatePolicy.Guidance` ["only a callable subject can supply a draft row", row 2](Trulic.Verification.GatePolicy.md#/functions/Guidance/verify/1/row/2), `Trulic.Verification.GatePolicy.Guidance` ["only a callable subject can supply a draft row", row 3](Trulic.Verification.GatePolicy.md#/functions/Guidance/verify/1/row/3), `Trulic.Verification.GatePolicy.Guidance` ["only a callable subject can supply a draft row", row 4](Trulic.Verification.GatePolicy.md#/functions/Guidance/verify/1/row/4), `Trulic.Verification.GatePolicy.Guidance` ["only a callable subject can supply a draft row", row 6](Trulic.Verification.GatePolicy.md#/functions/Guidance/verify/1/row/6)
- `&& -> ||` (occurrence 2) caught by `Trulic.Verification.GatePolicy.Guidance` ["only a callable subject can supply a draft row", row 2](Trulic.Verification.GatePolicy.md#/functions/Guidance/verify/1/row/2), `Trulic.Verification.GatePolicy.Guidance` ["only a callable subject can supply a draft row", row 3](Trulic.Verification.GatePolicy.md#/functions/Guidance/verify/1/row/3)
- `!callable -> callable` (occurrence 1) caught by `Trulic.Verification.GatePolicy.Guidance` ["only a callable subject can supply a draft row", row 1](Trulic.Verification.GatePolicy.md#/functions/Guidance/verify/1/row/1), `Trulic.Verification.GatePolicy.Guidance` ["only a callable subject can supply a draft row", row 4](Trulic.Verification.GatePolicy.md#/functions/Guidance/verify/1/row/4), `Trulic.Verification.GatePolicy.Guidance` ["only a callable subject can supply a draft row", row 6](Trulic.Verification.GatePolicy.md#/functions/Guidance/verify/1/row/6)
- `Hint.Input -> Hint.Comparison` (occurrence 1) caught by `Trulic.Verification.GatePolicy.Guidance` ["only a callable subject can supply a draft row", row 1](Trulic.Verification.GatePolicy.md#/functions/Guidance/verify/1/row/1)
- `if (comparison) { … } -> (removed)` (occurrence 1) caught by `Trulic.Verification.GatePolicy.Guidance` ["only a callable subject can supply a draft row", row 2](Trulic.Verification.GatePolicy.md#/functions/Guidance/verify/1/row/2), `Trulic.Verification.GatePolicy.Guidance` ["only a callable subject can supply a draft row", row 3](Trulic.Verification.GatePolicy.md#/functions/Guidance/verify/1/row/3)
- `outcomes ? … -> !outcomes ? …` (occurrence 1) caught by `Trulic.Verification.GatePolicy.Guidance` ["only a callable subject can supply a draft row", row 2](Trulic.Verification.GatePolicy.md#/functions/Guidance/verify/1/row/2), `Trulic.Verification.GatePolicy.Guidance` ["only a callable subject can supply a draft row", row 3](Trulic.Verification.GatePolicy.md#/functions/Guidance/verify/1/row/3), `Trulic.Verification.GatePolicy.Guidance` ["only a callable subject can supply a draft row", row 4](Trulic.Verification.GatePolicy.md#/functions/Guidance/verify/1/row/4)
- `Hint.Comparison -> Hint.Refusal` (occurrence 1) caught by `Trulic.Verification.GatePolicy.Guidance` ["only a callable subject can supply a draft row", row 2](Trulic.Verification.GatePolicy.md#/functions/Guidance/verify/1/row/2), `Trulic.Verification.GatePolicy.Guidance` ["only a callable subject can supply a draft row", row 3](Trulic.Verification.GatePolicy.md#/functions/Guidance/verify/1/row/3)
- `Hint.Refusal -> Hint.Disproof` (occurrence 1) caught by `Trulic.Verification.GatePolicy.Guidance` ["only a callable subject can supply a draft row", row 4](Trulic.Verification.GatePolicy.md#/functions/Guidance/verify/1/row/4)
- `if (disproved) { … } -> (removed)` (occurrence 1) caught by `Trulic.Verification.GatePolicy.Guidance` ["only a callable subject can supply a draft row", row 5](Trulic.Verification.GatePolicy.md#/functions/Guidance/verify/1/row/5)
- `Hint.Disproof -> Hint.Unsupported` (occurrence 1) caught by `Trulic.Verification.GatePolicy.Guidance` ["only a callable subject can supply a draft row", row 5](Trulic.Verification.GatePolicy.md#/functions/Guidance/verify/1/row/5)
- `refused ? … -> !refused ? …` (occurrence 1) caught by `Trulic.Verification.GatePolicy.Guidance` ["only a callable subject can supply a draft row", row 6](Trulic.Verification.GatePolicy.md#/functions/Guidance/verify/1/row/6), `Trulic.Verification.GatePolicy.Guidance` ["only a callable subject can supply a draft row", row 7](Trulic.Verification.GatePolicy.md#/functions/Guidance/verify/1/row/7), `Trulic.Verification.GatePolicy.Guidance` ["only a callable subject can supply a draft row", row 8](Trulic.Verification.GatePolicy.md#/functions/Guidance/verify/1/row/8), `Trulic.Verification.GatePolicy.Guidance` ["only a callable subject can supply a draft row", row 9](Trulic.Verification.GatePolicy.md#/functions/Guidance/verify/1/row/9)
- `Hint.Refusal -> Hint.Disproof` (occurrence 2) caught by `Trulic.Verification.GatePolicy.Guidance` ["only a callable subject can supply a draft row", row 6](Trulic.Verification.GatePolicy.md#/functions/Guidance/verify/1/row/6), `Trulic.Verification.GatePolicy.Guidance` ["only a callable subject can supply a draft row", row 8](Trulic.Verification.GatePolicy.md#/functions/Guidance/verify/1/row/8)
- `Hint.Unsupported -> Hint.Input` (occurrence 1) caught by `Trulic.Verification.GatePolicy.Guidance` ["only a callable subject can supply a draft row", row 7](Trulic.Verification.GatePolicy.md#/functions/Guidance/verify/1/row/7), `Trulic.Verification.GatePolicy.Guidance` ["only a callable subject can supply a draft row", row 9](Trulic.Verification.GatePolicy.md#/functions/Guidance/verify/1/row/9)

<a id="/declarations/function/4472616674466f72"></a>

### `private pure DraftFor`(hidden: `Boolean`, sampled: `Boolean`, witness: `Boolean`, row: `Boolean`): [Draft](Trulic.Verification.GatePolicy.md#/declarations/enum/4472616674)

**Rule:**

<details><summary>Source</summary>

```trulic
{
    if (hidden) {
        return Draft.Hidden
    }
    if (sampled) {
        return row ? Draft.SampleWithRow : Draft.SampleWithoutRow
    }
    if (!witness) {
        return Draft.NoWitness
    }
    return row ? Draft.ProofWithRow : Draft.ProofWithoutRow
}
```

</details>

**Verified behaviors:**

- **protected inputs stay out of draft rows** _[verified]_ — listed examples checked
  - <a id="/functions/DraftFor/verify/1/row/1"></a>`(hidden: true, sampled: true, witness: true, row: true)` == Draft.Hidden _[verified]_ — returned a value
  - <a id="/functions/DraftFor/verify/1/row/2"></a>`(hidden: false, sampled: true, witness: true, row: true)` == Draft.SampleWithRow _[verified]_ — returned a value
  - <a id="/functions/DraftFor/verify/1/row/3"></a>`(hidden: false, sampled: true, witness: true, row: false)` == Draft.SampleWithoutRow _[verified]_ — returned a value
  - <a id="/functions/DraftFor/verify/1/row/4"></a>`(hidden: false, sampled: false, witness: true, row: true)` == Draft.ProofWithRow _[verified]_ — returned a value
  - <a id="/functions/DraftFor/verify/1/row/5"></a>`(hidden: false, sampled: false, witness: true, row: false)` == Draft.ProofWithoutRow _[verified]_ — returned a value
  - <a id="/functions/DraftFor/verify/1/row/6"></a>`(hidden: false, sampled: false, witness: false, row: true)` == Draft.NoWitness _[verified]_ — returned a value

**Evidence:** 10 outcomes · 10 by rows · CC 6

**Mutation:** 15 changes · 15 caught by examples

- `(hidden: Boolean, sampled: Boolean) -> (sampled: Boolean, hidden: Boolean)` (occurrence 1) caught by `Trulic.Verification.GatePolicy.DraftFor` ["protected inputs stay out of draft rows", row 2](Trulic.Verification.GatePolicy.md#/functions/DraftFor/verify/1/row/2), `Trulic.Verification.GatePolicy.DraftFor` ["protected inputs stay out of draft rows", row 3](Trulic.Verification.GatePolicy.md#/functions/DraftFor/verify/1/row/3)
- `(sampled: Boolean, witness: Boolean) -> (witness: Boolean, sampled: Boolean)` (occurrence 1) caught by `Trulic.Verification.GatePolicy.DraftFor` ["protected inputs stay out of draft rows", row 4](Trulic.Verification.GatePolicy.md#/functions/DraftFor/verify/1/row/4), `Trulic.Verification.GatePolicy.DraftFor` ["protected inputs stay out of draft rows", row 5](Trulic.Verification.GatePolicy.md#/functions/DraftFor/verify/1/row/5)
- `(witness: Boolean, row: Boolean) -> (row: Boolean, witness: Boolean)` (occurrence 1) caught by `Trulic.Verification.GatePolicy.DraftFor` ["protected inputs stay out of draft rows", row 3](Trulic.Verification.GatePolicy.md#/functions/DraftFor/verify/1/row/3), `Trulic.Verification.GatePolicy.DraftFor` ["protected inputs stay out of draft rows", row 5](Trulic.Verification.GatePolicy.md#/functions/DraftFor/verify/1/row/5), `Trulic.Verification.GatePolicy.DraftFor` ["protected inputs stay out of draft rows", row 6](Trulic.Verification.GatePolicy.md#/functions/DraftFor/verify/1/row/6)
- `if (hidden) { … } -> (removed)` (occurrence 1) caught by `Trulic.Verification.GatePolicy.DraftFor` ["protected inputs stay out of draft rows", row 1](Trulic.Verification.GatePolicy.md#/functions/DraftFor/verify/1/row/1)
- `Draft.Hidden -> Draft.SampleWithRow` (occurrence 1) caught by `Trulic.Verification.GatePolicy.DraftFor` ["protected inputs stay out of draft rows", row 1](Trulic.Verification.GatePolicy.md#/functions/DraftFor/verify/1/row/1)
- `if (sampled) { … } -> (removed)` (occurrence 1) caught by `Trulic.Verification.GatePolicy.DraftFor` ["protected inputs stay out of draft rows", row 2](Trulic.Verification.GatePolicy.md#/functions/DraftFor/verify/1/row/2), `Trulic.Verification.GatePolicy.DraftFor` ["protected inputs stay out of draft rows", row 3](Trulic.Verification.GatePolicy.md#/functions/DraftFor/verify/1/row/3)
- `row ? … -> !row ? …` (occurrence 1) caught by `Trulic.Verification.GatePolicy.DraftFor` ["protected inputs stay out of draft rows", row 2](Trulic.Verification.GatePolicy.md#/functions/DraftFor/verify/1/row/2), `Trulic.Verification.GatePolicy.DraftFor` ["protected inputs stay out of draft rows", row 3](Trulic.Verification.GatePolicy.md#/functions/DraftFor/verify/1/row/3)
- `Draft.SampleWithRow -> Draft.SampleWithoutRow` (occurrence 1) caught by `Trulic.Verification.GatePolicy.DraftFor` ["protected inputs stay out of draft rows", row 2](Trulic.Verification.GatePolicy.md#/functions/DraftFor/verify/1/row/2)
- `Draft.SampleWithoutRow -> Draft.ProofWithRow` (occurrence 1) caught by `Trulic.Verification.GatePolicy.DraftFor` ["protected inputs stay out of draft rows", row 3](Trulic.Verification.GatePolicy.md#/functions/DraftFor/verify/1/row/3)
- `if (!witness) { … } -> (removed)` (occurrence 1) caught by `Trulic.Verification.GatePolicy.DraftFor` ["protected inputs stay out of draft rows", row 6](Trulic.Verification.GatePolicy.md#/functions/DraftFor/verify/1/row/6)
- `!witness -> witness` (occurrence 1) caught by `Trulic.Verification.GatePolicy.DraftFor` ["protected inputs stay out of draft rows", row 4](Trulic.Verification.GatePolicy.md#/functions/DraftFor/verify/1/row/4), `Trulic.Verification.GatePolicy.DraftFor` ["protected inputs stay out of draft rows", row 5](Trulic.Verification.GatePolicy.md#/functions/DraftFor/verify/1/row/5), `Trulic.Verification.GatePolicy.DraftFor` ["protected inputs stay out of draft rows", row 6](Trulic.Verification.GatePolicy.md#/functions/DraftFor/verify/1/row/6)
- `Draft.NoWitness -> Draft.Hidden` (occurrence 1) caught by `Trulic.Verification.GatePolicy.DraftFor` ["protected inputs stay out of draft rows", row 6](Trulic.Verification.GatePolicy.md#/functions/DraftFor/verify/1/row/6)
- `row ? … -> !row ? …` (occurrence 2) caught by `Trulic.Verification.GatePolicy.DraftFor` ["protected inputs stay out of draft rows", row 4](Trulic.Verification.GatePolicy.md#/functions/DraftFor/verify/1/row/4), `Trulic.Verification.GatePolicy.DraftFor` ["protected inputs stay out of draft rows", row 5](Trulic.Verification.GatePolicy.md#/functions/DraftFor/verify/1/row/5)
- `Draft.ProofWithRow -> Draft.ProofWithoutRow` (occurrence 1) caught by `Trulic.Verification.GatePolicy.DraftFor` ["protected inputs stay out of draft rows", row 4](Trulic.Verification.GatePolicy.md#/functions/DraftFor/verify/1/row/4)
- `Draft.ProofWithoutRow -> Draft.NoWitness` (occurrence 1) caught by `Trulic.Verification.GatePolicy.DraftFor` ["protected inputs stay out of draft rows", row 5](Trulic.Verification.GatePolicy.md#/functions/DraftFor/verify/1/row/5)

<a id="/declarations/function/43616e446972656374"></a>

### `private pure CanDirect`(dropped: `Boolean`, hiddenWitness: `Boolean`, hiddenRow: `Boolean`): `Boolean`

**Rule:** `dropped && !hiddenWitness && !hiddenRow`

**Verified behaviors:**

- **direction needs a visible input and edit** _[verified]_ — listed examples checked
  - <a id="/functions/CanDirect/verify/1/row/1"></a>`(dropped: true, hiddenWitness: false, hiddenRow: false)` == true _[verified]_ — returned a value
  - <a id="/functions/CanDirect/verify/1/row/2"></a>`(dropped: false, hiddenWitness: false, hiddenRow: false)` == false _[verified]_ — returned a value
  - <a id="/functions/CanDirect/verify/1/row/3"></a>`(dropped: true, hiddenWitness: true, hiddenRow: false)` == false _[verified]_ — returned a value
  - <a id="/functions/CanDirect/verify/1/row/4"></a>`(dropped: true, hiddenWitness: false, hiddenRow: true)` == false _[verified]_ — returned a value

**Evidence:** no branch outcomes to cover · CC 1

**Mutation:** 6 changes · 5 caught by examples · 1 proved equivalent

- `(dropped: Boolean, hiddenWitness: Boolean) -> (hiddenWitness: Boolean, dropped: Boolean)` (occurrence 1) caught by `Trulic.Verification.GatePolicy.CanDirect` ["direction needs a visible input and edit", row 1](Trulic.Verification.GatePolicy.md#/functions/CanDirect/verify/1/row/1)
- `&& -> ||` (occurrence 1) caught by `Trulic.Verification.GatePolicy.CanDirect` ["direction needs a visible input and edit", row 2](Trulic.Verification.GatePolicy.md#/functions/CanDirect/verify/1/row/2), `Trulic.Verification.GatePolicy.CanDirect` ["direction needs a visible input and edit", row 3](Trulic.Verification.GatePolicy.md#/functions/CanDirect/verify/1/row/3), `Trulic.Verification.GatePolicy.CanDirect` ["direction needs a visible input and edit", row 4](Trulic.Verification.GatePolicy.md#/functions/CanDirect/verify/1/row/4)
- `&& -> ||` (occurrence 2) caught by `Trulic.Verification.GatePolicy.CanDirect` ["direction needs a visible input and edit", row 2](Trulic.Verification.GatePolicy.md#/functions/CanDirect/verify/1/row/2), `Trulic.Verification.GatePolicy.CanDirect` ["direction needs a visible input and edit", row 3](Trulic.Verification.GatePolicy.md#/functions/CanDirect/verify/1/row/3)
- `!hiddenWitness -> hiddenWitness` (occurrence 1) caught by `Trulic.Verification.GatePolicy.CanDirect` ["direction needs a visible input and edit", row 1](Trulic.Verification.GatePolicy.md#/functions/CanDirect/verify/1/row/1), `Trulic.Verification.GatePolicy.CanDirect` ["direction needs a visible input and edit", row 3](Trulic.Verification.GatePolicy.md#/functions/CanDirect/verify/1/row/3)
- `!hiddenRow -> hiddenRow` (occurrence 1) caught by `Trulic.Verification.GatePolicy.CanDirect` ["direction needs a visible input and edit", row 1](Trulic.Verification.GatePolicy.md#/functions/CanDirect/verify/1/row/1), `Trulic.Verification.GatePolicy.CanDirect` ["direction needs a visible input and edit", row 4](Trulic.Verification.GatePolicy.md#/functions/CanDirect/verify/1/row/4)

## Verification work

- `Trulic.Verification.GatePolicy.BeforeMeasurement` arguments · routine check · reached the input budget. Population 16 before admission. Distinct inputs 10 of 10, checked 10, excluded 0, lost 0. Evaluator calls 10. Evaluator only. Sources Example 5, Boundary 5, Draw 2. Independent draws 1. Generator 5, seed 42.
- `Trulic.Verification.GatePolicy.Guidance` arguments · routine check · reached the input budget. Population 64 before admission. Distinct inputs 10 of 10, checked 10, excluded 0, lost 0. Evaluator calls 10. Evaluator only. Sources Example 9, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Verification.GatePolicy.DraftFor` arguments · routine check · reached the input budget. Population 16 before admission. Distinct inputs 10 of 10, checked 10, excluded 0, lost 0. Evaluator calls 10. Evaluator only. Sources Example 6, Boundary 4, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Verification.GatePolicy.BeforeUpdate` arguments · routine check · checked the full admitted domain. Population 8 before admission. Distinct inputs 8 of 8, checked 8, excluded 0, lost 0. Evaluator calls 8. Evaluator only. Sources Example 4, Enumeration 8, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Verification.GatePolicy.Unmeasured` arguments · routine check · checked the full admitted domain. Population 8 before admission. Distinct inputs 8 of 8, checked 8, excluded 0, lost 0. Evaluator calls 8. Evaluator only. Sources Example 4, Enumeration 8, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Verification.GatePolicy.CanDirect` arguments · routine check · checked the full admitted domain. Population 8 before admission. Distinct inputs 8 of 8, checked 8, excluded 0, lost 0. Evaluator calls 8. Evaluator only. Sources Example 4, Enumeration 8, Draw 1. Independent draws 1. Generator 5, seed 42.
- Exploration · questions 6, failures 0, unresolved 3.
- Inputs from the budget 54. Evaluator calls 54, emitted calls 0, reused observations 0.
- Engine agreements 0, shared defects 0, disagreements 0. Lost inputs 0.

Exploration does not prove a claim. Counts exclude fresh confirmation, reduction and draft comparisons. One input can have several sources.

<a id="/evidence"></a>

## Module evidence

**Evidence:** 44 outcomes · 44 by rows · CC 25

**Mutation:** 64 changes · 61 caught by examples · 3 proved equivalent

## Trust

No trust entries.

