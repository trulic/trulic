# Module: Test.Docs.States

[Source file](../../States.trulic)

**Claims:** failed

## Functions

<a id="/declarations/function/53616d65"></a>

### `pure Same`(n: `Integer`): `Integer`

**Rule:** `n`

**Verified behaviors:**

- **verified rows** _[verified]_ — listed examples checked
  - `1` == 1 _[verified]_ — returned a value
- **failed rows** _[failed]_
  - `2` == 2 _[failed]_ — returned a value
- **refused rows** _[refused]_
  - `3` == 3 _[refused]_ — returned a value
- **unverified rows** _[unverified]_
  - `4` == 4 _[unverified]_ — returned a value
- **rows with no result** _[no result]_
  - `5` == 5 _[no result]_ — execution unknown

**Forall claims:**

- **proven claim** _[proven]_ — proved for every input in the stated scope; value comparisons assume applicable preconditions — `forall (n)`
  - Assumption evidence: assumptions of the proven claim
  - `n` == n — inferred: `n: Integer`
- **sampled claim** _[sampled(40)]_ — each assertion held on at least this many samples — `forall (n) where n > 1`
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
  - `(key: [redacted], label: "[redacted]")` == [redacted] _[verified]_ — returned a value

**Evidence:** no decision · CC 1

**Mutation:** not measured

## Tags

| Tag | Propagates | Declares `redacts` |
|-----|:---------:|:----------------:|
| `@Secret` | yes | yes |

## Module evidence

**Evidence:** no decision · CC 2

**Mutation:** not measured

## Trust

| Kind | Declaration | Rests on | Reason |
|------|-------------|----------|--------|
| sampled | `Same` | `sampled claim` | held on 40 sampled case(s) |
