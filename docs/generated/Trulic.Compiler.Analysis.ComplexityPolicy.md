# Module: Trulic.Compiler.Analysis.ComplexityPolicy

_Project: `src/Trulic.Compiler`_

## Rationale

> A configured maximum is a source style ceiling for each executable owner.
> Coverage obligations do not depend on this decision.

**Claims:** verified

## Functions

<a id="/declarations/function/45786365656473"></a>

### `pure Exceeds`(cc: `Integer`, maximum: `Integer`): `Boolean`

**Rule:** `cc > maximum`

**Verified behaviors:**

- **Strict ceiling** _[verified]_ — listed examples checked
  - `(cc: 5, maximum: 6)` == false _[verified]_ — returned a value
  - `(cc: 6, maximum: 6)` == false _[verified]_ — returned a value
  - `(cc: 7, maximum: 6)` == true _[verified]_ — returned a value
  - `(cc: 1, maximum: 1)` == false _[verified]_ — returned a value
  - `(cc: 2, maximum: 1)` == true _[verified]_ — returned a value
  - `(cc: 2147483647, maximum: 2147483647)` == false _[verified]_ — returned a value

**Evidence:** no decision · CC 1

**Mutation:** 2 variants · 2 by rows

## Module evidence

**Evidence:** no decision · CC 1

**Mutation:** 2 variants · 2 by rows

## Trust

No trust entries.

