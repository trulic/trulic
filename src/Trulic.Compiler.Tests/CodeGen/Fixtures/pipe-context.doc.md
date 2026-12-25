# Module: Probe.Pipes

## Scenarios

- values · `Formula` · not run
- arms · `Cases` · not run
- literal · `Literal` · not run
- gate · `Gate` · not run

## Functions

<a id="/declarations/function/466f726d756c61"></a>

### `pure Formula`(a: `Boolean`, b: `Boolean`): `Boolean`

**Rule:** `a || b`

**Verified behaviors:**

- **values** _[not run]_
  - `(a: false, b: false)` == false
  - `(a: true, b: false)` == true

<a id="/declarations/function/4361736573"></a>

### `pure Cases`(a: `Boolean`, b: `Boolean`): `Boolean`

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

<a id="/declarations/function/4c69746572616c"></a>

### `pure Literal`(): `String`

**Rule:** `"a\\|b"`

**Verified behaviors:**

- **literal** _[not run]_
  - `()` == "a\\\\\|b"

## Types

<a id="/declarations/alias/47617465"></a>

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
