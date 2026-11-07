# Module: Docs.Private

_Numeric model: `exact-rational-v1` (language reference §4.8)._

## Shapes

### `PublicS`

**Implements:** `T`

| Field | Type | Tags | Description |
|-------|------|------|-------------|
| `Value` | `Integer` | — | — |

## Private

Only this module uses these declarations: another module cannot import them, and the host cannot call or name them.

### `private type A`

**Base type:** `Integer`

### `private trait T`

| Field | Type | Tags | Description |
|-------|------|------|-------------|
| `Value` | `Integer` | — | — |

### `private union U`

- **`One`**

### `private enum E`

| Member | Value | Wire string | Description |
|---|---|---|---|
| `One` | 0 | `One` | — |

### `private error F`

- **`Bad`**

### `private shape S`

| Field | Type | Tags | Description |
|-------|------|------|-------------|
| `Value` | `Integer` | — | — |

### `private entity R`

**Identity:** `Id`

| Field | Type | Tags | Description |
|-------|------|------|-------------|
| `Id` | `Uuid` | — | — |

### `private pure H(n: Integer): Integer`

## Trust

No trust entries.
