# Module: Probe.Entry

## Functions

<a id="/declarations/function/54616b65"></a>

### `pure Take`(a: `Integer`, n: @Secret `Integer`): `Integer`

**Rule:** `1`

**Verified behaviors:**

- **own** _[not run]_
  - `(a: 0, n: [redacted])` == 1

## Tags

| Tag | Propagates | Blocks |
|-----|:---------:|--------|
| `@Secret` | yes | Logging |

## Unions

<a id="/declarations/union/53656174"></a>

### `Seat`

- **`Open`**
- **`Shut`(N: `Integer`)**

**Commands by state:**

| State | `Take` |
| --- | --- |
| `Open` | → `Shut` |
| `Shut` | not allowed |

**State transitions:**

```mermaid
flowchart LR
    Open
    Shut
    __start((" "))
    __start --> Open
    Open -->|"Take"| Shut
```

**Starts as:** `Open`

**Final states:** `Shut`

**Verified transitions:**

- **rows** _[not run]_
  - `Take(Open, 9137)` == Shut(9137) — inferred: `Take(Open, 9137): Seat`, `Shut(9137): Seat`

## Trust

No trust entries.
