# Module: Probe.Use

## Functions

<a id="/declarations/function/426164"></a>

### `pure Bad`(pin: `Integer`): `Boolean`

**Rule:** `true`

**Verified behaviors:**

- **own** _[not run]_
  - `0` == true

## Tags

| Tag | Propagates | Blocks |
|-----|:---------:|--------|
| `@Secret` | yes | Logging |

## Unions

<a id="/declarations/union/446f6f72"></a>

### `Door`

- **`Open`**
- **`Shut`**

**Commands by state:**

| State | `Close` |
| --- | --- |
| `Open` | → `Shut` `check n > 0 rejects Fault.Bad(0)` |
| `Shut` | not allowed |

**State transitions:**

```mermaid
flowchart LR
    Open
    Shut
    __start((" "))
    __start --> Open
    Open -->|"Close"| Shut
```

**Starts as:** `Open`

**Final states:** `Shut`

**Verified transitions:**

- **rows** _[not run]_
  - `Close(Door.Open, 0)` rejects Bad(0) — inferred: `Close(Door.Open, 0): Door`, `Bad(0): Fault`
  - `Close(Door.Open, 1)` == Door.Shut — inferred: `Close(Door.Open, 1): Door`

## Errors

<a id="/declarations/error/4661756c74"></a>

### `Fault`

- **`Bad`(N: `Integer`)**

## Trust

No trust entries.
