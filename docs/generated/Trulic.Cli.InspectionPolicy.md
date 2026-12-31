# Module: Trulic.Cli.InspectionPolicy

[Source file](../../src/Trulic.Cli/InspectionPolicy.trulic)

_Project: `src/Trulic.Cli`_

## Scenarios

- a path belongs to the revision that the application uses · `ReachOf` · verified

**Evidence in this build** · source `d4260b6dd816`

- **Build:** passed
- **Examples:** 5 passed ([ReachOf](Trulic.Cli.InspectionPolicy.md#/declarations/function/52656163684f66) 5)
- **Claims about all inputs:** none
- **Outcomes:** 6 of 6 with passing evidence (6 by examples: [ReachOf](Trulic.Cli.InspectionPolicy.md#/declarations/function/52656163684f66) 6)
- **Would we notice a change?** [10 changes](Trulic.Cli.InspectionPolicy.md#/evidence) · 10 detected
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

## Enums

<a id="/declarations/enum/5265616368"></a>

### `Reach`

A path is possible in the selected assemblies. Only an observation can say which calls ran.

| Member | Value | Wire string |
|---|---|---|
| `Possible` | 0 | `Possible` |
| `Unknown` | 1 | `Unknown` |
| `NoPathFound` | 2 | `NoPathFound` |

## Verification work

- `Trulic.Cli.InspectionPolicy.ReachOf` arguments · routine check · checked the full admitted domain. Population 8 before admission. Distinct inputs 8 of 8, checked 8, excluded 0, lost 0. Evaluator calls 8. Evaluator only. Sources Example 5, Enumeration 5, Draw 1. Independent draws 1. Generator 5, seed 42.
- Exploration · questions 1, failures 0, unresolved 0.
- Inputs from the budget 8. Evaluator calls 8, emitted calls 0, reused observations 0.
- Engine agreements 0, shared defects 0, disagreements 0. Lost inputs 0.

Exploration does not prove a claim. Counts exclude fresh confirmation, reduction and draft comparisons. One input can have several sources.

<a id="/evidence"></a>

## Module evidence

**Evidence:** 6 outcomes · 6 by rows · CC 4

**Mutation:** 10 changes · 10 caught by examples

## Trust

No trust entries.

