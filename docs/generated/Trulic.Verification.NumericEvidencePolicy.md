# Module: Trulic.Verification.NumericEvidencePolicy

_Numeric model: `exact-rational-v1` (language reference §4.8)._

## Functions

### `pure AdmitsModel(algebraic: Boolean, realQuantifier: Boolean, completeQuery: Boolean): Boolean`

Concrete Rational evidence requires a complete query and rational assignments.

**Evidence:** 0 outcomes · 0 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 1

**Mutation:** 6 variants · 5 by rows · 0 by defect · 0 by analysis · 0 by proof · 1 equivalent (Z3) · 0 equivalent (Sampled)

**Verified behaviors:**

- **all model evidence states** _[verified]_
  - `(algebraic: false, realQuantifier: false, completeQuery: true)` == true
  - `(algebraic: true, realQuantifier: false, completeQuery: true)` == false
  - `(algebraic: false, realQuantifier: true, completeQuery: true)` == false
  - `(algebraic: true, realQuantifier: true, completeQuery: true)` == false
  - `(algebraic: false, realQuantifier: false, completeQuery: false)` == false
  - `(algebraic: true, realQuantifier: false, completeQuery: false)` == false
  - `(algebraic: false, realQuantifier: true, completeQuery: false)` == false
  - `(algebraic: true, realQuantifier: true, completeQuery: false)` == false

### `pure RequiresUniversalDefinedness(unsatisfiable: Boolean, hasOperations: Boolean): Boolean`

An absence query must also prove that excluded operational defects cannot occur.

**Evidence:** 0 outcomes · 0 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 1

**Mutation:** 2 variants · 1 by rows · 0 by defect · 0 by analysis · 0 by proof · 1 equivalent (Z3) · 0 equivalent (Sampled)

**Verified behaviors:**

- **all absence evidence states** _[verified]_
  - `(unsatisfiable: false, hasOperations: false)` == false
  - `(unsatisfiable: false, hasOperations: true)` == false
  - `(unsatisfiable: true, hasOperations: false)` == false
  - `(unsatisfiable: true, hasOperations: true)` == true

### `pure EncodesDecimalGrid(places: Integer): Boolean`

Bounds backend numeral work, not the mathematical value or runtime precision.

**Evidence:** 0 outcomes · 0 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 1

**Mutation:** 1 variants · 1 by rows · 0 by defect · 0 by analysis · 0 by proof · 0 equivalent (Z3) · 0 equivalent (Sampled)

**Verified behaviors:**

- **encoding allocation boundary** _[verified]_
  - `0` == true
  - `28` == true
  - `1024` == true
  - `1025` == false
  - `10000000` == false
  - `2147483647` == false

## Module evidence

**Evidence:** 0 outcomes · 0 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 3

**Mutation:** 9 variants · 7 by rows · 0 by defect · 0 by analysis · 0 by proof · 2 equivalent (Z3) · 0 equivalent (Sampled)

## Trust

**Totals:** 0 outcomes · 0 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 3; mutation: 9 variants · 7 by rows · 0 by defect · 0 by analysis · 0 by proof · 2 equivalent (Z3) · 0 equivalent (Sampled)

No trust entries.

