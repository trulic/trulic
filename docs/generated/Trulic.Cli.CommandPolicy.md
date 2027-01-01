# Module: Trulic.Cli.CommandPolicy

[Source file](../../src/Trulic.Cli/CommandPolicy.trulic)

_Project: `src/Trulic.Cli`_

**Imports:** [Trulic.Verification.DiscoveryPolicy](Trulic.Verification.DiscoveryPolicy.md) { Answer }, [Trulic.Verification.ExplorationPolicy](Trulic.Verification.ExplorationPolicy.md) { Reproduction }

## Scenarios

- an explicit request and the first invalid option · `Explore` · verified
- either setting can turn discovery off · `Discover` · verified
- only a disagreement calls for a fault report · `DiscoveryFault` · verified
- check fails on either condition, a fix reports skipped files first · `Fix` · verified
- a successful replay confirms a failure · `Replay` · verified
- host inputs need an application and test entries need an assembly · `Inspect` · verified
- only an acknowledgement requires a reason · `Review` · verified
- filters combine by union · `IncludeDecision` · verified
- only check fails on a complete report with errors · `DecisionFails` · verified
- only a project can contain host files · `ValidLayout` · verified
- an omitted option keeps the project value · `Effective` · verified

**Evidence in this build** · source `c4d4bd6c87c9`

