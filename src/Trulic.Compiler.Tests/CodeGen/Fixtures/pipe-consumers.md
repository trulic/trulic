# Module: Probe.Pipes

## Functions

<a id="/declarations/function/46"></a>

### `pure F`(a: `Boolean`): `Boolean`

**Preconditions:**

- `a || !a` rejects `"a\|b"`

**Rule:** `a`

**Verified behaviors:**

- **values** _[not run]_
  - `true || false` == true — inferred: `true || false: Boolean`
  - `Send` is not allowed on `Box { Text: "a|b" }`

**Verified through callers:** credited

- `F(true || false) from Host.row`

**Forall claims:**

- **all** _[not run]_ — `forall (a: Boolean) where a || !a`
  - `true || false` == true — inferred: `true || false: Boolean`

## Shapes

### `Box`

| Field | Type |
|-------|------|
| `Text` | `String` |

**Initial record:** `Text: "a|b"`

## Trust

No trust entries.
