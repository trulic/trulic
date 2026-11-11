# Module: Trulic.Compiler.Analysis.ComplexityPolicy

_Numeric model: `exact-rational-v1` (language reference §4.8)._

## Rationale

> A configured maximum is a source style ceiling for each executable owner.
> Coverage obligations do not depend on this decision.

## Functions

### `pure Exceeds(cc: Integer, maximum: Integer): Boolean`

**Evidence:** 0 outcomes · 0 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 1

**Mutation:** 2 variants · 2 by rows · 0 by defect · 0 by analysis · 0 by proof · 0 equivalent (Z3) · 0 equivalent (Sampled)

**Verified behaviors:**

- **Strict ceiling** _[verified]_
  - `(cc: 5, maximum: 6)` == false
  - `(cc: 6, maximum: 6)` == false
  - `(cc: 7, maximum: 6)` == true
  - `(cc: 1, maximum: 1)` == false
  - `(cc: 2, maximum: 1)` == true
  - `(cc: 2147483647, maximum: 2147483647)` == false

## Module evidence

**Evidence:** 0 outcomes · 0 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 1

**Mutation:** 2 variants · 2 by rows · 0 by defect · 0 by analysis · 0 by proof · 0 equivalent (Z3) · 0 equivalent (Sampled)

## Trust

**Totals:** 0 outcomes · 0 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 1; mutation: 2 variants · 2 by rows · 0 by defect · 0 by analysis · 0 by proof · 0 equivalent (Z3) · 0 equivalent (Sampled)

No trust entries.

