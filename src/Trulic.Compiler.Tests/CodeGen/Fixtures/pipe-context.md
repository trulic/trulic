# Module: Probe.Pipes

## Functions

### `pure Formula(a: Boolean, b: Boolean): Boolean`

**Rule:** `a || b`

**Verified behaviors:**

- **values** _[not run]_
  - `(a: false, b: false)` == false
  - `(a: true, b: false)` == true

### `pure Cases(a: Boolean, b: Boolean): Boolean`

**Rule:** cases of `a || b`

| case | result |
|---|---|
| `true` | `true` |
| `false` | `false` |

_No run joined these cases to examples._

**Verified behaviors:**

- **arms** _[not run]_
  - `(a: false, b: false)` == false
  - `(a: true, b: false)` == true

### `pure Literal(): String`

**Rule:** `"a\\|b"`

**Verified behaviors:**

- **literal** _[not run]_
  - `()` == "a\\\|b"

## Types

### `Gate`

**Base type:** `Boolean`

**Constraints:**

- `value || value` rejects `InvalidGate("a|b")`

**Verified construction:**

- **gate** _[not run]_
  - `false` rejects InvalidGate — inferred: `InvalidGate: ValidationError`
  - `true` == true

## Trust

No trust entries.

