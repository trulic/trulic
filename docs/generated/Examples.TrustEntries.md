# Module: Examples.TrustEntries

_Numeric model: `exact-rational-v1` (language reference §4.8)._

## Rationale

> A trust entry (#1047) the examples can show without weakening a claim.
> The examples corpus documents no refused or sampled claim, and builds
> without the stdlib externs, so those kinds show elsewhere: the accepted
> survivors in the policy modules, and the stdlib externs in the HTML
> page's extern justifications.

## Functions

### `contextual IsPastDeadline(deadline: Instant): Boolean`

Whether a moment is past a deadline. The first block leaves `Moment` to
the canonical default the verification run supplies, which the module's
Trust section names; the second states it.

**Evidence:** 0 outcomes · 0 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 1

**Mutation:** 1 variants · 1 by rows · 0 by defect · 0 by analysis · 0 by proof · 0 equivalent (Z3) · 0 equivalent (Sampled)

**Uses capabilities:** `Moment`

**Verified behaviors:**

- **against the run's clock** _[verified]_
  - `"2000-01-01T00:00:00Z"` == true
- **the deadline itself is not past** _[verified]_
  - `("2026-03-01T00:00:00Z", Moment: "2026-03-01T00:00:00Z")` == false

## Module evidence

**Evidence:** 0 outcomes · 0 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 1

**Mutation:** 1 variants · 1 by rows · 0 by defect · 0 by analysis · 0 by proof · 0 equivalent (Z3) · 0 equivalent (Sampled)

## Trust

**Totals:** 0 outcomes · 0 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 1; mutation: 1 variants · 1 by rows · 0 by defect · 0 by analysis · 0 by proof · 0 equivalent (Z3) · 0 equivalent (Sampled)

| Kind | Declaration | Rests on | Reason |
|------|-------------|----------|--------|
| contextual default | `IsPastDeadline` | `against the run's clock` | a row observes the canonical Moment default |

