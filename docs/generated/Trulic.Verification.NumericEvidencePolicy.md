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

## Module evidence

**Evidence:** 0 outcomes · 0 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 2

**Mutation:** 8 variants · 6 by rows · 0 by defect · 0 by analysis · 0 by proof · 2 equivalent (Z3) · 0 equivalent (Sampled)

## Trust

**Totals:** 0 outcomes · 0 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 2; mutation: 8 variants · 6 by rows · 0 by defect · 0 by analysis · 0 by proof · 2 equivalent (Z3) · 0 equivalent (Sampled)

No trust entries.