- **Build:** passed
- **Examples:** 75 passed ([Explore](Trulic.Cli.CommandPolicy.md#/declarations/function/4578706c6f7265) 19, [Discover](Trulic.Cli.CommandPolicy.md#/declarations/function/446973636f766572) 4, [DiscoveryFault](Trulic.Cli.CommandPolicy.md#/declarations/function/446973636f766572794661756c74) 4, [Fix](Trulic.Cli.CommandPolicy.md#/declarations/function/466978) 8, [Replay](Trulic.Cli.CommandPolicy.md#/declarations/function/5265706c6179) 4, [Inspect](Trulic.Cli.CommandPolicy.md#/declarations/function/496e7370656374) 8, [Review](Trulic.Cli.CommandPolicy.md#/declarations/function/526576696577) 5, [IncludeDecision](Trulic.Cli.CommandPolicy.md#/declarations/function/496e636c7564654465636973696f6e) 11, [DecisionFails](Trulic.Cli.CommandPolicy.md#/declarations/function/4465636973696f6e4661696c73) 4, [ValidLayout](Trulic.Cli.CommandPolicy.md#/declarations/function/56616c69644c61796f7574) 4, [Effective](Trulic.Cli.CommandPolicy.md#/declarations/function/456666656374697665) 4)
- **Claims about all inputs:** none
- **Outcomes:** 87 of 87 with passing evidence (87 by examples: [Explore](Trulic.Cli.CommandPolicy.md#/declarations/function/4578706c6f7265) 38, [Fix](Trulic.Cli.CommandPolicy.md#/declarations/function/466978) 5, [Replay](Trulic.Cli.CommandPolicy.md#/declarations/function/5265706c6179) 4, [Inspect](Trulic.Cli.CommandPolicy.md#/declarations/function/496e7370656374) 18, [Review](Trulic.Cli.CommandPolicy.md#/declarations/function/526576696577) 12, [Effective](Trulic.Cli.CommandPolicy.md#/declarations/function/456666656374697665) 10)
- **Would we notice a change?** [125 changes](Trulic.Cli.CommandPolicy.md#/evidence) · 120 detected · 5 equivalent
- **Assumptions and limits:** none listed in the trust report

## Private

Only this module uses these declarations: another module cannot import them, and the host cannot call or name them.

<a id="/declarations/const/44656661756c7473"></a>

### `private const Defaults`

**Type:** [SearchOptions](Trulic.Cli.CommandPolicy.md#/declarations/shape/5365617263684f7074696f6e73)

**Defined as:** `SearchOptions { Show: false, Rule: None, Budget: None, Seed: None, Engines: None, Claims: None }`

<a id="/declarations/const/50726f6a656374"></a>

### `private const Project`

**Type:** [SearchSettings](Trulic.Cli.CommandPolicy.md#/declarations/shape/53656172636853657474696e6773)

**Defined as:** `SearchSettings { Rule: Some("Shop.Fee"), Budget: 50, Seed: 42, Engines: "evaluator", Claims: true }`

<a id="/declarations/enum/46697853756d6d617279"></a>

### `private enum FixSummary`

| Member | Value | Wire string |
|---|---|---|
| `WouldChange` | 0 | `WouldChange` |
| `WouldSkip` | 1 | `WouldSkip` |
| `Skipped` | 2 | `Skipped` |
| `Fixed` | 3 | `Fixed` |
| `Unchanged` | 4 | `Unchanged` |

<a id="/declarations/enum/5265706c61794f7574636f6d65"></a>

### `private enum ReplayOutcome`

| Member | Value | Wire string |
|---|---|---|
| `Reproduced` | 0 | `reproduced` |
| `Stale` | 1 | `stale` |
| `Irreproducible` | 2 | `irreproducible` |
| `Incomplete` | 3 | `incomplete` |

<a id="/declarations/enum/4d697373696e67"></a>

### `private enum Missing`

| Member | Value | Wire string |
|---|---|---|
| `Nothing` | 0 | `Nothing` |
| `Application` | 1 | `Application` |
| `Tests` | 2 | `Tests` |
| `SelectionOrReviewer` | 3 | `SelectionOrReviewer` |
| `Reason` | 4 | `Reason` |

<a id="/declarations/error/4578706c6f72654572726f72"></a>

### `private error ExploreError`

- **`Disabled`**
- **`Rule`**
- **`Budget`**
- **`Seed`**
- **`Engines`**
- **`Claims`**

<a id="/declarations/shape/5365617263684f7074696f6e73"></a>

### `private shape SearchOptions`

| Field | Type |
|-------|------|
| `Show` | `Boolean` |
| `Rule` | `Option<String>` |
| `Budget` | `Option<Integer>` |
| `Seed` | `Option<Integer>` |
| `Engines` | `Option<String>` |
| `Claims` | `Option<String>` |

<a id="/declarations/shape/53656172636853657474696e6773"></a>

### `private shape SearchSettings`

| Field | Type |
|-------|------|
| `Rule` | `Option<String>` |
| `Budget` | `Integer` |
| `Seed` | `Integer` |
| `Engines` | `String` |
| `Claims` | `Boolean` |

<a id="/declarations/function/4578706c6f7265"></a>

### `private pure Explore`(options: [SearchOptions](Trulic.Cli.CommandPolicy.md#/declarations/shape/5365617263684f7074696f6e73), disabled: `Boolean`, maximum: `Integer`): `Boolean`

An explicit request changes what the build reports. A conflict with --no-explore takes priority.

**Rejects:** [ExploreError](Trulic.Cli.CommandPolicy.md#/declarations/error/4578706c6f72654572726f72)

**Rule:**

<details><summary>Source</summary>

```trulic
{
    let requested = options != Defaults
    if (disabled && requested) {
        reject ExploreError.Disabled
    }
    if (options.Rule == Some("")) {
        reject ExploreError.Rule
    }
    if (options.Budget != None && (options.Budget.Value < 1 || options.Budget.Value > maximum)) {
        reject ExploreError.Budget
    }
    if (options.Seed != None && options.Seed.Value < 0) {
        reject ExploreError.Seed
    }
    if (options.Engines != None && options.Engines != Some("both") && options.Engines != Some("evaluator")) {
        reject ExploreError.Engines
    }
    if (options.Claims != None && options.Claims != Some("on") && options.Claims != Some("off")) {
        reject ExploreError.Claims
    }
    return requested
}
```

</details>

**Reads constants:** [Trulic.Cli.CommandPolicy.Defaults](Trulic.Cli.CommandPolicy.md#/declarations/const/44656661756c7473)

**Verified behaviors:**

- **an explicit request and the first invalid option** _[verified]_ — listed examples checked
  - <a id="/functions/Explore/verify/1/row/1"></a>`(Defaults, false, 100000)` == false — inferred: `Defaults: SearchOptions` _[verified]_ — returned a value
  - <a id="/functions/Explore/verify/1/row/2"></a>`(Defaults, true, 100000)` == false — inferred: `Defaults: SearchOptions` _[verified]_ — returned a value
  - <a id="/functions/Explore/verify/1/row/3"></a>`(Defaults with { Show: true }, false, 100000)` == true — inferred: `Defaults with { Show: true }: SearchOptions` _[verified]_ — returned a value
  - <a id="/functions/Explore/verify/1/row/4"></a>`(Defaults with { Show: true }, true, 100000)` rejects ExploreError.Disabled — inferred: `Defaults with { Show: true }: SearchOptions` _[verified]_ — rejected
  - <a id="/functions/Explore/verify/1/row/5"></a>`(Defaults with { Rule: Some("Shop.Fee") }, false, 100000)` == true — inferred: `Defaults with { Rule: Some("Shop.Fee") }: SearchOptions` _[verified]_ — returned a value
  - <a id="/functions/Explore/verify/1/row/6"></a>`(Defaults with { Rule: Some("") }, true, 100000)` rejects ExploreError.Disabled — inferred: `Defaults with { Rule: Some("") }: SearchOptions` _[verified]_ — rejected
  - <a id="/functions/Explore/verify/1/row/7"></a>`(Defaults with { Rule: Some(""), Budget: Some(0) }, false, 100000)` rejects ExploreError.Rule — inferred: `Defaults with { Rule: Some(""), Budget: Some(0) }: SearchOptions` _[verified]_ — rejected
  - <a id="/functions/Explore/verify/1/row/8"></a>`(Defaults with { Budget: Some(0), Seed: Some(-1) }, false, 100000)` rejects ExploreError.Budget — inferred: `Defaults with { Budget: Some(0), Seed: Some(-1) }: SearchOptions` _[verified]_ — rejected
  - <a id="/functions/Explore/verify/1/row/9"></a>`(Defaults with { Budget: Some(1) }, false, 100000)` == true — inferred: `Defaults with { Budget: Some(1) }: SearchOptions` _[verified]_ — returned a value
  - <a id="/functions/Explore/verify/1/row/10"></a>`(Defaults with { Budget: Some(100000) }, false, 100000)` == true — inferred: `Defaults with { Budget: Some(100000) }: SearchOptions` _[verified]_ — returned a value
  - <a id="/functions/Explore/verify/1/row/11"></a>`(Defaults with { Budget: Some(100001) }, false, 100000)` rejects ExploreError.Budget — inferred: `Defaults with { Budget: Some(100001) }: SearchOptions` _[verified]_ — rejected
  - <a id="/functions/Explore/verify/1/row/12"></a>`(Defaults with { Seed: Some(-1), Engines: Some("other") }, false, 100000)` rejects ExploreError.Seed — inferred: `Defaults with { Seed: Some(-1), Engines: Some("other") }: SearchOptions` _[verified]_ — rejected
  - <a id="/functions/Explore/verify/1/row/13"></a>`(Defaults with { Seed: Some(0) }, false, 100000)` == true — inferred: `Defaults with { Seed: Some(0) }: SearchOptions` _[verified]_ — returned a value
  - <a id="/functions/Explore/verify/1/row/14"></a>`(Defaults with { Engines: Some("other"), Claims: Some("yes") }, false, 100000)` rejects ExploreError.Engines — inferred: `Defaults with { Engines: Some("other"), Claims: Some("yes") }: SearchOptions` _[verified]_ — rejected
  - <a id="/functions/Explore/verify/1/row/15"></a>`(Defaults with { Engines: Some("both") }, false, 100000)` == true — inferred: `Defaults with { Engines: Some("both") }: SearchOptions` _[verified]_ — returned a value
  - <a id="/functions/Explore/verify/1/row/16"></a>`(Defaults with { Engines: Some("evaluator") }, false, 100000)` == true — inferred: `Defaults with { Engines: Some("evaluator") }: SearchOptions` _[verified]_ — returned a value
  - <a id="/functions/Explore/verify/1/row/17"></a>`(Defaults with { Claims: Some("yes") }, false, 100000)` rejects ExploreError.Claims — inferred: `Defaults with { Claims: Some("yes") }: SearchOptions` _[verified]_ — rejected
  - <a id="/functions/Explore/verify/1/row/18"></a>`(Defaults with { Claims: Some("on") }, false, 100000)` == true — inferred: `Defaults with { Claims: Some("on") }: SearchOptions` _[verified]_ — returned a value
  - <a id="/functions/Explore/verify/1/row/19"></a>`(Defaults with { Claims: Some("off") }, false, 100000)` == true — inferred: `Defaults with { Claims: Some("off") }: SearchOptions` _[verified]_ — returned a value

**Evidence:** 38 outcomes · 38 by rows · CC 15

**Mutation:** 57 changes · 17 caught by examples · 40 rejected by the compiler

- `!= -> ==` (occurrence 1) caught by `Trulic.Cli.CommandPolicy.Explore` ["an explicit request and the first invalid option", row 1](Trulic.Cli.CommandPolicy.md#/functions/Explore/verify/1/row/1), `Trulic.Cli.CommandPolicy.Explore` ["an explicit request and the first invalid option", row 10](Trulic.Cli.CommandPolicy.md#/functions/Explore/verify/1/row/10), `Trulic.Cli.CommandPolicy.Explore` ["an explicit request and the first invalid option", row 13](Trulic.Cli.CommandPolicy.md#/functions/Explore/verify/1/row/13), `Trulic.Cli.CommandPolicy.Explore` ["an explicit request and the first invalid option", row 15](Trulic.Cli.CommandPolicy.md#/functions/Explore/verify/1/row/15), `Trulic.Cli.CommandPolicy.Explore` ["an explicit request and the first invalid option", row 16](Trulic.Cli.CommandPolicy.md#/functions/Explore/verify/1/row/16), `Trulic.Cli.CommandPolicy.Explore` ["an explicit request and the first invalid option", row 18](Trulic.Cli.CommandPolicy.md#/functions/Explore/verify/1/row/18), `Trulic.Cli.CommandPolicy.Explore` ["an explicit request and the first invalid option", row 19](Trulic.Cli.CommandPolicy.md#/functions/Explore/verify/1/row/19), `Trulic.Cli.CommandPolicy.Explore` ["an explicit request and the first invalid option", row 2](Trulic.Cli.CommandPolicy.md#/functions/Explore/verify/1/row/2), `Trulic.Cli.CommandPolicy.Explore` ["an explicit request and the first invalid option", row 3](Trulic.Cli.CommandPolicy.md#/functions/Explore/verify/1/row/3), `Trulic.Cli.CommandPolicy.Explore` ["an explicit request and the first invalid option", row 4](Trulic.Cli.CommandPolicy.md#/functions/Explore/verify/1/row/4), `Trulic.Cli.CommandPolicy.Explore` ["an explicit request and the first invalid option", row 5](Trulic.Cli.CommandPolicy.md#/functions/Explore/verify/1/row/5), `Trulic.Cli.CommandPolicy.Explore` ["an explicit request and the first invalid option", row 6](Trulic.Cli.CommandPolicy.md#/functions/Explore/verify/1/row/6), `Trulic.Cli.CommandPolicy.Explore` ["an explicit request and the first invalid option", row 9](Trulic.Cli.CommandPolicy.md#/functions/Explore/verify/1/row/9)
- `&& -> ||` (occurrence 1) caught by `Trulic.Cli.CommandPolicy.Explore` ["an explicit request and the first invalid option", row 10](Trulic.Cli.CommandPolicy.md#/functions/Explore/verify/1/row/10), `Trulic.Cli.CommandPolicy.Explore` ["an explicit request and the first invalid option", row 11](Trulic.Cli.CommandPolicy.md#/functions/Explore/verify/1/row/11), `Trulic.Cli.CommandPolicy.Explore` ["an explicit request and the first invalid option", row 12](Trulic.Cli.CommandPolicy.md#/functions/Explore/verify/1/row/12), `Trulic.Cli.CommandPolicy.Explore` ["an explicit request and the first invalid option", row 13](Trulic.Cli.CommandPolicy.md#/functions/Explore/verify/1/row/13), `Trulic.Cli.CommandPolicy.Explore` ["an explicit request and the first invalid option", row 14](Trulic.Cli.CommandPolicy.md#/functions/Explore/verify/1/row/14), `Trulic.Cli.CommandPolicy.Explore` ["an explicit request and the first invalid option", row 15](Trulic.Cli.CommandPolicy.md#/functions/Explore/verify/1/row/15), `Trulic.Cli.CommandPolicy.Explore` ["an explicit request and the first invalid option", row 16](Trulic.Cli.CommandPolicy.md#/functions/Explore/verify/1/row/16), `Trulic.Cli.CommandPolicy.Explore` ["an explicit request and the first invalid option", row 17](Trulic.Cli.CommandPolicy.md#/functions/Explore/verify/1/row/17), `Trulic.Cli.CommandPolicy.Explore` ["an explicit request and the first invalid option", row 18](Trulic.Cli.CommandPolicy.md#/functions/Explore/verify/1/row/18), `Trulic.Cli.CommandPolicy.Explore` ["an explicit request and the first invalid option", row 19](Trulic.Cli.CommandPolicy.md#/functions/Explore/verify/1/row/19), `Trulic.Cli.CommandPolicy.Explore` ["an explicit request and the first invalid option", row 2](Trulic.Cli.CommandPolicy.md#/functions/Explore/verify/1/row/2), `Trulic.Cli.CommandPolicy.Explore` ["an explicit request and the first invalid option", row 3](Trulic.Cli.CommandPolicy.md#/functions/Explore/verify/1/row/3), `Trulic.Cli.CommandPolicy.Explore` ["an explicit request and the first invalid option", row 5](Trulic.Cli.CommandPolicy.md#/functions/Explore/verify/1/row/5), `Trulic.Cli.CommandPolicy.Explore` ["an explicit request and the first invalid option", row 7](Trulic.Cli.CommandPolicy.md#/functions/Explore/verify/1/row/7), `Trulic.Cli.CommandPolicy.Explore` ["an explicit request and the first invalid option", row 8](Trulic.Cli.CommandPolicy.md#/functions/Explore/verify/1/row/8), `Trulic.Cli.CommandPolicy.Explore` ["an explicit request and the first invalid option", row 9](Trulic.Cli.CommandPolicy.md#/functions/Explore/verify/1/row/9)
- `== -> !=` (occurrence 1) caught by `Trulic.Cli.CommandPolicy.Explore` ["an explicit request and the first invalid option", row 1](Trulic.Cli.CommandPolicy.md#/functions/Explore/verify/1/row/1), `Trulic.Cli.CommandPolicy.Explore` ["an explicit request and the first invalid option", row 10](Trulic.Cli.CommandPolicy.md#/functions/Explore/verify/1/row/10), `Trulic.Cli.CommandPolicy.Explore` ["an explicit request and the first invalid option", row 11](Trulic.Cli.CommandPolicy.md#/functions/Explore/verify/1/row/11), `Trulic.Cli.CommandPolicy.Explore` ["an explicit request and the first invalid option", row 12](Trulic.Cli.CommandPolicy.md#/functions/Explore/verify/1/row/12), `Trulic.Cli.CommandPolicy.Explore` ["an explicit request and the first invalid option", row 13](Trulic.Cli.CommandPolicy.md#/functions/Explore/verify/1/row/13), `Trulic.Cli.CommandPolicy.Explore` ["an explicit request and the first invalid option", row 14](Trulic.Cli.CommandPolicy.md#/functions/Explore/verify/1/row/14), `Trulic.Cli.CommandPolicy.Explore` ["an explicit request and the first invalid option", row 15](Trulic.Cli.CommandPolicy.md#/functions/Explore/verify/1/row/15), `Trulic.Cli.CommandPolicy.Explore` ["an explicit request and the first invalid option", row 16](Trulic.Cli.CommandPolicy.md#/functions/Explore/verify/1/row/16), `Trulic.Cli.CommandPolicy.Explore` ["an explicit request and the first invalid option", row 17](Trulic.Cli.CommandPolicy.md#/functions/Explore/verify/1/row/17), `Trulic.Cli.CommandPolicy.Explore` ["an explicit request and the first invalid option", row 18](Trulic.Cli.CommandPolicy.md#/functions/Explore/verify/1/row/18), `Trulic.Cli.CommandPolicy.Explore` ["an explicit request and the first invalid option", row 19](Trulic.Cli.CommandPolicy.md#/functions/Explore/verify/1/row/19), `Trulic.Cli.CommandPolicy.Explore` ["an explicit request and the first invalid option", row 2](Trulic.Cli.CommandPolicy.md#/functions/Explore/verify/1/row/2), `Trulic.Cli.CommandPolicy.Explore` ["an explicit request and the first invalid option", row 3](Trulic.Cli.CommandPolicy.md#/functions/Explore/verify/1/row/3), `Trulic.Cli.CommandPolicy.Explore` ["an explicit request and the first invalid option", row 5](Trulic.Cli.CommandPolicy.md#/functions/Explore/verify/1/row/5), `Trulic.Cli.CommandPolicy.Explore` ["an explicit request and the first invalid option", row 7](Trulic.Cli.CommandPolicy.md#/functions/Explore/verify/1/row/7), `Trulic.Cli.CommandPolicy.Explore` ["an explicit request and the first invalid option", row 8](Trulic.Cli.CommandPolicy.md#/functions/Explore/verify/1/row/8), `Trulic.Cli.CommandPolicy.Explore` ["an explicit request and the first invalid option", row 9](Trulic.Cli.CommandPolicy.md#/functions/Explore/verify/1/row/9)
- `|| -> &&` (occurrence 1) caught by `Trulic.Cli.CommandPolicy.Explore` ["an explicit request and the first invalid option", row 11](Trulic.Cli.CommandPolicy.md#/functions/Explore/verify/1/row/11), `Trulic.Cli.CommandPolicy.Explore` ["an explicit request and the first invalid option", row 8](Trulic.Cli.CommandPolicy.md#/functions/Explore/verify/1/row/8)
- `< -> <=` (occurrence 1) caught by `Trulic.Cli.CommandPolicy.Explore` ["an explicit request and the first invalid option", row 9](Trulic.Cli.CommandPolicy.md#/functions/Explore/verify/1/row/9)
- `> -> >=` (occurrence 1) caught by `Trulic.Cli.CommandPolicy.Explore` ["an explicit request and the first invalid option", row 10](Trulic.Cli.CommandPolicy.md#/functions/Explore/verify/1/row/10)
- `< -> <=` (occurrence 2) caught by `Trulic.Cli.CommandPolicy.Explore` ["an explicit request and the first invalid option", row 13](Trulic.Cli.CommandPolicy.md#/functions/Explore/verify/1/row/13)
- `&& -> ||` (occurrence 4) caught by `Trulic.Cli.CommandPolicy.Explore` ["an explicit request and the first invalid option", row 1](Trulic.Cli.CommandPolicy.md#/functions/Explore/verify/1/row/1), `Trulic.Cli.CommandPolicy.Explore` ["an explicit request and the first invalid option", row 10](Trulic.Cli.CommandPolicy.md#/functions/Explore/verify/1/row/10), `Trulic.Cli.CommandPolicy.Explore` ["an explicit request and the first invalid option", row 13](Trulic.Cli.CommandPolicy.md#/functions/Explore/verify/1/row/13), `Trulic.Cli.CommandPolicy.Explore` ["an explicit request and the first invalid option", row 15](Trulic.Cli.CommandPolicy.md#/functions/Explore/verify/1/row/15), `Trulic.Cli.CommandPolicy.Explore` ["an explicit request and the first invalid option", row 16](Trulic.Cli.CommandPolicy.md#/functions/Explore/verify/1/row/16), `Trulic.Cli.CommandPolicy.Explore` ["an explicit request and the first invalid option", row 17](Trulic.Cli.CommandPolicy.md#/functions/Explore/verify/1/row/17), `Trulic.Cli.CommandPolicy.Explore` ["an explicit request and the first invalid option", row 18](Trulic.Cli.CommandPolicy.md#/functions/Explore/verify/1/row/18), `Trulic.Cli.CommandPolicy.Explore` ["an explicit request and the first invalid option", row 19](Trulic.Cli.CommandPolicy.md#/functions/Explore/verify/1/row/19), `Trulic.Cli.CommandPolicy.Explore` ["an explicit request and the first invalid option", row 2](Trulic.Cli.CommandPolicy.md#/functions/Explore/verify/1/row/2), `Trulic.Cli.CommandPolicy.Explore` ["an explicit request and the first invalid option", row 3](Trulic.Cli.CommandPolicy.md#/functions/Explore/verify/1/row/3), `Trulic.Cli.CommandPolicy.Explore` ["an explicit request and the first invalid option", row 5](Trulic.Cli.CommandPolicy.md#/functions/Explore/verify/1/row/5), `Trulic.Cli.CommandPolicy.Explore` ["an explicit request and the first invalid option", row 9](Trulic.Cli.CommandPolicy.md#/functions/Explore/verify/1/row/9)
- `&& -> ||` (occurrence 5) caught by `Trulic.Cli.CommandPolicy.Explore` ["an explicit request and the first invalid option", row 1](Trulic.Cli.CommandPolicy.md#/functions/Explore/verify/1/row/1), `Trulic.Cli.CommandPolicy.Explore` ["an explicit request and the first invalid option", row 10](Trulic.Cli.CommandPolicy.md#/functions/Explore/verify/1/row/10), `Trulic.Cli.CommandPolicy.Explore` ["an explicit request and the first invalid option", row 13](Trulic.Cli.CommandPolicy.md#/functions/Explore/verify/1/row/13), `Trulic.Cli.CommandPolicy.Explore` ["an explicit request and the first invalid option", row 15](Trulic.Cli.CommandPolicy.md#/functions/Explore/verify/1/row/15), `Trulic.Cli.CommandPolicy.Explore` ["an explicit request and the first invalid option", row 17](Trulic.Cli.CommandPolicy.md#/functions/Explore/verify/1/row/17), `Trulic.Cli.CommandPolicy.Explore` ["an explicit request and the first invalid option", row 18](Trulic.Cli.CommandPolicy.md#/functions/Explore/verify/1/row/18), `Trulic.Cli.CommandPolicy.Explore` ["an explicit request and the first invalid option", row 19](Trulic.Cli.CommandPolicy.md#/functions/Explore/verify/1/row/19), `Trulic.Cli.CommandPolicy.Explore` ["an explicit request and the first invalid option", row 2](Trulic.Cli.CommandPolicy.md#/functions/Explore/verify/1/row/2), `Trulic.Cli.CommandPolicy.Explore` ["an explicit request and the first invalid option", row 3](Trulic.Cli.CommandPolicy.md#/functions/Explore/verify/1/row/3), `Trulic.Cli.CommandPolicy.Explore` ["an explicit request and the first invalid option", row 5](Trulic.Cli.CommandPolicy.md#/functions/Explore/verify/1/row/5), `Trulic.Cli.CommandPolicy.Explore` ["an explicit request and the first invalid option", row 9](Trulic.Cli.CommandPolicy.md#/functions/Explore/verify/1/row/9)
- `!= -> ==` (occurrence 4) caught by `Trulic.Cli.CommandPolicy.Explore` ["an explicit request and the first invalid option", row 1](Trulic.Cli.CommandPolicy.md#/functions/Explore/verify/1/row/1), `Trulic.Cli.CommandPolicy.Explore` ["an explicit request and the first invalid option", row 10](Trulic.Cli.CommandPolicy.md#/functions/Explore/verify/1/row/10), `Trulic.Cli.CommandPolicy.Explore` ["an explicit request and the first invalid option", row 13](Trulic.Cli.CommandPolicy.md#/functions/Explore/verify/1/row/13), `Trulic.Cli.CommandPolicy.Explore` ["an explicit request and the first invalid option", row 14](Trulic.Cli.CommandPolicy.md#/functions/Explore/verify/1/row/14), `Trulic.Cli.CommandPolicy.Explore` ["an explicit request and the first invalid option", row 17](Trulic.Cli.CommandPolicy.md#/functions/Explore/verify/1/row/17), `Trulic.Cli.CommandPolicy.Explore` ["an explicit request and the first invalid option", row 18](Trulic.Cli.CommandPolicy.md#/functions/Explore/verify/1/row/18), `Trulic.Cli.CommandPolicy.Explore` ["an explicit request and the first invalid option", row 19](Trulic.Cli.CommandPolicy.md#/functions/Explore/verify/1/row/19), `Trulic.Cli.CommandPolicy.Explore` ["an explicit request and the first invalid option", row 2](Trulic.Cli.CommandPolicy.md#/functions/Explore/verify/1/row/2), `Trulic.Cli.CommandPolicy.Explore` ["an explicit request and the first invalid option", row 3](Trulic.Cli.CommandPolicy.md#/functions/Explore/verify/1/row/3), `Trulic.Cli.CommandPolicy.Explore` ["an explicit request and the first invalid option", row 5](Trulic.Cli.CommandPolicy.md#/functions/Explore/verify/1/row/5), `Trulic.Cli.CommandPolicy.Explore` ["an explicit request and the first invalid option", row 9](Trulic.Cli.CommandPolicy.md#/functions/Explore/verify/1/row/9)
- `!= -> ==` (occurrence 5) caught by `Trulic.Cli.CommandPolicy.Explore` ["an explicit request and the first invalid option", row 14](Trulic.Cli.CommandPolicy.md#/functions/Explore/verify/1/row/14), `Trulic.Cli.CommandPolicy.Explore` ["an explicit request and the first invalid option", row 15](Trulic.Cli.CommandPolicy.md#/functions/Explore/verify/1/row/15)
- `!= -> ==` (occurrence 6) caught by `Trulic.Cli.CommandPolicy.Explore` ["an explicit request and the first invalid option", row 14](Trulic.Cli.CommandPolicy.md#/functions/Explore/verify/1/row/14), `Trulic.Cli.CommandPolicy.Explore` ["an explicit request and the first invalid option", row 16](Trulic.Cli.CommandPolicy.md#/functions/Explore/verify/1/row/16)
- `&& -> ||` (occurrence 6) caught by `Trulic.Cli.CommandPolicy.Explore` ["an explicit request and the first invalid option", row 1](Trulic.Cli.CommandPolicy.md#/functions/Explore/verify/1/row/1), `Trulic.Cli.CommandPolicy.Explore` ["an explicit request and the first invalid option", row 10](Trulic.Cli.CommandPolicy.md#/functions/Explore/verify/1/row/10), `Trulic.Cli.CommandPolicy.Explore` ["an explicit request and the first invalid option", row 13](Trulic.Cli.CommandPolicy.md#/functions/Explore/verify/1/row/13), `Trulic.Cli.CommandPolicy.Explore` ["an explicit request and the first invalid option", row 15](Trulic.Cli.CommandPolicy.md#/functions/Explore/verify/1/row/15), `Trulic.Cli.CommandPolicy.Explore` ["an explicit request and the first invalid option", row 16](Trulic.Cli.CommandPolicy.md#/functions/Explore/verify/1/row/16), `Trulic.Cli.CommandPolicy.Explore` ["an explicit request and the first invalid option", row 18](Trulic.Cli.CommandPolicy.md#/functions/Explore/verify/1/row/18), `Trulic.Cli.CommandPolicy.Explore` ["an explicit request and the first invalid option", row 19](Trulic.Cli.CommandPolicy.md#/functions/Explore/verify/1/row/19), `Trulic.Cli.CommandPolicy.Explore` ["an explicit request and the first invalid option", row 2](Trulic.Cli.CommandPolicy.md#/functions/Explore/verify/1/row/2), `Trulic.Cli.CommandPolicy.Explore` ["an explicit request and the first invalid option", row 3](Trulic.Cli.CommandPolicy.md#/functions/Explore/verify/1/row/3), `Trulic.Cli.CommandPolicy.Explore` ["an explicit request and the first invalid option", row 5](Trulic.Cli.CommandPolicy.md#/functions/Explore/verify/1/row/5), `Trulic.Cli.CommandPolicy.Explore` ["an explicit request and the first invalid option", row 9](Trulic.Cli.CommandPolicy.md#/functions/Explore/verify/1/row/9)
- `&& -> ||` (occurrence 7) caught by `Trulic.Cli.CommandPolicy.Explore` ["an explicit request and the first invalid option", row 1](Trulic.Cli.CommandPolicy.md#/functions/Explore/verify/1/row/1), `Trulic.Cli.CommandPolicy.Explore` ["an explicit request and the first invalid option", row 10](Trulic.Cli.CommandPolicy.md#/functions/Explore/verify/1/row/10), `Trulic.Cli.CommandPolicy.Explore` ["an explicit request and the first invalid option", row 13](Trulic.Cli.CommandPolicy.md#/functions/Explore/verify/1/row/13), `Trulic.Cli.CommandPolicy.Explore` ["an explicit request and the first invalid option", row 15](Trulic.Cli.CommandPolicy.md#/functions/Explore/verify/1/row/15), `Trulic.Cli.CommandPolicy.Explore` ["an explicit request and the first invalid option", row 16](Trulic.Cli.CommandPolicy.md#/functions/Explore/verify/1/row/16), `Trulic.Cli.CommandPolicy.Explore` ["an explicit request and the first invalid option", row 18](Trulic.Cli.CommandPolicy.md#/functions/Explore/verify/1/row/18), `Trulic.Cli.CommandPolicy.Explore` ["an explicit request and the first invalid option", row 2](Trulic.Cli.CommandPolicy.md#/functions/Explore/verify/1/row/2), `Trulic.Cli.CommandPolicy.Explore` ["an explicit request and the first invalid option", row 3](Trulic.Cli.CommandPolicy.md#/functions/Explore/verify/1/row/3), `Trulic.Cli.CommandPolicy.Explore` ["an explicit request and the first invalid option", row 5](Trulic.Cli.CommandPolicy.md#/functions/Explore/verify/1/row/5), `Trulic.Cli.CommandPolicy.Explore` ["an explicit request and the first invalid option", row 9](Trulic.Cli.CommandPolicy.md#/functions/Explore/verify/1/row/9)
- `!= -> ==` (occurrence 7) caught by `Trulic.Cli.CommandPolicy.Explore` ["an explicit request and the first invalid option", row 1](Trulic.Cli.CommandPolicy.md#/functions/Explore/verify/1/row/1), `Trulic.Cli.CommandPolicy.Explore` ["an explicit request and the first invalid option", row 10](Trulic.Cli.CommandPolicy.md#/functions/Explore/verify/1/row/10), `Trulic.Cli.CommandPolicy.Explore` ["an explicit request and the first invalid option", row 13](Trulic.Cli.CommandPolicy.md#/functions/Explore/verify/1/row/13), `Trulic.Cli.CommandPolicy.Explore` ["an explicit request and the first invalid option", row 15](Trulic.Cli.CommandPolicy.md#/functions/Explore/verify/1/row/15), `Trulic.Cli.CommandPolicy.Explore` ["an explicit request and the first invalid option", row 16](Trulic.Cli.CommandPolicy.md#/functions/Explore/verify/1/row/16), `Trulic.Cli.CommandPolicy.Explore` ["an explicit request and the first invalid option", row 17](Trulic.Cli.CommandPolicy.md#/functions/Explore/verify/1/row/17), `Trulic.Cli.CommandPolicy.Explore` ["an explicit request and the first invalid option", row 2](Trulic.Cli.CommandPolicy.md#/functions/Explore/verify/1/row/2), `Trulic.Cli.CommandPolicy.Explore` ["an explicit request and the first invalid option", row 3](Trulic.Cli.CommandPolicy.md#/functions/Explore/verify/1/row/3), `Trulic.Cli.CommandPolicy.Explore` ["an explicit request and the first invalid option", row 5](Trulic.Cli.CommandPolicy.md#/functions/Explore/verify/1/row/5), `Trulic.Cli.CommandPolicy.Explore` ["an explicit request and the first invalid option", row 9](Trulic.Cli.CommandPolicy.md#/functions/Explore/verify/1/row/9)
- `!= -> ==` (occurrence 8) caught by `Trulic.Cli.CommandPolicy.Explore` ["an explicit request and the first invalid option", row 17](Trulic.Cli.CommandPolicy.md#/functions/Explore/verify/1/row/17), `Trulic.Cli.CommandPolicy.Explore` ["an explicit request and the first invalid option", row 18](Trulic.Cli.CommandPolicy.md#/functions/Explore/verify/1/row/18)
- `!= -> ==` (occurrence 9) caught by `Trulic.Cli.CommandPolicy.Explore` ["an explicit request and the first invalid option", row 17](Trulic.Cli.CommandPolicy.md#/functions/Explore/verify/1/row/17), `Trulic.Cli.CommandPolicy.Explore` ["an explicit request and the first invalid option", row 19](Trulic.Cli.CommandPolicy.md#/functions/Explore/verify/1/row/19)

<a id="/declarations/function/446973636f766572"></a>

### `private pure Discover`(disabled: `Boolean`, configured: `Boolean`): `Boolean`

**Rule:** `!disabled && configured`

**Verified behaviors:**

- **either setting can turn discovery off** _[verified]_ — listed examples checked
  - <a id="/functions/Discover/verify/1/row/1"></a>`(disabled: false, configured: true)` == true _[verified]_ — returned a value
  - <a id="/functions/Discover/verify/1/row/2"></a>`(disabled: true, configured: true)` == false _[verified]_ — returned a value
  - <a id="/functions/Discover/verify/1/row/3"></a>`(disabled: false, configured: false)` == false _[verified]_ — returned a value
  - <a id="/functions/Discover/verify/1/row/4"></a>`(disabled: true, configured: false)` == false _[verified]_ — returned a value

**Evidence:** no branch outcomes to cover · CC 1

**Mutation:** 3 changes · 3 caught by examples

- `(disabled: Boolean, configured: Boolean) -> (configured: Boolean, disabled: Boolean)` (occurrence 1) caught by `Trulic.Cli.CommandPolicy.Discover` ["either setting can turn discovery off", row 1](Trulic.Cli.CommandPolicy.md#/functions/Discover/verify/1/row/1), `Trulic.Cli.CommandPolicy.Discover` ["either setting can turn discovery off", row 4](Trulic.Cli.CommandPolicy.md#/functions/Discover/verify/1/row/4)
- `&& -> ||` (occurrence 1) caught by `Trulic.Cli.CommandPolicy.Discover` ["either setting can turn discovery off", row 2](Trulic.Cli.CommandPolicy.md#/functions/Discover/verify/1/row/2), `Trulic.Cli.CommandPolicy.Discover` ["either setting can turn discovery off", row 3](Trulic.Cli.CommandPolicy.md#/functions/Discover/verify/1/row/3)
- `!disabled -> disabled` (occurrence 1) caught by `Trulic.Cli.CommandPolicy.Discover` ["either setting can turn discovery off", row 1](Trulic.Cli.CommandPolicy.md#/functions/Discover/verify/1/row/1), `Trulic.Cli.CommandPolicy.Discover` ["either setting can turn discovery off", row 2](Trulic.Cli.CommandPolicy.md#/functions/Discover/verify/1/row/2)

<a id="/declarations/function/446973636f766572794661756c74"></a>

### `private pure DiscoveryFault`(answer: [Answer](Trulic.Verification.DiscoveryPolicy.md#/declarations/enum/416e73776572)): `Boolean`

**Rule:** `answer == Answer.Contradicted`

**Verified behaviors:**

- **only a disagreement calls for a fault report** _[verified]_ — listed examples checked
  - <a id="/functions/DiscoveryFault/verify/1/row/1"></a>`Answer.Confirmed` == false _[verified]_ — returned a value
  - <a id="/functions/DiscoveryFault/verify/1/row/2"></a>`Answer.Disproved` == false _[verified]_ — returned a value
  - <a id="/functions/DiscoveryFault/verify/1/row/3"></a>`Answer.Undecided` == false _[verified]_ — returned a value
  - <a id="/functions/DiscoveryFault/verify/1/row/4"></a>`Answer.Contradicted` == true _[verified]_ — returned a value

**Evidence:** no branch outcomes to cover · CC 1

**Mutation:** 2 changes · 2 caught by examples

- `== -> !=` (occurrence 1) caught by `Trulic.Cli.CommandPolicy.DiscoveryFault` ["only a disagreement calls for a fault report", row 1](Trulic.Cli.CommandPolicy.md#/functions/DiscoveryFault/verify/1/row/1), `Trulic.Cli.CommandPolicy.DiscoveryFault` ["only a disagreement calls for a fault report", row 2](Trulic.Cli.CommandPolicy.md#/functions/DiscoveryFault/verify/1/row/2), `Trulic.Cli.CommandPolicy.DiscoveryFault` ["only a disagreement calls for a fault report", row 3](Trulic.Cli.CommandPolicy.md#/functions/DiscoveryFault/verify/1/row/3), `Trulic.Cli.CommandPolicy.DiscoveryFault` ["only a disagreement calls for a fault report", row 4](Trulic.Cli.CommandPolicy.md#/functions/DiscoveryFault/verify/1/row/4)
- `Answer.Contradicted -> Answer.Confirmed` (occurrence 1) caught by `Trulic.Cli.CommandPolicy.DiscoveryFault` ["only a disagreement calls for a fault report", row 1](Trulic.Cli.CommandPolicy.md#/functions/DiscoveryFault/verify/1/row/1), `Trulic.Cli.CommandPolicy.DiscoveryFault` ["only a disagreement calls for a fault report", row 4](Trulic.Cli.CommandPolicy.md#/functions/DiscoveryFault/verify/1/row/4)

<a id="/declarations/function/466978"></a>

### `private pure Fix`(checkOnly: `Boolean`, changed: `Boolean`, skipped: `Boolean`): [FixSummary](Trulic.Cli.CommandPolicy.md#/declarations/enum/46697853756d6d617279)

**Rule:** decision table

| `checkOnly` | `changed` | `skipped` | result | shown by |
|---|---|---|---|---|
| `true` | `true` | `_` | `FixSummary.WouldChange` | ["check fails on either condition, a fix reports skipped files first", row 1](Trulic.Cli.CommandPolicy.md#/functions/Fix/verify/1/row/1), ["check fails on either condition, a fix reports skipped files first", row 2](Trulic.Cli.CommandPolicy.md#/functions/Fix/verify/1/row/2) |
| `true` | `false` | `true` | `FixSummary.WouldSkip` | ["check fails on either condition, a fix reports skipped files first", row 3](Trulic.Cli.CommandPolicy.md#/functions/Fix/verify/1/row/3) |
| `false` | `_` | `true` | `FixSummary.Skipped` | ["check fails on either condition, a fix reports skipped files first", row 5](Trulic.Cli.CommandPolicy.md#/functions/Fix/verify/1/row/5), ["check fails on either condition, a fix reports skipped files first", row 7](Trulic.Cli.CommandPolicy.md#/functions/Fix/verify/1/row/7) |
| `false` | `true` | `false` | `FixSummary.Fixed` | ["check fails on either condition, a fix reports skipped files first", row 6](Trulic.Cli.CommandPolicy.md#/functions/Fix/verify/1/row/6) |
| `_` | `_` | `_` | `FixSummary.Unchanged` | ["check fails on either condition, a fix reports skipped files first", row 4](Trulic.Cli.CommandPolicy.md#/functions/Fix/verify/1/row/4), ["check fails on either condition, a fix reports skipped files first", row 8](Trulic.Cli.CommandPolicy.md#/functions/Fix/verify/1/row/8) |

**Verified behaviors:**

- **check fails on either condition, a fix reports skipped files first** _[verified]_ — listed examples checked
  - <a id="/functions/Fix/verify/1/row/1"></a>`(checkOnly: true, changed: true, skipped: true)` == FixSummary.WouldChange _[verified]_ — returned a value
  - <a id="/functions/Fix/verify/1/row/2"></a>`(checkOnly: true, changed: true, skipped: false)` == FixSummary.WouldChange _[verified]_ — returned a value
  - <a id="/functions/Fix/verify/1/row/3"></a>`(checkOnly: true, changed: false, skipped: true)` == FixSummary.WouldSkip _[verified]_ — returned a value
  - <a id="/functions/Fix/verify/1/row/4"></a>`(checkOnly: true, changed: false, skipped: false)` == FixSummary.Unchanged _[verified]_ — returned a value
  - <a id="/functions/Fix/verify/1/row/5"></a>`(checkOnly: false, changed: true, skipped: true)` == FixSummary.Skipped _[verified]_ — returned a value
  - <a id="/functions/Fix/verify/1/row/6"></a>`(checkOnly: false, changed: true, skipped: false)` == FixSummary.Fixed _[verified]_ — returned a value
  - <a id="/functions/Fix/verify/1/row/7"></a>`(checkOnly: false, changed: false, skipped: true)` == FixSummary.Skipped _[verified]_ — returned a value
  - <a id="/functions/Fix/verify/1/row/8"></a>`(checkOnly: false, changed: false, skipped: false)` == FixSummary.Unchanged _[verified]_ — returned a value

**Evidence:** 5 outcomes · 5 by rows · CC 5

**Mutation:** 7 changes · 7 caught by examples

- `(checkOnly: Boolean, changed: Boolean) -> (changed: Boolean, checkOnly: Boolean)` (occurrence 1) caught by `Trulic.Cli.CommandPolicy.Fix` ["check fails on either condition, a fix reports skipped files first", row 3](Trulic.Cli.CommandPolicy.md#/functions/Fix/verify/1/row/3), `Trulic.Cli.CommandPolicy.Fix` ["check fails on either condition, a fix reports skipped files first", row 4](Trulic.Cli.CommandPolicy.md#/functions/Fix/verify/1/row/4), `Trulic.Cli.CommandPolicy.Fix` ["check fails on either condition, a fix reports skipped files first", row 5](Trulic.Cli.CommandPolicy.md#/functions/Fix/verify/1/row/5), `Trulic.Cli.CommandPolicy.Fix` ["check fails on either condition, a fix reports skipped files first", row 6](Trulic.Cli.CommandPolicy.md#/functions/Fix/verify/1/row/6)
- `(changed: Boolean, skipped: Boolean) -> (skipped: Boolean, changed: Boolean)` (occurrence 1) caught by `Trulic.Cli.CommandPolicy.Fix` ["check fails on either condition, a fix reports skipped files first", row 2](Trulic.Cli.CommandPolicy.md#/functions/Fix/verify/1/row/2), `Trulic.Cli.CommandPolicy.Fix` ["check fails on either condition, a fix reports skipped files first", row 3](Trulic.Cli.CommandPolicy.md#/functions/Fix/verify/1/row/3), `Trulic.Cli.CommandPolicy.Fix` ["check fails on either condition, a fix reports skipped files first", row 6](Trulic.Cli.CommandPolicy.md#/functions/Fix/verify/1/row/6), `Trulic.Cli.CommandPolicy.Fix` ["check fails on either condition, a fix reports skipped files first", row 7](Trulic.Cli.CommandPolicy.md#/functions/Fix/verify/1/row/7)
- `FixSummary.WouldChange -> FixSummary.WouldSkip` (occurrence 1) caught by `Trulic.Cli.CommandPolicy.Fix` ["check fails on either condition, a fix reports skipped files first", row 1](Trulic.Cli.CommandPolicy.md#/functions/Fix/verify/1/row/1), `Trulic.Cli.CommandPolicy.Fix` ["check fails on either condition, a fix reports skipped files first", row 2](Trulic.Cli.CommandPolicy.md#/functions/Fix/verify/1/row/2)
- `FixSummary.WouldSkip -> FixSummary.Skipped` (occurrence 1) caught by `Trulic.Cli.CommandPolicy.Fix` ["check fails on either condition, a fix reports skipped files first", row 3](Trulic.Cli.CommandPolicy.md#/functions/Fix/verify/1/row/3)
- `FixSummary.Skipped -> FixSummary.Fixed` (occurrence 1) caught by `Trulic.Cli.CommandPolicy.Fix` ["check fails on either condition, a fix reports skipped files first", row 5](Trulic.Cli.CommandPolicy.md#/functions/Fix/verify/1/row/5), `Trulic.Cli.CommandPolicy.Fix` ["check fails on either condition, a fix reports skipped files first", row 7](Trulic.Cli.CommandPolicy.md#/functions/Fix/verify/1/row/7)
- `FixSummary.Fixed -> FixSummary.Unchanged` (occurrence 1) caught by `Trulic.Cli.CommandPolicy.Fix` ["check fails on either condition, a fix reports skipped files first", row 6](Trulic.Cli.CommandPolicy.md#/functions/Fix/verify/1/row/6)
- `FixSummary.Unchanged -> FixSummary.WouldChange` (occurrence 1) caught by `Trulic.Cli.CommandPolicy.Fix` ["check fails on either condition, a fix reports skipped files first", row 4](Trulic.Cli.CommandPolicy.md#/functions/Fix/verify/1/row/4), `Trulic.Cli.CommandPolicy.Fix` ["check fails on either condition, a fix reports skipped files first", row 8](Trulic.Cli.CommandPolicy.md#/functions/Fix/verify/1/row/8)

<a id="/declarations/function/5265706c6179"></a>

### `private pure Replay`(status: [Reproduction](Trulic.Verification.ExplorationPolicy.md#/declarations/enum/526570726f64756374696f6e)): [ReplayOutcome](Trulic.Cli.CommandPolicy.md#/declarations/enum/5265706c61794f7574636f6d65)

**Rule:** cases of `status`

| case | result | shown by |
|---|---|---|
| `Stale` | `ReplayOutcome.Stale` | ["a successful replay confirms a failure", row 2](Trulic.Cli.CommandPolicy.md#/functions/Replay/verify/1/row/2) |
| `Irreproducible` | `ReplayOutcome.Irreproducible` | ["a successful replay confirms a failure", row 3](Trulic.Cli.CommandPolicy.md#/functions/Replay/verify/1/row/3) |
| `Incomplete` | `ReplayOutcome.Incomplete` | ["a successful replay confirms a failure", row 4](Trulic.Cli.CommandPolicy.md#/functions/Replay/verify/1/row/4) |
| `Confirmed` | `ReplayOutcome.Reproduced` | ["a successful replay confirms a failure", row 1](Trulic.Cli.CommandPolicy.md#/functions/Replay/verify/1/row/1) |

**Verified behaviors:**

- **a successful replay confirms a failure** _[verified]_ — listed examples checked
  - <a id="/functions/Replay/verify/1/row/1"></a>`Reproduction.Confirmed` == ReplayOutcome.Reproduced _[verified]_ — returned a value
  - <a id="/functions/Replay/verify/1/row/2"></a>`Reproduction.Stale` == ReplayOutcome.Stale _[verified]_ — returned a value
  - <a id="/functions/Replay/verify/1/row/3"></a>`Reproduction.Irreproducible` == ReplayOutcome.Irreproducible _[verified]_ — returned a value
  - <a id="/functions/Replay/verify/1/row/4"></a>`Reproduction.Incomplete` == ReplayOutcome.Incomplete _[verified]_ — returned a value

**Evidence:** 4 outcomes · 4 by rows · CC 4

**Mutation:** 4 changes · 4 caught by examples

- `ReplayOutcome.Stale -> ReplayOutcome.Irreproducible` (occurrence 1) caught by `Trulic.Cli.CommandPolicy.Replay` ["a successful replay confirms a failure", row 2](Trulic.Cli.CommandPolicy.md#/functions/Replay/verify/1/row/2)
- `ReplayOutcome.Irreproducible -> ReplayOutcome.Incomplete` (occurrence 1) caught by `Trulic.Cli.CommandPolicy.Replay` ["a successful replay confirms a failure", row 3](Trulic.Cli.CommandPolicy.md#/functions/Replay/verify/1/row/3)
- `ReplayOutcome.Incomplete -> ReplayOutcome.Reproduced` (occurrence 1) caught by `Trulic.Cli.CommandPolicy.Replay` ["a successful replay confirms a failure", row 4](Trulic.Cli.CommandPolicy.md#/functions/Replay/verify/1/row/4)
- `ReplayOutcome.Reproduced -> ReplayOutcome.Stale` (occurrence 1) caught by `Trulic.Cli.CommandPolicy.Replay` ["a successful replay confirms a failure", row 1](Trulic.Cli.CommandPolicy.md#/functions/Replay/verify/1/row/1)

<a id="/declarations/function/496e7370656374"></a>

### `private pure Inspect`(app: `Boolean`, assemblies: `Boolean`, entries: `Boolean`, reports: `Boolean`, tests: `Boolean`, testEntries: `Boolean`): [Missing](Trulic.Cli.CommandPolicy.md#/declarations/enum/4d697373696e67)

**Rule:** conditional

| when | result | shown by |
|---|---|---|
| `!app && (assemblies \|\| entries \|\| reports \|\| tests)` | `Missing.Application` | ["host inputs need an application and test entries need an assembly", row 2](Trulic.Cli.CommandPolicy.md#/functions/Inspect/verify/1/row/2), ["host inputs need an application and test entries need an assembly", row 3](Trulic.Cli.CommandPolicy.md#/functions/Inspect/verify/1/row/3), ["host inputs need an application and test entries need an assembly", row 4](Trulic.Cli.CommandPolicy.md#/functions/Inspect/verify/1/row/4), ["host inputs need an application and test entries need an assembly", row 5](Trulic.Cli.CommandPolicy.md#/functions/Inspect/verify/1/row/5) |
| _otherwise_ | `!tests && testEntries ? Missing.Tests : Missing.Nothing` | ["host inputs need an application and test entries need an assembly", row 1](Trulic.Cli.CommandPolicy.md#/functions/Inspect/verify/1/row/1), ["host inputs need an application and test entries need an assembly", row 6](Trulic.Cli.CommandPolicy.md#/functions/Inspect/verify/1/row/6), ["host inputs need an application and test entries need an assembly", row 7](Trulic.Cli.CommandPolicy.md#/functions/Inspect/verify/1/row/7), ["host inputs need an application and test entries need an assembly", row 8](Trulic.Cli.CommandPolicy.md#/functions/Inspect/verify/1/row/8) |

**Verified behaviors:**

- **host inputs need an application and test entries need an assembly** _[verified]_ — listed examples checked
  - <a id="/functions/Inspect/verify/1/row/1"></a>`(app: false, assemblies: false, entries: false, reports: false, tests: false, testEntries: false)` == Missing.Nothing _[verified]_ — returned a value
  - <a id="/functions/Inspect/verify/1/row/2"></a>`(app: false, assemblies: true, entries: false, reports: false, tests: false, testEntries: false)` == Missing.Application _[verified]_ — returned a value
  - <a id="/functions/Inspect/verify/1/row/3"></a>`(app: false, assemblies: false, entries: true, reports: false, tests: false, testEntries: false)` == Missing.Application _[verified]_ — returned a value
  - <a id="/functions/Inspect/verify/1/row/4"></a>`(app: false, assemblies: false, entries: false, reports: true, tests: false, testEntries: true)` == Missing.Application _[verified]_ — returned a value
  - <a id="/functions/Inspect/verify/1/row/5"></a>`(app: false, assemblies: false, entries: false, reports: false, tests: true, testEntries: false)` == Missing.Application _[verified]_ — returned a value
  - <a id="/functions/Inspect/verify/1/row/6"></a>`(app: false, assemblies: false, entries: false, reports: false, tests: false, testEntries: true)` == Missing.Tests _[verified]_ — returned a value
  - <a id="/functions/Inspect/verify/1/row/7"></a>`(app: true, assemblies: true, entries: true, reports: true, tests: false, testEntries: true)` == Missing.Tests _[verified]_ — returned a value
  - <a id="/functions/Inspect/verify/1/row/8"></a>`(app: true, assemblies: true, entries: true, reports: true, tests: true, testEntries: true)` == Missing.Nothing _[verified]_ — returned a value

**Evidence:** 18 outcomes · 18 by rows · CC 8

**Mutation:** 16 changes · 14 caught by examples · 2 proved equivalent

- `(app: Boolean, assemblies: Boolean) -> (assemblies: Boolean, app: Boolean)` (occurrence 1) caught by `Trulic.Cli.CommandPolicy.Inspect` ["host inputs need an application and test entries need an assembly", row 2](Trulic.Cli.CommandPolicy.md#/functions/Inspect/verify/1/row/2)
- `(reports: Boolean, tests: Boolean) -> (tests: Boolean, reports: Boolean)` (occurrence 1) caught by `Trulic.Cli.CommandPolicy.Inspect` ["host inputs need an application and test entries need an assembly", row 7](Trulic.Cli.CommandPolicy.md#/functions/Inspect/verify/1/row/7)
- `(tests: Boolean, testEntries: Boolean) -> (testEntries: Boolean, tests: Boolean)` (occurrence 1) caught by `Trulic.Cli.CommandPolicy.Inspect` ["host inputs need an application and test entries need an assembly", row 5](Trulic.Cli.CommandPolicy.md#/functions/Inspect/verify/1/row/5), `Trulic.Cli.CommandPolicy.Inspect` ["host inputs need an application and test entries need an assembly", row 6](Trulic.Cli.CommandPolicy.md#/functions/Inspect/verify/1/row/6), `Trulic.Cli.CommandPolicy.Inspect` ["host inputs need an application and test entries need an assembly", row 7](Trulic.Cli.CommandPolicy.md#/functions/Inspect/verify/1/row/7)
- `if (!app && (assemblies || entries || reports || tests)) { … } -> (removed)` (occurrence 1) caught by `Trulic.Cli.CommandPolicy.Inspect` ["host inputs need an application and test entries need an assembly", row 2](Trulic.Cli.CommandPolicy.md#/functions/Inspect/verify/1/row/2), `Trulic.Cli.CommandPolicy.Inspect` ["host inputs need an application and test entries need an assembly", row 3](Trulic.Cli.CommandPolicy.md#/functions/Inspect/verify/1/row/3), `Trulic.Cli.CommandPolicy.Inspect` ["host inputs need an application and test entries need an assembly", row 4](Trulic.Cli.CommandPolicy.md#/functions/Inspect/verify/1/row/4), `Trulic.Cli.CommandPolicy.Inspect` ["host inputs need an application and test entries need an assembly", row 5](Trulic.Cli.CommandPolicy.md#/functions/Inspect/verify/1/row/5)
- `&& -> ||` (occurrence 1) caught by `Trulic.Cli.CommandPolicy.Inspect` ["host inputs need an application and test entries need an assembly", row 1](Trulic.Cli.CommandPolicy.md#/functions/Inspect/verify/1/row/1), `Trulic.Cli.CommandPolicy.Inspect` ["host inputs need an application and test entries need an assembly", row 6](Trulic.Cli.CommandPolicy.md#/functions/Inspect/verify/1/row/6), `Trulic.Cli.CommandPolicy.Inspect` ["host inputs need an application and test entries need an assembly", row 7](Trulic.Cli.CommandPolicy.md#/functions/Inspect/verify/1/row/7), `Trulic.Cli.CommandPolicy.Inspect` ["host inputs need an application and test entries need an assembly", row 8](Trulic.Cli.CommandPolicy.md#/functions/Inspect/verify/1/row/8)
- `!app -> app` (occurrence 1) caught by `Trulic.Cli.CommandPolicy.Inspect` ["host inputs need an application and test entries need an assembly", row 2](Trulic.Cli.CommandPolicy.md#/functions/Inspect/verify/1/row/2), `Trulic.Cli.CommandPolicy.Inspect` ["host inputs need an application and test entries need an assembly", row 3](Trulic.Cli.CommandPolicy.md#/functions/Inspect/verify/1/row/3), `Trulic.Cli.CommandPolicy.Inspect` ["host inputs need an application and test entries need an assembly", row 4](Trulic.Cli.CommandPolicy.md#/functions/Inspect/verify/1/row/4), `Trulic.Cli.CommandPolicy.Inspect` ["host inputs need an application and test entries need an assembly", row 5](Trulic.Cli.CommandPolicy.md#/functions/Inspect/verify/1/row/5), `Trulic.Cli.CommandPolicy.Inspect` ["host inputs need an application and test entries need an assembly", row 7](Trulic.Cli.CommandPolicy.md#/functions/Inspect/verify/1/row/7), `Trulic.Cli.CommandPolicy.Inspect` ["host inputs need an application and test entries need an assembly", row 8](Trulic.Cli.CommandPolicy.md#/functions/Inspect/verify/1/row/8)
- `|| -> &&` (occurrence 1) caught by `Trulic.Cli.CommandPolicy.Inspect` ["host inputs need an application and test entries need an assembly", row 2](Trulic.Cli.CommandPolicy.md#/functions/Inspect/verify/1/row/2), `Trulic.Cli.CommandPolicy.Inspect` ["host inputs need an application and test entries need an assembly", row 3](Trulic.Cli.CommandPolicy.md#/functions/Inspect/verify/1/row/3), `Trulic.Cli.CommandPolicy.Inspect` ["host inputs need an application and test entries need an assembly", row 4](Trulic.Cli.CommandPolicy.md#/functions/Inspect/verify/1/row/4), `Trulic.Cli.CommandPolicy.Inspect` ["host inputs need an application and test entries need an assembly", row 5](Trulic.Cli.CommandPolicy.md#/functions/Inspect/verify/1/row/5)
- `|| -> &&` (occurrence 2) caught by `Trulic.Cli.CommandPolicy.Inspect` ["host inputs need an application and test entries need an assembly", row 2](Trulic.Cli.CommandPolicy.md#/functions/Inspect/verify/1/row/2), `Trulic.Cli.CommandPolicy.Inspect` ["host inputs need an application and test entries need an assembly", row 3](Trulic.Cli.CommandPolicy.md#/functions/Inspect/verify/1/row/3), `Trulic.Cli.CommandPolicy.Inspect` ["host inputs need an application and test entries need an assembly", row 4](Trulic.Cli.CommandPolicy.md#/functions/Inspect/verify/1/row/4)
- `|| -> &&` (occurrence 3) caught by `Trulic.Cli.CommandPolicy.Inspect` ["host inputs need an application and test entries need an assembly", row 2](Trulic.Cli.CommandPolicy.md#/functions/Inspect/verify/1/row/2), `Trulic.Cli.CommandPolicy.Inspect` ["host inputs need an application and test entries need an assembly", row 3](Trulic.Cli.CommandPolicy.md#/functions/Inspect/verify/1/row/3)
- `Missing.Application -> Missing.Tests` (occurrence 1) caught by `Trulic.Cli.CommandPolicy.Inspect` ["host inputs need an application and test entries need an assembly", row 2](Trulic.Cli.CommandPolicy.md#/functions/Inspect/verify/1/row/2), `Trulic.Cli.CommandPolicy.Inspect` ["host inputs need an application and test entries need an assembly", row 3](Trulic.Cli.CommandPolicy.md#/functions/Inspect/verify/1/row/3), `Trulic.Cli.CommandPolicy.Inspect` ["host inputs need an application and test entries need an assembly", row 4](Trulic.Cli.CommandPolicy.md#/functions/Inspect/verify/1/row/4), `Trulic.Cli.CommandPolicy.Inspect` ["host inputs need an application and test entries need an assembly", row 5](Trulic.Cli.CommandPolicy.md#/functions/Inspect/verify/1/row/5)
- `&& -> ||` (occurrence 2) caught by `Trulic.Cli.CommandPolicy.Inspect` ["host inputs need an application and test entries need an assembly", row 1](Trulic.Cli.CommandPolicy.md#/functions/Inspect/verify/1/row/1), `Trulic.Cli.CommandPolicy.Inspect` ["host inputs need an application and test entries need an assembly", row 8](Trulic.Cli.CommandPolicy.md#/functions/Inspect/verify/1/row/8)
- `!tests -> tests` (occurrence 1) caught by `Trulic.Cli.CommandPolicy.Inspect` ["host inputs need an application and test entries need an assembly", row 6](Trulic.Cli.CommandPolicy.md#/functions/Inspect/verify/1/row/6), `Trulic.Cli.CommandPolicy.Inspect` ["host inputs need an application and test entries need an assembly", row 7](Trulic.Cli.CommandPolicy.md#/functions/Inspect/verify/1/row/7), `Trulic.Cli.CommandPolicy.Inspect` ["host inputs need an application and test entries need an assembly", row 8](Trulic.Cli.CommandPolicy.md#/functions/Inspect/verify/1/row/8)
- `Missing.Tests -> Missing.SelectionOrReviewer` (occurrence 1) caught by `Trulic.Cli.CommandPolicy.Inspect` ["host inputs need an application and test entries need an assembly", row 6](Trulic.Cli.CommandPolicy.md#/functions/Inspect/verify/1/row/6), `Trulic.Cli.CommandPolicy.Inspect` ["host inputs need an application and test entries need an assembly", row 7](Trulic.Cli.CommandPolicy.md#/functions/Inspect/verify/1/row/7)
- `Missing.Nothing -> Missing.Application` (occurrence 1) caught by `Trulic.Cli.CommandPolicy.Inspect` ["host inputs need an application and test entries need an assembly", row 1](Trulic.Cli.CommandPolicy.md#/functions/Inspect/verify/1/row/1), `Trulic.Cli.CommandPolicy.Inspect` ["host inputs need an application and test entries need an assembly", row 8](Trulic.Cli.CommandPolicy.md#/functions/Inspect/verify/1/row/8)

<a id="/declarations/function/526576696577"></a>

### `private pure Review`(selected: `Boolean`, reviewer: `Boolean`, acknowledge: `Boolean`, reason: `Boolean`): [Missing](Trulic.Cli.CommandPolicy.md#/declarations/enum/4d697373696e67)

**Rule:** conditional

| when | result | shown by |
|---|---|---|
| `!selected \|\| !reviewer` | `Missing.SelectionOrReviewer` | ["only an acknowledgement requires a reason", row 1](Trulic.Cli.CommandPolicy.md#/functions/Review/verify/1/row/1), ["only an acknowledgement requires a reason", row 2](Trulic.Cli.CommandPolicy.md#/functions/Review/verify/1/row/2) |
| _otherwise_ | `acknowledge && !reason ? Missing.Reason : Missing.Nothing` | ["only an acknowledgement requires a reason", row 3](Trulic.Cli.CommandPolicy.md#/functions/Review/verify/1/row/3), ["only an acknowledgement requires a reason", row 4](Trulic.Cli.CommandPolicy.md#/functions/Review/verify/1/row/4), ["only an acknowledgement requires a reason", row 5](Trulic.Cli.CommandPolicy.md#/functions/Review/verify/1/row/5) |

**Verified behaviors:**

- **only an acknowledgement requires a reason** _[verified]_ — listed examples checked
  - <a id="/functions/Review/verify/1/row/1"></a>`(selected: false, reviewer: true, acknowledge: true, reason: false)` == Missing.SelectionOrReviewer _[verified]_ — returned a value
  - <a id="/functions/Review/verify/1/row/2"></a>`(selected: true, reviewer: false, acknowledge: true, reason: false)` == Missing.SelectionOrReviewer _[verified]_ — returned a value
  - <a id="/functions/Review/verify/1/row/3"></a>`(selected: true, reviewer: true, acknowledge: true, reason: false)` == Missing.Reason _[verified]_ — returned a value
  - <a id="/functions/Review/verify/1/row/4"></a>`(selected: true, reviewer: true, acknowledge: true, reason: true)` == Missing.Nothing _[verified]_ — returned a value
  - <a id="/functions/Review/verify/1/row/5"></a>`(selected: true, reviewer: true, acknowledge: false, reason: false)` == Missing.Nothing _[verified]_ — returned a value

**Evidence:** 12 outcomes · 12 by rows · CC 5

**Mutation:** 12 changes · 11 caught by examples · 1 proved equivalent

- `(reviewer: Boolean, acknowledge: Boolean) -> (acknowledge: Boolean, reviewer: Boolean)` (occurrence 1) caught by `Trulic.Cli.CommandPolicy.Review` ["only an acknowledgement requires a reason", row 2](Trulic.Cli.CommandPolicy.md#/functions/Review/verify/1/row/2), `Trulic.Cli.CommandPolicy.Review` ["only an acknowledgement requires a reason", row 5](Trulic.Cli.CommandPolicy.md#/functions/Review/verify/1/row/5)
- `(acknowledge: Boolean, reason: Boolean) -> (reason: Boolean, acknowledge: Boolean)` (occurrence 1) caught by `Trulic.Cli.CommandPolicy.Review` ["only an acknowledgement requires a reason", row 3](Trulic.Cli.CommandPolicy.md#/functions/Review/verify/1/row/3)
- `if (!selected || !reviewer) { … } -> (removed)` (occurrence 1) caught by `Trulic.Cli.CommandPolicy.Review` ["only an acknowledgement requires a reason", row 1](Trulic.Cli.CommandPolicy.md#/functions/Review/verify/1/row/1), `Trulic.Cli.CommandPolicy.Review` ["only an acknowledgement requires a reason", row 2](Trulic.Cli.CommandPolicy.md#/functions/Review/verify/1/row/2)
- `|| -> &&` (occurrence 1) caught by `Trulic.Cli.CommandPolicy.Review` ["only an acknowledgement requires a reason", row 1](Trulic.Cli.CommandPolicy.md#/functions/Review/verify/1/row/1), `Trulic.Cli.CommandPolicy.Review` ["only an acknowledgement requires a reason", row 2](Trulic.Cli.CommandPolicy.md#/functions/Review/verify/1/row/2)
- `!selected -> selected` (occurrence 1) caught by `Trulic.Cli.CommandPolicy.Review` ["only an acknowledgement requires a reason", row 1](Trulic.Cli.CommandPolicy.md#/functions/Review/verify/1/row/1), `Trulic.Cli.CommandPolicy.Review` ["only an acknowledgement requires a reason", row 3](Trulic.Cli.CommandPolicy.md#/functions/Review/verify/1/row/3), `Trulic.Cli.CommandPolicy.Review` ["only an acknowledgement requires a reason", row 4](Trulic.Cli.CommandPolicy.md#/functions/Review/verify/1/row/4), `Trulic.Cli.CommandPolicy.Review` ["only an acknowledgement requires a reason", row 5](Trulic.Cli.CommandPolicy.md#/functions/Review/verify/1/row/5)
- `!reviewer -> reviewer` (occurrence 1) caught by `Trulic.Cli.CommandPolicy.Review` ["only an acknowledgement requires a reason", row 2](Trulic.Cli.CommandPolicy.md#/functions/Review/verify/1/row/2), `Trulic.Cli.CommandPolicy.Review` ["only an acknowledgement requires a reason", row 3](Trulic.Cli.CommandPolicy.md#/functions/Review/verify/1/row/3), `Trulic.Cli.CommandPolicy.Review` ["only an acknowledgement requires a reason", row 4](Trulic.Cli.CommandPolicy.md#/functions/Review/verify/1/row/4), `Trulic.Cli.CommandPolicy.Review` ["only an acknowledgement requires a reason", row 5](Trulic.Cli.CommandPolicy.md#/functions/Review/verify/1/row/5)
- `Missing.SelectionOrReviewer -> Missing.Reason` (occurrence 1) caught by `Trulic.Cli.CommandPolicy.Review` ["only an acknowledgement requires a reason", row 1](Trulic.Cli.CommandPolicy.md#/functions/Review/verify/1/row/1), `Trulic.Cli.CommandPolicy.Review` ["only an acknowledgement requires a reason", row 2](Trulic.Cli.CommandPolicy.md#/functions/Review/verify/1/row/2)
- `&& -> ||` (occurrence 1) caught by `Trulic.Cli.CommandPolicy.Review` ["only an acknowledgement requires a reason", row 4](Trulic.Cli.CommandPolicy.md#/functions/Review/verify/1/row/4), `Trulic.Cli.CommandPolicy.Review` ["only an acknowledgement requires a reason", row 5](Trulic.Cli.CommandPolicy.md#/functions/Review/verify/1/row/5)
- `!reason -> reason` (occurrence 1) caught by `Trulic.Cli.CommandPolicy.Review` ["only an acknowledgement requires a reason", row 3](Trulic.Cli.CommandPolicy.md#/functions/Review/verify/1/row/3), `Trulic.Cli.CommandPolicy.Review` ["only an acknowledgement requires a reason", row 4](Trulic.Cli.CommandPolicy.md#/functions/Review/verify/1/row/4)
- `Missing.Reason -> Missing.Nothing` (occurrence 1) caught by `Trulic.Cli.CommandPolicy.Review` ["only an acknowledgement requires a reason", row 3](Trulic.Cli.CommandPolicy.md#/functions/Review/verify/1/row/3)
- `Missing.Nothing -> Missing.Application` (occurrence 1) caught by `Trulic.Cli.CommandPolicy.Review` ["only an acknowledgement requires a reason", row 4](Trulic.Cli.CommandPolicy.md#/functions/Review/verify/1/row/4), `Trulic.Cli.CommandPolicy.Review` ["only an acknowledgement requires a reason", row 5](Trulic.Cli.CommandPolicy.md#/functions/Review/verify/1/row/5)

<a id="/declarations/function/496e636c7564654465636973696f6e"></a>

### `private pure IncludeDecision`(open: `Boolean`, review: `Boolean`, unconfirmed: `Boolean`, status: `String`, missingEvidence: `Boolean`): `Boolean`

**Rule:** `!open && !review && !unconfirmed || open && status == "Open" || review && status == "NeedsReview" || unconfirmed && missingEvidence`

**Verified behaviors:**

- **filters combine by union** _[verified]_ — listed examples checked
  - <a id="/functions/IncludeDecision/verify/1/row/1"></a>`(open: false, review: false, unconfirmed: false, status: "Current", missingEvidence: false)` == true _[verified]_ — returned a value
  - <a id="/functions/IncludeDecision/verify/1/row/2"></a>`(open: true, review: false, unconfirmed: false, status: "Open", missingEvidence: false)` == true _[verified]_ — returned a value
  - <a id="/functions/IncludeDecision/verify/1/row/3"></a>`(open: true, review: false, unconfirmed: false, status: "NeedsReview", missingEvidence: false)` == false _[verified]_ — returned a value
  - <a id="/functions/IncludeDecision/verify/1/row/4"></a>`(open: false, review: true, unconfirmed: false, status: "NeedsReview", missingEvidence: false)` == true _[verified]_ — returned a value
  - <a id="/functions/IncludeDecision/verify/1/row/5"></a>`(open: false, review: true, unconfirmed: false, status: "Open", missingEvidence: false)` == false _[verified]_ — returned a value
  - <a id="/functions/IncludeDecision/verify/1/row/6"></a>`(open: false, review: false, unconfirmed: true, status: "Current", missingEvidence: true)` == true _[verified]_ — returned a value
  - <a id="/functions/IncludeDecision/verify/1/row/7"></a>`(open: false, review: false, unconfirmed: true, status: "Current", missingEvidence: false)` == false _[verified]_ — returned a value
  - <a id="/functions/IncludeDecision/verify/1/row/8"></a>`(open: true, review: true, unconfirmed: true, status: "Current", missingEvidence: false)` == false _[verified]_ — returned a value
  - <a id="/functions/IncludeDecision/verify/1/row/9"></a>`(open: true, review: true, unconfirmed: false, status: "Open", missingEvidence: false)` == true _[verified]_ — returned a value
  - <a id="/functions/IncludeDecision/verify/1/row/10"></a>`(open: true, review: true, unconfirmed: false, status: "NeedsReview", missingEvidence: false)` == true _[verified]_ — returned a value
  - <a id="/functions/IncludeDecision/verify/1/row/11"></a>`(open: true, review: true, unconfirmed: false, status: "Current", missingEvidence: true)` == false _[verified]_ — returned a value

**Evidence:** no branch outcomes to cover · CC 1

**Mutation:** 15 changes · 15 caught by examples

- `(open: Boolean, review: Boolean) -> (review: Boolean, open: Boolean)` (occurrence 1) caught by `Trulic.Cli.CommandPolicy.IncludeDecision` ["filters combine by union", row 2](Trulic.Cli.CommandPolicy.md#/functions/IncludeDecision/verify/1/row/2), `Trulic.Cli.CommandPolicy.IncludeDecision` ["filters combine by union", row 3](Trulic.Cli.CommandPolicy.md#/functions/IncludeDecision/verify/1/row/3), `Trulic.Cli.CommandPolicy.IncludeDecision` ["filters combine by union", row 4](Trulic.Cli.CommandPolicy.md#/functions/IncludeDecision/verify/1/row/4), `Trulic.Cli.CommandPolicy.IncludeDecision` ["filters combine by union", row 5](Trulic.Cli.CommandPolicy.md#/functions/IncludeDecision/verify/1/row/5)
- `(review: Boolean, unconfirmed: Boolean) -> (unconfirmed: Boolean, review: Boolean)` (occurrence 1) caught by `Trulic.Cli.CommandPolicy.IncludeDecision` ["filters combine by union", row 10](Trulic.Cli.CommandPolicy.md#/functions/IncludeDecision/verify/1/row/10), `Trulic.Cli.CommandPolicy.IncludeDecision` ["filters combine by union", row 11](Trulic.Cli.CommandPolicy.md#/functions/IncludeDecision/verify/1/row/11), `Trulic.Cli.CommandPolicy.IncludeDecision` ["filters combine by union", row 4](Trulic.Cli.CommandPolicy.md#/functions/IncludeDecision/verify/1/row/4), `Trulic.Cli.CommandPolicy.IncludeDecision` ["filters combine by union", row 6](Trulic.Cli.CommandPolicy.md#/functions/IncludeDecision/verify/1/row/6)
- `|| -> &&` (occurrence 1) caught by `Trulic.Cli.CommandPolicy.IncludeDecision` ["filters combine by union", row 1](Trulic.Cli.CommandPolicy.md#/functions/IncludeDecision/verify/1/row/1), `Trulic.Cli.CommandPolicy.IncludeDecision` ["filters combine by union", row 10](Trulic.Cli.CommandPolicy.md#/functions/IncludeDecision/verify/1/row/10), `Trulic.Cli.CommandPolicy.IncludeDecision` ["filters combine by union", row 2](Trulic.Cli.CommandPolicy.md#/functions/IncludeDecision/verify/1/row/2), `Trulic.Cli.CommandPolicy.IncludeDecision` ["filters combine by union", row 4](Trulic.Cli.CommandPolicy.md#/functions/IncludeDecision/verify/1/row/4), `Trulic.Cli.CommandPolicy.IncludeDecision` ["filters combine by union", row 6](Trulic.Cli.CommandPolicy.md#/functions/IncludeDecision/verify/1/row/6), `Trulic.Cli.CommandPolicy.IncludeDecision` ["filters combine by union", row 9](Trulic.Cli.CommandPolicy.md#/functions/IncludeDecision/verify/1/row/9)
- `|| -> &&` (occurrence 2) caught by `Trulic.Cli.CommandPolicy.IncludeDecision` ["filters combine by union", row 1](Trulic.Cli.CommandPolicy.md#/functions/IncludeDecision/verify/1/row/1), `Trulic.Cli.CommandPolicy.IncludeDecision` ["filters combine by union", row 10](Trulic.Cli.CommandPolicy.md#/functions/IncludeDecision/verify/1/row/10), `Trulic.Cli.CommandPolicy.IncludeDecision` ["filters combine by union", row 2](Trulic.Cli.CommandPolicy.md#/functions/IncludeDecision/verify/1/row/2), `Trulic.Cli.CommandPolicy.IncludeDecision` ["filters combine by union", row 4](Trulic.Cli.CommandPolicy.md#/functions/IncludeDecision/verify/1/row/4), `Trulic.Cli.CommandPolicy.IncludeDecision` ["filters combine by union", row 9](Trulic.Cli.CommandPolicy.md#/functions/IncludeDecision/verify/1/row/9)
- `|| -> &&` (occurrence 3) caught by `Trulic.Cli.CommandPolicy.IncludeDecision` ["filters combine by union", row 1](Trulic.Cli.CommandPolicy.md#/functions/IncludeDecision/verify/1/row/1), `Trulic.Cli.CommandPolicy.IncludeDecision` ["filters combine by union", row 2](Trulic.Cli.CommandPolicy.md#/functions/IncludeDecision/verify/1/row/2), `Trulic.Cli.CommandPolicy.IncludeDecision` ["filters combine by union", row 9](Trulic.Cli.CommandPolicy.md#/functions/IncludeDecision/verify/1/row/9)
- `&& -> ||` (occurrence 1) caught by `Trulic.Cli.CommandPolicy.IncludeDecision` ["filters combine by union", row 11](Trulic.Cli.CommandPolicy.md#/functions/IncludeDecision/verify/1/row/11), `Trulic.Cli.CommandPolicy.IncludeDecision` ["filters combine by union", row 3](Trulic.Cli.CommandPolicy.md#/functions/IncludeDecision/verify/1/row/3), `Trulic.Cli.CommandPolicy.IncludeDecision` ["filters combine by union", row 5](Trulic.Cli.CommandPolicy.md#/functions/IncludeDecision/verify/1/row/5), `Trulic.Cli.CommandPolicy.IncludeDecision` ["filters combine by union", row 7](Trulic.Cli.CommandPolicy.md#/functions/IncludeDecision/verify/1/row/7)
- `&& -> ||` (occurrence 2) caught by `Trulic.Cli.CommandPolicy.IncludeDecision` ["filters combine by union", row 3](Trulic.Cli.CommandPolicy.md#/functions/IncludeDecision/verify/1/row/3), `Trulic.Cli.CommandPolicy.IncludeDecision` ["filters combine by union", row 5](Trulic.Cli.CommandPolicy.md#/functions/IncludeDecision/verify/1/row/5)
- `!open -> open` (occurrence 1) caught by `Trulic.Cli.CommandPolicy.IncludeDecision` ["filters combine by union", row 1](Trulic.Cli.CommandPolicy.md#/functions/IncludeDecision/verify/1/row/1), `Trulic.Cli.CommandPolicy.IncludeDecision` ["filters combine by union", row 3](Trulic.Cli.CommandPolicy.md#/functions/IncludeDecision/verify/1/row/3)
- `!review -> review` (occurrence 1) caught by `Trulic.Cli.CommandPolicy.IncludeDecision` ["filters combine by union", row 1](Trulic.Cli.CommandPolicy.md#/functions/IncludeDecision/verify/1/row/1), `Trulic.Cli.CommandPolicy.IncludeDecision` ["filters combine by union", row 5](Trulic.Cli.CommandPolicy.md#/functions/IncludeDecision/verify/1/row/5)
- `!unconfirmed -> unconfirmed` (occurrence 1) caught by `Trulic.Cli.CommandPolicy.IncludeDecision` ["filters combine by union", row 1](Trulic.Cli.CommandPolicy.md#/functions/IncludeDecision/verify/1/row/1), `Trulic.Cli.CommandPolicy.IncludeDecision` ["filters combine by union", row 7](Trulic.Cli.CommandPolicy.md#/functions/IncludeDecision/verify/1/row/7)
- `&& -> ||` (occurrence 3) caught by `Trulic.Cli.CommandPolicy.IncludeDecision` ["filters combine by union", row 11](Trulic.Cli.CommandPolicy.md#/functions/IncludeDecision/verify/1/row/11), `Trulic.Cli.CommandPolicy.IncludeDecision` ["filters combine by union", row 3](Trulic.Cli.CommandPolicy.md#/functions/IncludeDecision/verify/1/row/3), `Trulic.Cli.CommandPolicy.IncludeDecision` ["filters combine by union", row 5](Trulic.Cli.CommandPolicy.md#/functions/IncludeDecision/verify/1/row/5), `Trulic.Cli.CommandPolicy.IncludeDecision` ["filters combine by union", row 8](Trulic.Cli.CommandPolicy.md#/functions/IncludeDecision/verify/1/row/8)
- `== -> !=` (occurrence 1) caught by `Trulic.Cli.CommandPolicy.IncludeDecision` ["filters combine by union", row 11](Trulic.Cli.CommandPolicy.md#/functions/IncludeDecision/verify/1/row/11), `Trulic.Cli.CommandPolicy.IncludeDecision` ["filters combine by union", row 2](Trulic.Cli.CommandPolicy.md#/functions/IncludeDecision/verify/1/row/2), `Trulic.Cli.CommandPolicy.IncludeDecision` ["filters combine by union", row 3](Trulic.Cli.CommandPolicy.md#/functions/IncludeDecision/verify/1/row/3), `Trulic.Cli.CommandPolicy.IncludeDecision` ["filters combine by union", row 8](Trulic.Cli.CommandPolicy.md#/functions/IncludeDecision/verify/1/row/8), `Trulic.Cli.CommandPolicy.IncludeDecision` ["filters combine by union", row 9](Trulic.Cli.CommandPolicy.md#/functions/IncludeDecision/verify/1/row/9)
- `&& -> ||` (occurrence 4) caught by `Trulic.Cli.CommandPolicy.IncludeDecision` ["filters combine by union", row 11](Trulic.Cli.CommandPolicy.md#/functions/IncludeDecision/verify/1/row/11), `Trulic.Cli.CommandPolicy.IncludeDecision` ["filters combine by union", row 3](Trulic.Cli.CommandPolicy.md#/functions/IncludeDecision/verify/1/row/3), `Trulic.Cli.CommandPolicy.IncludeDecision` ["filters combine by union", row 5](Trulic.Cli.CommandPolicy.md#/functions/IncludeDecision/verify/1/row/5), `Trulic.Cli.CommandPolicy.IncludeDecision` ["filters combine by union", row 8](Trulic.Cli.CommandPolicy.md#/functions/IncludeDecision/verify/1/row/8)
- `== -> !=` (occurrence 2) caught by `Trulic.Cli.CommandPolicy.IncludeDecision` ["filters combine by union", row 10](Trulic.Cli.CommandPolicy.md#/functions/IncludeDecision/verify/1/row/10), `Trulic.Cli.CommandPolicy.IncludeDecision` ["filters combine by union", row 11](Trulic.Cli.CommandPolicy.md#/functions/IncludeDecision/verify/1/row/11), `Trulic.Cli.CommandPolicy.IncludeDecision` ["filters combine by union", row 4](Trulic.Cli.CommandPolicy.md#/functions/IncludeDecision/verify/1/row/4), `Trulic.Cli.CommandPolicy.IncludeDecision` ["filters combine by union", row 5](Trulic.Cli.CommandPolicy.md#/functions/IncludeDecision/verify/1/row/5), `Trulic.Cli.CommandPolicy.IncludeDecision` ["filters combine by union", row 8](Trulic.Cli.CommandPolicy.md#/functions/IncludeDecision/verify/1/row/8)
- `&& -> ||` (occurrence 5) caught by `Trulic.Cli.CommandPolicy.IncludeDecision` ["filters combine by union", row 11](Trulic.Cli.CommandPolicy.md#/functions/IncludeDecision/verify/1/row/11), `Trulic.Cli.CommandPolicy.IncludeDecision` ["filters combine by union", row 7](Trulic.Cli.CommandPolicy.md#/functions/IncludeDecision/verify/1/row/7), `Trulic.Cli.CommandPolicy.IncludeDecision` ["filters combine by union", row 8](Trulic.Cli.CommandPolicy.md#/functions/IncludeDecision/verify/1/row/8)

<a id="/declarations/function/4465636973696f6e4661696c73"></a>

### `private pure DecisionFails`(incomplete: `Boolean`, checking: `Boolean`, errors: `Boolean`): `Boolean`

**Rule:** `incomplete || checking && errors`

**Verified behaviors:**

- **only check fails on a complete report with errors** _[verified]_ — listed examples checked
  - <a id="/functions/DecisionFails/verify/1/row/1"></a>`(incomplete: true, checking: false, errors: false)` == true _[verified]_ — returned a value
  - <a id="/functions/DecisionFails/verify/1/row/2"></a>`(incomplete: false, checking: false, errors: true)` == false _[verified]_ — returned a value
  - <a id="/functions/DecisionFails/verify/1/row/3"></a>`(incomplete: false, checking: true, errors: false)` == false _[verified]_ — returned a value
  - <a id="/functions/DecisionFails/verify/1/row/4"></a>`(incomplete: false, checking: true, errors: true)` == true _[verified]_ — returned a value

**Evidence:** no branch outcomes to cover · CC 1

**Mutation:** 4 changes · 3 caught by examples · 1 proved equivalent

- `(incomplete: Boolean, checking: Boolean) -> (checking: Boolean, incomplete: Boolean)` (occurrence 1) caught by `Trulic.Cli.CommandPolicy.DecisionFails` ["only check fails on a complete report with errors", row 1](Trulic.Cli.CommandPolicy.md#/functions/DecisionFails/verify/1/row/1), `Trulic.Cli.CommandPolicy.DecisionFails` ["only check fails on a complete report with errors", row 3](Trulic.Cli.CommandPolicy.md#/functions/DecisionFails/verify/1/row/3)
- `|| -> &&` (occurrence 1) caught by `Trulic.Cli.CommandPolicy.DecisionFails` ["only check fails on a complete report with errors", row 1](Trulic.Cli.CommandPolicy.md#/functions/DecisionFails/verify/1/row/1), `Trulic.Cli.CommandPolicy.DecisionFails` ["only check fails on a complete report with errors", row 4](Trulic.Cli.CommandPolicy.md#/functions/DecisionFails/verify/1/row/4)
- `&& -> ||` (occurrence 1) caught by `Trulic.Cli.CommandPolicy.DecisionFails` ["only check fails on a complete report with errors", row 2](Trulic.Cli.CommandPolicy.md#/functions/DecisionFails/verify/1/row/2), `Trulic.Cli.CommandPolicy.DecisionFails` ["only check fails on a complete report with errors", row 3](Trulic.Cli.CommandPolicy.md#/functions/DecisionFails/verify/1/row/3)

<a id="/declarations/function/56616c69644c61796f7574"></a>

### `private pure ValidLayout`(workspace: `Boolean`, inHost: `Boolean`): `Boolean`

**Rule:** `!(workspace && inHost)`

**Verified behaviors:**

- **only a project can contain host files** _[verified]_ — listed examples checked
  - <a id="/functions/ValidLayout/verify/1/row/1"></a>`(workspace: false, inHost: false)` == true _[verified]_ — returned a value
  - <a id="/functions/ValidLayout/verify/1/row/2"></a>`(workspace: false, inHost: true)` == true _[verified]_ — returned a value
  - <a id="/functions/ValidLayout/verify/1/row/3"></a>`(workspace: true, inHost: false)` == true _[verified]_ — returned a value
  - <a id="/functions/ValidLayout/verify/1/row/4"></a>`(workspace: true, inHost: true)` == false _[verified]_ — returned a value

**Evidence:** no branch outcomes to cover · CC 1

**Mutation:** 3 changes · 2 caught by examples · 1 proved equivalent

- `!(workspace && inHost) -> workspace && inHost` (occurrence 1) caught by `Trulic.Cli.CommandPolicy.ValidLayout` ["only a project can contain host files", row 1](Trulic.Cli.CommandPolicy.md#/functions/ValidLayout/verify/1/row/1), `Trulic.Cli.CommandPolicy.ValidLayout` ["only a project can contain host files", row 2](Trulic.Cli.CommandPolicy.md#/functions/ValidLayout/verify/1/row/2), `Trulic.Cli.CommandPolicy.ValidLayout` ["only a project can contain host files", row 3](Trulic.Cli.CommandPolicy.md#/functions/ValidLayout/verify/1/row/3), `Trulic.Cli.CommandPolicy.ValidLayout` ["only a project can contain host files", row 4](Trulic.Cli.CommandPolicy.md#/functions/ValidLayout/verify/1/row/4)
- `&& -> ||` (occurrence 1) caught by `Trulic.Cli.CommandPolicy.ValidLayout` ["only a project can contain host files", row 2](Trulic.Cli.CommandPolicy.md#/functions/ValidLayout/verify/1/row/2), `Trulic.Cli.CommandPolicy.ValidLayout` ["only a project can contain host files", row 3](Trulic.Cli.CommandPolicy.md#/functions/ValidLayout/verify/1/row/3)

<a id="/declarations/function/456666656374697665"></a>

### `private pure Effective`(options: [SearchOptions](Trulic.Cli.CommandPolicy.md#/declarations/shape/5365617263684f7074696f6e73), current: [SearchSettings](Trulic.Cli.CommandPolicy.md#/declarations/shape/53656172636853657474696e6773)): [SearchSettings](Trulic.Cli.CommandPolicy.md#/declarations/shape/53656172636853657474696e6773)

Each supplied option replaces only its own project setting.

**Rule:**

```trulic
SearchSettings {
    Rule: options.Rule == None ? current.Rule : options.Rule
    Budget: match options.Budget {
        Some(count) => count
        None => current.Budget
    }
    Seed: match options.Seed {
        Some(seed) => seed
        None => current.Seed
    }
    Engines: match options.Engines {
        Some(mode) => mode
        None => current.Engines
    }
    Claims: match options.Claims {
        Some(mode) => mode == "on"
        None => current.Claims
    }
}
```

**Reads constants:** [Trulic.Cli.CommandPolicy.Defaults](Trulic.Cli.CommandPolicy.md#/declarations/const/44656661756c7473), [Trulic.Cli.CommandPolicy.Project](Trulic.Cli.CommandPolicy.md#/declarations/const/50726f6a656374)

**Verified behaviors:**

- **an omitted option keeps the project value** _[verified]_ — listed examples checked
  - <a id="/functions/Effective/verify/1/row/1"></a>`(Defaults, Project)` == Project — inferred: `Defaults: SearchOptions`, `Project: SearchSettings` _[verified]_ — returned a value
    - checks `result.Rule`, `result.Budget`, `result.Seed`, `result.Engines`, `result.Claims`
  - <a id="/functions/Effective/verify/1/row/2"></a>`(Defaults with { Budget: Some(1), Seed: Some(0) }, Project)` == Project with { Budget: 1, Seed: 0 } — inferred: `Defaults with { Budget: Some(1), Seed: Some(0) }: SearchOptions`, `Project: SearchSettings`, `Project with { Budget: 1, Seed: 0 }: SearchSettings` _[verified]_ — returned a value
    - checks `result.Rule`, `result.Budget`, `result.Seed`, `result.Engines`, `result.Claims`
  - <a id="/functions/Effective/verify/1/row/3"></a>`(Defaults with { Rule: Some("Shop.Tax"), Engines: Some("both"), Claims: Some("off") }, Project)` == Project with { Rule: Some("Shop.Tax"), Engines: "both", Claims: false } — inferred: `Defaults with { Rule: Some("Shop.Tax"), Engines: Some("both"), Claims: Some("off") }: SearchOptions`, `Project: SearchSettings`, `Project with { Rule: Some("Shop.Tax"), Engines: "both", Claims: false }: SearchSettings` _[verified]_ — returned a value
    - checks `result.Rule`, `result.Budget`, `result.Seed`, `result.Engines`, `result.Claims`
  - <a id="/functions/Effective/verify/1/row/4"></a>`(Defaults with { Claims: Some("on") }, Project with { Claims: false })` == Project — inferred: `Defaults with { Claims: Some("on") }: SearchOptions`, `Project with { Claims: false }: SearchSettings`, `Project: SearchSettings` _[verified]_ — returned a value
    - checks `result.Rule`, `result.Budget`, `result.Seed`, `result.Engines`, `result.Claims`

**Evidence:** 10 outcomes · 10 by rows · CC 6

**Mutation:** 2 changes · 2 caught by examples

- `== -> !=` (occurrence 1) caught by `Trulic.Cli.CommandPolicy.Effective` ["an omitted option keeps the project value", row 1](Trulic.Cli.CommandPolicy.md#/functions/Effective/verify/1/row/1), `Trulic.Cli.CommandPolicy.Effective` ["an omitted option keeps the project value", row 2](Trulic.Cli.CommandPolicy.md#/functions/Effective/verify/1/row/2), `Trulic.Cli.CommandPolicy.Effective` ["an omitted option keeps the project value", row 3](Trulic.Cli.CommandPolicy.md#/functions/Effective/verify/1/row/3), `Trulic.Cli.CommandPolicy.Effective` ["an omitted option keeps the project value", row 4](Trulic.Cli.CommandPolicy.md#/functions/Effective/verify/1/row/4)
- `== -> !=` (occurrence 2) caught by `Trulic.Cli.CommandPolicy.Effective` ["an omitted option keeps the project value", row 3](Trulic.Cli.CommandPolicy.md#/functions/Effective/verify/1/row/3), `Trulic.Cli.CommandPolicy.Effective` ["an omitted option keeps the project value", row 4](Trulic.Cli.CommandPolicy.md#/functions/Effective/verify/1/row/4)

## Verification work

- `Trulic.Cli.CommandPolicy.Explore` arguments · routine check · reached the input budget. Distinct inputs 31 of 31, checked 31, excluded 0, lost 0. Evaluator calls 31. Evaluator only. Sources Example 19, Boundary 9, Draw 3. Independent draws 3. Generator 5, seed 42.
- `Trulic.Cli.CommandPolicy.Inspect` arguments · routine check · reached the input budget. Population 64 before admission. Distinct inputs 31 of 31, checked 31, excluded 0, lost 0. Evaluator calls 31. Evaluator only. Sources Example 8, Boundary 7, Draw 23. Independent draws 3. Generator 5, seed 42.
- `Trulic.Cli.CommandPolicy.IncludeDecision` arguments · routine check · reached the input budget. Distinct inputs 30 of 30, checked 30, excluded 0, lost 0. Evaluator calls 30. Evaluator only. Sources Example 11, Boundary 8, Draw 14. Independent draws 3. Generator 5, seed 42.
- `Trulic.Cli.CommandPolicy.Effective` arguments · routine check · reached the input budget. Distinct inputs 30 of 30, checked 30, excluded 0, lost 0. Evaluator calls 30. Evaluator only. Sources Example 4, Boundary 23, Draw 3. Independent draws 3. Generator 5, seed 42.
- `Trulic.Cli.CommandPolicy.Discover` arguments · routine check · checked the full admitted domain. Population 4 before admission. Distinct inputs 4 of 4, checked 4, excluded 0, lost 0. Evaluator calls 4. Evaluator only. Sources Example 4, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Cli.CommandPolicy.DiscoveryFault` arguments · routine check · checked the full admitted domain. Population 4 before admission. Distinct inputs 4 of 4, checked 4, excluded 0, lost 0. Evaluator calls 4. Evaluator only. Sources Example 4, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Cli.CommandPolicy.Fix` arguments · routine check · checked the full admitted domain. Population 8 before admission. Distinct inputs 8 of 8, checked 8, excluded 0, lost 0. Evaluator calls 8. Evaluator only. Sources Example 8, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Cli.CommandPolicy.Replay` arguments · routine check · checked the full admitted domain. Population 4 before admission. Distinct inputs 4 of 4, checked 4, excluded 0, lost 0. Evaluator calls 4. Evaluator only. Sources Example 4, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Cli.CommandPolicy.Review` arguments · routine check · checked the full admitted domain. Population 16 before admission. Distinct inputs 16 of 16, checked 16, excluded 0, lost 0. Evaluator calls 16. Evaluator only. Sources Example 5, Enumeration 15, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Cli.CommandPolicy.DecisionFails` arguments · routine check · checked the full admitted domain. Population 8 before admission. Distinct inputs 8 of 8, checked 8, excluded 0, lost 0. Evaluator calls 8. Evaluator only. Sources Example 4, Enumeration 8, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Cli.CommandPolicy.ValidLayout` arguments · routine check · checked the full admitted domain. Population 4 before admission. Distinct inputs 4 of 4, checked 4, excluded 0, lost 0. Evaluator calls 4. Evaluator only. Sources Example 4, Draw 1. Independent draws 1. Generator 5, seed 42.
- Exploration · questions 11, failures 0, unresolved 4.
- Inputs from the budget 170. Evaluator calls 170, emitted calls 0, reused observations 0.
- Engine agreements 0, shared defects 0, disagreements 0. Lost inputs 0.

Exploration does not prove a claim. Counts exclude fresh confirmation, reduction and draft comparisons. One input can have several sources.

<a id="/evidence"></a>

## Module evidence

**Evidence:** 87 outcomes · 87 by rows · CC 48

**Mutation:** 125 changes · 80 caught by examples · 40 rejected by the compiler · 5 proved equivalent

## Trust

No trust entries.

