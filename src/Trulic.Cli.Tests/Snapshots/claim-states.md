# Module: Test.Docs.States

_Numeric model: `exact-rational-v1` (language reference §4.8)._

## Tags

| Tag | Propagates | Blocks | Parameters |
|-----|:---------:|--------|------------|
| `@Secret` | yes | Logging | — |

## Functions

### `pure Same(n: Integer): Integer`

**Evidence:** 0 outcomes · 0 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 1

**Mutation:** not measured

**Verified behaviors:**

- **verified rows** _[verified]_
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

- **proven claim** _[proven]_ — `forall (n)`
  - Assumption evidence: assumptions of the proven claim
  - `n` == n — inferred: `n: Integer`
- **sampled claim** _[sampled(40)]_ — `forall (n) where n > 1`
  - `n` == n — inferred: `n: Integer`
- **skipped claim** _[skipped: rows failed]_ — `forall (n) where n > 0`
  - `n` == n — inferred: `n: Integer`

### `pure Differs(key: @Secret String, label: String): Boolean`

**Evidence:** 0 outcomes · 0 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 1

**Mutation:** not measured

**Verified behaviors:**

- **keys** _[verified]_
  - `(key: [redacted], label: "[redacted]")` == true

## Module evidence

**Evidence:** 0 outcomes · 0 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 2

**Mutation:** not measured

## Trust

**Totals:** 0 outcomes · 0 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 2; mutation: not measured

| Kind | Declaration | Rests on | Reason |
|------|-------------|----------|--------|
| sampled | `Same` | `sampled claim` | held on 40 sampled case(s) |
