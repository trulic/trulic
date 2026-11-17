# Module: Docs.Private

## Shapes

### `PublicS`

**Implements:** `T`

| Field | Type |
|-------|------|
| `Value` | `Integer` |

## Private

Only this module uses these declarations: another module cannot import them, and the host cannot call or name them.

### `private type A`

**Base type:** `Integer`

### `private trait T`

| Field | Type |
|-------|------|
| `Value` | `Integer` |

### `private union U`

- **`One`**

### `private enum E`

| Member | Value | Wire string |
|---|---|---|
| `One` | 0 | `One` |

### `private error F`

- **`Bad`**

### `private shape S`

| Field | Type |
|-------|------|
| `Value` | `Integer` |

### `private entity R`

**Identity:** `Id`

| Field | Type |
|-------|------|
| `Id` | `Uuid` |

### `private pure H(n: Integer): Integer`

**Rule:** `n`

## Trust

No trust entries.
