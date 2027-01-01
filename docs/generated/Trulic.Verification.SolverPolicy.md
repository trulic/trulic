# Module: Trulic.Verification.SolverPolicy

[Source file](../../src/Trulic.Verification/SolverPolicy.trulic)

_Project: `src/Trulic.Verification`_

## Guarantees

- a tracked query always needs the worker · `TryInternal` · proven

## Scenarios

- recognized values and the fallback · `ConfiguredMode` · verified
- a disabled solver cannot cross-check · `EffectiveMode` · verified
- explicit limits take precedence within the ceiling · `Limit` · verified
- only plain queries can skip a worker · `TryInternal` · verified
- an unknown answer cannot contradict a model · `Compare` · verified
- an incomplete theory is distinct from an interruption · `ClassifyUnknown` · verified

**Evidence in this build** · source `24082048d634`

- **Build:** passed
- **Examples:** 35 passed ([ConfiguredMode](Trulic.Verification.SolverPolicy.md#/declarations/function/436f6e666967757265644d6f6465) 8, [EffectiveMode](Trulic.Verification.SolverPolicy.md#/declarations/function/4566666563746976654d6f6465) 6, [Limit](Trulic.Verification.SolverPolicy.md#/declarations/function/4c696d6974) 7, [TryInternal](Trulic.Verification.SolverPolicy.md#/declarations/function/547279496e7465726e616c) 6, [Compare](Trulic.Verification.SolverPolicy.md#/declarations/function/436f6d70617265) 4, [ClassifyUnknown](Trulic.Verification.SolverPolicy.md#/declarations/function/436c617373696679556e6b6e6f776e) 4)
- **Claims about all inputs:** 1 proven: [TryInternal “a tracked query always needs the worker”](Trulic.Verification.SolverPolicy.md#/functions/TryInternal/forall/1) `forall (nativeOnly, experiment, delay, observer)`
- **Outcomes:** 34 of 34 with passing evidence (34 by examples: [ConfiguredMode](Trulic.Verification.SolverPolicy.md#/declarations/function/436f6e666967757265644d6f6465) 8, [EffectiveMode](Trulic.Verification.SolverPolicy.md#/declarations/function/4566666563746976654d6f6465) 4, [Limit](Trulic.Verification.SolverPolicy.md#/declarations/function/4c696d6974) 10, [Compare](Trulic.Verification.SolverPolicy.md#/declarations/function/436f6d70617265) 4, [ClassifyUnknown](Trulic.Verification.SolverPolicy.md#/declarations/function/436c617373696679556e6b6e6f776e) 8)
- **Would we notice a change?** [46 changes](Trulic.Verification.SolverPolicy.md#/evidence) · 39 detected · 7 equivalent
- **Assumptions and limits:** none listed in the trust report

## Private

Only this module uses these declarations: another module cannot import them, and the host cannot call or name them.

<a id="/declarations/enum/4d6f6465"></a>

### `private enum Mode`

| Member | Value | Wire string |
|---|---|---|
| `Default` | 0 | `Default` |
| `Z3Only` | 1 | `Z3Only` |
| `CrossCheck` | 2 | `CrossCheck` |
| `Invalid` | 3 | `Invalid` |

<a id="/declarations/enum/436f6d70617269736f6e"></a>

### `private enum Comparison`

| Member | Value | Wire string |
|---|---|---|
| `Agreed` | 0 | `Agreed` |
| `Disagreed` | 1 | `Disagreed` |
| `Inconclusive` | 2 | `Inconclusive` |

<a id="/declarations/enum/556e6b6e6f776e526561736f6e"></a>

### `private enum UnknownReason`

| Member | Value | Wire string |
|---|---|---|
| `TimeoutInDischarge` | 0 | `TimeoutInDischarge` |
| `SolverIncomplete` | 1 | `SolverIncomplete` |

<a id="/declarations/function/436f6e666967757265644d6f6465"></a>

### `private pure ConfiguredMode`(name: `String`): [Mode](Trulic.Verification.SolverPolicy.md#/declarations/enum/4d6f6465)

**Rule:** cases of `name`

| case | result | shown by |
|---|---|---|
| `""` | `Mode.Default` | ["recognized values and the fallback", row 1](Trulic.Verification.SolverPolicy.md#/functions/ConfiguredMode/verify/1/row/1) |
| `"auto"` | `Mode.Default` | ["recognized values and the fallback", row 2](Trulic.Verification.SolverPolicy.md#/functions/ConfiguredMode/verify/1/row/2) |
| `"default"` | `Mode.Default` | ["recognized values and the fallback", row 3](Trulic.Verification.SolverPolicy.md#/functions/ConfiguredMode/verify/1/row/3) |
| `"internal"` | `Mode.Default` | ["recognized values and the fallback", row 4](Trulic.Verification.SolverPolicy.md#/functions/ConfiguredMode/verify/1/row/4) |
| `"z3"` | `Mode.Z3Only` | ["recognized values and the fallback", row 5](Trulic.Verification.SolverPolicy.md#/functions/ConfiguredMode/verify/1/row/5) |
| `"cross-check"` | `Mode.CrossCheck` | ["recognized values and the fallback", row 6](Trulic.Verification.SolverPolicy.md#/functions/ConfiguredMode/verify/1/row/6) |
| `"crosscheck"` | `Mode.CrossCheck` | ["recognized values and the fallback", row 7](Trulic.Verification.SolverPolicy.md#/functions/ConfiguredMode/verify/1/row/7) |
| `_` | `Mode.Invalid` | ["recognized values and the fallback", row 8](Trulic.Verification.SolverPolicy.md#/functions/ConfiguredMode/verify/1/row/8) |

**Verified behaviors:**

- **recognized values and the fallback** _[verified]_ — listed examples checked
  - <a id="/functions/ConfiguredMode/verify/1/row/1"></a>`""` == Mode.Default _[verified]_ — returned a value
  - <a id="/functions/ConfiguredMode/verify/1/row/2"></a>`"auto"` == Mode.Default _[verified]_ — returned a value
  - <a id="/functions/ConfiguredMode/verify/1/row/3"></a>`"default"` == Mode.Default _[verified]_ — returned a value
  - <a id="/functions/ConfiguredMode/verify/1/row/4"></a>`"internal"` == Mode.Default _[verified]_ — returned a value
  - <a id="/functions/ConfiguredMode/verify/1/row/5"></a>`"z3"` == Mode.Z3Only _[verified]_ — returned a value
  - <a id="/functions/ConfiguredMode/verify/1/row/6"></a>`"cross-check"` == Mode.CrossCheck _[verified]_ — returned a value
  - <a id="/functions/ConfiguredMode/verify/1/row/7"></a>`"crosscheck"` == Mode.CrossCheck _[verified]_ — returned a value
  - <a id="/functions/ConfiguredMode/verify/1/row/8"></a>`"unknown"` == Mode.Invalid _[verified]_ — returned a value

**Evidence:** 8 outcomes · 8 by rows · CC 8

**Mutation:** 8 changes · 8 caught by examples

- `Mode.Default -> Mode.Z3Only` (occurrence 1) caught by `Trulic.Verification.SolverPolicy.ConfiguredMode` ["recognized values and the fallback", row 1](Trulic.Verification.SolverPolicy.md#/functions/ConfiguredMode/verify/1/row/1)
- `Mode.Default -> Mode.Z3Only` (occurrence 2) caught by `Trulic.Verification.SolverPolicy.ConfiguredMode` ["recognized values and the fallback", row 2](Trulic.Verification.SolverPolicy.md#/functions/ConfiguredMode/verify/1/row/2)
- `Mode.Default -> Mode.Z3Only` (occurrence 3) caught by `Trulic.Verification.SolverPolicy.ConfiguredMode` ["recognized values and the fallback", row 3](Trulic.Verification.SolverPolicy.md#/functions/ConfiguredMode/verify/1/row/3)
- `Mode.Default -> Mode.Z3Only` (occurrence 4) caught by `Trulic.Verification.SolverPolicy.ConfiguredMode` ["recognized values and the fallback", row 4](Trulic.Verification.SolverPolicy.md#/functions/ConfiguredMode/verify/1/row/4)
- `Mode.Z3Only -> Mode.CrossCheck` (occurrence 1) caught by `Trulic.Verification.SolverPolicy.ConfiguredMode` ["recognized values and the fallback", row 5](Trulic.Verification.SolverPolicy.md#/functions/ConfiguredMode/verify/1/row/5)
- `Mode.CrossCheck -> Mode.Invalid` (occurrence 1) caught by `Trulic.Verification.SolverPolicy.ConfiguredMode` ["recognized values and the fallback", row 6](Trulic.Verification.SolverPolicy.md#/functions/ConfiguredMode/verify/1/row/6)
- `Mode.CrossCheck -> Mode.Invalid` (occurrence 2) caught by `Trulic.Verification.SolverPolicy.ConfiguredMode` ["recognized values and the fallback", row 7](Trulic.Verification.SolverPolicy.md#/functions/ConfiguredMode/verify/1/row/7)
- `Mode.Invalid -> Mode.Default` (occurrence 1) caught by `Trulic.Verification.SolverPolicy.ConfiguredMode` ["recognized values and the fallback", row 8](Trulic.Verification.SolverPolicy.md#/functions/ConfiguredMode/verify/1/row/8)

<a id="/declarations/function/4566666563746976654d6f6465"></a>

### `private pure EffectiveMode`(configured: [Mode](Trulic.Verification.SolverPolicy.md#/declarations/enum/4d6f6465), disabled: `Boolean`, crossCheck: `Boolean`): [Mode](Trulic.Verification.SolverPolicy.md#/declarations/enum/4d6f6465)

**Rule:** conditional

| when | result | shown by |
|---|---|---|
| disabled is true (`disabled`) | `Mode.Z3Only` | ["a disabled solver cannot cross-check", row 1](Trulic.Verification.SolverPolicy.md#/functions/EffectiveMode/verify/1/row/1), ["a disabled solver cannot cross-check", row 5](Trulic.Verification.SolverPolicy.md#/functions/EffectiveMode/verify/1/row/5) |
| disabled is false | `crossCheck ? Mode.CrossCheck : configured` | ["a disabled solver cannot cross-check", row 2](Trulic.Verification.SolverPolicy.md#/functions/EffectiveMode/verify/1/row/2), ["a disabled solver cannot cross-check", row 3](Trulic.Verification.SolverPolicy.md#/functions/EffectiveMode/verify/1/row/3), ["a disabled solver cannot cross-check", row 4](Trulic.Verification.SolverPolicy.md#/functions/EffectiveMode/verify/1/row/4), ["a disabled solver cannot cross-check", row 6](Trulic.Verification.SolverPolicy.md#/functions/EffectiveMode/verify/1/row/6) |

**Verified behaviors:**

- **a disabled solver cannot cross-check** _[verified]_ — listed examples checked
  - <a id="/functions/EffectiveMode/verify/1/row/1"></a>`(Mode.Default, disabled: true, crossCheck: true)` == Mode.Z3Only _[verified]_ — returned a value
  - <a id="/functions/EffectiveMode/verify/1/row/2"></a>`(Mode.Default, disabled: false, crossCheck: true)` == Mode.CrossCheck _[verified]_ — returned a value
  - <a id="/functions/EffectiveMode/verify/1/row/3"></a>`(Mode.Default, disabled: false, crossCheck: false)` == Mode.Default _[verified]_ — returned a value
  - <a id="/functions/EffectiveMode/verify/1/row/4"></a>`(Mode.Z3Only, disabled: false, crossCheck: true)` == Mode.CrossCheck _[verified]_ — returned a value
  - <a id="/functions/EffectiveMode/verify/1/row/5"></a>`(Mode.CrossCheck, disabled: true, crossCheck: false)` == Mode.Z3Only _[verified]_ — returned a value
  - <a id="/functions/EffectiveMode/verify/1/row/6"></a>`(Mode.CrossCheck, disabled: false, crossCheck: false)` == Mode.CrossCheck _[verified]_ — returned a value

**Evidence:** 4 outcomes · 4 by rows · CC 3

**Mutation:** 5 changes · 5 caught by examples

- `(disabled: Boolean, crossCheck: Boolean) -> (crossCheck: Boolean, disabled: Boolean)` (occurrence 1) caught by `Trulic.Verification.SolverPolicy.EffectiveMode` ["a disabled solver cannot cross-check", row 2](Trulic.Verification.SolverPolicy.md#/functions/EffectiveMode/verify/1/row/2), `Trulic.Verification.SolverPolicy.EffectiveMode` ["a disabled solver cannot cross-check", row 4](Trulic.Verification.SolverPolicy.md#/functions/EffectiveMode/verify/1/row/4), `Trulic.Verification.SolverPolicy.EffectiveMode` ["a disabled solver cannot cross-check", row 5](Trulic.Verification.SolverPolicy.md#/functions/EffectiveMode/verify/1/row/5)
- `disabled ? … -> !disabled ? …` (occurrence 1) caught by `Trulic.Verification.SolverPolicy.EffectiveMode` ["a disabled solver cannot cross-check", row 1](Trulic.Verification.SolverPolicy.md#/functions/EffectiveMode/verify/1/row/1), `Trulic.Verification.SolverPolicy.EffectiveMode` ["a disabled solver cannot cross-check", row 2](Trulic.Verification.SolverPolicy.md#/functions/EffectiveMode/verify/1/row/2), `Trulic.Verification.SolverPolicy.EffectiveMode` ["a disabled solver cannot cross-check", row 3](Trulic.Verification.SolverPolicy.md#/functions/EffectiveMode/verify/1/row/3), `Trulic.Verification.SolverPolicy.EffectiveMode` ["a disabled solver cannot cross-check", row 4](Trulic.Verification.SolverPolicy.md#/functions/EffectiveMode/verify/1/row/4), `Trulic.Verification.SolverPolicy.EffectiveMode` ["a disabled solver cannot cross-check", row 5](Trulic.Verification.SolverPolicy.md#/functions/EffectiveMode/verify/1/row/5), `Trulic.Verification.SolverPolicy.EffectiveMode` ["a disabled solver cannot cross-check", row 6](Trulic.Verification.SolverPolicy.md#/functions/EffectiveMode/verify/1/row/6)
- `Mode.Z3Only -> Mode.CrossCheck` (occurrence 1) caught by `Trulic.Verification.SolverPolicy.EffectiveMode` ["a disabled solver cannot cross-check", row 1](Trulic.Verification.SolverPolicy.md#/functions/EffectiveMode/verify/1/row/1), `Trulic.Verification.SolverPolicy.EffectiveMode` ["a disabled solver cannot cross-check", row 5](Trulic.Verification.SolverPolicy.md#/functions/EffectiveMode/verify/1/row/5)
- `crossCheck ? … -> !crossCheck ? …` (occurrence 1) caught by `Trulic.Verification.SolverPolicy.EffectiveMode` ["a disabled solver cannot cross-check", row 2](Trulic.Verification.SolverPolicy.md#/functions/EffectiveMode/verify/1/row/2), `Trulic.Verification.SolverPolicy.EffectiveMode` ["a disabled solver cannot cross-check", row 3](Trulic.Verification.SolverPolicy.md#/functions/EffectiveMode/verify/1/row/3), `Trulic.Verification.SolverPolicy.EffectiveMode` ["a disabled solver cannot cross-check", row 4](Trulic.Verification.SolverPolicy.md#/functions/EffectiveMode/verify/1/row/4)
- `Mode.CrossCheck -> Mode.Invalid` (occurrence 1) caught by `Trulic.Verification.SolverPolicy.EffectiveMode` ["a disabled solver cannot cross-check", row 2](Trulic.Verification.SolverPolicy.md#/functions/EffectiveMode/verify/1/row/2), `Trulic.Verification.SolverPolicy.EffectiveMode` ["a disabled solver cannot cross-check", row 4](Trulic.Verification.SolverPolicy.md#/functions/EffectiveMode/verify/1/row/4)

<a id="/declarations/function/4c696d6974"></a>

### `private pure Limit`(requested: `Integer`, configured: `Integer`, fallback: `Integer`, ceiling: `Integer`): `Integer`

**Rule:**

<details><summary>Source</summary>

```trulic
{
    let limit = requested > 0 ? requested : (configured > 0 ? configured : fallback)
    return ceiling > 0 && ceiling < limit ? ceiling : limit
}
```

</details>

**Verified behaviors:**

- **explicit limits take precedence within the ceiling** _[verified]_ — listed examples checked
  - <a id="/functions/Limit/verify/1/row/1"></a>`(requested: 1, configured: 2, fallback: 3, ceiling: 0)` == 1 _[verified]_ — returned a value
  - <a id="/functions/Limit/verify/1/row/2"></a>`(requested: 0, configured: 1, fallback: 3, ceiling: 0)` == 1 _[verified]_ — returned a value
  - <a id="/functions/Limit/verify/1/row/3"></a>`(requested: 0, configured: 0, fallback: 3, ceiling: 0)` == 3 _[verified]_ — returned a value
  - <a id="/functions/Limit/verify/1/row/4"></a>`(requested: 2, configured: 0, fallback: 3, ceiling: 1)` == 1 _[verified]_ — returned a value
  - <a id="/functions/Limit/verify/1/row/5"></a>`(requested: 0, configured: 3, fallback: 2, ceiling: 4)` == 3 _[verified]_ — returned a value
  - <a id="/functions/Limit/verify/1/row/6"></a>`(requested: 0, configured: 0, fallback: 3, ceiling: 1)` == 1 _[verified]_ — returned a value
  - `(requested: 1, configured: 0, fallback: 3, ceiling: 1)` == 1 _[verified]_ — returned a value

**Evidence:** 10 outcomes · 10 by rows · CC 5

**Mutation:** 8 changes · 7 caught by examples · 1 proved equivalent

- `(requested: Integer, configured: Integer) -> (configured: Integer, requested: Integer)` (occurrence 1) caught by `Trulic.Verification.SolverPolicy.Limit` ["explicit limits take precedence within the ceiling", row 1](Trulic.Verification.SolverPolicy.md#/functions/Limit/verify/1/row/1)
- `(configured: Integer, fallback: Integer) -> (fallback: Integer, configured: Integer)` (occurrence 1) caught by `Trulic.Verification.SolverPolicy.Limit` ["explicit limits take precedence within the ceiling", row 2](Trulic.Verification.SolverPolicy.md#/functions/Limit/verify/1/row/2), `Trulic.Verification.SolverPolicy.Limit` ["explicit limits take precedence within the ceiling", row 5](Trulic.Verification.SolverPolicy.md#/functions/Limit/verify/1/row/5)
- `(fallback: Integer, ceiling: Integer) -> (ceiling: Integer, fallback: Integer)` (occurrence 1) caught by `Trulic.Verification.SolverPolicy.Limit` ["explicit limits take precedence within the ceiling", row 3](Trulic.Verification.SolverPolicy.md#/functions/Limit/verify/1/row/3), `Trulic.Verification.SolverPolicy.Limit` ["explicit limits take precedence within the ceiling", row 4](Trulic.Verification.SolverPolicy.md#/functions/Limit/verify/1/row/4), `Trulic.Verification.SolverPolicy.Limit` ["explicit limits take precedence within the ceiling", row 5](Trulic.Verification.SolverPolicy.md#/functions/Limit/verify/1/row/5)
- `> -> >=` (occurrence 1) caught by `Trulic.Verification.SolverPolicy.Limit` ["explicit limits take precedence within the ceiling", row 2](Trulic.Verification.SolverPolicy.md#/functions/Limit/verify/1/row/2), `Trulic.Verification.SolverPolicy.Limit` ["explicit limits take precedence within the ceiling", row 3](Trulic.Verification.SolverPolicy.md#/functions/Limit/verify/1/row/3), `Trulic.Verification.SolverPolicy.Limit` ["explicit limits take precedence within the ceiling", row 5](Trulic.Verification.SolverPolicy.md#/functions/Limit/verify/1/row/5), `Trulic.Verification.SolverPolicy.Limit` ["explicit limits take precedence within the ceiling", row 6](Trulic.Verification.SolverPolicy.md#/functions/Limit/verify/1/row/6)
- `> -> >=` (occurrence 2) caught by `Trulic.Verification.SolverPolicy.Limit` ["explicit limits take precedence within the ceiling", row 3](Trulic.Verification.SolverPolicy.md#/functions/Limit/verify/1/row/3), `Trulic.Verification.SolverPolicy.Limit` ["explicit limits take precedence within the ceiling", row 6](Trulic.Verification.SolverPolicy.md#/functions/Limit/verify/1/row/6)
- `&& -> ||` (occurrence 1) caught by `Trulic.Verification.SolverPolicy.Limit` ["explicit limits take precedence within the ceiling", row 1](Trulic.Verification.SolverPolicy.md#/functions/Limit/verify/1/row/1), `Trulic.Verification.SolverPolicy.Limit` ["explicit limits take precedence within the ceiling", row 2](Trulic.Verification.SolverPolicy.md#/functions/Limit/verify/1/row/2), `Trulic.Verification.SolverPolicy.Limit` ["explicit limits take precedence within the ceiling", row 3](Trulic.Verification.SolverPolicy.md#/functions/Limit/verify/1/row/3), `Trulic.Verification.SolverPolicy.Limit` ["explicit limits take precedence within the ceiling", row 5](Trulic.Verification.SolverPolicy.md#/functions/Limit/verify/1/row/5)
- `> -> >=` (occurrence 3) caught by `Trulic.Verification.SolverPolicy.Limit` ["explicit limits take precedence within the ceiling", row 1](Trulic.Verification.SolverPolicy.md#/functions/Limit/verify/1/row/1), `Trulic.Verification.SolverPolicy.Limit` ["explicit limits take precedence within the ceiling", row 2](Trulic.Verification.SolverPolicy.md#/functions/Limit/verify/1/row/2), `Trulic.Verification.SolverPolicy.Limit` ["explicit limits take precedence within the ceiling", row 3](Trulic.Verification.SolverPolicy.md#/functions/Limit/verify/1/row/3)

<a id="/declarations/function/547279496e7465726e616c"></a>

### `private pure TryInternal`(nativeOnly: `Boolean`, tracked: `Boolean`, experiment: `Boolean`, delay: `Boolean`, observer: `Boolean`): `Boolean`

**Rule:** `!nativeOnly && !tracked && !experiment && !delay && !observer`

**Verified behaviors:**

- **only plain queries can skip a worker** _[verified]_ — listed examples checked
  - <a id="/functions/TryInternal/verify/1/row/1"></a>`(nativeOnly: false, tracked: false, experiment: false, delay: false, observer: false)` == true _[verified]_ — returned a value
  - <a id="/functions/TryInternal/verify/1/row/2"></a>`(nativeOnly: true, tracked: false, experiment: false, delay: false, observer: false)` == false _[verified]_ — returned a value
  - <a id="/functions/TryInternal/verify/1/row/3"></a>`(nativeOnly: false, tracked: true, experiment: false, delay: false, observer: false)` == false _[verified]_ — returned a value
  - <a id="/functions/TryInternal/verify/1/row/4"></a>`(nativeOnly: false, tracked: false, experiment: true, delay: false, observer: false)` == false _[verified]_ — returned a value
  - <a id="/functions/TryInternal/verify/1/row/5"></a>`(nativeOnly: false, tracked: false, experiment: false, delay: true, observer: false)` == false _[verified]_ — returned a value
  - <a id="/functions/TryInternal/verify/1/row/6"></a>`(nativeOnly: false, tracked: false, experiment: false, delay: false, observer: true)` == false _[verified]_ — returned a value

**Claims about all inputs:**

- <a id="/functions/TryInternal/forall/1"></a>**a tracked query always needs the worker** _[proven]_ — proved for every input in the stated scope; value comparisons assume applicable preconditions — `forall (nativeOnly, experiment, delay, observer)`
  - `(nativeOnly, true, experiment, delay, observer)` == false — inferred: `nativeOnly: Boolean`, `experiment: Boolean`, `delay: Boolean`, `observer: Boolean`

**Evidence:** no branch outcomes to cover · CC 1

**Mutation:** 13 changes · 9 caught by examples · 4 proved equivalent

- `&& -> ||` (occurrence 1) caught by `Trulic.Verification.SolverPolicy.TryInternal` ["only plain queries can skip a worker", row 2](Trulic.Verification.SolverPolicy.md#/functions/TryInternal/verify/1/row/2), `Trulic.Verification.SolverPolicy.TryInternal` ["only plain queries can skip a worker", row 3](Trulic.Verification.SolverPolicy.md#/functions/TryInternal/verify/1/row/3), `Trulic.Verification.SolverPolicy.TryInternal` ["only plain queries can skip a worker", row 4](Trulic.Verification.SolverPolicy.md#/functions/TryInternal/verify/1/row/4), `Trulic.Verification.SolverPolicy.TryInternal` ["only plain queries can skip a worker", row 5](Trulic.Verification.SolverPolicy.md#/functions/TryInternal/verify/1/row/5), `Trulic.Verification.SolverPolicy.TryInternal` ["only plain queries can skip a worker", row 6](Trulic.Verification.SolverPolicy.md#/functions/TryInternal/verify/1/row/6)
- `&& -> ||` (occurrence 2) caught by `Trulic.Verification.SolverPolicy.TryInternal` ["only plain queries can skip a worker", row 2](Trulic.Verification.SolverPolicy.md#/functions/TryInternal/verify/1/row/2), `Trulic.Verification.SolverPolicy.TryInternal` ["only plain queries can skip a worker", row 3](Trulic.Verification.SolverPolicy.md#/functions/TryInternal/verify/1/row/3), `Trulic.Verification.SolverPolicy.TryInternal` ["only plain queries can skip a worker", row 4](Trulic.Verification.SolverPolicy.md#/functions/TryInternal/verify/1/row/4), `Trulic.Verification.SolverPolicy.TryInternal` ["only plain queries can skip a worker", row 5](Trulic.Verification.SolverPolicy.md#/functions/TryInternal/verify/1/row/5)
- `&& -> ||` (occurrence 3) caught by `Trulic.Verification.SolverPolicy.TryInternal` ["only plain queries can skip a worker", row 2](Trulic.Verification.SolverPolicy.md#/functions/TryInternal/verify/1/row/2), `Trulic.Verification.SolverPolicy.TryInternal` ["only plain queries can skip a worker", row 3](Trulic.Verification.SolverPolicy.md#/functions/TryInternal/verify/1/row/3), `Trulic.Verification.SolverPolicy.TryInternal` ["only plain queries can skip a worker", row 4](Trulic.Verification.SolverPolicy.md#/functions/TryInternal/verify/1/row/4)
- `&& -> ||` (occurrence 4) caught by `Trulic.Verification.SolverPolicy.TryInternal` ["only plain queries can skip a worker", row 2](Trulic.Verification.SolverPolicy.md#/functions/TryInternal/verify/1/row/2), `Trulic.Verification.SolverPolicy.TryInternal` ["only plain queries can skip a worker", row 3](Trulic.Verification.SolverPolicy.md#/functions/TryInternal/verify/1/row/3)
- `!nativeOnly -> nativeOnly` (occurrence 1) caught by `Trulic.Verification.SolverPolicy.TryInternal` ["only plain queries can skip a worker", row 1](Trulic.Verification.SolverPolicy.md#/functions/TryInternal/verify/1/row/1), `Trulic.Verification.SolverPolicy.TryInternal` ["only plain queries can skip a worker", row 2](Trulic.Verification.SolverPolicy.md#/functions/TryInternal/verify/1/row/2)
- `!tracked -> tracked` (occurrence 1) caught by `Trulic.Verification.SolverPolicy.TryInternal` ["only plain queries can skip a worker", row 1](Trulic.Verification.SolverPolicy.md#/functions/TryInternal/verify/1/row/1), `Trulic.Verification.SolverPolicy.TryInternal` ["only plain queries can skip a worker", row 3](Trulic.Verification.SolverPolicy.md#/functions/TryInternal/verify/1/row/3)
- `!experiment -> experiment` (occurrence 1) caught by `Trulic.Verification.SolverPolicy.TryInternal` ["only plain queries can skip a worker", row 1](Trulic.Verification.SolverPolicy.md#/functions/TryInternal/verify/1/row/1), `Trulic.Verification.SolverPolicy.TryInternal` ["only plain queries can skip a worker", row 4](Trulic.Verification.SolverPolicy.md#/functions/TryInternal/verify/1/row/4)
- `!delay -> delay` (occurrence 1) caught by `Trulic.Verification.SolverPolicy.TryInternal` ["only plain queries can skip a worker", row 1](Trulic.Verification.SolverPolicy.md#/functions/TryInternal/verify/1/row/1), `Trulic.Verification.SolverPolicy.TryInternal` ["only plain queries can skip a worker", row 5](Trulic.Verification.SolverPolicy.md#/functions/TryInternal/verify/1/row/5)
- `!observer -> observer` (occurrence 1) caught by `Trulic.Verification.SolverPolicy.TryInternal` ["only plain queries can skip a worker", row 1](Trulic.Verification.SolverPolicy.md#/functions/TryInternal/verify/1/row/1), `Trulic.Verification.SolverPolicy.TryInternal` ["only plain queries can skip a worker", row 6](Trulic.Verification.SolverPolicy.md#/functions/TryInternal/verify/1/row/6)

<a id="/declarations/function/436f6d70617265"></a>

### `private pure Compare`(unknown: `Boolean`, same: `Boolean`): [Comparison](Trulic.Verification.SolverPolicy.md#/declarations/enum/436f6d70617269736f6e)

**Rule:** conditional

| when | result | shown by |
|---|---|---|
| unknown is true (`unknown`) | `Comparison.Inconclusive` | ["an unknown answer cannot contradict a model", row 1](Trulic.Verification.SolverPolicy.md#/functions/Compare/verify/1/row/1), ["an unknown answer cannot contradict a model", row 2](Trulic.Verification.SolverPolicy.md#/functions/Compare/verify/1/row/2) |
| unknown is false | `same ? Comparison.Agreed : Comparison.Disagreed` | ["an unknown answer cannot contradict a model", row 3](Trulic.Verification.SolverPolicy.md#/functions/Compare/verify/1/row/3), ["an unknown answer cannot contradict a model", row 4](Trulic.Verification.SolverPolicy.md#/functions/Compare/verify/1/row/4) |

**Verified behaviors:**

- **an unknown answer cannot contradict a model** _[verified]_ — listed examples checked
  - <a id="/functions/Compare/verify/1/row/1"></a>`(unknown: true, same: false)` == Comparison.Inconclusive _[verified]_ — returned a value
  - <a id="/functions/Compare/verify/1/row/2"></a>`(unknown: true, same: true)` == Comparison.Inconclusive _[verified]_ — returned a value
  - <a id="/functions/Compare/verify/1/row/3"></a>`(unknown: false, same: true)` == Comparison.Agreed _[verified]_ — returned a value
  - <a id="/functions/Compare/verify/1/row/4"></a>`(unknown: false, same: false)` == Comparison.Disagreed _[verified]_ — returned a value

**Evidence:** 4 outcomes · 4 by rows · CC 3

**Mutation:** 6 changes · 6 caught by examples

- `(unknown: Boolean, same: Boolean) -> (same: Boolean, unknown: Boolean)` (occurrence 1) caught by `Trulic.Verification.SolverPolicy.Compare` ["an unknown answer cannot contradict a model", row 1](Trulic.Verification.SolverPolicy.md#/functions/Compare/verify/1/row/1), `Trulic.Verification.SolverPolicy.Compare` ["an unknown answer cannot contradict a model", row 3](Trulic.Verification.SolverPolicy.md#/functions/Compare/verify/1/row/3)
- `unknown ? … -> !unknown ? …` (occurrence 1) caught by `Trulic.Verification.SolverPolicy.Compare` ["an unknown answer cannot contradict a model", row 1](Trulic.Verification.SolverPolicy.md#/functions/Compare/verify/1/row/1), `Trulic.Verification.SolverPolicy.Compare` ["an unknown answer cannot contradict a model", row 2](Trulic.Verification.SolverPolicy.md#/functions/Compare/verify/1/row/2), `Trulic.Verification.SolverPolicy.Compare` ["an unknown answer cannot contradict a model", row 3](Trulic.Verification.SolverPolicy.md#/functions/Compare/verify/1/row/3), `Trulic.Verification.SolverPolicy.Compare` ["an unknown answer cannot contradict a model", row 4](Trulic.Verification.SolverPolicy.md#/functions/Compare/verify/1/row/4)
- `Comparison.Inconclusive -> Comparison.Agreed` (occurrence 1) caught by `Trulic.Verification.SolverPolicy.Compare` ["an unknown answer cannot contradict a model", row 1](Trulic.Verification.SolverPolicy.md#/functions/Compare/verify/1/row/1), `Trulic.Verification.SolverPolicy.Compare` ["an unknown answer cannot contradict a model", row 2](Trulic.Verification.SolverPolicy.md#/functions/Compare/verify/1/row/2)
- `same ? … -> !same ? …` (occurrence 1) caught by `Trulic.Verification.SolverPolicy.Compare` ["an unknown answer cannot contradict a model", row 3](Trulic.Verification.SolverPolicy.md#/functions/Compare/verify/1/row/3), `Trulic.Verification.SolverPolicy.Compare` ["an unknown answer cannot contradict a model", row 4](Trulic.Verification.SolverPolicy.md#/functions/Compare/verify/1/row/4)
- `Comparison.Agreed -> Comparison.Disagreed` (occurrence 1) caught by `Trulic.Verification.SolverPolicy.Compare` ["an unknown answer cannot contradict a model", row 3](Trulic.Verification.SolverPolicy.md#/functions/Compare/verify/1/row/3)
- `Comparison.Disagreed -> Comparison.Inconclusive` (occurrence 1) caught by `Trulic.Verification.SolverPolicy.Compare` ["an unknown answer cannot contradict a model", row 4](Trulic.Verification.SolverPolicy.md#/functions/Compare/verify/1/row/4)

<a id="/declarations/function/436c617373696679556e6b6e6f776e"></a>

### `private pure ClassifyUnknown`(timeout: `Boolean`, cancelled: `Boolean`, resource: `Boolean`): [UnknownReason](Trulic.Verification.SolverPolicy.md#/declarations/enum/556e6b6e6f776e526561736f6e)

**Rule:** conditional

| when | result | shown by |
|---|---|---|
| `timeout \|\| cancelled \|\| resource` | `UnknownReason.TimeoutInDischarge` | ["an incomplete theory is distinct from an interruption", row 2](Trulic.Verification.SolverPolicy.md#/functions/ClassifyUnknown/verify/1/row/2), ["an incomplete theory is distinct from an interruption", row 3](Trulic.Verification.SolverPolicy.md#/functions/ClassifyUnknown/verify/1/row/3), ["an incomplete theory is distinct from an interruption", row 4](Trulic.Verification.SolverPolicy.md#/functions/ClassifyUnknown/verify/1/row/4) |
| _otherwise_ | `UnknownReason.SolverIncomplete` | ["an incomplete theory is distinct from an interruption", row 1](Trulic.Verification.SolverPolicy.md#/functions/ClassifyUnknown/verify/1/row/1) |

**Verified behaviors:**

- **an incomplete theory is distinct from an interruption** _[verified]_ — listed examples checked
  - <a id="/functions/ClassifyUnknown/verify/1/row/1"></a>`(timeout: false, cancelled: false, resource: false)` == UnknownReason.SolverIncomplete _[verified]_ — returned a value
  - <a id="/functions/ClassifyUnknown/verify/1/row/2"></a>`(timeout: true, cancelled: false, resource: false)` == UnknownReason.TimeoutInDischarge _[verified]_ — returned a value
  - <a id="/functions/ClassifyUnknown/verify/1/row/3"></a>`(timeout: false, cancelled: true, resource: false)` == UnknownReason.TimeoutInDischarge _[verified]_ — returned a value
  - <a id="/functions/ClassifyUnknown/verify/1/row/4"></a>`(timeout: false, cancelled: false, resource: true)` == UnknownReason.TimeoutInDischarge _[verified]_ — returned a value

**Evidence:** 8 outcomes · 8 by rows · CC 4

**Mutation:** 6 changes · 4 caught by examples · 2 proved equivalent

- `|| -> &&` (occurrence 1) caught by `Trulic.Verification.SolverPolicy.ClassifyUnknown` ["an incomplete theory is distinct from an interruption", row 2](Trulic.Verification.SolverPolicy.md#/functions/ClassifyUnknown/verify/1/row/2), `Trulic.Verification.SolverPolicy.ClassifyUnknown` ["an incomplete theory is distinct from an interruption", row 3](Trulic.Verification.SolverPolicy.md#/functions/ClassifyUnknown/verify/1/row/3), `Trulic.Verification.SolverPolicy.ClassifyUnknown` ["an incomplete theory is distinct from an interruption", row 4](Trulic.Verification.SolverPolicy.md#/functions/ClassifyUnknown/verify/1/row/4)
- `|| -> &&` (occurrence 2) caught by `Trulic.Verification.SolverPolicy.ClassifyUnknown` ["an incomplete theory is distinct from an interruption", row 2](Trulic.Verification.SolverPolicy.md#/functions/ClassifyUnknown/verify/1/row/2), `Trulic.Verification.SolverPolicy.ClassifyUnknown` ["an incomplete theory is distinct from an interruption", row 3](Trulic.Verification.SolverPolicy.md#/functions/ClassifyUnknown/verify/1/row/3)
- `UnknownReason.TimeoutInDischarge -> UnknownReason.SolverIncomplete` (occurrence 1) caught by `Trulic.Verification.SolverPolicy.ClassifyUnknown` ["an incomplete theory is distinct from an interruption", row 2](Trulic.Verification.SolverPolicy.md#/functions/ClassifyUnknown/verify/1/row/2), `Trulic.Verification.SolverPolicy.ClassifyUnknown` ["an incomplete theory is distinct from an interruption", row 3](Trulic.Verification.SolverPolicy.md#/functions/ClassifyUnknown/verify/1/row/3), `Trulic.Verification.SolverPolicy.ClassifyUnknown` ["an incomplete theory is distinct from an interruption", row 4](Trulic.Verification.SolverPolicy.md#/functions/ClassifyUnknown/verify/1/row/4)
- `UnknownReason.SolverIncomplete -> UnknownReason.TimeoutInDischarge` (occurrence 1) caught by `Trulic.Verification.SolverPolicy.ClassifyUnknown` ["an incomplete theory is distinct from an interruption", row 1](Trulic.Verification.SolverPolicy.md#/functions/ClassifyUnknown/verify/1/row/1)

## Verification work

- `Trulic.Verification.SolverPolicy.TryInternal` at 85:3 · proven. Independent check confirms the solver result on the inputs it checked. Sample attempts 200, excluded 0, lost 0. Completed checks per assertion #1 = 200. Evaluator calls 200, reused observations 0.
- `Trulic.Verification.SolverPolicy.ConfiguredMode` arguments · routine check · reached the input budget. Distinct inputs 9 of 9, checked 9, excluded 0, lost 0. Evaluator calls 9. Evaluator only. Sources Example 8, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Verification.SolverPolicy.EffectiveMode` arguments · routine check · reached the input budget. Population 16 before admission. Distinct inputs 9 of 9, checked 9, excluded 0, lost 0. Evaluator calls 9. Evaluator only. Sources Example 6, Boundary 5, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Verification.SolverPolicy.Limit` arguments · routine check · reached the input budget. Distinct inputs 9 of 9, checked 9, excluded 0, lost 0. Evaluator calls 9. Evaluator only. Sources Example 7, Boundary 1, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Verification.SolverPolicy.TryInternal` arguments · routine check · reached the input budget. Population 32 before admission. Distinct inputs 9 of 9, checked 9, excluded 0, lost 0. Evaluator calls 9. Evaluator only. Sources Example 6, Boundary 6, Draw 4. Independent draws 1. Generator 5, seed 42.
- `Trulic.Verification.SolverPolicy.TryInternal` claim at 85:3, assertion 1 bindings · proof control on prior inputs only · checked only the available bindings. Population 16 before admission. Distinct inputs 8 of 9, checked 8, excluded 0, lost 0. Evaluator calls 8. Evaluator only. Sources Example 5, Boundary 5, Draw 4. Independent draws 0. Generator 5, seed 42.
- `Trulic.Verification.SolverPolicy.Compare` arguments · routine check · checked the full admitted domain. Population 4 before admission. Distinct inputs 4 of 4, checked 4, excluded 0, lost 0. Evaluator calls 4. Evaluator only. Sources Example 4, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Verification.SolverPolicy.ClassifyUnknown` arguments · routine check · checked the full admitted domain. Population 8 before admission. Distinct inputs 8 of 8, checked 8, excluded 0, lost 0. Evaluator calls 8. Evaluator only. Sources Example 4, Enumeration 8, Draw 1. Independent draws 1. Generator 5, seed 42.
- Exploration · questions 7, failures 0, unresolved 4.
- Inputs from the budget 48. Evaluator calls 56, emitted calls 0, reused observations 0.
- Engine agreements 0, shared defects 0, disagreements 0. Lost inputs 0.
- Claim samples 1 · evaluator calls 200, reused observations 0.

Exploration does not prove a claim. Counts exclude fresh confirmation, reduction and draft comparisons. One input can have several sources.

<a id="/evidence"></a>

## Module evidence

**Evidence:** 34 outcomes · 34 by rows · CC 24

**Mutation:** 46 changes · 39 caught by examples · 7 proved equivalent

## Trust

No trust entries.

