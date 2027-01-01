# Module: Trulic.Verification.BaselinePolicy

[Source file](../../src/Trulic.Verification/BaselinePolicy.trulic)

_Project: `src/Trulic.Verification`_

## Scenarios

- only the current schema can supply evidence · `ReadSchema` · verified
- one disposition per attempt · `CheckSample` · verified
- equivalence requires the corresponding evidence · `Consistent` · verified
- partial evidence does not assert agreement · `Agreement` · verified
- agreement includes the reason the proof stopped · `SupportsAgreement` · verified
- occurrences start at one and counts start at zero · `ValidRows` · verified
- record one input per boundary attempted · `BoundariesMatch` · verified

**Evidence in this build** · source `ae7f33a8fe28`

- **Build:** passed
- **Examples:** 56 passed ([ReadSchema](Trulic.Verification.BaselinePolicy.md#/declarations/function/52656164536368656d61) 6, [CheckSample](Trulic.Verification.BaselinePolicy.md#/declarations/function/436865636b53616d706c65) 17, [Consistent](Trulic.Verification.BaselinePolicy.md#/declarations/function/436f6e73697374656e74) 11, [Agreement](Trulic.Verification.BaselinePolicy.md#/declarations/function/41677265656d656e74) 6, [SupportsAgreement](Trulic.Verification.BaselinePolicy.md#/declarations/function/537570706f72747341677265656d656e74) 6, [ValidRows](Trulic.Verification.BaselinePolicy.md#/declarations/function/56616c6964526f7773) 5, [BoundariesMatch](Trulic.Verification.BaselinePolicy.md#/declarations/function/426f756e6461726965734d61746368) 5)
- **Claims about all inputs:** none
- **Outcomes:** 36 of 36 with passing evidence (36 by examples: [ReadSchema](Trulic.Verification.BaselinePolicy.md#/declarations/function/52656164536368656d61) 7, [SampleCounts](Trulic.Verification.BaselinePolicy.md#/declarations/shape/53616d706c65436f756e7473) 24, [Consistent](Trulic.Verification.BaselinePolicy.md#/declarations/function/436f6e73697374656e74) 3, [BoundariesMatch](Trulic.Verification.BaselinePolicy.md#/declarations/function/426f756e6461726965734d61746368) 2)
- **Would we notice a change?** [110 changes](Trulic.Verification.BaselinePolicy.md#/evidence) · 106 detected · 4 equivalent
- **Assumptions and limits:** none listed in the trust report

## Private

Only this module uses these declarations: another module cannot import them, and the host cannot call or name them.

<a id="/declarations/const/43757272656e74536368656d61"></a>

### `private const CurrentSchema`

**Type:** `String`

**Value:** `"0.5"`

<a id="/declarations/enum/536368656d61"></a>

### `private enum Schema`

| Member | Value | Wire string |
|---|---|---|
| `Retired` | 0 | `Retired` |
| `Remeasure` | 1 | `Remeasure` |
| `Current` | 2 | `Current` |
| `Malformed` | 3 | `Malformed` |

<a id="/declarations/enum/4d65617375726564"></a>

### `private enum Measured`

| Member | Value | Wire string |
|---|---|---|
| `Proof` | 0 | `Proof` |
| `Exhaustion` | 1 | `Exhaustion` |
| `Survivor` | 2 | `Survivor` |
| `Other` | 3 | `Other` |

<a id="/declarations/enum/45766964656e6365"></a>

### `private enum Evidence`

| Member | Value | Wire string |
|---|---|---|
| `Proof` | 0 | `Proof` |
| `Exhaustion` | 1 | `Exhaustion` |
| `Refused` | 2 | `Refused` |
| `Other` | 3 | `Other` |

<a id="/declarations/error/496e76616c696453616d706c65"></a>

### `private error InvalidSample`

- **`Budget`**
- **`Counts`**
- **`Boundaries`**

<a id="/declarations/shape/53616d706c65436f756e7473"></a>

### `private shape SampleCounts`

| Field | Type |
|-------|------|
| `Requested` | `Integer` |
| `Attempted` | `Integer` |
| `Compared` | `Integer` |
| `Excluded` | `Integer` |
| `Lost` | `Integer` |
| `Required` | `Integer` |
| `Complete` | `Boolean` |
| `Recorded` | `Integer` |

**Invariants:**

- `Requested > 0 && Attempted >= 0 && Attempted <= Requested` rejects `InvalidSample.Budget`
- `Compared >= 0 && Excluded >= 0 && Excluded <= Attempted - Compared && Lost == Attempted - Compared - Excluded` rejects `InvalidSample.Counts`
- `Required >= 0 && BoundariesMatch(Required, Recorded, Attempted)` rejects `InvalidSample.Boundaries`
- `!Complete || Required > 0 && Attempted >= Required` rejects `InvalidSample.Boundaries`

**Creation and restoration:**

- **Creation mode:** `checked`
- **Create:** `SampleCounts.Create(...)`
- **Create:** `SampleCounts.With(...)`
- **Create:** `SampleCounts.Parse(...)` / `Input<SampleCounts>` / ordinary JSON
- **Restore:** `DomainRestorer.Restore<SampleCounts>(...)` (complete saved state passing all current checks)
- **Host choice:** Host chooses creation (`Parse`, `Input<T>`, ordinary `JsonSerializer`) for new external input, or explicit persistence restoration (`DomainRestorer.Restore<T>` / `restorer.CreateJsonOptions()`) for saved state.

**Evidence:**

- checks: 24 outcomes · 24 by rows · CC 13; mutation: 48 changes · 44 caught by examples · 4 rejected by the compiler

- `&& -> ||` (occurrence 1) caught by `Trulic.Verification.BaselinePolicy.CheckSample` ["one disposition per attempt", row 5](Trulic.Verification.BaselinePolicy.md#/functions/CheckSample/verify/1/row/5), `Trulic.Verification.BaselinePolicy.CheckSample` ["one disposition per attempt", row 6](Trulic.Verification.BaselinePolicy.md#/functions/CheckSample/verify/1/row/6), `Trulic.Verification.BaselinePolicy.CheckSample` ["one disposition per attempt", row 7](Trulic.Verification.BaselinePolicy.md#/functions/CheckSample/verify/1/row/7)
- `Requested > 0 && Attempted >= 0 && Attempted <= Requested -> Attempted <= Requested` (occurrence 1) caught by `Trulic.Verification.BaselinePolicy.CheckSample` ["one disposition per attempt", row 5](Trulic.Verification.BaselinePolicy.md#/functions/CheckSample/verify/1/row/5), `Trulic.Verification.BaselinePolicy.CheckSample` ["one disposition per attempt", row 6](Trulic.Verification.BaselinePolicy.md#/functions/CheckSample/verify/1/row/6)
- `Requested > 0 && Attempted >= 0 && Attempted <= Requested -> Requested > 0 && Attempted >= 0` (occurrence 1) caught by `Trulic.Verification.BaselinePolicy.CheckSample` ["one disposition per attempt", row 7](Trulic.Verification.BaselinePolicy.md#/functions/CheckSample/verify/1/row/7)
- `&& -> ||` (occurrence 2) caught by `Trulic.Verification.BaselinePolicy.CheckSample` ["one disposition per attempt", row 5](Trulic.Verification.BaselinePolicy.md#/functions/CheckSample/verify/1/row/5), `Trulic.Verification.BaselinePolicy.CheckSample` ["one disposition per attempt", row 6](Trulic.Verification.BaselinePolicy.md#/functions/CheckSample/verify/1/row/6)
- `Requested > 0 && Attempted >= 0 -> Attempted >= 0` (occurrence 1) caught by `Trulic.Verification.BaselinePolicy.CheckSample` ["one disposition per attempt", row 5](Trulic.Verification.BaselinePolicy.md#/functions/CheckSample/verify/1/row/5)
- `Requested > 0 && Attempted >= 0 -> Requested > 0` (occurrence 1) caught by `Trulic.Verification.BaselinePolicy.CheckSample` ["one disposition per attempt", row 6](Trulic.Verification.BaselinePolicy.md#/functions/CheckSample/verify/1/row/6)
- `> -> >=` (occurrence 1) caught by `Trulic.Verification.BaselinePolicy.CheckSample` ["one disposition per attempt", row 5](Trulic.Verification.BaselinePolicy.md#/functions/CheckSample/verify/1/row/5)
- `>= -> >` (occurrence 1) caught by `Trulic.Verification.BaselinePolicy.CheckSample` ["one disposition per attempt", row 10](Trulic.Verification.BaselinePolicy.md#/functions/CheckSample/verify/1/row/10), `Trulic.Verification.BaselinePolicy.CheckSample` ["one disposition per attempt", row 2](Trulic.Verification.BaselinePolicy.md#/functions/CheckSample/verify/1/row/2)
- `<= -> <` (occurrence 1) caught by `Trulic.Verification.BaselinePolicy.CheckSample` ["one disposition per attempt", row 1](Trulic.Verification.BaselinePolicy.md#/functions/CheckSample/verify/1/row/1), `Trulic.Verification.BaselinePolicy.CheckSample` ["one disposition per attempt", row 11](Trulic.Verification.BaselinePolicy.md#/functions/CheckSample/verify/1/row/11), `Trulic.Verification.BaselinePolicy.CheckSample` ["one disposition per attempt", row 12](Trulic.Verification.BaselinePolicy.md#/functions/CheckSample/verify/1/row/12), `Trulic.Verification.BaselinePolicy.CheckSample` ["one disposition per attempt", row 13](Trulic.Verification.BaselinePolicy.md#/functions/CheckSample/verify/1/row/13), `Trulic.Verification.BaselinePolicy.CheckSample` ["one disposition per attempt", row 14](Trulic.Verification.BaselinePolicy.md#/functions/CheckSample/verify/1/row/14), `Trulic.Verification.BaselinePolicy.CheckSample` ["one disposition per attempt", row 15](Trulic.Verification.BaselinePolicy.md#/functions/CheckSample/verify/1/row/15), `Trulic.Verification.BaselinePolicy.CheckSample` ["one disposition per attempt", row 16](Trulic.Verification.BaselinePolicy.md#/functions/CheckSample/verify/1/row/16), `Trulic.Verification.BaselinePolicy.CheckSample` ["one disposition per attempt", row 4](Trulic.Verification.BaselinePolicy.md#/functions/CheckSample/verify/1/row/4), `Trulic.Verification.BaselinePolicy.CheckSample` ["one disposition per attempt", row 8](Trulic.Verification.BaselinePolicy.md#/functions/CheckSample/verify/1/row/8), `Trulic.Verification.BaselinePolicy.CheckSample` ["one disposition per attempt", row 9](Trulic.Verification.BaselinePolicy.md#/functions/CheckSample/verify/1/row/9)
- `&& -> ||` (occurrence 3) caught by `Trulic.Verification.BaselinePolicy.CheckSample` ["one disposition per attempt", row 11](Trulic.Verification.BaselinePolicy.md#/functions/CheckSample/verify/1/row/11), `Trulic.Verification.BaselinePolicy.CheckSample` ["one disposition per attempt", row 12](Trulic.Verification.BaselinePolicy.md#/functions/CheckSample/verify/1/row/12), `Trulic.Verification.BaselinePolicy.CheckSample` ["one disposition per attempt", row 13](Trulic.Verification.BaselinePolicy.md#/functions/CheckSample/verify/1/row/13), `Trulic.Verification.BaselinePolicy.CheckSample` ["one disposition per attempt", row 8](Trulic.Verification.BaselinePolicy.md#/functions/CheckSample/verify/1/row/8), `Trulic.Verification.BaselinePolicy.CheckSample` ["one disposition per attempt", row 9](Trulic.Verification.BaselinePolicy.md#/functions/CheckSample/verify/1/row/9)
- `Compared >= 0 && Excluded >= 0 && Excluded <= Attempted - Compared && Lost == Attempted - Compared - Excluded -> Lost == Attempted - Compared - Excluded` (occurrence 1) caught by `Trulic.Verification.BaselinePolicy.CheckSample` ["one disposition per attempt", row 11](Trulic.Verification.BaselinePolicy.md#/functions/CheckSample/verify/1/row/11), `Trulic.Verification.BaselinePolicy.CheckSample` ["one disposition per attempt", row 12](Trulic.Verification.BaselinePolicy.md#/functions/CheckSample/verify/1/row/12), `Trulic.Verification.BaselinePolicy.CheckSample` ["one disposition per attempt", row 8](Trulic.Verification.BaselinePolicy.md#/functions/CheckSample/verify/1/row/8), `Trulic.Verification.BaselinePolicy.CheckSample` ["one disposition per attempt", row 9](Trulic.Verification.BaselinePolicy.md#/functions/CheckSample/verify/1/row/9)
- `Compared >= 0 && Excluded >= 0 && Excluded <= Attempted - Compared && Lost == Attempted - Compared - Excluded -> Compared >= 0 && Excluded >= 0 && Excluded <= Attempted - Compared` (occurrence 1) caught by `Trulic.Verification.BaselinePolicy.CheckSample` ["one disposition per attempt", row 13](Trulic.Verification.BaselinePolicy.md#/functions/CheckSample/verify/1/row/13)
- `&& -> ||` (occurrence 4) caught by `Trulic.Verification.BaselinePolicy.CheckSample` ["one disposition per attempt", row 11](Trulic.Verification.BaselinePolicy.md#/functions/CheckSample/verify/1/row/11), `Trulic.Verification.BaselinePolicy.CheckSample` ["one disposition per attempt", row 12](Trulic.Verification.BaselinePolicy.md#/functions/CheckSample/verify/1/row/12), `Trulic.Verification.BaselinePolicy.CheckSample` ["one disposition per attempt", row 8](Trulic.Verification.BaselinePolicy.md#/functions/CheckSample/verify/1/row/8), `Trulic.Verification.BaselinePolicy.CheckSample` ["one disposition per attempt", row 9](Trulic.Verification.BaselinePolicy.md#/functions/CheckSample/verify/1/row/9)
- `Compared >= 0 && Excluded >= 0 && Excluded <= Attempted - Compared -> Excluded <= Attempted - Compared` (occurrence 1) caught by `Trulic.Verification.BaselinePolicy.CheckSample` ["one disposition per attempt", row 11](Trulic.Verification.BaselinePolicy.md#/functions/CheckSample/verify/1/row/11), `Trulic.Verification.BaselinePolicy.CheckSample` ["one disposition per attempt", row 8](Trulic.Verification.BaselinePolicy.md#/functions/CheckSample/verify/1/row/8)
- `Compared >= 0 && Excluded >= 0 && Excluded <= Attempted - Compared -> Compared >= 0 && Excluded >= 0` (occurrence 1) caught by `Trulic.Verification.BaselinePolicy.CheckSample` ["one disposition per attempt", row 12](Trulic.Verification.BaselinePolicy.md#/functions/CheckSample/verify/1/row/12), `Trulic.Verification.BaselinePolicy.CheckSample` ["one disposition per attempt", row 9](Trulic.Verification.BaselinePolicy.md#/functions/CheckSample/verify/1/row/9)
- `&& -> ||` (occurrence 5) caught by `Trulic.Verification.BaselinePolicy.CheckSample` ["one disposition per attempt", row 11](Trulic.Verification.BaselinePolicy.md#/functions/CheckSample/verify/1/row/11), `Trulic.Verification.BaselinePolicy.CheckSample` ["one disposition per attempt", row 8](Trulic.Verification.BaselinePolicy.md#/functions/CheckSample/verify/1/row/8)
- `Compared >= 0 && Excluded >= 0 -> Excluded >= 0` (occurrence 1) caught by `Trulic.Verification.BaselinePolicy.CheckSample` ["one disposition per attempt", row 8](Trulic.Verification.BaselinePolicy.md#/functions/CheckSample/verify/1/row/8)
- `Compared >= 0 && Excluded >= 0 -> Compared >= 0` (occurrence 1) caught by `Trulic.Verification.BaselinePolicy.CheckSample` ["one disposition per attempt", row 11](Trulic.Verification.BaselinePolicy.md#/functions/CheckSample/verify/1/row/11)
- `>= -> >` (occurrence 2) caught by `Trulic.Verification.BaselinePolicy.CheckSample` ["one disposition per attempt", row 2](Trulic.Verification.BaselinePolicy.md#/functions/CheckSample/verify/1/row/2), `Trulic.Verification.BaselinePolicy.CheckSample` ["one disposition per attempt", row 4](Trulic.Verification.BaselinePolicy.md#/functions/CheckSample/verify/1/row/4)
- `>= -> >` (occurrence 3) caught by `Trulic.Verification.BaselinePolicy.CheckSample` ["one disposition per attempt", row 14](Trulic.Verification.BaselinePolicy.md#/functions/CheckSample/verify/1/row/14), `Trulic.Verification.BaselinePolicy.CheckSample` ["one disposition per attempt", row 15](Trulic.Verification.BaselinePolicy.md#/functions/CheckSample/verify/1/row/15), `Trulic.Verification.BaselinePolicy.CheckSample` ["one disposition per attempt", row 16](Trulic.Verification.BaselinePolicy.md#/functions/CheckSample/verify/1/row/16), `Trulic.Verification.BaselinePolicy.CheckSample` ["one disposition per attempt", row 17](Trulic.Verification.BaselinePolicy.md#/functions/CheckSample/verify/1/row/17), `Trulic.Verification.BaselinePolicy.CheckSample` ["one disposition per attempt", row 2](Trulic.Verification.BaselinePolicy.md#/functions/CheckSample/verify/1/row/2), `Trulic.Verification.BaselinePolicy.CheckSample` ["one disposition per attempt", row 3](Trulic.Verification.BaselinePolicy.md#/functions/CheckSample/verify/1/row/3)
- `<= -> <` (occurrence 2) caught by `Trulic.Verification.BaselinePolicy.CheckSample` ["one disposition per attempt", row 14](Trulic.Verification.BaselinePolicy.md#/functions/CheckSample/verify/1/row/14), `Trulic.Verification.BaselinePolicy.CheckSample` ["one disposition per attempt", row 15](Trulic.Verification.BaselinePolicy.md#/functions/CheckSample/verify/1/row/15), `Trulic.Verification.BaselinePolicy.CheckSample` ["one disposition per attempt", row 16](Trulic.Verification.BaselinePolicy.md#/functions/CheckSample/verify/1/row/16), `Trulic.Verification.BaselinePolicy.CheckSample` ["one disposition per attempt", row 17](Trulic.Verification.BaselinePolicy.md#/functions/CheckSample/verify/1/row/17), `Trulic.Verification.BaselinePolicy.CheckSample` ["one disposition per attempt", row 2](Trulic.Verification.BaselinePolicy.md#/functions/CheckSample/verify/1/row/2), `Trulic.Verification.BaselinePolicy.CheckSample` ["one disposition per attempt", row 3](Trulic.Verification.BaselinePolicy.md#/functions/CheckSample/verify/1/row/3), `Trulic.Verification.BaselinePolicy.CheckSample` ["one disposition per attempt", row 4](Trulic.Verification.BaselinePolicy.md#/functions/CheckSample/verify/1/row/4)
- `- -> +` (occurrence 1) caught by `Trulic.Verification.BaselinePolicy.CheckSample` ["one disposition per attempt", row 12](Trulic.Verification.BaselinePolicy.md#/functions/CheckSample/verify/1/row/12), `Trulic.Verification.BaselinePolicy.CheckSample` ["one disposition per attempt", row 9](Trulic.Verification.BaselinePolicy.md#/functions/CheckSample/verify/1/row/9)
- `== -> !=` (occurrence 1) caught by `Trulic.Verification.BaselinePolicy.CheckSample` ["one disposition per attempt", row 1](Trulic.Verification.BaselinePolicy.md#/functions/CheckSample/verify/1/row/1), `Trulic.Verification.BaselinePolicy.CheckSample` ["one disposition per attempt", row 13](Trulic.Verification.BaselinePolicy.md#/functions/CheckSample/verify/1/row/13), `Trulic.Verification.BaselinePolicy.CheckSample` ["one disposition per attempt", row 14](Trulic.Verification.BaselinePolicy.md#/functions/CheckSample/verify/1/row/14), `Trulic.Verification.BaselinePolicy.CheckSample` ["one disposition per attempt", row 15](Trulic.Verification.BaselinePolicy.md#/functions/CheckSample/verify/1/row/15), `Trulic.Verification.BaselinePolicy.CheckSample` ["one disposition per attempt", row 16](Trulic.Verification.BaselinePolicy.md#/functions/CheckSample/verify/1/row/16), `Trulic.Verification.BaselinePolicy.CheckSample` ["one disposition per attempt", row 17](Trulic.Verification.BaselinePolicy.md#/functions/CheckSample/verify/1/row/17), `Trulic.Verification.BaselinePolicy.CheckSample` ["one disposition per attempt", row 2](Trulic.Verification.BaselinePolicy.md#/functions/CheckSample/verify/1/row/2), `Trulic.Verification.BaselinePolicy.CheckSample` ["one disposition per attempt", row 3](Trulic.Verification.BaselinePolicy.md#/functions/CheckSample/verify/1/row/3), `Trulic.Verification.BaselinePolicy.CheckSample` ["one disposition per attempt", row 4](Trulic.Verification.BaselinePolicy.md#/functions/CheckSample/verify/1/row/4)
- `- -> +` (occurrence 2) caught by `Trulic.Verification.BaselinePolicy.CheckSample` ["one disposition per attempt", row 1](Trulic.Verification.BaselinePolicy.md#/functions/CheckSample/verify/1/row/1), `Trulic.Verification.BaselinePolicy.CheckSample` ["one disposition per attempt", row 4](Trulic.Verification.BaselinePolicy.md#/functions/CheckSample/verify/1/row/4)
- `- -> +` (occurrence 3) caught by `Trulic.Verification.BaselinePolicy.CheckSample` ["one disposition per attempt", row 1](Trulic.Verification.BaselinePolicy.md#/functions/CheckSample/verify/1/row/1), `Trulic.Verification.BaselinePolicy.CheckSample` ["one disposition per attempt", row 14](Trulic.Verification.BaselinePolicy.md#/functions/CheckSample/verify/1/row/14), `Trulic.Verification.BaselinePolicy.CheckSample` ["one disposition per attempt", row 15](Trulic.Verification.BaselinePolicy.md#/functions/CheckSample/verify/1/row/15), `Trulic.Verification.BaselinePolicy.CheckSample` ["one disposition per attempt", row 16](Trulic.Verification.BaselinePolicy.md#/functions/CheckSample/verify/1/row/16), `Trulic.Verification.BaselinePolicy.CheckSample` ["one disposition per attempt", row 17](Trulic.Verification.BaselinePolicy.md#/functions/CheckSample/verify/1/row/17), `Trulic.Verification.BaselinePolicy.CheckSample` ["one disposition per attempt", row 3](Trulic.Verification.BaselinePolicy.md#/functions/CheckSample/verify/1/row/3)
- `&& -> ||` (occurrence 6) caught by `Trulic.Verification.BaselinePolicy.CheckSample` ["one disposition per attempt", row 14](Trulic.Verification.BaselinePolicy.md#/functions/CheckSample/verify/1/row/14), `Trulic.Verification.BaselinePolicy.CheckSample` ["one disposition per attempt", row 15](Trulic.Verification.BaselinePolicy.md#/functions/CheckSample/verify/1/row/15)
- `Required >= 0 && BoundariesMatch(Required, Recorded, Attempted) -> BoundariesMatch(Required, Recorded, Attempted)` (occurrence 1) caught by `Trulic.Verification.BaselinePolicy.CheckSample` ["one disposition per attempt", row 14](Trulic.Verification.BaselinePolicy.md#/functions/CheckSample/verify/1/row/14)
- `Required >= 0 && BoundariesMatch(Required, Recorded, Attempted) -> Required >= 0` (occurrence 1) caught by `Trulic.Verification.BaselinePolicy.CheckSample` ["one disposition per attempt", row 15](Trulic.Verification.BaselinePolicy.md#/functions/CheckSample/verify/1/row/15)
- `>= -> >` (occurrence 4) caught by `Trulic.Verification.BaselinePolicy.CheckSample` ["one disposition per attempt", row 2](Trulic.Verification.BaselinePolicy.md#/functions/CheckSample/verify/1/row/2)
- `BoundariesMatch(Required, Recorded, Attempted) -> BoundariesMatch(Recorded, Required, Attempted)` (occurrence 1) caught by `Trulic.Verification.BaselinePolicy.CheckSample` ["one disposition per attempt", row 3](Trulic.Verification.BaselinePolicy.md#/functions/CheckSample/verify/1/row/3)
- `BoundariesMatch(Required, Recorded, Attempted) -> BoundariesMatch(Required, Attempted, Recorded)` (occurrence 1) caught by `Trulic.Verification.BaselinePolicy.CheckSample` ["one disposition per attempt", row 1](Trulic.Verification.BaselinePolicy.md#/functions/CheckSample/verify/1/row/1)
- `InvalidSample.Boundaries -> InvalidSample.Budget` (occurrence 1) caught by `Trulic.Verification.BaselinePolicy.CheckSample` ["one disposition per attempt", row 14](Trulic.Verification.BaselinePolicy.md#/functions/CheckSample/verify/1/row/14), `Trulic.Verification.BaselinePolicy.CheckSample` ["one disposition per attempt", row 15](Trulic.Verification.BaselinePolicy.md#/functions/CheckSample/verify/1/row/15)
- `InvalidSample.Boundaries -> InvalidSample.Counts` (occurrence 1) caught by `Trulic.Verification.BaselinePolicy.CheckSample` ["one disposition per attempt", row 14](Trulic.Verification.BaselinePolicy.md#/functions/CheckSample/verify/1/row/14), `Trulic.Verification.BaselinePolicy.CheckSample` ["one disposition per attempt", row 15](Trulic.Verification.BaselinePolicy.md#/functions/CheckSample/verify/1/row/15)
- `|| -> &&` (occurrence 1) caught by `Trulic.Verification.BaselinePolicy.CheckSample` ["one disposition per attempt", row 1](Trulic.Verification.BaselinePolicy.md#/functions/CheckSample/verify/1/row/1), `Trulic.Verification.BaselinePolicy.CheckSample` ["one disposition per attempt", row 2](Trulic.Verification.BaselinePolicy.md#/functions/CheckSample/verify/1/row/2), `Trulic.Verification.BaselinePolicy.CheckSample` ["one disposition per attempt", row 3](Trulic.Verification.BaselinePolicy.md#/functions/CheckSample/verify/1/row/3), `Trulic.Verification.BaselinePolicy.CheckSample` ["one disposition per attempt", row 4](Trulic.Verification.BaselinePolicy.md#/functions/CheckSample/verify/1/row/4)
- `!Complete || Required > 0 && Attempted >= Required -> Required > 0 && Attempted >= Required` (occurrence 1) caught by `Trulic.Verification.BaselinePolicy.CheckSample` ["one disposition per attempt", row 2](Trulic.Verification.BaselinePolicy.md#/functions/CheckSample/verify/1/row/2), `Trulic.Verification.BaselinePolicy.CheckSample` ["one disposition per attempt", row 3](Trulic.Verification.BaselinePolicy.md#/functions/CheckSample/verify/1/row/3)
- `!Complete || Required > 0 && Attempted >= Required -> !Complete` (occurrence 1) caught by `Trulic.Verification.BaselinePolicy.CheckSample` ["one disposition per attempt", row 1](Trulic.Verification.BaselinePolicy.md#/functions/CheckSample/verify/1/row/1), `Trulic.Verification.BaselinePolicy.CheckSample` ["one disposition per attempt", row 4](Trulic.Verification.BaselinePolicy.md#/functions/CheckSample/verify/1/row/4)
- `!Complete -> Complete` (occurrence 1) caught by `Trulic.Verification.BaselinePolicy.CheckSample` ["one disposition per attempt", row 16](Trulic.Verification.BaselinePolicy.md#/functions/CheckSample/verify/1/row/16), `Trulic.Verification.BaselinePolicy.CheckSample` ["one disposition per attempt", row 17](Trulic.Verification.BaselinePolicy.md#/functions/CheckSample/verify/1/row/17), `Trulic.Verification.BaselinePolicy.CheckSample` ["one disposition per attempt", row 2](Trulic.Verification.BaselinePolicy.md#/functions/CheckSample/verify/1/row/2), `Trulic.Verification.BaselinePolicy.CheckSample` ["one disposition per attempt", row 3](Trulic.Verification.BaselinePolicy.md#/functions/CheckSample/verify/1/row/3)
- `&& -> ||` (occurrence 7) caught by `Trulic.Verification.BaselinePolicy.CheckSample` ["one disposition per attempt", row 16](Trulic.Verification.BaselinePolicy.md#/functions/CheckSample/verify/1/row/16), `Trulic.Verification.BaselinePolicy.CheckSample` ["one disposition per attempt", row 17](Trulic.Verification.BaselinePolicy.md#/functions/CheckSample/verify/1/row/17)
- `Required > 0 && Attempted >= Required -> Attempted >= Required` (occurrence 1) caught by `Trulic.Verification.BaselinePolicy.CheckSample` ["one disposition per attempt", row 16](Trulic.Verification.BaselinePolicy.md#/functions/CheckSample/verify/1/row/16)
- `Required > 0 && Attempted >= Required -> Required > 0` (occurrence 1) caught by `Trulic.Verification.BaselinePolicy.CheckSample` ["one disposition per attempt", row 17](Trulic.Verification.BaselinePolicy.md#/functions/CheckSample/verify/1/row/17)
- `> -> >=` (occurrence 2) caught by `Trulic.Verification.BaselinePolicy.CheckSample` ["one disposition per attempt", row 16](Trulic.Verification.BaselinePolicy.md#/functions/CheckSample/verify/1/row/16)
- `>= -> >` (occurrence 5) caught by `Trulic.Verification.BaselinePolicy.CheckSample` ["one disposition per attempt", row 4](Trulic.Verification.BaselinePolicy.md#/functions/CheckSample/verify/1/row/4)
- `InvalidSample.Boundaries -> InvalidSample.Budget` (occurrence 2) caught by `Trulic.Verification.BaselinePolicy.CheckSample` ["one disposition per attempt", row 16](Trulic.Verification.BaselinePolicy.md#/functions/CheckSample/verify/1/row/16), `Trulic.Verification.BaselinePolicy.CheckSample` ["one disposition per attempt", row 17](Trulic.Verification.BaselinePolicy.md#/functions/CheckSample/verify/1/row/17)
- `InvalidSample.Boundaries -> InvalidSample.Counts` (occurrence 2) caught by `Trulic.Verification.BaselinePolicy.CheckSample` ["one disposition per attempt", row 16](Trulic.Verification.BaselinePolicy.md#/functions/CheckSample/verify/1/row/16), `Trulic.Verification.BaselinePolicy.CheckSample` ["one disposition per attempt", row 17](Trulic.Verification.BaselinePolicy.md#/functions/CheckSample/verify/1/row/17)

<a id="/declarations/function/52656164536368656d61"></a>

### `private pure ReadSchema`(version: `String`): [Schema](Trulic.Verification.BaselinePolicy.md#/declarations/enum/536368656d61)

**Rule:** cases of `version`

| case | result | shown by |
|---|---|---|
| `"0.1"` | `Schema.Retired` | ["only the current schema can supply evidence", row 1](Trulic.Verification.BaselinePolicy.md#/functions/ReadSchema/verify/1/row/1) |
| `"0.2"` | `Schema.Retired` | ["only the current schema can supply evidence", row 2](Trulic.Verification.BaselinePolicy.md#/functions/ReadSchema/verify/1/row/2) |
| `"0.3"` | `Schema.Retired` | ["only the current schema can supply evidence", row 3](Trulic.Verification.BaselinePolicy.md#/functions/ReadSchema/verify/1/row/3) |
| `"0.4"` | `Schema.Remeasure` | ["only the current schema can supply evidence", row 4](Trulic.Verification.BaselinePolicy.md#/functions/ReadSchema/verify/1/row/4) |
| `_` | `version == CurrentSchema ? Schema.Current : Schema.Malformed` | ["only the current schema can supply evidence", row 5](Trulic.Verification.BaselinePolicy.md#/functions/ReadSchema/verify/1/row/5), ["only the current schema can supply evidence", row 6](Trulic.Verification.BaselinePolicy.md#/functions/ReadSchema/verify/1/row/6) |

**Reads constants:** [Trulic.Verification.BaselinePolicy.CurrentSchema](Trulic.Verification.BaselinePolicy.md#/declarations/const/43757272656e74536368656d61) = `"0.5"`

**Verified behaviors:**

- **only the current schema can supply evidence** _[verified]_ — listed examples checked
  - <a id="/functions/ReadSchema/verify/1/row/1"></a>`"0.1"` == Schema.Retired _[verified]_ — returned a value
  - <a id="/functions/ReadSchema/verify/1/row/2"></a>`"0.2"` == Schema.Retired _[verified]_ — returned a value
  - <a id="/functions/ReadSchema/verify/1/row/3"></a>`"0.3"` == Schema.Retired _[verified]_ — returned a value
  - <a id="/functions/ReadSchema/verify/1/row/4"></a>`"0.4"` == Schema.Remeasure _[verified]_ — returned a value
  - <a id="/functions/ReadSchema/verify/1/row/5"></a>`"0.5"` == Schema.Current _[verified]_ — returned a value
  - <a id="/functions/ReadSchema/verify/1/row/6"></a>`"0.6"` == Schema.Malformed _[verified]_ — returned a value

**Evidence:** 7 outcomes · 7 by rows · CC 6

**Mutation:** 7 changes · 7 caught by examples

- `Schema.Retired -> Schema.Remeasure` (occurrence 1) caught by `Trulic.Verification.BaselinePolicy.ReadSchema` ["only the current schema can supply evidence", row 1](Trulic.Verification.BaselinePolicy.md#/functions/ReadSchema/verify/1/row/1)
- `Schema.Retired -> Schema.Remeasure` (occurrence 2) caught by `Trulic.Verification.BaselinePolicy.ReadSchema` ["only the current schema can supply evidence", row 2](Trulic.Verification.BaselinePolicy.md#/functions/ReadSchema/verify/1/row/2)
- `Schema.Retired -> Schema.Remeasure` (occurrence 3) caught by `Trulic.Verification.BaselinePolicy.ReadSchema` ["only the current schema can supply evidence", row 3](Trulic.Verification.BaselinePolicy.md#/functions/ReadSchema/verify/1/row/3)
- `Schema.Remeasure -> Schema.Current` (occurrence 1) caught by `Trulic.Verification.BaselinePolicy.ReadSchema` ["only the current schema can supply evidence", row 4](Trulic.Verification.BaselinePolicy.md#/functions/ReadSchema/verify/1/row/4)
- `== -> !=` (occurrence 1) caught by `Trulic.Verification.BaselinePolicy.ReadSchema` ["only the current schema can supply evidence", row 5](Trulic.Verification.BaselinePolicy.md#/functions/ReadSchema/verify/1/row/5), `Trulic.Verification.BaselinePolicy.ReadSchema` ["only the current schema can supply evidence", row 6](Trulic.Verification.BaselinePolicy.md#/functions/ReadSchema/verify/1/row/6)
- `Schema.Current -> Schema.Malformed` (occurrence 1) caught by `Trulic.Verification.BaselinePolicy.ReadSchema` ["only the current schema can supply evidence", row 5](Trulic.Verification.BaselinePolicy.md#/functions/ReadSchema/verify/1/row/5)
- `Schema.Malformed -> Schema.Retired` (occurrence 1) caught by `Trulic.Verification.BaselinePolicy.ReadSchema` ["only the current schema can supply evidence", row 6](Trulic.Verification.BaselinePolicy.md#/functions/ReadSchema/verify/1/row/6)

<a id="/declarations/function/436865636b53616d706c65"></a>

### `private pure CheckSample`(requested: `Integer`, attempted: `Integer`, compared: `Integer`, excluded: `Integer`, lost: `Integer`, required: `Integer`, complete: `Boolean`, recorded: `Integer`): [SampleCounts](Trulic.Verification.BaselinePolicy.md#/declarations/shape/53616d706c65436f756e7473)

**Rejects:** [InvalidSample](Trulic.Verification.BaselinePolicy.md#/declarations/error/496e76616c696453616d706c65)

**Rule:**

```trulic
SampleCounts {
    Requested: requested
    Attempted: attempted
    Compared: compared
    Excluded: excluded
    Lost: lost
    Required: required
    Complete: complete
    Recorded: recorded
}
```

**Verified behaviors:**

- **one disposition per attempt** _[verified]_ — listed examples checked
  - <a id="/functions/CheckSample/verify/1/row/1"></a>`(requested: 6, attempted: 6, compared: 3, excluded: 2, lost: 1, required: 2, complete: true, recorded: 2)` is { Excluded: 2 } _[verified]_ — returned a value
    - checks `result.Excluded`
  - <a id="/functions/CheckSample/verify/1/row/2"></a>`(requested: 1, attempted: 0, compared: 0, excluded: 0, lost: 0, required: 0, complete: false, recorded: 0)` is { Attempted: 0 } _[verified]_ — returned a value
    - checks `result.Attempted`
  - <a id="/functions/CheckSample/verify/1/row/3"></a>`(requested: 2, attempted: 1, compared: 1, excluded: 0, lost: 0, required: 2, complete: false, recorded: 1)` is { Recorded: 1 } _[verified]_ — returned a value
    - checks `result.Recorded`
  - <a id="/functions/CheckSample/verify/1/row/4"></a>`(requested: 1, attempted: 1, compared: 0, excluded: 1, lost: 0, required: 1, complete: true, recorded: 1)` is { Complete: true } _[verified]_ — returned a value
    - checks `result.Complete`
  - <a id="/functions/CheckSample/verify/1/row/5"></a>`(requested: 0, attempted: 0, compared: 0, excluded: 0, lost: 0, required: 0, complete: false, recorded: 0)` rejects InvalidSample.Budget _[verified]_ — rejected
  - <a id="/functions/CheckSample/verify/1/row/6"></a>`(requested: 1, attempted: -1, compared: 0, excluded: 0, lost: 0, required: 0, complete: false, recorded: 0)` rejects InvalidSample.Budget _[verified]_ — rejected
  - <a id="/functions/CheckSample/verify/1/row/7"></a>`(requested: 1, attempted: 2, compared: 2, excluded: 0, lost: 0, required: 0, complete: false, recorded: 0)` rejects InvalidSample.Budget _[verified]_ — rejected
  - <a id="/functions/CheckSample/verify/1/row/8"></a>`(requested: 1, attempted: 1, compared: -1, excluded: 1, lost: 1, required: 0, complete: false, recorded: 0)` rejects InvalidSample.Counts _[verified]_ — rejected
  - <a id="/functions/CheckSample/verify/1/row/9"></a>`(requested: 1, attempted: 1, compared: 2, excluded: 0, lost: -1, required: 0, complete: false, recorded: 0)` rejects InvalidSample.Counts _[verified]_ — rejected
  - <a id="/functions/CheckSample/verify/1/row/10"></a>`(requested: 1, attempted: 0, compared: 0, excluded: -1, lost: 0, required: -1, complete: false, recorded: -2)` rejects InvalidSample.Counts _[verified]_ — rejected
  - <a id="/functions/CheckSample/verify/1/row/11"></a>`(requested: 1, attempted: 1, compared: 1, excluded: -1, lost: 1, required: 0, complete: false, recorded: 0)` rejects InvalidSample.Counts _[verified]_ — rejected
  - <a id="/functions/CheckSample/verify/1/row/12"></a>`(requested: 1, attempted: 1, compared: 1, excluded: 1, lost: -1, required: 0, complete: false, recorded: 0)` rejects InvalidSample.Counts _[verified]_ — rejected
  - <a id="/functions/CheckSample/verify/1/row/13"></a>`(requested: 1, attempted: 1, compared: 0, excluded: 0, lost: 0, required: 0, complete: false, recorded: 0)` rejects InvalidSample.Counts _[verified]_ — rejected
  - <a id="/functions/CheckSample/verify/1/row/14"></a>`(requested: 1, attempted: 1, compared: 1, excluded: 0, lost: 0, required: -1, complete: false, recorded: -1)` rejects InvalidSample.Boundaries _[verified]_ — rejected
  - <a id="/functions/CheckSample/verify/1/row/15"></a>`(requested: 1, attempted: 1, compared: 1, excluded: 0, lost: 0, required: 1, complete: true, recorded: 0)` rejects InvalidSample.Boundaries _[verified]_ — rejected
  - <a id="/functions/CheckSample/verify/1/row/16"></a>`(requested: 1, attempted: 1, compared: 1, excluded: 0, lost: 0, required: 0, complete: true, recorded: 0)` rejects InvalidSample.Boundaries _[verified]_ — rejected
  - <a id="/functions/CheckSample/verify/1/row/17"></a>`(requested: 2, attempted: 1, compared: 1, excluded: 0, lost: 0, required: 2, complete: true, recorded: 1)` rejects InvalidSample.Boundaries _[verified]_ — rejected

**Evidence:** no branch outcomes to cover · CC 1

**Mutation:** 5 changes · 5 caught by examples

- `(requested: Integer, attempted: Integer) -> (attempted: Integer, requested: Integer)` (occurrence 1) caught by `Trulic.Verification.BaselinePolicy.CheckSample` ["one disposition per attempt", row 10](Trulic.Verification.BaselinePolicy.md#/functions/CheckSample/verify/1/row/10), `Trulic.Verification.BaselinePolicy.CheckSample` ["one disposition per attempt", row 17](Trulic.Verification.BaselinePolicy.md#/functions/CheckSample/verify/1/row/17), `Trulic.Verification.BaselinePolicy.CheckSample` ["one disposition per attempt", row 2](Trulic.Verification.BaselinePolicy.md#/functions/CheckSample/verify/1/row/2), `Trulic.Verification.BaselinePolicy.CheckSample` ["one disposition per attempt", row 3](Trulic.Verification.BaselinePolicy.md#/functions/CheckSample/verify/1/row/3), `Trulic.Verification.BaselinePolicy.CheckSample` ["one disposition per attempt", row 7](Trulic.Verification.BaselinePolicy.md#/functions/CheckSample/verify/1/row/7)
- `(attempted: Integer, compared: Integer) -> (compared: Integer, attempted: Integer)` (occurrence 1) caught by `Trulic.Verification.BaselinePolicy.CheckSample` ["one disposition per attempt", row 1](Trulic.Verification.BaselinePolicy.md#/functions/CheckSample/verify/1/row/1), `Trulic.Verification.BaselinePolicy.CheckSample` ["one disposition per attempt", row 4](Trulic.Verification.BaselinePolicy.md#/functions/CheckSample/verify/1/row/4), `Trulic.Verification.BaselinePolicy.CheckSample` ["one disposition per attempt", row 6](Trulic.Verification.BaselinePolicy.md#/functions/CheckSample/verify/1/row/6), `Trulic.Verification.BaselinePolicy.CheckSample` ["one disposition per attempt", row 8](Trulic.Verification.BaselinePolicy.md#/functions/CheckSample/verify/1/row/8), `Trulic.Verification.BaselinePolicy.CheckSample` ["one disposition per attempt", row 9](Trulic.Verification.BaselinePolicy.md#/functions/CheckSample/verify/1/row/9)
- `(compared: Integer, excluded: Integer) -> (excluded: Integer, compared: Integer)` (occurrence 1) caught by `Trulic.Verification.BaselinePolicy.CheckSample` ["one disposition per attempt", row 1](Trulic.Verification.BaselinePolicy.md#/functions/CheckSample/verify/1/row/1)
- `(excluded: Integer, lost: Integer) -> (lost: Integer, excluded: Integer)` (occurrence 1) caught by `Trulic.Verification.BaselinePolicy.CheckSample` ["one disposition per attempt", row 1](Trulic.Verification.BaselinePolicy.md#/functions/CheckSample/verify/1/row/1)
- `(lost: Integer, required: Integer) -> (required: Integer, lost: Integer)` (occurrence 1) caught by `Trulic.Verification.BaselinePolicy.CheckSample` ["one disposition per attempt", row 1](Trulic.Verification.BaselinePolicy.md#/functions/CheckSample/verify/1/row/1), `Trulic.Verification.BaselinePolicy.CheckSample` ["one disposition per attempt", row 14](Trulic.Verification.BaselinePolicy.md#/functions/CheckSample/verify/1/row/14), `Trulic.Verification.BaselinePolicy.CheckSample` ["one disposition per attempt", row 15](Trulic.Verification.BaselinePolicy.md#/functions/CheckSample/verify/1/row/15), `Trulic.Verification.BaselinePolicy.CheckSample` ["one disposition per attempt", row 17](Trulic.Verification.BaselinePolicy.md#/functions/CheckSample/verify/1/row/17), `Trulic.Verification.BaselinePolicy.CheckSample` ["one disposition per attempt", row 3](Trulic.Verification.BaselinePolicy.md#/functions/CheckSample/verify/1/row/3), `Trulic.Verification.BaselinePolicy.CheckSample` ["one disposition per attempt", row 4](Trulic.Verification.BaselinePolicy.md#/functions/CheckSample/verify/1/row/4)

<a id="/declarations/function/436f6e73697374656e74"></a>

### `private pure Consistent`(verdict: [Measured](Trulic.Verification.BaselinePolicy.md#/declarations/enum/4d65617375726564), evidence: [Evidence](Trulic.Verification.BaselinePolicy.md#/declarations/enum/45766964656e6365), sampled: `Boolean`, proverCode: `Boolean`, cause: `Boolean`): `Boolean`

**Rule:** cases of `verdict`

| case | result | shown by |
|---|---|---|
| `Proof` | `evidence == Evidence.Proof && !proverCode` | ["equivalence requires the corresponding evidence", row 1](Trulic.Verification.BaselinePolicy.md#/functions/Consistent/verify/1/row/1), ["equivalence requires the corresponding evidence", row 2](Trulic.Verification.BaselinePolicy.md#/functions/Consistent/verify/1/row/2), ["equivalence requires the corresponding evidence", row 3](Trulic.Verification.BaselinePolicy.md#/functions/Consistent/verify/1/row/3) |
| `Exhaustion` | `evidence == Evidence.Exhaustion && !sampled && cause` | ["equivalence requires the corresponding evidence", row 4](Trulic.Verification.BaselinePolicy.md#/functions/Consistent/verify/1/row/4), ["equivalence requires the corresponding evidence", row 5](Trulic.Verification.BaselinePolicy.md#/functions/Consistent/verify/1/row/5), ["equivalence requires the corresponding evidence", row 6](Trulic.Verification.BaselinePolicy.md#/functions/Consistent/verify/1/row/6), ["equivalence requires the corresponding evidence", row 7](Trulic.Verification.BaselinePolicy.md#/functions/Consistent/verify/1/row/7) |
| `_` | `evidence != Evidence.Proof && evidence != Evidence.Exhaustion` | ["equivalence requires the corresponding evidence", row 10](Trulic.Verification.BaselinePolicy.md#/functions/Consistent/verify/1/row/10), ["equivalence requires the corresponding evidence", row 11](Trulic.Verification.BaselinePolicy.md#/functions/Consistent/verify/1/row/11), ["equivalence requires the corresponding evidence", row 8](Trulic.Verification.BaselinePolicy.md#/functions/Consistent/verify/1/row/8), ["equivalence requires the corresponding evidence", row 9](Trulic.Verification.BaselinePolicy.md#/functions/Consistent/verify/1/row/9) |

**Verified behaviors:**

- **equivalence requires the corresponding evidence** _[verified]_ — listed examples checked
  - <a id="/functions/Consistent/verify/1/row/1"></a>`(Measured.Proof, Evidence.Proof, sampled: true, proverCode: false, cause: false)` == true _[verified]_ — returned a value
  - <a id="/functions/Consistent/verify/1/row/2"></a>`(Measured.Proof, Evidence.Proof, sampled: true, proverCode: true, cause: false)` == false _[verified]_ — returned a value
  - <a id="/functions/Consistent/verify/1/row/3"></a>`(Measured.Proof, Evidence.Other, sampled: false, proverCode: false, cause: false)` == false _[verified]_ — returned a value
  - <a id="/functions/Consistent/verify/1/row/4"></a>`(Measured.Exhaustion, Evidence.Exhaustion, sampled: false, proverCode: false, cause: true)` == true _[verified]_ — returned a value
  - <a id="/functions/Consistent/verify/1/row/5"></a>`(Measured.Exhaustion, Evidence.Proof, sampled: false, proverCode: false, cause: true)` == false _[verified]_ — returned a value
  - <a id="/functions/Consistent/verify/1/row/6"></a>`(Measured.Exhaustion, Evidence.Exhaustion, sampled: true, proverCode: false, cause: true)` == false _[verified]_ — returned a value
  - <a id="/functions/Consistent/verify/1/row/7"></a>`(Measured.Exhaustion, Evidence.Exhaustion, sampled: false, proverCode: false, cause: false)` == false _[verified]_ — returned a value
  - <a id="/functions/Consistent/verify/1/row/8"></a>`(Measured.Survivor, Evidence.Refused, sampled: true, proverCode: true, cause: false)` == true _[verified]_ — returned a value
  - <a id="/functions/Consistent/verify/1/row/9"></a>`(Measured.Other, Evidence.Other, sampled: true, proverCode: true, cause: true)` == true _[verified]_ — returned a value
  - <a id="/functions/Consistent/verify/1/row/10"></a>`(Measured.Other, Evidence.Proof, sampled: false, proverCode: false, cause: true)` == false _[verified]_ — returned a value
  - <a id="/functions/Consistent/verify/1/row/11"></a>`(Measured.Other, Evidence.Exhaustion, sampled: false, proverCode: false, cause: true)` == false _[verified]_ — returned a value

**Evidence:** 3 outcomes · 3 by rows · CC 3

**Mutation:** 16 changes · 16 caught by examples

- `(sampled: Boolean, proverCode: Boolean) -> (proverCode: Boolean, sampled: Boolean)` (occurrence 1) caught by `Trulic.Verification.BaselinePolicy.Consistent` ["equivalence requires the corresponding evidence", row 1](Trulic.Verification.BaselinePolicy.md#/functions/Consistent/verify/1/row/1), `Trulic.Verification.BaselinePolicy.Consistent` ["equivalence requires the corresponding evidence", row 6](Trulic.Verification.BaselinePolicy.md#/functions/Consistent/verify/1/row/6)
- `(proverCode: Boolean, cause: Boolean) -> (cause: Boolean, proverCode: Boolean)` (occurrence 1) caught by `Trulic.Verification.BaselinePolicy.Consistent` ["equivalence requires the corresponding evidence", row 2](Trulic.Verification.BaselinePolicy.md#/functions/Consistent/verify/1/row/2), `Trulic.Verification.BaselinePolicy.Consistent` ["equivalence requires the corresponding evidence", row 4](Trulic.Verification.BaselinePolicy.md#/functions/Consistent/verify/1/row/4)
- `&& -> ||` (occurrence 1) caught by `Trulic.Verification.BaselinePolicy.Consistent` ["equivalence requires the corresponding evidence", row 2](Trulic.Verification.BaselinePolicy.md#/functions/Consistent/verify/1/row/2), `Trulic.Verification.BaselinePolicy.Consistent` ["equivalence requires the corresponding evidence", row 3](Trulic.Verification.BaselinePolicy.md#/functions/Consistent/verify/1/row/3)
- `== -> !=` (occurrence 1) caught by `Trulic.Verification.BaselinePolicy.Consistent` ["equivalence requires the corresponding evidence", row 1](Trulic.Verification.BaselinePolicy.md#/functions/Consistent/verify/1/row/1), `Trulic.Verification.BaselinePolicy.Consistent` ["equivalence requires the corresponding evidence", row 3](Trulic.Verification.BaselinePolicy.md#/functions/Consistent/verify/1/row/3)
- `Evidence.Proof -> Evidence.Exhaustion` (occurrence 1) caught by `Trulic.Verification.BaselinePolicy.Consistent` ["equivalence requires the corresponding evidence", row 1](Trulic.Verification.BaselinePolicy.md#/functions/Consistent/verify/1/row/1)
- `!proverCode -> proverCode` (occurrence 1) caught by `Trulic.Verification.BaselinePolicy.Consistent` ["equivalence requires the corresponding evidence", row 1](Trulic.Verification.BaselinePolicy.md#/functions/Consistent/verify/1/row/1), `Trulic.Verification.BaselinePolicy.Consistent` ["equivalence requires the corresponding evidence", row 2](Trulic.Verification.BaselinePolicy.md#/functions/Consistent/verify/1/row/2)
- `&& -> ||` (occurrence 2) caught by `Trulic.Verification.BaselinePolicy.Consistent` ["equivalence requires the corresponding evidence", row 5](Trulic.Verification.BaselinePolicy.md#/functions/Consistent/verify/1/row/5), `Trulic.Verification.BaselinePolicy.Consistent` ["equivalence requires the corresponding evidence", row 6](Trulic.Verification.BaselinePolicy.md#/functions/Consistent/verify/1/row/6), `Trulic.Verification.BaselinePolicy.Consistent` ["equivalence requires the corresponding evidence", row 7](Trulic.Verification.BaselinePolicy.md#/functions/Consistent/verify/1/row/7)
- `&& -> ||` (occurrence 3) caught by `Trulic.Verification.BaselinePolicy.Consistent` ["equivalence requires the corresponding evidence", row 5](Trulic.Verification.BaselinePolicy.md#/functions/Consistent/verify/1/row/5), `Trulic.Verification.BaselinePolicy.Consistent` ["equivalence requires the corresponding evidence", row 6](Trulic.Verification.BaselinePolicy.md#/functions/Consistent/verify/1/row/6)
- `== -> !=` (occurrence 2) caught by `Trulic.Verification.BaselinePolicy.Consistent` ["equivalence requires the corresponding evidence", row 4](Trulic.Verification.BaselinePolicy.md#/functions/Consistent/verify/1/row/4), `Trulic.Verification.BaselinePolicy.Consistent` ["equivalence requires the corresponding evidence", row 5](Trulic.Verification.BaselinePolicy.md#/functions/Consistent/verify/1/row/5)
- `Evidence.Exhaustion -> Evidence.Refused` (occurrence 1) caught by `Trulic.Verification.BaselinePolicy.Consistent` ["equivalence requires the corresponding evidence", row 4](Trulic.Verification.BaselinePolicy.md#/functions/Consistent/verify/1/row/4)
- `!sampled -> sampled` (occurrence 1) caught by `Trulic.Verification.BaselinePolicy.Consistent` ["equivalence requires the corresponding evidence", row 4](Trulic.Verification.BaselinePolicy.md#/functions/Consistent/verify/1/row/4), `Trulic.Verification.BaselinePolicy.Consistent` ["equivalence requires the corresponding evidence", row 6](Trulic.Verification.BaselinePolicy.md#/functions/Consistent/verify/1/row/6)
- `&& -> ||` (occurrence 4) caught by `Trulic.Verification.BaselinePolicy.Consistent` ["equivalence requires the corresponding evidence", row 10](Trulic.Verification.BaselinePolicy.md#/functions/Consistent/verify/1/row/10), `Trulic.Verification.BaselinePolicy.Consistent` ["equivalence requires the corresponding evidence", row 11](Trulic.Verification.BaselinePolicy.md#/functions/Consistent/verify/1/row/11)
- `!= -> ==` (occurrence 1) caught by `Trulic.Verification.BaselinePolicy.Consistent` ["equivalence requires the corresponding evidence", row 10](Trulic.Verification.BaselinePolicy.md#/functions/Consistent/verify/1/row/10), `Trulic.Verification.BaselinePolicy.Consistent` ["equivalence requires the corresponding evidence", row 8](Trulic.Verification.BaselinePolicy.md#/functions/Consistent/verify/1/row/8), `Trulic.Verification.BaselinePolicy.Consistent` ["equivalence requires the corresponding evidence", row 9](Trulic.Verification.BaselinePolicy.md#/functions/Consistent/verify/1/row/9)
- `Evidence.Proof -> Evidence.Exhaustion` (occurrence 2) caught by `Trulic.Verification.BaselinePolicy.Consistent` ["equivalence requires the corresponding evidence", row 10](Trulic.Verification.BaselinePolicy.md#/functions/Consistent/verify/1/row/10)
- `!= -> ==` (occurrence 2) caught by `Trulic.Verification.BaselinePolicy.Consistent` ["equivalence requires the corresponding evidence", row 11](Trulic.Verification.BaselinePolicy.md#/functions/Consistent/verify/1/row/11), `Trulic.Verification.BaselinePolicy.Consistent` ["equivalence requires the corresponding evidence", row 8](Trulic.Verification.BaselinePolicy.md#/functions/Consistent/verify/1/row/8), `Trulic.Verification.BaselinePolicy.Consistent` ["equivalence requires the corresponding evidence", row 9](Trulic.Verification.BaselinePolicy.md#/functions/Consistent/verify/1/row/9)
- `Evidence.Exhaustion -> Evidence.Refused` (occurrence 2) caught by `Trulic.Verification.BaselinePolicy.Consistent` ["equivalence requires the corresponding evidence", row 11](Trulic.Verification.BaselinePolicy.md#/functions/Consistent/verify/1/row/11), `Trulic.Verification.BaselinePolicy.Consistent` ["equivalence requires the corresponding evidence", row 8](Trulic.Verification.BaselinePolicy.md#/functions/Consistent/verify/1/row/8)

<a id="/declarations/function/41677265656d656e74"></a>

### `private pure Agreement`(verdict: [Measured](Trulic.Verification.BaselinePolicy.md#/declarations/enum/4d65617375726564), evidence: [Evidence](Trulic.Verification.BaselinePolicy.md#/declarations/enum/45766964656e6365), comparison: `Boolean`, attempted: `Integer`, limited: `Boolean`): `Boolean`

**Rule:** `verdict == Measured.Survivor && evidence == Evidence.Refused && !comparison && attempted > 0 && !limited`

**Verified behaviors:**

- **partial evidence does not assert agreement** _[verified]_ — listed examples checked
  - <a id="/functions/Agreement/verify/1/row/1"></a>`(Measured.Survivor, Evidence.Refused, comparison: false, attempted: 1, limited: false)` == true _[verified]_ — returned a value
  - <a id="/functions/Agreement/verify/1/row/2"></a>`(Measured.Other, Evidence.Refused, comparison: false, attempted: 1, limited: false)` == false _[verified]_ — returned a value
  - <a id="/functions/Agreement/verify/1/row/3"></a>`(Measured.Survivor, Evidence.Other, comparison: false, attempted: 1, limited: false)` == false _[verified]_ — returned a value
  - <a id="/functions/Agreement/verify/1/row/4"></a>`(Measured.Survivor, Evidence.Refused, comparison: true, attempted: 1, limited: false)` == false _[verified]_ — returned a value
  - <a id="/functions/Agreement/verify/1/row/5"></a>`(Measured.Survivor, Evidence.Refused, comparison: false, attempted: 0, limited: false)` == false _[verified]_ — returned a value
  - <a id="/functions/Agreement/verify/1/row/6"></a>`(Measured.Survivor, Evidence.Refused, comparison: false, attempted: 1, limited: true)` == false _[verified]_ — returned a value

**Evidence:** no branch outcomes to cover · CC 1

**Mutation:** 11 changes · 11 caught by examples

- `&& -> ||` (occurrence 1) caught by `Trulic.Verification.BaselinePolicy.Agreement` ["partial evidence does not assert agreement", row 2](Trulic.Verification.BaselinePolicy.md#/functions/Agreement/verify/1/row/2), `Trulic.Verification.BaselinePolicy.Agreement` ["partial evidence does not assert agreement", row 3](Trulic.Verification.BaselinePolicy.md#/functions/Agreement/verify/1/row/3), `Trulic.Verification.BaselinePolicy.Agreement` ["partial evidence does not assert agreement", row 4](Trulic.Verification.BaselinePolicy.md#/functions/Agreement/verify/1/row/4), `Trulic.Verification.BaselinePolicy.Agreement` ["partial evidence does not assert agreement", row 5](Trulic.Verification.BaselinePolicy.md#/functions/Agreement/verify/1/row/5), `Trulic.Verification.BaselinePolicy.Agreement` ["partial evidence does not assert agreement", row 6](Trulic.Verification.BaselinePolicy.md#/functions/Agreement/verify/1/row/6)
- `&& -> ||` (occurrence 2) caught by `Trulic.Verification.BaselinePolicy.Agreement` ["partial evidence does not assert agreement", row 2](Trulic.Verification.BaselinePolicy.md#/functions/Agreement/verify/1/row/2), `Trulic.Verification.BaselinePolicy.Agreement` ["partial evidence does not assert agreement", row 3](Trulic.Verification.BaselinePolicy.md#/functions/Agreement/verify/1/row/3), `Trulic.Verification.BaselinePolicy.Agreement` ["partial evidence does not assert agreement", row 4](Trulic.Verification.BaselinePolicy.md#/functions/Agreement/verify/1/row/4), `Trulic.Verification.BaselinePolicy.Agreement` ["partial evidence does not assert agreement", row 5](Trulic.Verification.BaselinePolicy.md#/functions/Agreement/verify/1/row/5)
- `&& -> ||` (occurrence 3) caught by `Trulic.Verification.BaselinePolicy.Agreement` ["partial evidence does not assert agreement", row 2](Trulic.Verification.BaselinePolicy.md#/functions/Agreement/verify/1/row/2), `Trulic.Verification.BaselinePolicy.Agreement` ["partial evidence does not assert agreement", row 3](Trulic.Verification.BaselinePolicy.md#/functions/Agreement/verify/1/row/3), `Trulic.Verification.BaselinePolicy.Agreement` ["partial evidence does not assert agreement", row 4](Trulic.Verification.BaselinePolicy.md#/functions/Agreement/verify/1/row/4)
- `&& -> ||` (occurrence 4) caught by `Trulic.Verification.BaselinePolicy.Agreement` ["partial evidence does not assert agreement", row 2](Trulic.Verification.BaselinePolicy.md#/functions/Agreement/verify/1/row/2), `Trulic.Verification.BaselinePolicy.Agreement` ["partial evidence does not assert agreement", row 3](Trulic.Verification.BaselinePolicy.md#/functions/Agreement/verify/1/row/3)
- `== -> !=` (occurrence 1) caught by `Trulic.Verification.BaselinePolicy.Agreement` ["partial evidence does not assert agreement", row 1](Trulic.Verification.BaselinePolicy.md#/functions/Agreement/verify/1/row/1), `Trulic.Verification.BaselinePolicy.Agreement` ["partial evidence does not assert agreement", row 2](Trulic.Verification.BaselinePolicy.md#/functions/Agreement/verify/1/row/2)
- `Measured.Survivor -> Measured.Other` (occurrence 1) caught by `Trulic.Verification.BaselinePolicy.Agreement` ["partial evidence does not assert agreement", row 1](Trulic.Verification.BaselinePolicy.md#/functions/Agreement/verify/1/row/1), `Trulic.Verification.BaselinePolicy.Agreement` ["partial evidence does not assert agreement", row 2](Trulic.Verification.BaselinePolicy.md#/functions/Agreement/verify/1/row/2)
- `== -> !=` (occurrence 2) caught by `Trulic.Verification.BaselinePolicy.Agreement` ["partial evidence does not assert agreement", row 1](Trulic.Verification.BaselinePolicy.md#/functions/Agreement/verify/1/row/1), `Trulic.Verification.BaselinePolicy.Agreement` ["partial evidence does not assert agreement", row 3](Trulic.Verification.BaselinePolicy.md#/functions/Agreement/verify/1/row/3)
- `Evidence.Refused -> Evidence.Other` (occurrence 1) caught by `Trulic.Verification.BaselinePolicy.Agreement` ["partial evidence does not assert agreement", row 1](Trulic.Verification.BaselinePolicy.md#/functions/Agreement/verify/1/row/1), `Trulic.Verification.BaselinePolicy.Agreement` ["partial evidence does not assert agreement", row 3](Trulic.Verification.BaselinePolicy.md#/functions/Agreement/verify/1/row/3)
- `!comparison -> comparison` (occurrence 1) caught by `Trulic.Verification.BaselinePolicy.Agreement` ["partial evidence does not assert agreement", row 1](Trulic.Verification.BaselinePolicy.md#/functions/Agreement/verify/1/row/1), `Trulic.Verification.BaselinePolicy.Agreement` ["partial evidence does not assert agreement", row 4](Trulic.Verification.BaselinePolicy.md#/functions/Agreement/verify/1/row/4)
- `> -> >=` (occurrence 1) caught by `Trulic.Verification.BaselinePolicy.Agreement` ["partial evidence does not assert agreement", row 5](Trulic.Verification.BaselinePolicy.md#/functions/Agreement/verify/1/row/5)
- `!limited -> limited` (occurrence 1) caught by `Trulic.Verification.BaselinePolicy.Agreement` ["partial evidence does not assert agreement", row 1](Trulic.Verification.BaselinePolicy.md#/functions/Agreement/verify/1/row/1), `Trulic.Verification.BaselinePolicy.Agreement` ["partial evidence does not assert agreement", row 6](Trulic.Verification.BaselinePolicy.md#/functions/Agreement/verify/1/row/6)

<a id="/declarations/function/537570706f72747341677265656d656e74"></a>

### `private pure SupportsAgreement`(compared: `Integer`, complete: `Boolean`, lost: `Integer`, code: `Boolean`, cause: `Boolean`): `Boolean`

**Rule:** `compared > 0 && complete && lost == 0 && code && cause`

**Verified behaviors:**

- **agreement includes the reason the proof stopped** _[verified]_ — listed examples checked
  - <a id="/functions/SupportsAgreement/verify/1/row/1"></a>`(compared: 1, complete: true, lost: 0, code: true, cause: true)` == true _[verified]_ — returned a value
  - <a id="/functions/SupportsAgreement/verify/1/row/2"></a>`(compared: 0, complete: true, lost: 0, code: true, cause: true)` == false _[verified]_ — returned a value
  - <a id="/functions/SupportsAgreement/verify/1/row/3"></a>`(compared: 1, complete: false, lost: 0, code: true, cause: true)` == false _[verified]_ — returned a value
  - <a id="/functions/SupportsAgreement/verify/1/row/4"></a>`(compared: 1, complete: true, lost: 1, code: true, cause: true)` == false _[verified]_ — returned a value
  - <a id="/functions/SupportsAgreement/verify/1/row/5"></a>`(compared: 1, complete: true, lost: 0, code: false, cause: true)` == false _[verified]_ — returned a value
  - <a id="/functions/SupportsAgreement/verify/1/row/6"></a>`(compared: 1, complete: true, lost: 0, code: true, cause: false)` == false _[verified]_ — returned a value

**Evidence:** no branch outcomes to cover · CC 1

**Mutation:** 7 changes · 6 caught by examples · 1 proved equivalent

- `&& -> ||` (occurrence 1) caught by `Trulic.Verification.BaselinePolicy.SupportsAgreement` ["agreement includes the reason the proof stopped", row 2](Trulic.Verification.BaselinePolicy.md#/functions/SupportsAgreement/verify/1/row/2), `Trulic.Verification.BaselinePolicy.SupportsAgreement` ["agreement includes the reason the proof stopped", row 3](Trulic.Verification.BaselinePolicy.md#/functions/SupportsAgreement/verify/1/row/3), `Trulic.Verification.BaselinePolicy.SupportsAgreement` ["agreement includes the reason the proof stopped", row 4](Trulic.Verification.BaselinePolicy.md#/functions/SupportsAgreement/verify/1/row/4), `Trulic.Verification.BaselinePolicy.SupportsAgreement` ["agreement includes the reason the proof stopped", row 5](Trulic.Verification.BaselinePolicy.md#/functions/SupportsAgreement/verify/1/row/5), `Trulic.Verification.BaselinePolicy.SupportsAgreement` ["agreement includes the reason the proof stopped", row 6](Trulic.Verification.BaselinePolicy.md#/functions/SupportsAgreement/verify/1/row/6)
- `&& -> ||` (occurrence 2) caught by `Trulic.Verification.BaselinePolicy.SupportsAgreement` ["agreement includes the reason the proof stopped", row 2](Trulic.Verification.BaselinePolicy.md#/functions/SupportsAgreement/verify/1/row/2), `Trulic.Verification.BaselinePolicy.SupportsAgreement` ["agreement includes the reason the proof stopped", row 3](Trulic.Verification.BaselinePolicy.md#/functions/SupportsAgreement/verify/1/row/3), `Trulic.Verification.BaselinePolicy.SupportsAgreement` ["agreement includes the reason the proof stopped", row 4](Trulic.Verification.BaselinePolicy.md#/functions/SupportsAgreement/verify/1/row/4), `Trulic.Verification.BaselinePolicy.SupportsAgreement` ["agreement includes the reason the proof stopped", row 5](Trulic.Verification.BaselinePolicy.md#/functions/SupportsAgreement/verify/1/row/5)
- `&& -> ||` (occurrence 3) caught by `Trulic.Verification.BaselinePolicy.SupportsAgreement` ["agreement includes the reason the proof stopped", row 2](Trulic.Verification.BaselinePolicy.md#/functions/SupportsAgreement/verify/1/row/2), `Trulic.Verification.BaselinePolicy.SupportsAgreement` ["agreement includes the reason the proof stopped", row 3](Trulic.Verification.BaselinePolicy.md#/functions/SupportsAgreement/verify/1/row/3), `Trulic.Verification.BaselinePolicy.SupportsAgreement` ["agreement includes the reason the proof stopped", row 4](Trulic.Verification.BaselinePolicy.md#/functions/SupportsAgreement/verify/1/row/4)
- `&& -> ||` (occurrence 4) caught by `Trulic.Verification.BaselinePolicy.SupportsAgreement` ["agreement includes the reason the proof stopped", row 2](Trulic.Verification.BaselinePolicy.md#/functions/SupportsAgreement/verify/1/row/2), `Trulic.Verification.BaselinePolicy.SupportsAgreement` ["agreement includes the reason the proof stopped", row 3](Trulic.Verification.BaselinePolicy.md#/functions/SupportsAgreement/verify/1/row/3)
- `> -> >=` (occurrence 1) caught by `Trulic.Verification.BaselinePolicy.SupportsAgreement` ["agreement includes the reason the proof stopped", row 2](Trulic.Verification.BaselinePolicy.md#/functions/SupportsAgreement/verify/1/row/2)
- `== -> !=` (occurrence 1) caught by `Trulic.Verification.BaselinePolicy.SupportsAgreement` ["agreement includes the reason the proof stopped", row 1](Trulic.Verification.BaselinePolicy.md#/functions/SupportsAgreement/verify/1/row/1), `Trulic.Verification.BaselinePolicy.SupportsAgreement` ["agreement includes the reason the proof stopped", row 4](Trulic.Verification.BaselinePolicy.md#/functions/SupportsAgreement/verify/1/row/4)

<a id="/declarations/function/56616c6964526f7773"></a>

### `private pure ValidRows`(occurrence: `Integer`, oracle: `Integer`, disqualified: `Integer`, executed: `Integer`): `Boolean`

**Rule:** `occurrence >= 1 && oracle >= 0 && disqualified >= 0 && executed >= 0`

**Verified behaviors:**

- **occurrences start at one and counts start at zero** _[verified]_ — listed examples checked
  - <a id="/functions/ValidRows/verify/1/row/1"></a>`(occurrence: 1, oracle: 0, disqualified: 0, executed: 0)` == true _[verified]_ — returned a value
  - <a id="/functions/ValidRows/verify/1/row/2"></a>`(occurrence: 0, oracle: 0, disqualified: 0, executed: 0)` == false _[verified]_ — returned a value
  - <a id="/functions/ValidRows/verify/1/row/3"></a>`(occurrence: 1, oracle: -1, disqualified: 0, executed: 0)` == false _[verified]_ — returned a value
  - <a id="/functions/ValidRows/verify/1/row/4"></a>`(occurrence: 1, oracle: 0, disqualified: -1, executed: 0)` == false _[verified]_ — returned a value
  - <a id="/functions/ValidRows/verify/1/row/5"></a>`(occurrence: 1, oracle: 0, disqualified: 0, executed: -1)` == false _[verified]_ — returned a value

**Evidence:** no branch outcomes to cover · CC 1

**Mutation:** 10 changes · 8 caught by examples · 2 proved equivalent

- `(occurrence: Integer, oracle: Integer) -> (oracle: Integer, occurrence: Integer)` (occurrence 1) caught by `Trulic.Verification.BaselinePolicy.ValidRows` ["occurrences start at one and counts start at zero", row 1](Trulic.Verification.BaselinePolicy.md#/functions/ValidRows/verify/1/row/1)
- `&& -> ||` (occurrence 1) caught by `Trulic.Verification.BaselinePolicy.ValidRows` ["occurrences start at one and counts start at zero", row 2](Trulic.Verification.BaselinePolicy.md#/functions/ValidRows/verify/1/row/2), `Trulic.Verification.BaselinePolicy.ValidRows` ["occurrences start at one and counts start at zero", row 3](Trulic.Verification.BaselinePolicy.md#/functions/ValidRows/verify/1/row/3), `Trulic.Verification.BaselinePolicy.ValidRows` ["occurrences start at one and counts start at zero", row 4](Trulic.Verification.BaselinePolicy.md#/functions/ValidRows/verify/1/row/4), `Trulic.Verification.BaselinePolicy.ValidRows` ["occurrences start at one and counts start at zero", row 5](Trulic.Verification.BaselinePolicy.md#/functions/ValidRows/verify/1/row/5)
- `&& -> ||` (occurrence 2) caught by `Trulic.Verification.BaselinePolicy.ValidRows` ["occurrences start at one and counts start at zero", row 2](Trulic.Verification.BaselinePolicy.md#/functions/ValidRows/verify/1/row/2), `Trulic.Verification.BaselinePolicy.ValidRows` ["occurrences start at one and counts start at zero", row 3](Trulic.Verification.BaselinePolicy.md#/functions/ValidRows/verify/1/row/3), `Trulic.Verification.BaselinePolicy.ValidRows` ["occurrences start at one and counts start at zero", row 4](Trulic.Verification.BaselinePolicy.md#/functions/ValidRows/verify/1/row/4)
- `&& -> ||` (occurrence 3) caught by `Trulic.Verification.BaselinePolicy.ValidRows` ["occurrences start at one and counts start at zero", row 2](Trulic.Verification.BaselinePolicy.md#/functions/ValidRows/verify/1/row/2), `Trulic.Verification.BaselinePolicy.ValidRows` ["occurrences start at one and counts start at zero", row 3](Trulic.Verification.BaselinePolicy.md#/functions/ValidRows/verify/1/row/3)
- `>= -> >` (occurrence 1) caught by `Trulic.Verification.BaselinePolicy.ValidRows` ["occurrences start at one and counts start at zero", row 1](Trulic.Verification.BaselinePolicy.md#/functions/ValidRows/verify/1/row/1)
- `>= -> >` (occurrence 2) caught by `Trulic.Verification.BaselinePolicy.ValidRows` ["occurrences start at one and counts start at zero", row 1](Trulic.Verification.BaselinePolicy.md#/functions/ValidRows/verify/1/row/1)
- `>= -> >` (occurrence 3) caught by `Trulic.Verification.BaselinePolicy.ValidRows` ["occurrences start at one and counts start at zero", row 1](Trulic.Verification.BaselinePolicy.md#/functions/ValidRows/verify/1/row/1)
- `>= -> >` (occurrence 4) caught by `Trulic.Verification.BaselinePolicy.ValidRows` ["occurrences start at one and counts start at zero", row 1](Trulic.Verification.BaselinePolicy.md#/functions/ValidRows/verify/1/row/1)

<a id="/declarations/function/426f756e6461726965734d61746368"></a>

### `private pure BoundariesMatch`(required: `Integer`, recorded: `Integer`, attempted: `Integer`): `Boolean`

**Rule:** `recorded == (required < attempted ? required : attempted)`

**Verified behaviors:**

- **record one input per boundary attempted** _[verified]_ — listed examples checked
  - <a id="/functions/BoundariesMatch/verify/1/row/1"></a>`(required: 1, recorded: 1, attempted: 2)` == true _[verified]_ — returned a value
  - <a id="/functions/BoundariesMatch/verify/1/row/2"></a>`(required: 2, recorded: 1, attempted: 1)` == true _[verified]_ — returned a value
  - <a id="/functions/BoundariesMatch/verify/1/row/3"></a>`(required: 1, recorded: 1, attempted: 1)` == true _[verified]_ — returned a value
  - <a id="/functions/BoundariesMatch/verify/1/row/4"></a>`(required: 2, recorded: 2, attempted: 1)` == false _[verified]_ — returned a value
  - <a id="/functions/BoundariesMatch/verify/1/row/5"></a>`(required: 1, recorded: 2, attempted: 2)` == false _[verified]_ — returned a value

**Evidence:** 2 outcomes · 2 by rows · CC 2

**Mutation:** 4 changes · 3 caught by examples · 1 proved equivalent

- `(required: Integer, recorded: Integer) -> (recorded: Integer, required: Integer)` (occurrence 1) caught by `Trulic.Verification.BaselinePolicy.BoundariesMatch` ["record one input per boundary attempted", row 2](Trulic.Verification.BaselinePolicy.md#/functions/BoundariesMatch/verify/1/row/2), `Trulic.Verification.BaselinePolicy.CheckSample` ["one disposition per attempt", row 3](Trulic.Verification.BaselinePolicy.md#/functions/CheckSample/verify/1/row/3)
- `(recorded: Integer, attempted: Integer) -> (attempted: Integer, recorded: Integer)` (occurrence 1) caught by `Trulic.Verification.BaselinePolicy.BoundariesMatch` ["record one input per boundary attempted", row 1](Trulic.Verification.BaselinePolicy.md#/functions/BoundariesMatch/verify/1/row/1), `Trulic.Verification.BaselinePolicy.CheckSample` ["one disposition per attempt", row 1](Trulic.Verification.BaselinePolicy.md#/functions/CheckSample/verify/1/row/1)
- `== -> !=` (occurrence 1) caught by `Trulic.Verification.BaselinePolicy.BoundariesMatch` ["record one input per boundary attempted", row 1](Trulic.Verification.BaselinePolicy.md#/functions/BoundariesMatch/verify/1/row/1), `Trulic.Verification.BaselinePolicy.BoundariesMatch` ["record one input per boundary attempted", row 2](Trulic.Verification.BaselinePolicy.md#/functions/BoundariesMatch/verify/1/row/2), `Trulic.Verification.BaselinePolicy.BoundariesMatch` ["record one input per boundary attempted", row 3](Trulic.Verification.BaselinePolicy.md#/functions/BoundariesMatch/verify/1/row/3), `Trulic.Verification.BaselinePolicy.BoundariesMatch` ["record one input per boundary attempted", row 4](Trulic.Verification.BaselinePolicy.md#/functions/BoundariesMatch/verify/1/row/4), `Trulic.Verification.BaselinePolicy.BoundariesMatch` ["record one input per boundary attempted", row 5](Trulic.Verification.BaselinePolicy.md#/functions/BoundariesMatch/verify/1/row/5), `Trulic.Verification.BaselinePolicy.CheckSample` ["one disposition per attempt", row 1](Trulic.Verification.BaselinePolicy.md#/functions/CheckSample/verify/1/row/1), `Trulic.Verification.BaselinePolicy.CheckSample` ["one disposition per attempt", row 15](Trulic.Verification.BaselinePolicy.md#/functions/CheckSample/verify/1/row/15), `Trulic.Verification.BaselinePolicy.CheckSample` ["one disposition per attempt", row 2](Trulic.Verification.BaselinePolicy.md#/functions/CheckSample/verify/1/row/2), `Trulic.Verification.BaselinePolicy.CheckSample` ["one disposition per attempt", row 3](Trulic.Verification.BaselinePolicy.md#/functions/CheckSample/verify/1/row/3), `Trulic.Verification.BaselinePolicy.CheckSample` ["one disposition per attempt", row 4](Trulic.Verification.BaselinePolicy.md#/functions/CheckSample/verify/1/row/4)

## Verification work

- `Trulic.Verification.BaselinePolicy.ReadSchema` arguments · routine check · reached the input budget. Distinct inputs 10 of 10, checked 10, excluded 0, lost 0. Evaluator calls 10. Evaluator only. Sources Example 6, Boundary 7, Draw 5. Independent draws 1. Generator 5, seed 42.
- `Trulic.Verification.BaselinePolicy.CheckSample` arguments · routine check · reached the input budget. Distinct inputs 10 of 10, checked 10, excluded 0, lost 0. Evaluator calls 10. Evaluator only. Sources Example 9, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Verification.BaselinePolicy.Consistent` arguments · routine check · reached the input budget. Population 128 before admission. Distinct inputs 10 of 10, checked 10, excluded 0, lost 0. Evaluator calls 10. Evaluator only. Sources Example 9, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Verification.BaselinePolicy.Agreement` arguments · routine check · reached the input budget. Distinct inputs 10 of 10, checked 10, excluded 0, lost 0. Evaluator calls 10. Evaluator only. Sources Example 6, Boundary 5, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Verification.BaselinePolicy.SupportsAgreement` arguments · routine check · reached the input budget. Distinct inputs 10 of 10, checked 10, excluded 0, lost 0. Evaluator calls 10. Evaluator only. Sources Example 6, Boundary 9, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Verification.BaselinePolicy.ValidRows` arguments · routine check · reached the input budget. Distinct inputs 10 of 10, checked 10, excluded 0, lost 0. Evaluator calls 10. Evaluator only. Sources Example 5, Boundary 9, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Verification.BaselinePolicy.BoundariesMatch` arguments · routine check · reached the input budget. Distinct inputs 10 of 10, checked 10, excluded 0, lost 0. Evaluator calls 10. Evaluator only. Sources Example 5, Trace 1, Boundary 3, Draw 1. Independent draws 1. Generator 5, seed 42.
- Exploration · questions 7, failures 0, unresolved 7.
- Inputs from the budget 70. Evaluator calls 70, emitted calls 0, reused observations 0.
- Engine agreements 0, shared defects 0, disagreements 0. Lost inputs 0.

Exploration does not prove a claim. Counts exclude fresh confirmation, reduction and draft comparisons. One input can have several sources.

<a id="/evidence"></a>

## Module evidence

**Evidence:** 36 outcomes · 36 by rows · CC 28

**Mutation:** 110 changes · 102 caught by examples · 4 rejected by the compiler · 4 proved equivalent

## Trust

No trust entries.

