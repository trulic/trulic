# Module: Probe.Entry

## Scenarios

- own · `Take` · not run
- rows · `Seat` · not run

## Functions

<a id="/declarations/function/54616b65"></a>

### `pure Take`(\_a: `Integer`, \_n: @Secret `Integer`): `Integer`

**Rule:** `1`

**Verified behaviors:**

- **own** _[not run]_
  - `(_a: 0, _n: [redacted])` == 1

## Tags

| Tag | Propagates | Declares `redacts` |
|-----|:---------:|:----------------:|
| `@Secret` | yes | yes |

## Unions

<a id="/declarations/union/53656174"></a>

### `Seat`

- **`Open`**
- **`Shut`(N: `Integer`)**

**Creation and restoration:**

- **Creation mode:** `init-state` (`init Open`)
- **Create:** `Seat.Open` (declared `init` state)
- **Create:** `Seat.Parse(...)`, `Input<Seat>`, and ordinary JSON accept `Open` only and reject non-initial cases with `InvalidInitialState`
- **Restore:** `DomainRestorer.Restore<Seat>(...)` and `JsonSerializer` with `restorer.CreateJsonOptions()`
- **Restore:** Requires a complete saved state; accepts any declared case passing current checks (including unreachable cases and unions without `init`)
- **Host choice:** Host chooses creation (`Parse`, `Input<T>`, ordinary `JsonSerializer`) for new external input, or explicit persistence restoration (`DomainRestorer.Restore<T>` / `restorer.CreateJsonOptions()`) for saved state.
- **Reachable from creation:** `Open`, `Shut`
- **Restorable only (not reachable from creation):** _none_

**State commands:**

- <a id="/unions/Seat/command/Take"></a>`Take(n: Integer)`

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

- `Take · Open → Shut` · ○ Declared · no recorded evidence

**Starts as:** `Open`

**Final states:** `Shut`

**Verified transitions:**

- **rows** _[not run]_
  - `Take(Open, 9137)` == Shut(9137) — inferred: `Take(Open, 9137): Seat`, `Shut(9137): Seat` _(starts in `init`)_

## Trust

No trust entries.
