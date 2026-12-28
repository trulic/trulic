# Module: Test.Docs.States

## Guarantees

- proven claim · `Same` · proven
- sampled claim · `Same` · sampled(40)
- skipped claim · `Same` · skipped: rows failed

## Scenarios

- verified rows · `Same` · verified
- failed rows · `Same` · failed
- refused rows · `Same` · refused
- unverified rows · `Same` · unverified
- rows with no result · `Same` · no result
- keys · `Differs` · verified

**Evidence in this build** · source `4dbc0ba9b182`

- **Examples:** 2 passed ([Same](Test.Docs.States.md#/declarations/function/53616d65) 1, [Differs](Test.Docs.States.md#/declarations/function/44696666657273) 1) · 1 failed: [Same “failed rows”, row 1](Test.Docs.States.md#/functions/Same/verify/2/row/1) · 1 unverified: [Same “unverified rows”, row 1](Test.Docs.States.md#/functions/Same/verify/4/row/1) · 1 refused: [Same “refused rows”, row 1](Test.Docs.States.md#/functions/Same/verify/3/row/1) · 1 without a result: [Same “rows with no result”, row 1](Test.Docs.States.md#/functions/Same/verify/5/row/1)
- **Claims about all inputs:** 1 proven: [Same “proven claim”](Test.Docs.States.md#/functions/Same/forall/1) `forall (n)` · 1 sampled: [Same “sampled claim”](Test.Docs.States.md#/functions/Same/forall/2) `forall (n) where n > 1` on 40 cases · 1 skipped because an example failed: [Same “skipped claim”](Test.Docs.States.md#/functions/Same/forall/3) `forall (n) where n > 0`
- **Outcomes:** no branch outcomes to cover
- **Would we notice a change?** not measured: [Same](Test.Docs.States.md#/declarations/function/53616d65), [Differs](Test.Docs.States.md#/declarations/function/44696666657273)
- **Assumptions and limits:** [1 sampled](Test.Docs.States.md#/trust)

## Functions

<a id="/declarations/function/53616d65"></a>

### `pure Same`(n: `Integer`): `Integer`

**Rule:** `n`

**Verified behaviors:**

- **verified rows** _[verified]_ — listed examples checked
  - `1` == 1 _[verified]_ — returned a value
- **failed rows** _[failed]_
  - <a id="/functions/Same/verify/2/row/1"></a>`2` == 2 _[failed]_ — returned a value
- **refused rows** _[refused]_ — Trulic could not decide the claim. This check gives no result for the business rule.
  - <a id="/functions/Same/verify/3/row/1"></a>`3` == 3 _[refused]_ — returned a value
- **unverified rows** _[unverified]_
  - <a id="/functions/Same/verify/4/row/1"></a>`4` == 4 _[unverified]_ — returned a value
- **rows with no result** _[no result]_
  - <a id="/functions/Same/verify/5/row/1"></a>`5` == 5 _[no result]_ — execution unknown

**Claims about all inputs:**

- <a id="/functions/Same/forall/1"></a>**proven claim** _[proven]_ — proved for every input in the stated scope; value comparisons assume applicable preconditions — `forall (n)`
  - Assumption evidence: assumptions of the proven claim
  - `n` == n — inferred: `n: Integer`
- <a id="/functions/Same/forall/2"></a>**sampled claim** _[sampled(40)]_ — each assertion held on at least this many samples — `forall (n) where n > 1`
  - `n` == n — inferred: `n: Integer`
- <a id="/functions/Same/forall/3"></a>**skipped claim** _[skipped: rows failed]_ — `forall (n) where n > 0`
  - `n` == n — inferred: `n: Integer`

**Evidence:** no branch outcomes to cover · CC 1

**Mutation:** Not measured

<a id="/declarations/function/44696666657273"></a>

### `pure Differs`(key: @Secret `String`, label: `String`): `Boolean`

**Rule:** `[redacted]`

**Verified behaviors:**

- **keys** — Author prose (_[proven]_) is no badge. _[verified]_ — listed examples checked
  - `(key: [redacted], label: "[redacted]")` == [redacted] _[verified]_ — returned a value

**Evidence:** no branch outcomes to cover · CC 1

**Mutation:** Not measured

## Tags

| Tag | Propagates | Declares `redacts` |
|-----|:---------:|:----------------:|
| `@Secret` | yes | yes |

## Verification work

- `Test.Docs.States.Same` at 15:3 · sampled(40).
- `Test.Docs.States.Same` at 14:3 · proven. Independent check confirms the solver result on the inputs it checked. Sample attempts 200, excluded 0, lost 0. Completed checks per assertion #1 = 200. Evaluator calls 200, reused observations 0.
- No exploration results.
- Claim samples 1 · evaluator calls 200, reused observations 0.

<a id="/evidence"></a>

## Module evidence

**Evidence:** no branch outcomes to cover · CC 2

**Mutation:** Not measured

<a id="/trust"></a>

## Trust

| Kind | Declaration | Rests on | Reason |
|------|-------------|----------|--------|
| sampled | `Same` | `sampled claim` | held on 40 sampled case(s) |
