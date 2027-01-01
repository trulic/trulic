# Module: Trulic.Cli.InspectionPolicy

[Source file](../../src/Trulic.Cli/InspectionPolicy.trulic)

_Project: `src/Trulic.Cli`_

## Scenarios

- a path belongs to the revision that the application uses · `ReachOf` · verified
- a test cannot supply a missing identity or cross a revision · `MatchOf` · verified

**Evidence in this build** · source `de2b5908e2fc`

- **Build:** passed
- **Examples:** 10 passed ([ReachOf](Trulic.Cli.InspectionPolicy.md#/declarations/function/52656163684f66) 5, [MatchOf](Trulic.Cli.InspectionPolicy.md#/declarations/function/4d617463684f66) 5)
- **Claims about all inputs:** none
- **Outcomes:** 12 of 12 with passing evidence (12 by examples: [ReachOf](Trulic.Cli.InspectionPolicy.md#/declarations/function/52656163684f66) 6, [MatchOf](Trulic.Cli.InspectionPolicy.md#/declarations/function/4d617463684f66) 6)
- **Would we notice a change?** [21 changes](Trulic.Cli.InspectionPolicy.md#/evidence) · 21 detected
- **Assumptions and limits:** none listed in the trust report

## Functions

<a id="/declarations/function/52656163684f66"></a>

### `pure ReachOf`(current: `Boolean`, found: `Boolean`, complete: `Boolean`): [Reach](Trulic.Cli.InspectionPolicy.md#/declarations/enum/5265616368)

A resolved path still counts if the search cannot follow another call.

**Rule:**

<details><summary>Source</summary>

```trulic
{
    if (!current) {
        return Reach.Unknown
    }
    if (found) {
        return Reach.Possible
    }
    return complete ? Reach.NoPathFound : Reach.Unknown
}
```

</details>

**Verified behaviors:**

- **a path belongs to the revision that the application uses** _[verified]_ — listed examples checked
  - <a id="/functions/ReachOf/verify/1/row/1"></a>`(current: false, found: true, complete: true)` == Reach.Unknown _[verified]_ — returned a value
  - <a id="/functions/ReachOf/verify/1/row/2"></a>`(current: true, found: true, complete: false)` == Reach.Possible _[verified]_ — returned a value
  - <a id="/functions/ReachOf/verify/1/row/3"></a>`(current: true, found: true, complete: true)` == Reach.Possible _[verified]_ — returned a value
  - <a id="/functions/ReachOf/verify/1/row/4"></a>`(current: true, found: false, complete: false)` == Reach.Unknown _[verified]_ — returned a value
  - <a id="/functions/ReachOf/verify/1/row/5"></a>`(current: true, found: false, complete: true)` == Reach.NoPathFound _[verified]_ — returned a value

**Evidence:** 6 outcomes · 6 by rows · CC 4

**Mutation:** 10 changes · 10 caught by examples

- `(current: Boolean, found: Boolean) -> (found: Boolean, current: Boolean)` (occurrence 1) caught by `Trulic.Cli.InspectionPolicy.ReachOf` ["a path belongs to the revision that the application uses", row 1](Trulic.Cli.InspectionPolicy.md#/functions/ReachOf/verify/1/row/1), `Trulic.Cli.InspectionPolicy.ReachOf` ["a path belongs to the revision that the application uses", row 5](Trulic.Cli.InspectionPolicy.md#/functions/ReachOf/verify/1/row/5)
- `(found: Boolean, complete: Boolean) -> (complete: Boolean, found: Boolean)` (occurrence 1) caught by `Trulic.Cli.InspectionPolicy.ReachOf` ["a path belongs to the revision that the application uses", row 2](Trulic.Cli.InspectionPolicy.md#/functions/ReachOf/verify/1/row/2), `Trulic.Cli.InspectionPolicy.ReachOf` ["a path belongs to the revision that the application uses", row 5](Trulic.Cli.InspectionPolicy.md#/functions/ReachOf/verify/1/row/5)
- `if (!current) { … } -> (removed)` (occurrence 1) caught by `Trulic.Cli.InspectionPolicy.ReachOf` ["a path belongs to the revision that the application uses", row 1](Trulic.Cli.InspectionPolicy.md#/functions/ReachOf/verify/1/row/1)
- `!current -> current` (occurrence 1) caught by `Trulic.Cli.InspectionPolicy.ReachOf` ["a path belongs to the revision that the application uses", row 1](Trulic.Cli.InspectionPolicy.md#/functions/ReachOf/verify/1/row/1), `Trulic.Cli.InspectionPolicy.ReachOf` ["a path belongs to the revision that the application uses", row 2](Trulic.Cli.InspectionPolicy.md#/functions/ReachOf/verify/1/row/2), `Trulic.Cli.InspectionPolicy.ReachOf` ["a path belongs to the revision that the application uses", row 3](Trulic.Cli.InspectionPolicy.md#/functions/ReachOf/verify/1/row/3), `Trulic.Cli.InspectionPolicy.ReachOf` ["a path belongs to the revision that the application uses", row 5](Trulic.Cli.InspectionPolicy.md#/functions/ReachOf/verify/1/row/5)
- `Reach.Unknown -> Reach.NoPathFound` (occurrence 1) caught by `Trulic.Cli.InspectionPolicy.ReachOf` ["a path belongs to the revision that the application uses", row 1](Trulic.Cli.InspectionPolicy.md#/functions/ReachOf/verify/1/row/1)
- `if (found) { … } -> (removed)` (occurrence 1) caught by `Trulic.Cli.InspectionPolicy.ReachOf` ["a path belongs to the revision that the application uses", row 2](Trulic.Cli.InspectionPolicy.md#/functions/ReachOf/verify/1/row/2), `Trulic.Cli.InspectionPolicy.ReachOf` ["a path belongs to the revision that the application uses", row 3](Trulic.Cli.InspectionPolicy.md#/functions/ReachOf/verify/1/row/3)
- `Reach.Possible -> Reach.Unknown` (occurrence 1) caught by `Trulic.Cli.InspectionPolicy.ReachOf` ["a path belongs to the revision that the application uses", row 2](Trulic.Cli.InspectionPolicy.md#/functions/ReachOf/verify/1/row/2), `Trulic.Cli.InspectionPolicy.ReachOf` ["a path belongs to the revision that the application uses", row 3](Trulic.Cli.InspectionPolicy.md#/functions/ReachOf/verify/1/row/3)
- `complete ? … -> !complete ? …` (occurrence 1) caught by `Trulic.Cli.InspectionPolicy.ReachOf` ["a path belongs to the revision that the application uses", row 4](Trulic.Cli.InspectionPolicy.md#/functions/ReachOf/verify/1/row/4), `Trulic.Cli.InspectionPolicy.ReachOf` ["a path belongs to the revision that the application uses", row 5](Trulic.Cli.InspectionPolicy.md#/functions/ReachOf/verify/1/row/5)
- `Reach.NoPathFound -> Reach.Possible` (occurrence 1) caught by `Trulic.Cli.InspectionPolicy.ReachOf` ["a path belongs to the revision that the application uses", row 5](Trulic.Cli.InspectionPolicy.md#/functions/ReachOf/verify/1/row/5)
- `Reach.Unknown -> Reach.NoPathFound` (occurrence 2) caught by `Trulic.Cli.InspectionPolicy.ReachOf` ["a path belongs to the revision that the application uses", row 4](Trulic.Cli.InspectionPolicy.md#/functions/ReachOf/verify/1/row/4)

<a id="/declarations/function/4d617463684f66"></a>

### `pure MatchOf`(sameApplication: `Boolean`, identified: `Boolean`, sameRule: `Boolean`): [HostMatch](Trulic.Cli.InspectionPolicy.md#/declarations/enum/486f73744d61746368)

A test can describe a comparison only for the application and command that the reviewer selected.

**Rule:**

<details><summary>Source</summary>

```trulic
{
    if (!sameApplication) {
        return HostMatch.StaleApplication
    }
    if (!identified) {
        return HostMatch.Unresolved
    }
    return sameRule ? HostMatch.Current : HostMatch.StaleRule
}
```

</details>

**Verified behaviors:**

- **a test cannot supply a missing identity or cross a revision** _[verified]_ — listed examples checked
  - <a id="/functions/MatchOf/verify/1/row/1"></a>`(sameApplication: false, identified: true, sameRule: true)` == HostMatch.StaleApplication _[verified]_ — returned a value
  - <a id="/functions/MatchOf/verify/1/row/2"></a>`(sameApplication: false, identified: false, sameRule: false)` == HostMatch.StaleApplication _[verified]_ — returned a value
  - <a id="/functions/MatchOf/verify/1/row/3"></a>`(sameApplication: true, identified: false, sameRule: false)` == HostMatch.Unresolved _[verified]_ — returned a value
  - <a id="/functions/MatchOf/verify/1/row/4"></a>`(sameApplication: true, identified: true, sameRule: false)` == HostMatch.StaleRule _[verified]_ — returned a value
  - <a id="/functions/MatchOf/verify/1/row/5"></a>`(sameApplication: true, identified: true, sameRule: true)` == HostMatch.Current _[verified]_ — returned a value

**Evidence:** 6 outcomes · 6 by rows · CC 4

**Mutation:** 11 changes · 11 caught by examples

- `(sameApplication: Boolean, identified: Boolean) -> (identified: Boolean, sameApplication: Boolean)` (occurrence 1) caught by `Trulic.Cli.InspectionPolicy.MatchOf` ["a test cannot supply a missing identity or cross a revision", row 1](Trulic.Cli.InspectionPolicy.md#/functions/MatchOf/verify/1/row/1), `Trulic.Cli.InspectionPolicy.MatchOf` ["a test cannot supply a missing identity or cross a revision", row 3](Trulic.Cli.InspectionPolicy.md#/functions/MatchOf/verify/1/row/3)
- `(identified: Boolean, sameRule: Boolean) -> (sameRule: Boolean, identified: Boolean)` (occurrence 1) caught by `Trulic.Cli.InspectionPolicy.MatchOf` ["a test cannot supply a missing identity or cross a revision", row 4](Trulic.Cli.InspectionPolicy.md#/functions/MatchOf/verify/1/row/4)
- `if (!sameApplication) { … } -> (removed)` (occurrence 1) caught by `Trulic.Cli.InspectionPolicy.MatchOf` ["a test cannot supply a missing identity or cross a revision", row 1](Trulic.Cli.InspectionPolicy.md#/functions/MatchOf/verify/1/row/1), `Trulic.Cli.InspectionPolicy.MatchOf` ["a test cannot supply a missing identity or cross a revision", row 2](Trulic.Cli.InspectionPolicy.md#/functions/MatchOf/verify/1/row/2)
- `!sameApplication -> sameApplication` (occurrence 1) caught by `Trulic.Cli.InspectionPolicy.MatchOf` ["a test cannot supply a missing identity or cross a revision", row 1](Trulic.Cli.InspectionPolicy.md#/functions/MatchOf/verify/1/row/1), `Trulic.Cli.InspectionPolicy.MatchOf` ["a test cannot supply a missing identity or cross a revision", row 2](Trulic.Cli.InspectionPolicy.md#/functions/MatchOf/verify/1/row/2), `Trulic.Cli.InspectionPolicy.MatchOf` ["a test cannot supply a missing identity or cross a revision", row 3](Trulic.Cli.InspectionPolicy.md#/functions/MatchOf/verify/1/row/3), `Trulic.Cli.InspectionPolicy.MatchOf` ["a test cannot supply a missing identity or cross a revision", row 4](Trulic.Cli.InspectionPolicy.md#/functions/MatchOf/verify/1/row/4), `Trulic.Cli.InspectionPolicy.MatchOf` ["a test cannot supply a missing identity or cross a revision", row 5](Trulic.Cli.InspectionPolicy.md#/functions/MatchOf/verify/1/row/5)
- `HostMatch.StaleApplication -> HostMatch.StaleRule` (occurrence 1) caught by `Trulic.Cli.InspectionPolicy.MatchOf` ["a test cannot supply a missing identity or cross a revision", row 1](Trulic.Cli.InspectionPolicy.md#/functions/MatchOf/verify/1/row/1), `Trulic.Cli.InspectionPolicy.MatchOf` ["a test cannot supply a missing identity or cross a revision", row 2](Trulic.Cli.InspectionPolicy.md#/functions/MatchOf/verify/1/row/2)
- `if (!identified) { … } -> (removed)` (occurrence 1) caught by `Trulic.Cli.InspectionPolicy.MatchOf` ["a test cannot supply a missing identity or cross a revision", row 3](Trulic.Cli.InspectionPolicy.md#/functions/MatchOf/verify/1/row/3)
- `!identified -> identified` (occurrence 1) caught by `Trulic.Cli.InspectionPolicy.MatchOf` ["a test cannot supply a missing identity or cross a revision", row 3](Trulic.Cli.InspectionPolicy.md#/functions/MatchOf/verify/1/row/3), `Trulic.Cli.InspectionPolicy.MatchOf` ["a test cannot supply a missing identity or cross a revision", row 4](Trulic.Cli.InspectionPolicy.md#/functions/MatchOf/verify/1/row/4), `Trulic.Cli.InspectionPolicy.MatchOf` ["a test cannot supply a missing identity or cross a revision", row 5](Trulic.Cli.InspectionPolicy.md#/functions/MatchOf/verify/1/row/5)
- `HostMatch.Unresolved -> HostMatch.Current` (occurrence 1) caught by `Trulic.Cli.InspectionPolicy.MatchOf` ["a test cannot supply a missing identity or cross a revision", row 3](Trulic.Cli.InspectionPolicy.md#/functions/MatchOf/verify/1/row/3)
- `sameRule ? … -> !sameRule ? …` (occurrence 1) caught by `Trulic.Cli.InspectionPolicy.MatchOf` ["a test cannot supply a missing identity or cross a revision", row 4](Trulic.Cli.InspectionPolicy.md#/functions/MatchOf/verify/1/row/4), `Trulic.Cli.InspectionPolicy.MatchOf` ["a test cannot supply a missing identity or cross a revision", row 5](Trulic.Cli.InspectionPolicy.md#/functions/MatchOf/verify/1/row/5)
- `HostMatch.Current -> HostMatch.StaleApplication` (occurrence 1) caught by `Trulic.Cli.InspectionPolicy.MatchOf` ["a test cannot supply a missing identity or cross a revision", row 5](Trulic.Cli.InspectionPolicy.md#/functions/MatchOf/verify/1/row/5)
- `HostMatch.StaleRule -> HostMatch.Unresolved` (occurrence 1) caught by `Trulic.Cli.InspectionPolicy.MatchOf` ["a test cannot supply a missing identity or cross a revision", row 4](Trulic.Cli.InspectionPolicy.md#/functions/MatchOf/verify/1/row/4)

## Enums

<a id="/declarations/enum/5265616368"></a>

### `Reach`

A path is possible in the selected assemblies. Only an observation can say which calls ran.

| Member | Value | Wire string |
|---|---|---|
| `Possible` | 0 | `Possible` |
| `Unknown` | 1 | `Unknown` |
| `NoPathFound` | 2 | `NoPathFound` |

<a id="/declarations/enum/486f73744d61746368"></a>

### `HostMatch`

| Member | Value | Wire string |
|---|---|---|
| `Current` | 0 | `Current` |
| `StaleApplication` | 1 | `StaleApplication` |
| `StaleRule` | 2 | `StaleRule` |
| `Unresolved` | 3 | `Unresolved` |

## Verification work

- `Trulic.Cli.InspectionPolicy.ReachOf` arguments · routine check · checked the full admitted domain. Population 8 before admission. Distinct inputs 8 of 8, checked 8, excluded 0, lost 0. Evaluator calls 8. Evaluator only. Sources Example 5, Enumeration 5, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Cli.InspectionPolicy.MatchOf` arguments · routine check · checked the full admitted domain. Population 8 before admission. Distinct inputs 8 of 8, checked 8, excluded 0, lost 0. Evaluator calls 8. Evaluator only. Sources Example 5, Enumeration 6, Draw 1. Independent draws 1. Generator 5, seed 42.
- Exploration · questions 2, failures 0, unresolved 0.
- Inputs from the budget 16. Evaluator calls 16, emitted calls 0, reused observations 0.
- Engine agreements 0, shared defects 0, disagreements 0. Lost inputs 0.

Exploration does not prove a claim. Counts exclude fresh confirmation, reduction and draft comparisons. One input can have several sources.

<a id="/evidence"></a>

## Module evidence

**Evidence:** 12 outcomes · 12 by rows · CC 8

**Mutation:** 21 changes · 21 caught by examples

## Trust

No trust entries.

