# Module: Examples.TrustEntries

[Source file](../../examples/TrustEntries.trulic)

_Project: `examples`_

## Rationale

> A trust entry (#1047) the examples can show without weakening a claim.
> The examples corpus documents no refused or sampled claim, and builds
> without the stdlib externs, so those kinds show elsewhere: the accepted
> survivors in the policy modules, and the stdlib externs in the HTML
> page's extern justifications.

## Scenarios

- against the run's clock · `IsPastDeadline` · verified
- the deadline itself is not past · `IsPastDeadline` · verified

**Evidence in this build** · source `3bfd4a9bd8fd`

- **Build:** passed
- **Examples:** 2 passed ([IsPastDeadline](Examples.TrustEntries.md#/declarations/function/497350617374446561646c696e65) 2)
- **Forall claims:** none
- **Outcomes:** no decision
- **Mutations:** [1 variant](Examples.TrustEntries.md#/evidence) · 1 detected
- **Trust:** [1 contextual default](Examples.TrustEntries.md#/trust)

## Functions

<a id="/declarations/function/497350617374446561646c696e65"></a>

### `contextual IsPastDeadline`(deadline: `Instant`): `Boolean`

Whether a moment is past a deadline. The first block leaves `Moment` to
the canonical default the verification run supplies, which the module's
Trust section names; the second states it.

**Uses capabilities:** `Moment`

**Rule:** `Moment > deadline`

**Verified behaviors:**

- **against the run's clock** _[verified]_ — listed examples checked
  - `"2000-01-01T00:00:00Z"` == true · `Moment` verification default `2026-01-01T00:00:00Z` _[verified]_ — returned a value
- **the deadline itself is not past** _[verified]_ — listed examples checked
  - <a id="/functions/IsPastDeadline/verify/2/row/1"></a>`("2026-03-01T00:00:00Z", Moment: "2026-03-01T00:00:00Z")` == false _[verified]_ — returned a value

**Evidence:** no decision · CC 1

**Mutation:** 1 variants · 1 by rows

- `> -> >=` (occurrence 1) caught by `Examples.TrustEntries.IsPastDeadline` ["the deadline itself is not past", row 1](Examples.TrustEntries.md#/functions/IsPastDeadline/verify/2/row/1)

<a id="/evidence"></a>

## Module evidence

**Evidence:** no decision · CC 1

**Mutation:** 1 variants · 1 by rows

<a id="/trust"></a>

## Trust

| Kind | Declaration | Rests on | Reason |
|------|-------------|----------|--------|
| contextual default | `IsPastDeadline` | `against the run's clock` | a row omits Moment |

