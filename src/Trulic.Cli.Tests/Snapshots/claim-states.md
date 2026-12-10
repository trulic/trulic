# Module: Test.Docs.States

**Claims:** failed

## Functions

<a id="/declarations/function/53616d65"></a>

### `pure Same`(n: `Integer`): `Integer`

**Rule:** `n`

**Verified behaviors:**

- **verified rows** _[verified]_ — listed examples checked
  - `1` == 1
- **failed rows** _[failed]_
  - `2` == 2
- **refused rows** _[refused]_
  - `3` == 3
- **unverified rows** _[unverified]_
  - `4` == 4
- **rows with no result** _[no result]_
  - `5` == 5

**Forall claims:**

- **proven claim** _[proven]_ — proved for every input in the stated scope; value comparisons assume applicable preconditions — `forall (n)`
  - Assumption evidence: assumptions of the proven claim
  - `n` == n — inferred: `n: Integer`
- **sampled claim** _[sampled(40)]_ — random samples checked; not a proof — `forall (n) where n > 1`
  - `n` == n — inferred: `n: Integer`
- **skipped claim** _[skipped: rows failed]_ — `forall (n) where n > 0`
  - `n` == n — inferred: `n: Integer`

**Evidence:** no decision · CC 1

**Mutation:** not measured

<a id="/declarations/function/44696666657273"></a>

### `pure Differs`(key: @Secret `String`, label: `String`): `Boolean`

**Rule:** `[redacted]`

**Verified behaviors:**

- **keys** — Author prose (_[proven]_) is no badge. _[verified]_ — listed examples checked
  - `(key: [redacted], label: "[redacted]")` == true

**Evidence:** no decision · CC 1

**Mutation:** not measured

## Tags

| Tag | Propagates | Blocks |
|-----|:---------:|--------|
| `@Secret` | yes | Logging |

## Module evidence

**Evidence:** no decision · CC 2

**Mutation:** not measured

## Trust

| Kind | Declaration | Rests on | Reason |
|------|-------------|----------|--------|
| sampled | `Same` | `sampled claim` | held on 40 sampled case(s) |
