# Module: Trulic.Cli.ComparePolicy

[Source file](../../src/Trulic.Cli/ComparePolicy.trulic)

_Project: `src/Trulic.Cli`_

## Rationale

> What `trulic compare` says about one claim that two builds share: the
> evidence stayed, some of it is lost, or the two claims cannot be matched.

## Guarantees

- nothing is weaker than itself · `Weaker` · proven

## Scenarios

- conditions that are new or gone · `DomainOf` · verified
- each pair of results · `Weaker` · verified
- scope before strength · `FindingOf` · verified
- a new expectation · `FindingOfExpectation` · verified
- each pair of decisions · `LosesVariant` · verified
- exit code · `Fails` · verified
- documents and subcommands · `Route` · verified
- each kind of evidence · `Strength` · verified
- only between proofs · `NewAssumptions` · verified
- which laws lose inputs · `FindingOfDomain` · verified

**Evidence in this build** · source `ae7f33a8fe28`

- **Build:** passed
- **Examples:** 68 passed ([DomainOf](Trulic.Cli.ComparePolicy.md#/declarations/function/446f6d61696e4f66) 5, [Weaker](Trulic.Cli.ComparePolicy.md#/declarations/function/5765616b6572) 10, [FindingOf](Trulic.Cli.ComparePolicy.md#/declarations/function/46696e64696e674f66) 10, [FindingOfExpectation](Trulic.Cli.ComparePolicy.md#/declarations/function/46696e64696e674f664578706563746174696f6e) 5, [LosesVariant](Trulic.Cli.ComparePolicy.md#/declarations/function/4c6f73657356617269616e74) 8, [Fails](Trulic.Cli.ComparePolicy.md#/declarations/function/4661696c73) 3, [Route](Trulic.Cli.ComparePolicy.md#/declarations/function/526f757465) 10, [Strength](Trulic.Cli.ComparePolicy.md#/declarations/function/537472656e677468) 4, [NewAssumptions](Trulic.Cli.ComparePolicy.md#/declarations/function/4e6577417373756d7074696f6e73) 5, [FindingOfDomain](Trulic.Cli.ComparePolicy.md#/declarations/function/46696e64696e674f66446f6d61696e) 8)
- **Claims about all inputs:** 1 proven: [Weaker “nothing is weaker than itself”](Trulic.Cli.ComparePolicy.md#/functions/Weaker/forall/1) `forall (before)`
- **Outcomes:** 38 of 38 with passing evidence (38 by examples: [DomainOf](Trulic.Cli.ComparePolicy.md#/declarations/function/446f6d61696e4f66) 5, [Weaker](Trulic.Cli.ComparePolicy.md#/declarations/function/5765616b6572) 5, [FindingOf](Trulic.Cli.ComparePolicy.md#/declarations/function/46696e64696e674f66) 5, [FindingOfExpectation](Trulic.Cli.ComparePolicy.md#/declarations/function/46696e64696e674f664578706563746174696f6e) 4, [LosesVariant](Trulic.Cli.ComparePolicy.md#/declarations/function/4c6f73657356617269616e74) 5, [Route](Trulic.Cli.ComparePolicy.md#/declarations/function/526f757465) 7, [Strength](Trulic.Cli.ComparePolicy.md#/declarations/function/537472656e677468) 4, [FindingOfDomain](Trulic.Cli.ComparePolicy.md#/declarations/function/46696e64696e674f66446f6d61696e) 3)
- **Would we notice a change?** [66 changes](Trulic.Cli.ComparePolicy.md#/evidence) · 62 detected · 4 equivalent
- **Assumptions and limits:** none listed in the trust report

## Functions

<a id="/declarations/function/446f6d61696e4f66"></a>

### `pure DomainOf`(comparable: `Boolean`, added: `Integer`, removed: `Integer`): [Domain](Trulic.Cli.ComparePolicy.md#/declarations/enum/446f6d61696e)

The domain of a law whose conditions changed. A condition that is new leaves
inputs out, and a condition that is gone lets inputs in. The two sets of
conditions are comparable while the types and the called rules mean the same.

**Calculations**

- `narrows` = `added > 0`
- `widens` = `removed > 0`

**Rule:** decision table

| `comparable` | `narrows` | `widens` | result | shown by |
|---|---|---|---|---|
| `false` | `_` | `_` | `Domain.Unknown` | ["conditions that are new or gone", row 5](Trulic.Cli.ComparePolicy.md#/functions/DomainOf/verify/1/row/5) |
| `true` | `true` | `true` | `Domain.Unknown` | ["conditions that are new or gone", row 4](Trulic.Cli.ComparePolicy.md#/functions/DomainOf/verify/1/row/4) |
| `true` | `true` | `false` | `Domain.Narrower` | ["conditions that are new or gone", row 2](Trulic.Cli.ComparePolicy.md#/functions/DomainOf/verify/1/row/2) |
| `true` | `false` | `true` | `Domain.Wider` | ["conditions that are new or gone", row 3](Trulic.Cli.ComparePolicy.md#/functions/DomainOf/verify/1/row/3) |
| `true` | `false` | `false` | `Domain.Same` | ["conditions that are new or gone", row 1](Trulic.Cli.ComparePolicy.md#/functions/DomainOf/verify/1/row/1) |

**Verified behaviors:**

- **conditions that are new or gone** _[verified]_ — listed examples checked
  - <a id="/functions/DomainOf/verify/1/row/1"></a>`(comparable: true, added: 0, removed: 0)` == Domain.Same _[verified]_ — returned a value
  - <a id="/functions/DomainOf/verify/1/row/2"></a>`(comparable: true, added: 1, removed: 0)` == Domain.Narrower _[verified]_ — returned a value
  - <a id="/functions/DomainOf/verify/1/row/3"></a>`(comparable: true, added: 0, removed: 1)` == Domain.Wider _[verified]_ — returned a value
  - <a id="/functions/DomainOf/verify/1/row/4"></a>`(comparable: true, added: 1, removed: 1)` == Domain.Unknown _[verified]_ — returned a value
  - <a id="/functions/DomainOf/verify/1/row/5"></a>`(comparable: false, added: 0, removed: 0)` == Domain.Unknown _[verified]_ — returned a value

**Generated questions**

Ask the policy owner for the expected result. Each replay shows what the current rule does.

- <a id="/declarations/function/446f6d61696e4f66/questions/F2A804FF1C3DD7732FF4819C3F82ED4AA2052773A9E5801028EC212B0BE64884"></a>**Should DomainOf return a value when added is -1?**
  `DomainOf(false, -1, 0)` returned `Domain.Unknown`. Based on ["conditions that are new or gone", row 5](Trulic.Cli.ComparePolicy.md#/functions/DomainOf/verify/1/row/5).
- <a id="/declarations/function/446f6d61696e4f66/questions/1D11E13B4BA319969FACFB4CFD162D00CDCA8A274B864771F82AF4C618BE3F6A"></a>**What should DomainOf do when added is 1?**
  `DomainOf(false, 1, 0)` returned `Domain.Unknown`. Based on ["conditions that are new or gone", row 5](Trulic.Cli.ComparePolicy.md#/functions/DomainOf/verify/1/row/5).
- <a id="/declarations/function/446f6d61696e4f66/questions/C200619010DEAD2D5868B200453A74FCC439CE21C81F2ABC80E2B831AE2873B2"></a>**Should DomainOf return a value when added is -1?**
  `DomainOf(true, -1, 1)` returned `Domain.Wider`. Based on ["conditions that are new or gone", row 3](Trulic.Cli.ComparePolicy.md#/functions/DomainOf/verify/1/row/3).

**Evidence:** 5 outcomes · 5 by rows · CC 5

**Mutation:** 8 changes · 8 caught by examples

- `(added: Integer, removed: Integer) -> (removed: Integer, added: Integer)` (occurrence 1) caught by `Trulic.Cli.ComparePolicy.DomainOf` ["conditions that are new or gone", row 2](Trulic.Cli.ComparePolicy.md#/functions/DomainOf/verify/1/row/2), `Trulic.Cli.ComparePolicy.DomainOf` ["conditions that are new or gone", row 3](Trulic.Cli.ComparePolicy.md#/functions/DomainOf/verify/1/row/3)
- `> -> >=` (occurrence 1) caught by `Trulic.Cli.ComparePolicy.DomainOf` ["conditions that are new or gone", row 1](Trulic.Cli.ComparePolicy.md#/functions/DomainOf/verify/1/row/1), `Trulic.Cli.ComparePolicy.DomainOf` ["conditions that are new or gone", row 3](Trulic.Cli.ComparePolicy.md#/functions/DomainOf/verify/1/row/3)
- `> -> >=` (occurrence 2) caught by `Trulic.Cli.ComparePolicy.DomainOf` ["conditions that are new or gone", row 1](Trulic.Cli.ComparePolicy.md#/functions/DomainOf/verify/1/row/1), `Trulic.Cli.ComparePolicy.DomainOf` ["conditions that are new or gone", row 2](Trulic.Cli.ComparePolicy.md#/functions/DomainOf/verify/1/row/2)
- `Domain.Unknown -> Domain.Same` (occurrence 1) caught by `Trulic.Cli.ComparePolicy.DomainOf` ["conditions that are new or gone", row 5](Trulic.Cli.ComparePolicy.md#/functions/DomainOf/verify/1/row/5)
- `Domain.Unknown -> Domain.Same` (occurrence 2) caught by `Trulic.Cli.ComparePolicy.DomainOf` ["conditions that are new or gone", row 4](Trulic.Cli.ComparePolicy.md#/functions/DomainOf/verify/1/row/4)
- `Domain.Narrower -> Domain.Wider` (occurrence 1) caught by `Trulic.Cli.ComparePolicy.DomainOf` ["conditions that are new or gone", row 2](Trulic.Cli.ComparePolicy.md#/functions/DomainOf/verify/1/row/2)
- `Domain.Wider -> Domain.Unknown` (occurrence 1) caught by `Trulic.Cli.ComparePolicy.DomainOf` ["conditions that are new or gone", row 3](Trulic.Cli.ComparePolicy.md#/functions/DomainOf/verify/1/row/3)
- `Domain.Same -> Domain.Narrower` (occurrence 1) caught by `Trulic.Cli.ComparePolicy.DomainOf` ["conditions that are new or gone", row 1](Trulic.Cli.ComparePolicy.md#/functions/DomainOf/verify/1/row/1)

<a id="/declarations/function/5765616b6572"></a>

### `pure Weaker`(before: [Standing](Trulic.Cli.ComparePolicy.md#/declarations/union/5374616e64696e67), after: [Standing](Trulic.Cli.ComparePolicy.md#/declarations/union/5374616e64696e67)): `Boolean`

Whether the new result says less than the old one. A claim that the old build
left open can lose nothing.

**Rule:** decision table

| `before` | `after` | result | shown by |
|---|---|---|---|
| `Open` | `_` | `false` | ["scope before strength", row 3](Trulic.Cli.ComparePolicy.md#/functions/FindingOf/verify/1/row/3), ["scope before strength", row 4](Trulic.Cli.ComparePolicy.md#/functions/FindingOf/verify/1/row/4), ["each pair of results", row 10](Trulic.Cli.ComparePolicy.md#/functions/Weaker/verify/1/row/10); ["nothing is weaker than itself", proof](Trulic.Cli.ComparePolicy.md#/functions/Weaker/forall/1) |
| `_` | `Open` | `true` | ["scope before strength", row 6](Trulic.Cli.ComparePolicy.md#/functions/FindingOf/verify/1/row/6), ["each pair of results", row 3](Trulic.Cli.ComparePolicy.md#/functions/Weaker/verify/1/row/3), ["each pair of results", row 7](Trulic.Cli.ComparePolicy.md#/functions/Weaker/verify/1/row/7), ["each pair of results", row 9](Trulic.Cli.ComparePolicy.md#/functions/Weaker/verify/1/row/9) |
| `Proven` | `Sampled(_)` | `true` | ["scope before strength", row 8](Trulic.Cli.ComparePolicy.md#/functions/FindingOf/verify/1/row/8), ["each pair of results", row 2](Trulic.Cli.ComparePolicy.md#/functions/Weaker/verify/1/row/2) |
| `Sampled(old)` | `Sampled(new)` | `new < old` | ["each pair of results", row 5](Trulic.Cli.ComparePolicy.md#/functions/Weaker/verify/1/row/5), ["each pair of results", row 6](Trulic.Cli.ComparePolicy.md#/functions/Weaker/verify/1/row/6); ["nothing is weaker than itself", proof](Trulic.Cli.ComparePolicy.md#/functions/Weaker/forall/1) |
| `_` | `_` | `false` | ["scope before strength", row 10](Trulic.Cli.ComparePolicy.md#/functions/FindingOf/verify/1/row/10), ["scope before strength", row 5](Trulic.Cli.ComparePolicy.md#/functions/FindingOf/verify/1/row/5), ["scope before strength", row 7](Trulic.Cli.ComparePolicy.md#/functions/FindingOf/verify/1/row/7), ["scope before strength", row 9](Trulic.Cli.ComparePolicy.md#/functions/FindingOf/verify/1/row/9), ["each pair of results", row 1](Trulic.Cli.ComparePolicy.md#/functions/Weaker/verify/1/row/1), ["each pair of results", row 4](Trulic.Cli.ComparePolicy.md#/functions/Weaker/verify/1/row/4), ["each pair of results", row 8](Trulic.Cli.ComparePolicy.md#/functions/Weaker/verify/1/row/8); ["nothing is weaker than itself", proof](Trulic.Cli.ComparePolicy.md#/functions/Weaker/forall/1) |

**Called by Trulic functions:** [Trulic.Cli.ComparePolicy.FindingOf](Trulic.Cli.ComparePolicy.md#/declarations/function/46696e64696e674f66)

**Verified behaviors:**

- **each pair of results** _[verified]_ — listed examples checked
  - <a id="/functions/Weaker/verify/1/row/1"></a>`(before: Standing.Proven, after: Standing.Proven)` == false _[verified]_ — returned `false`
  - <a id="/functions/Weaker/verify/1/row/2"></a>`(before: Standing.Proven, after: Standing.Sampled(200))` == true _[verified]_ — returned `true`
  - <a id="/functions/Weaker/verify/1/row/3"></a>`(before: Standing.Proven, after: Standing.Open)` == true _[verified]_ — returned `true`
  - <a id="/functions/Weaker/verify/1/row/4"></a>`(before: Standing.Sampled(200), after: Standing.Proven)` == false _[verified]_ — returned `false`
  - <a id="/functions/Weaker/verify/1/row/5"></a>`(before: Standing.Sampled(200), after: Standing.Sampled(200))` == false _[verified]_ — returned `false`
  - <a id="/functions/Weaker/verify/1/row/6"></a>`(before: Standing.Sampled(200), after: Standing.Sampled(199))` == true _[verified]_ — returned `true`
  - <a id="/functions/Weaker/verify/1/row/7"></a>`(before: Standing.Sampled(200), after: Standing.Open)` == true _[verified]_ — returned `true`
  - <a id="/functions/Weaker/verify/1/row/8"></a>`(before: Standing.Checked, after: Standing.Checked)` == false _[verified]_ — returned `false`
  - <a id="/functions/Weaker/verify/1/row/9"></a>`(before: Standing.Checked, after: Standing.Open)` == true _[verified]_ — returned `true`
  - <a id="/functions/Weaker/verify/1/row/10"></a>`(before: Standing.Open, after: Standing.Open)` == false _[verified]_ — returned `false`

**Claims about all inputs:**

- <a id="/functions/Weaker/forall/1"></a>**nothing is weaker than itself** _[proven]_ — proved for every input in the stated scope; value comparisons assume applicable preconditions — `forall (before)`
  - `(before: before, after: before)` == false — inferred: `before: Standing`

**Evidence:** 5 outcomes · 5 by rows · CC 5

**Mutation:** 7 changes · 7 caught by examples

- `(before: Standing, after: Standing) -> (after: Standing, before: Standing)` (occurrence 1) caught by `Trulic.Cli.ComparePolicy.FindingOf` ["scope before strength", row 8](Trulic.Cli.ComparePolicy.md#/functions/FindingOf/verify/1/row/8), `Trulic.Cli.ComparePolicy.Weaker` ["each pair of results", row 2](Trulic.Cli.ComparePolicy.md#/functions/Weaker/verify/1/row/2), `Trulic.Cli.ComparePolicy.Weaker` ["each pair of results", row 3](Trulic.Cli.ComparePolicy.md#/functions/Weaker/verify/1/row/3), `Trulic.Cli.ComparePolicy.Weaker` ["each pair of results", row 4](Trulic.Cli.ComparePolicy.md#/functions/Weaker/verify/1/row/4), `Trulic.Cli.ComparePolicy.Weaker` ["each pair of results", row 6](Trulic.Cli.ComparePolicy.md#/functions/Weaker/verify/1/row/6), `Trulic.Cli.ComparePolicy.Weaker` ["each pair of results", row 7](Trulic.Cli.ComparePolicy.md#/functions/Weaker/verify/1/row/7), `Trulic.Cli.ComparePolicy.Weaker` ["each pair of results", row 9](Trulic.Cli.ComparePolicy.md#/functions/Weaker/verify/1/row/9)
- `(Open, _); (_, Open) -> (_, Open); (Open, _)` (occurrence 1) caught by `Trulic.Cli.ComparePolicy.Weaker` ["each pair of results", row 10](Trulic.Cli.ComparePolicy.md#/functions/Weaker/verify/1/row/10)
- `false -> true` (occurrence 1) caught by `Trulic.Cli.ComparePolicy.Weaker` ["each pair of results", row 10](Trulic.Cli.ComparePolicy.md#/functions/Weaker/verify/1/row/10)
- `true -> false` (occurrence 1) caught by `Trulic.Cli.ComparePolicy.Weaker` ["each pair of results", row 3](Trulic.Cli.ComparePolicy.md#/functions/Weaker/verify/1/row/3), `Trulic.Cli.ComparePolicy.Weaker` ["each pair of results", row 7](Trulic.Cli.ComparePolicy.md#/functions/Weaker/verify/1/row/7), `Trulic.Cli.ComparePolicy.Weaker` ["each pair of results", row 9](Trulic.Cli.ComparePolicy.md#/functions/Weaker/verify/1/row/9)
- `true -> false` (occurrence 2) caught by `Trulic.Cli.ComparePolicy.FindingOf` ["scope before strength", row 8](Trulic.Cli.ComparePolicy.md#/functions/FindingOf/verify/1/row/8), `Trulic.Cli.ComparePolicy.Weaker` ["each pair of results", row 2](Trulic.Cli.ComparePolicy.md#/functions/Weaker/verify/1/row/2)
- `< -> <=` (occurrence 1) caught by `Trulic.Cli.ComparePolicy.Weaker` ["each pair of results", row 5](Trulic.Cli.ComparePolicy.md#/functions/Weaker/verify/1/row/5)
- `false -> true` (occurrence 2) caught by `Trulic.Cli.ComparePolicy.FindingOf` ["scope before strength", row 10](Trulic.Cli.ComparePolicy.md#/functions/FindingOf/verify/1/row/10), `Trulic.Cli.ComparePolicy.FindingOf` ["scope before strength", row 9](Trulic.Cli.ComparePolicy.md#/functions/FindingOf/verify/1/row/9), `Trulic.Cli.ComparePolicy.Weaker` ["each pair of results", row 1](Trulic.Cli.ComparePolicy.md#/functions/Weaker/verify/1/row/1), `Trulic.Cli.ComparePolicy.Weaker` ["each pair of results", row 4](Trulic.Cli.ComparePolicy.md#/functions/Weaker/verify/1/row/4), `Trulic.Cli.ComparePolicy.Weaker` ["each pair of results", row 8](Trulic.Cli.ComparePolicy.md#/functions/Weaker/verify/1/row/8)

<a id="/declarations/function/46696e64696e674f66"></a>

### `pure FindingOf`(domain: [Domain](Trulic.Cli.ComparePolicy.md#/declarations/enum/446f6d61696e), before: [Standing](Trulic.Cli.ComparePolicy.md#/declarations/union/5374616e64696e67), after: [Standing](Trulic.Cli.ComparePolicy.md#/declarations/union/5374616e64696e67), assumes: `Boolean`): [Finding](Trulic.Cli.ComparePolicy.md#/declarations/enum/46696e64696e67)

What the command reports for a claim of both builds.

**Calculations**

- `weaker` = `assumes || Weaker(before: before, after: after)`

**Rule:** decision table

| `before` | `domain` | `weaker` | result | shown by |
|---|---|---|---|---|
| `Open` | `_` | `_` | `Finding.Kept` | ["scope before strength", row 3](Trulic.Cli.ComparePolicy.md#/functions/FindingOf/verify/1/row/3), ["scope before strength", row 4](Trulic.Cli.ComparePolicy.md#/functions/FindingOf/verify/1/row/4) |
| `_` | `Unknown` | `_` | `Finding.Unmatched` | ["scope before strength", row 2](Trulic.Cli.ComparePolicy.md#/functions/FindingOf/verify/1/row/2), ["scope before strength", row 5](Trulic.Cli.ComparePolicy.md#/functions/FindingOf/verify/1/row/5), ["scope before strength", row 6](Trulic.Cli.ComparePolicy.md#/functions/FindingOf/verify/1/row/6) |
| `_` | `Narrower` | `_` | `Finding.Lost` | ["scope before strength", row 7](Trulic.Cli.ComparePolicy.md#/functions/FindingOf/verify/1/row/7) |
| `_` | `_` | `true` | `Finding.Lost` | ["scope before strength", row 1](Trulic.Cli.ComparePolicy.md#/functions/FindingOf/verify/1/row/1), ["scope before strength", row 8](Trulic.Cli.ComparePolicy.md#/functions/FindingOf/verify/1/row/8) |
| `_` | `_` | `false` | `Finding.Kept` | ["scope before strength", row 10](Trulic.Cli.ComparePolicy.md#/functions/FindingOf/verify/1/row/10), ["scope before strength", row 9](Trulic.Cli.ComparePolicy.md#/functions/FindingOf/verify/1/row/9) |

**Calls:** [Trulic.Cli.ComparePolicy.Weaker](Trulic.Cli.ComparePolicy.md#/declarations/function/5765616b6572)

**Verified behaviors:**

- **scope before strength** _[verified]_ — listed examples checked
  - <a id="/functions/FindingOf/verify/1/row/1"></a>`(Domain.Same, before: Standing.Proven, after: Standing.Proven, assumes: true)` == Finding.Lost _[verified]_ — returned a value
  - <a id="/functions/FindingOf/verify/1/row/2"></a>`(Domain.Unknown, before: Standing.Proven, after: Standing.Proven, assumes: true)` == Finding.Unmatched _[verified]_ — returned a value
  - <a id="/functions/FindingOf/verify/1/row/3"></a>`(Domain.Narrower, before: Standing.Open, after: Standing.Open, assumes: false)` == Finding.Kept _[verified]_ — returned a value
  - <a id="/functions/FindingOf/verify/1/row/4"></a>`(Domain.Unknown, before: Standing.Open, after: Standing.Checked, assumes: false)` == Finding.Kept _[verified]_ — returned a value
  - <a id="/functions/FindingOf/verify/1/row/5"></a>`(Domain.Unknown, before: Standing.Proven, after: Standing.Proven, assumes: false)` == Finding.Unmatched _[verified]_ — returned a value
  - <a id="/functions/FindingOf/verify/1/row/6"></a>`(Domain.Unknown, before: Standing.Proven, after: Standing.Open, assumes: false)` == Finding.Unmatched _[verified]_ — returned a value
  - <a id="/functions/FindingOf/verify/1/row/7"></a>`(Domain.Narrower, before: Standing.Proven, after: Standing.Proven, assumes: false)` == Finding.Lost _[verified]_ — returned a value
  - <a id="/functions/FindingOf/verify/1/row/8"></a>`(Domain.Same, before: Standing.Proven, after: Standing.Sampled(200), assumes: false)` == Finding.Lost _[verified]_ — returned a value
  - <a id="/functions/FindingOf/verify/1/row/9"></a>`(Domain.Same, before: Standing.Proven, after: Standing.Proven, assumes: false)` == Finding.Kept _[verified]_ — returned a value
  - <a id="/functions/FindingOf/verify/1/row/10"></a>`(Domain.Wider, before: Standing.Proven, after: Standing.Proven, assumes: false)` == Finding.Kept _[verified]_ — returned a value

**Evidence:** 5 outcomes · 5 by rows · CC 5

**Mutation:** 11 changes · 11 caught by examples

- `(before: Standing, after: Standing) -> (after: Standing, before: Standing)` (occurrence 1) caught by `Trulic.Cli.ComparePolicy.FindingOf` ["scope before strength", row 4](Trulic.Cli.ComparePolicy.md#/functions/FindingOf/verify/1/row/4), `Trulic.Cli.ComparePolicy.FindingOf` ["scope before strength", row 6](Trulic.Cli.ComparePolicy.md#/functions/FindingOf/verify/1/row/6), `Trulic.Cli.ComparePolicy.FindingOf` ["scope before strength", row 8](Trulic.Cli.ComparePolicy.md#/functions/FindingOf/verify/1/row/8)
- `|| -> &&` (occurrence 1) caught by `Trulic.Cli.ComparePolicy.FindingOf` ["scope before strength", row 1](Trulic.Cli.ComparePolicy.md#/functions/FindingOf/verify/1/row/1), `Trulic.Cli.ComparePolicy.FindingOf` ["scope before strength", row 8](Trulic.Cli.ComparePolicy.md#/functions/FindingOf/verify/1/row/8)
- `Weaker(before: before, after: after) -> Weaker(before: after, after: before)` (occurrence 1) caught by `Trulic.Cli.ComparePolicy.FindingOf` ["scope before strength", row 8](Trulic.Cli.ComparePolicy.md#/functions/FindingOf/verify/1/row/8)
- `(Open, _, _); (_, Unknown, _) -> (_, Unknown, _); (Open, _, _)` (occurrence 1) caught by `Trulic.Cli.ComparePolicy.FindingOf` ["scope before strength", row 4](Trulic.Cli.ComparePolicy.md#/functions/FindingOf/verify/1/row/4)
- `Finding.Kept -> Finding.Lost` (occurrence 1) caught by `Trulic.Cli.ComparePolicy.FindingOf` ["scope before strength", row 3](Trulic.Cli.ComparePolicy.md#/functions/FindingOf/verify/1/row/3), `Trulic.Cli.ComparePolicy.FindingOf` ["scope before strength", row 4](Trulic.Cli.ComparePolicy.md#/functions/FindingOf/verify/1/row/4)
- `(_, Unknown, _); (_, _, true) -> (_, _, true); (_, Unknown, _)` (occurrence 1) caught by `Trulic.Cli.ComparePolicy.FindingOf` ["scope before strength", row 2](Trulic.Cli.ComparePolicy.md#/functions/FindingOf/verify/1/row/2), `Trulic.Cli.ComparePolicy.FindingOf` ["scope before strength", row 6](Trulic.Cli.ComparePolicy.md#/functions/FindingOf/verify/1/row/6)
- `Finding.Unmatched -> Finding.Kept` (occurrence 1) caught by `Trulic.Cli.ComparePolicy.FindingOf` ["scope before strength", row 2](Trulic.Cli.ComparePolicy.md#/functions/FindingOf/verify/1/row/2), `Trulic.Cli.ComparePolicy.FindingOf` ["scope before strength", row 5](Trulic.Cli.ComparePolicy.md#/functions/FindingOf/verify/1/row/5), `Trulic.Cli.ComparePolicy.FindingOf` ["scope before strength", row 6](Trulic.Cli.ComparePolicy.md#/functions/FindingOf/verify/1/row/6)
- `(_, Narrower, _); (_, _, false) -> (_, _, false); (_, Narrower, _)` (occurrence 1) caught by `Trulic.Cli.ComparePolicy.FindingOf` ["scope before strength", row 7](Trulic.Cli.ComparePolicy.md#/functions/FindingOf/verify/1/row/7)
- `Finding.Lost -> Finding.Changed` (occurrence 1) caught by `Trulic.Cli.ComparePolicy.FindingOf` ["scope before strength", row 7](Trulic.Cli.ComparePolicy.md#/functions/FindingOf/verify/1/row/7)
- `Finding.Lost -> Finding.Changed` (occurrence 2) caught by `Trulic.Cli.ComparePolicy.FindingOf` ["scope before strength", row 1](Trulic.Cli.ComparePolicy.md#/functions/FindingOf/verify/1/row/1), `Trulic.Cli.ComparePolicy.FindingOf` ["scope before strength", row 8](Trulic.Cli.ComparePolicy.md#/functions/FindingOf/verify/1/row/8)
- `Finding.Kept -> Finding.Lost` (occurrence 2) caught by `Trulic.Cli.ComparePolicy.FindingOf` ["scope before strength", row 10](Trulic.Cli.ComparePolicy.md#/functions/FindingOf/verify/1/row/10), `Trulic.Cli.ComparePolicy.FindingOf` ["scope before strength", row 9](Trulic.Cli.ComparePolicy.md#/functions/FindingOf/verify/1/row/9)

<a id="/declarations/function/46696e64696e674f664578706563746174696f6e"></a>

### `pure FindingOfExpectation`(changed: `Boolean`, fixesAsMuch: `Boolean`, weaker: `Boolean`): [Finding](Trulic.Cli.ComparePolicy.md#/declarations/enum/46696e64696e67)

What the command reports when a claim has a new expectation for the same
inputs. The behavior changed only when the rule did, or something below it.
The new claim must also fix as much of the result as the old one.

**Rule:** decision table

| `changed` | `fixesAsMuch` | `weaker` | result | shown by |
|---|---|---|---|---|
| `false` | `_` | `_` | `Finding.Unmatched` | ["a new expectation", row 4](Trulic.Cli.ComparePolicy.md#/functions/FindingOfExpectation/verify/1/row/4), ["a new expectation", row 5](Trulic.Cli.ComparePolicy.md#/functions/FindingOfExpectation/verify/1/row/5) |
| `_` | `false` | `_` | `Finding.Unmatched` | ["a new expectation", row 3](Trulic.Cli.ComparePolicy.md#/functions/FindingOfExpectation/verify/1/row/3) |
| `_` | `_` | `true` | `Finding.Lost` | ["a new expectation", row 2](Trulic.Cli.ComparePolicy.md#/functions/FindingOfExpectation/verify/1/row/2) |
| `_` | `_` | `false` | `Finding.Changed` | ["a new expectation", row 1](Trulic.Cli.ComparePolicy.md#/functions/FindingOfExpectation/verify/1/row/1) |

**Verified behaviors:**

- **a new expectation** _[verified]_ — listed examples checked
  - <a id="/functions/FindingOfExpectation/verify/1/row/1"></a>`(changed: true, fixesAsMuch: true, weaker: false)` == Finding.Changed _[verified]_ — returned a value
  - <a id="/functions/FindingOfExpectation/verify/1/row/2"></a>`(changed: true, fixesAsMuch: true, weaker: true)` == Finding.Lost _[verified]_ — returned a value
  - <a id="/functions/FindingOfExpectation/verify/1/row/3"></a>`(changed: true, fixesAsMuch: false, weaker: true)` == Finding.Unmatched _[verified]_ — returned a value
  - <a id="/functions/FindingOfExpectation/verify/1/row/4"></a>`(changed: false, fixesAsMuch: true, weaker: false)` == Finding.Unmatched _[verified]_ — returned a value
  - <a id="/functions/FindingOfExpectation/verify/1/row/5"></a>`(changed: false, fixesAsMuch: true, weaker: true)` == Finding.Unmatched _[verified]_ — returned a value

**Evidence:** 4 outcomes · 4 by rows · CC 4

**Mutation:** 8 changes · 7 caught by examples · 1 proved equivalent

- `(fixesAsMuch: Boolean, weaker: Boolean) -> (weaker: Boolean, fixesAsMuch: Boolean)` (occurrence 1) caught by `Trulic.Cli.ComparePolicy.FindingOfExpectation` ["a new expectation", row 1](Trulic.Cli.ComparePolicy.md#/functions/FindingOfExpectation/verify/1/row/1), `Trulic.Cli.ComparePolicy.FindingOfExpectation` ["a new expectation", row 3](Trulic.Cli.ComparePolicy.md#/functions/FindingOfExpectation/verify/1/row/3)
- `(false, _, _); (_, _, true) -> (_, _, true); (false, _, _)` (occurrence 1) caught by `Trulic.Cli.ComparePolicy.FindingOfExpectation` ["a new expectation", row 5](Trulic.Cli.ComparePolicy.md#/functions/FindingOfExpectation/verify/1/row/5)
- `Finding.Unmatched -> Finding.Kept` (occurrence 1) caught by `Trulic.Cli.ComparePolicy.FindingOfExpectation` ["a new expectation", row 4](Trulic.Cli.ComparePolicy.md#/functions/FindingOfExpectation/verify/1/row/4), `Trulic.Cli.ComparePolicy.FindingOfExpectation` ["a new expectation", row 5](Trulic.Cli.ComparePolicy.md#/functions/FindingOfExpectation/verify/1/row/5)
- `(_, false, _); (_, _, true) -> (_, _, true); (_, false, _)` (occurrence 1) caught by `Trulic.Cli.ComparePolicy.FindingOfExpectation` ["a new expectation", row 3](Trulic.Cli.ComparePolicy.md#/functions/FindingOfExpectation/verify/1/row/3)
- `Finding.Unmatched -> Finding.Kept` (occurrence 2) caught by `Trulic.Cli.ComparePolicy.FindingOfExpectation` ["a new expectation", row 3](Trulic.Cli.ComparePolicy.md#/functions/FindingOfExpectation/verify/1/row/3)
- `Finding.Lost -> Finding.Changed` (occurrence 1) caught by `Trulic.Cli.ComparePolicy.FindingOfExpectation` ["a new expectation", row 2](Trulic.Cli.ComparePolicy.md#/functions/FindingOfExpectation/verify/1/row/2)
- `Finding.Changed -> Finding.Unmatched` (occurrence 1) caught by `Trulic.Cli.ComparePolicy.FindingOfExpectation` ["a new expectation", row 1](Trulic.Cli.ComparePolicy.md#/functions/FindingOfExpectation/verify/1/row/1)

<a id="/declarations/function/4c6f73657356617269616e74"></a>

### `pure LosesVariant`(before: [VariantStanding](Trulic.Cli.ComparePolicy.md#/declarations/enum/56617269616e745374616e64696e67), after: [VariantStanding](Trulic.Cli.ComparePolicy.md#/declarations/enum/56617269616e745374616e64696e67)): `Boolean`

Whether the new build lost a decision about a variant. Agreement on samples
decided nothing, so an unresolved variant loses nothing against it.

**Rule:** decision table

| `before` | `after` | result | shown by |
|---|---|---|---|
| `Caught` | `Unresolved` | `true` | ["each pair of decisions", row 1](Trulic.Cli.ComparePolicy.md#/functions/LosesVariant/verify/1/row/1) |
| `Caught` | `SampledCredit` | `true` | ["each pair of decisions", row 2](Trulic.Cli.ComparePolicy.md#/functions/LosesVariant/verify/1/row/2) |
| `Equivalent` | `Unresolved` | `true` | ["each pair of decisions", row 4](Trulic.Cli.ComparePolicy.md#/functions/LosesVariant/verify/1/row/4) |
| `Equivalent` | `SampledCredit` | `true` | ["each pair of decisions", row 5](Trulic.Cli.ComparePolicy.md#/functions/LosesVariant/verify/1/row/5) |
| `_` | `_` | `false` | ["each pair of decisions", row 3](Trulic.Cli.ComparePolicy.md#/functions/LosesVariant/verify/1/row/3), ["each pair of decisions", row 6](Trulic.Cli.ComparePolicy.md#/functions/LosesVariant/verify/1/row/6), ["each pair of decisions", row 7](Trulic.Cli.ComparePolicy.md#/functions/LosesVariant/verify/1/row/7), ["each pair of decisions", row 8](Trulic.Cli.ComparePolicy.md#/functions/LosesVariant/verify/1/row/8) |

**Verified behaviors:**

- **each pair of decisions** _[verified]_ — listed examples checked
  - <a id="/functions/LosesVariant/verify/1/row/1"></a>`(before: VariantStanding.Caught, after: VariantStanding.Unresolved)` == true _[verified]_ — returned `true`
  - <a id="/functions/LosesVariant/verify/1/row/2"></a>`(before: VariantStanding.Caught, after: VariantStanding.SampledCredit)` == true _[verified]_ — returned `true`
  - <a id="/functions/LosesVariant/verify/1/row/3"></a>`(before: VariantStanding.Caught, after: VariantStanding.Equivalent)` == false _[verified]_ — returned `false`
  - <a id="/functions/LosesVariant/verify/1/row/4"></a>`(before: VariantStanding.Equivalent, after: VariantStanding.Unresolved)` == true _[verified]_ — returned `true`
  - <a id="/functions/LosesVariant/verify/1/row/5"></a>`(before: VariantStanding.Equivalent, after: VariantStanding.SampledCredit)` == true _[verified]_ — returned `true`
  - <a id="/functions/LosesVariant/verify/1/row/6"></a>`(before: VariantStanding.Equivalent, after: VariantStanding.Caught)` == false _[verified]_ — returned `false`
  - <a id="/functions/LosesVariant/verify/1/row/7"></a>`(before: VariantStanding.SampledCredit, after: VariantStanding.Unresolved)` == false _[verified]_ — returned `false`
  - <a id="/functions/LosesVariant/verify/1/row/8"></a>`(before: VariantStanding.Unresolved, after: VariantStanding.Unresolved)` == false _[verified]_ — returned `false`

**Evidence:** 5 outcomes · 5 by rows · CC 5

**Mutation:** 6 changes · 6 caught by examples

- `(before: VariantStanding, after: VariantStanding) -> (after: VariantStanding, before: VariantStanding)` (occurrence 1) caught by `Trulic.Cli.ComparePolicy.LosesVariant` ["each pair of decisions", row 1](Trulic.Cli.ComparePolicy.md#/functions/LosesVariant/verify/1/row/1), `Trulic.Cli.ComparePolicy.LosesVariant` ["each pair of decisions", row 2](Trulic.Cli.ComparePolicy.md#/functions/LosesVariant/verify/1/row/2), `Trulic.Cli.ComparePolicy.LosesVariant` ["each pair of decisions", row 4](Trulic.Cli.ComparePolicy.md#/functions/LosesVariant/verify/1/row/4), `Trulic.Cli.ComparePolicy.LosesVariant` ["each pair of decisions", row 5](Trulic.Cli.ComparePolicy.md#/functions/LosesVariant/verify/1/row/5)
- `true -> false` (occurrence 1) caught by `Trulic.Cli.ComparePolicy.LosesVariant` ["each pair of decisions", row 1](Trulic.Cli.ComparePolicy.md#/functions/LosesVariant/verify/1/row/1)
- `true -> false` (occurrence 2) caught by `Trulic.Cli.ComparePolicy.LosesVariant` ["each pair of decisions", row 2](Trulic.Cli.ComparePolicy.md#/functions/LosesVariant/verify/1/row/2)
- `true -> false` (occurrence 3) caught by `Trulic.Cli.ComparePolicy.LosesVariant` ["each pair of decisions", row 4](Trulic.Cli.ComparePolicy.md#/functions/LosesVariant/verify/1/row/4)
- `true -> false` (occurrence 4) caught by `Trulic.Cli.ComparePolicy.LosesVariant` ["each pair of decisions", row 5](Trulic.Cli.ComparePolicy.md#/functions/LosesVariant/verify/1/row/5)
- `false -> true` (occurrence 1) caught by `Trulic.Cli.ComparePolicy.LosesVariant` ["each pair of decisions", row 3](Trulic.Cli.ComparePolicy.md#/functions/LosesVariant/verify/1/row/3), `Trulic.Cli.ComparePolicy.LosesVariant` ["each pair of decisions", row 6](Trulic.Cli.ComparePolicy.md#/functions/LosesVariant/verify/1/row/6), `Trulic.Cli.ComparePolicy.LosesVariant` ["each pair of decisions", row 7](Trulic.Cli.ComparePolicy.md#/functions/LosesVariant/verify/1/row/7), `Trulic.Cli.ComparePolicy.LosesVariant` ["each pair of decisions", row 8](Trulic.Cli.ComparePolicy.md#/functions/LosesVariant/verify/1/row/8)

<a id="/declarations/function/4661696c73"></a>

### `pure Fails`(lost: `Integer`, unmatched: `Integer`): `Boolean`

Lost evidence and an uncertain match both need a decision of the author.
A changed expectation is a decision that the author already wrote.

**Rule:** `lost > 0 || unmatched > 0`

**Verified behaviors:**

- **exit code** _[verified]_ — listed examples checked
  - <a id="/functions/Fails/verify/1/row/1"></a>`(lost: 0, unmatched: 0)` == false _[verified]_ — returned a value
  - <a id="/functions/Fails/verify/1/row/2"></a>`(lost: 1, unmatched: 0)` == true _[verified]_ — returned a value
  - <a id="/functions/Fails/verify/1/row/3"></a>`(lost: 0, unmatched: 1)` == true _[verified]_ — returned a value

**Generated questions**

Ask the policy owner for the expected result. Each replay shows what the current rule does.

- <a id="/declarations/function/4661696c73/questions/D2506E437C404256D56059B5D40791E2B4A121D8906774028D1875BD4E1CA20E"></a>**Should Fails return a value when lost is -1?**
  `Fails(-1, 0)` returned `false`. Based on ["exit code", row 1](Trulic.Cli.ComparePolicy.md#/functions/Fails/verify/1/row/1).
- <a id="/declarations/function/4661696c73/questions/0B9CA3D8D0227CE0E2C4A7C84BDFA41F29EA4836F878FB4A3EFF0260B709F7BF"></a>**Should Fails return a value when lost is -1?**
  `Fails(-1, 1)` returned `true`. Based on ["exit code", row 3](Trulic.Cli.ComparePolicy.md#/functions/Fails/verify/1/row/3).
- <a id="/declarations/function/4661696c73/questions/DF4EF0A3C738BB7BA52E716813186919945F5B72EC76AD6B07434F967949B631"></a>**What should Fails do when lost is 1?**
  `Fails(1, 1)` returned `true`. Based on ["exit code", row 3](Trulic.Cli.ComparePolicy.md#/functions/Fails/verify/1/row/3).

**Evidence:** no branch outcomes to cover · CC 1

**Mutation:** 4 changes · 3 caught by examples · 1 proved equivalent

- `|| -> &&` (occurrence 1) caught by `Trulic.Cli.ComparePolicy.Fails` ["exit code", row 2](Trulic.Cli.ComparePolicy.md#/functions/Fails/verify/1/row/2), `Trulic.Cli.ComparePolicy.Fails` ["exit code", row 3](Trulic.Cli.ComparePolicy.md#/functions/Fails/verify/1/row/3)
- `> -> >=` (occurrence 1) caught by `Trulic.Cli.ComparePolicy.Fails` ["exit code", row 1](Trulic.Cli.ComparePolicy.md#/functions/Fails/verify/1/row/1)
- `> -> >=` (occurrence 2) caught by `Trulic.Cli.ComparePolicy.Fails` ["exit code", row 1](Trulic.Cli.ComparePolicy.md#/functions/Fails/verify/1/row/1)

<a id="/declarations/function/526f757465"></a>

### `pure Route`(command: `String`, argument: `String`, requestsHelp: `Boolean`): [CompareRoute](Trulic.Cli.ComparePolicy.md#/declarations/enum/436f6d70617265526f757465)

A file name selects document comparison. Help for that form belongs to the branch.

**Rule:** decision table

| `command` | `argument` | `requestsHelp` | result | shown by |
|---|---|---|---|---|
| `"compare"` | `"rules"` | `_` | `CompareRoute.Rules` | ["documents and subcommands", row 3](Trulic.Cli.ComparePolicy.md#/functions/Route/verify/1/row/3) |
| `"compare"` | `"revisions"` | `_` | `CompareRoute.Revisions` | ["documents and subcommands", row 4](Trulic.Cli.ComparePolicy.md#/functions/Route/verify/1/row/4), ["documents and subcommands", row 5](Trulic.Cli.ComparePolicy.md#/functions/Route/verify/1/row/5) |
| `"compare"` | `"policy"` | `_` | `CompareRoute.Change` | ["documents and subcommands", row 6](Trulic.Cli.ComparePolicy.md#/functions/Route/verify/1/row/6) |
| `"compare"` | `"limits"` | `_` | `CompareRoute.Change` | ["documents and subcommands", row 7](Trulic.Cli.ComparePolicy.md#/functions/Route/verify/1/row/7), ["documents and subcommands", row 8](Trulic.Cli.ComparePolicy.md#/functions/Route/verify/1/row/8) |
| `"compare"` | `_` | `true` | `CompareRoute.Help` | ["documents and subcommands", row 2](Trulic.Cli.ComparePolicy.md#/functions/Route/verify/1/row/2) |
| `"compare"` | `_` | `false` | `CompareRoute.Documents` | ["documents and subcommands", row 1](Trulic.Cli.ComparePolicy.md#/functions/Route/verify/1/row/1) |
| `_` | `_` | `_` | `CompareRoute.Unchanged` | ["documents and subcommands", row 10](Trulic.Cli.ComparePolicy.md#/functions/Route/verify/1/row/10), ["documents and subcommands", row 9](Trulic.Cli.ComparePolicy.md#/functions/Route/verify/1/row/9) |

**Verified behaviors:**

- **documents and subcommands** _[verified]_ — listed examples checked
  - <a id="/functions/Route/verify/1/row/1"></a>`(command: "compare", argument: "old.json", requestsHelp: false)` == CompareRoute.Documents _[verified]_ — returned a value
  - <a id="/functions/Route/verify/1/row/2"></a>`(command: "compare", argument: "old.json", requestsHelp: true)` == CompareRoute.Help _[verified]_ — returned a value
  - <a id="/functions/Route/verify/1/row/3"></a>`(command: "compare", argument: "rules", requestsHelp: true)` == CompareRoute.Rules _[verified]_ — returned a value
  - <a id="/functions/Route/verify/1/row/4"></a>`(command: "compare", argument: "revisions", requestsHelp: true)` == CompareRoute.Revisions _[verified]_ — returned a value
  - <a id="/functions/Route/verify/1/row/5"></a>`(command: "compare", argument: "revisions", requestsHelp: false)` == CompareRoute.Revisions _[verified]_ — returned a value
  - <a id="/functions/Route/verify/1/row/6"></a>`(command: "compare", argument: "policy", requestsHelp: true)` == CompareRoute.Change _[verified]_ — returned a value
  - <a id="/functions/Route/verify/1/row/7"></a>`(command: "compare", argument: "limits", requestsHelp: true)` == CompareRoute.Change _[verified]_ — returned a value
  - <a id="/functions/Route/verify/1/row/8"></a>`(command: "compare", argument: "limits", requestsHelp: false)` == CompareRoute.Change _[verified]_ — returned a value
  - <a id="/functions/Route/verify/1/row/9"></a>`(command: "compile", argument: "old.json", requestsHelp: false)` == CompareRoute.Unchanged _[verified]_ — returned a value
  - <a id="/functions/Route/verify/1/row/10"></a>`(command: "init", argument: "old.json", requestsHelp: true)` == CompareRoute.Unchanged _[verified]_ — returned a value

**Evidence:** 7 outcomes · 7 by rows · CC 7

**Mutation:** 12 changes · 12 caught by examples

- `(command: String, argument: String) -> (argument: String, command: String)` (occurrence 1) caught by `Trulic.Cli.ComparePolicy.Route` ["documents and subcommands", row 1](Trulic.Cli.ComparePolicy.md#/functions/Route/verify/1/row/1), `Trulic.Cli.ComparePolicy.Route` ["documents and subcommands", row 2](Trulic.Cli.ComparePolicy.md#/functions/Route/verify/1/row/2), `Trulic.Cli.ComparePolicy.Route` ["documents and subcommands", row 3](Trulic.Cli.ComparePolicy.md#/functions/Route/verify/1/row/3), `Trulic.Cli.ComparePolicy.Route` ["documents and subcommands", row 4](Trulic.Cli.ComparePolicy.md#/functions/Route/verify/1/row/4), `Trulic.Cli.ComparePolicy.Route` ["documents and subcommands", row 5](Trulic.Cli.ComparePolicy.md#/functions/Route/verify/1/row/5), `Trulic.Cli.ComparePolicy.Route` ["documents and subcommands", row 6](Trulic.Cli.ComparePolicy.md#/functions/Route/verify/1/row/6), `Trulic.Cli.ComparePolicy.Route` ["documents and subcommands", row 7](Trulic.Cli.ComparePolicy.md#/functions/Route/verify/1/row/7), `Trulic.Cli.ComparePolicy.Route` ["documents and subcommands", row 8](Trulic.Cli.ComparePolicy.md#/functions/Route/verify/1/row/8)
- `("compare", "rules", _); ("compare", _, true) -> ("compare", _, true); ("compare", "rules", _)` (occurrence 1) caught by `Trulic.Cli.ComparePolicy.Route` ["documents and subcommands", row 3](Trulic.Cli.ComparePolicy.md#/functions/Route/verify/1/row/3)
- `CompareRoute.Rules -> CompareRoute.Revisions` (occurrence 1) caught by `Trulic.Cli.ComparePolicy.Route` ["documents and subcommands", row 3](Trulic.Cli.ComparePolicy.md#/functions/Route/verify/1/row/3)
- `("compare", "revisions", _); ("compare", _, true) -> ("compare", _, true); ("compare", "revisions", _)` (occurrence 1) caught by `Trulic.Cli.ComparePolicy.Route` ["documents and subcommands", row 4](Trulic.Cli.ComparePolicy.md#/functions/Route/verify/1/row/4)
- `CompareRoute.Revisions -> CompareRoute.Change` (occurrence 1) caught by `Trulic.Cli.ComparePolicy.Route` ["documents and subcommands", row 4](Trulic.Cli.ComparePolicy.md#/functions/Route/verify/1/row/4), `Trulic.Cli.ComparePolicy.Route` ["documents and subcommands", row 5](Trulic.Cli.ComparePolicy.md#/functions/Route/verify/1/row/5)
- `("compare", "policy", _); ("compare", _, true) -> ("compare", _, true); ("compare", "policy", _)` (occurrence 1) caught by `Trulic.Cli.ComparePolicy.Route` ["documents and subcommands", row 6](Trulic.Cli.ComparePolicy.md#/functions/Route/verify/1/row/6)
- `CompareRoute.Change -> CompareRoute.Documents` (occurrence 1) caught by `Trulic.Cli.ComparePolicy.Route` ["documents and subcommands", row 6](Trulic.Cli.ComparePolicy.md#/functions/Route/verify/1/row/6)
- `("compare", "limits", _); ("compare", _, true) -> ("compare", _, true); ("compare", "limits", _)` (occurrence 1) caught by `Trulic.Cli.ComparePolicy.Route` ["documents and subcommands", row 7](Trulic.Cli.ComparePolicy.md#/functions/Route/verify/1/row/7)
- `CompareRoute.Change -> CompareRoute.Documents` (occurrence 2) caught by `Trulic.Cli.ComparePolicy.Route` ["documents and subcommands", row 7](Trulic.Cli.ComparePolicy.md#/functions/Route/verify/1/row/7), `Trulic.Cli.ComparePolicy.Route` ["documents and subcommands", row 8](Trulic.Cli.ComparePolicy.md#/functions/Route/verify/1/row/8)
- `CompareRoute.Help -> CompareRoute.Unchanged` (occurrence 1) caught by `Trulic.Cli.ComparePolicy.Route` ["documents and subcommands", row 2](Trulic.Cli.ComparePolicy.md#/functions/Route/verify/1/row/2)
- `CompareRoute.Documents -> CompareRoute.Help` (occurrence 1) caught by `Trulic.Cli.ComparePolicy.Route` ["documents and subcommands", row 1](Trulic.Cli.ComparePolicy.md#/functions/Route/verify/1/row/1)
- `CompareRoute.Unchanged -> CompareRoute.Rules` (occurrence 1) caught by `Trulic.Cli.ComparePolicy.Route` ["documents and subcommands", row 10](Trulic.Cli.ComparePolicy.md#/functions/Route/verify/1/row/10), `Trulic.Cli.ComparePolicy.Route` ["documents and subcommands", row 9](Trulic.Cli.ComparePolicy.md#/functions/Route/verify/1/row/9)

<a id="/declarations/function/537472656e677468"></a>

### `pure Strength`(standing: [Standing](Trulic.Cli.ComparePolicy.md#/declarations/union/5374616e64696e67)): `Integer`

Among matches for one claim, prefer a proof or a checked example, then the largest sample.

**Rule:** cases of `standing`

| case | result | shown by |
|---|---|---|
| `Proven` | `2147483647` | ["each kind of evidence", row 1](Trulic.Cli.ComparePolicy.md#/functions/Strength/verify/1/row/1) |
| `Checked` | `2147483647` | ["each kind of evidence", row 2](Trulic.Cli.ComparePolicy.md#/functions/Strength/verify/1/row/2) |
| `Sampled(cases)` | `cases` | ["each kind of evidence", row 3](Trulic.Cli.ComparePolicy.md#/functions/Strength/verify/1/row/3) |
| `Open` | `-1` | ["each kind of evidence", row 4](Trulic.Cli.ComparePolicy.md#/functions/Strength/verify/1/row/4) |

**Verified behaviors:**

- **each kind of evidence** _[verified]_ — listed examples checked
  - <a id="/functions/Strength/verify/1/row/1"></a>`Standing.Proven` == 2147483647 _[verified]_ — returned `2147483647`
  - <a id="/functions/Strength/verify/1/row/2"></a>`Standing.Checked` == 2147483647 _[verified]_ — returned `2147483647`
  - <a id="/functions/Strength/verify/1/row/3"></a>`Standing.Sampled(100)` == 100 _[verified]_ — returned a value
  - <a id="/functions/Strength/verify/1/row/4"></a>`Standing.Open` == -1 _[verified]_ — returned `-1`

**Evidence:** 4 outcomes · 4 by rows · CC 4

**Mutation:** No changes tested

<a id="/declarations/function/4e6577417373756d7074696f6e73"></a>

### `pure NewAssumptions`(beforeProven: `Boolean`, afterProven: `Boolean`, present: `Boolean`, same: `Boolean`): `Boolean`

A new assumption can weaken a proof even when the claim stays proven.

**Rule:** `beforeProven && afterProven && present && !same`

**Verified behaviors:**

- **only between proofs** _[verified]_ — listed examples checked
  - <a id="/functions/NewAssumptions/verify/1/row/1"></a>`(beforeProven: true, afterProven: true, present: true, same: false)` == true _[verified]_ — returned a value
  - <a id="/functions/NewAssumptions/verify/1/row/2"></a>`(beforeProven: true, afterProven: true, present: true, same: true)` == false _[verified]_ — returned a value
  - <a id="/functions/NewAssumptions/verify/1/row/3"></a>`(beforeProven: true, afterProven: true, present: false, same: false)` == false _[verified]_ — returned a value
  - <a id="/functions/NewAssumptions/verify/1/row/4"></a>`(beforeProven: true, afterProven: false, present: true, same: false)` == false _[verified]_ — returned a value
  - <a id="/functions/NewAssumptions/verify/1/row/5"></a>`(beforeProven: false, afterProven: true, present: true, same: false)` == false _[verified]_ — returned a value

**Evidence:** no branch outcomes to cover · CC 1

**Mutation:** 7 changes · 5 caught by examples · 2 proved equivalent

- `(present: Boolean, same: Boolean) -> (same: Boolean, present: Boolean)` (occurrence 1) caught by `Trulic.Cli.ComparePolicy.NewAssumptions` ["only between proofs", row 1](Trulic.Cli.ComparePolicy.md#/functions/NewAssumptions/verify/1/row/1)
- `&& -> ||` (occurrence 1) caught by `Trulic.Cli.ComparePolicy.NewAssumptions` ["only between proofs", row 2](Trulic.Cli.ComparePolicy.md#/functions/NewAssumptions/verify/1/row/2), `Trulic.Cli.ComparePolicy.NewAssumptions` ["only between proofs", row 3](Trulic.Cli.ComparePolicy.md#/functions/NewAssumptions/verify/1/row/3), `Trulic.Cli.ComparePolicy.NewAssumptions` ["only between proofs", row 4](Trulic.Cli.ComparePolicy.md#/functions/NewAssumptions/verify/1/row/4), `Trulic.Cli.ComparePolicy.NewAssumptions` ["only between proofs", row 5](Trulic.Cli.ComparePolicy.md#/functions/NewAssumptions/verify/1/row/5)
- `&& -> ||` (occurrence 2) caught by `Trulic.Cli.ComparePolicy.NewAssumptions` ["only between proofs", row 3](Trulic.Cli.ComparePolicy.md#/functions/NewAssumptions/verify/1/row/3), `Trulic.Cli.ComparePolicy.NewAssumptions` ["only between proofs", row 4](Trulic.Cli.ComparePolicy.md#/functions/NewAssumptions/verify/1/row/4), `Trulic.Cli.ComparePolicy.NewAssumptions` ["only between proofs", row 5](Trulic.Cli.ComparePolicy.md#/functions/NewAssumptions/verify/1/row/5)
- `&& -> ||` (occurrence 3) caught by `Trulic.Cli.ComparePolicy.NewAssumptions` ["only between proofs", row 4](Trulic.Cli.ComparePolicy.md#/functions/NewAssumptions/verify/1/row/4), `Trulic.Cli.ComparePolicy.NewAssumptions` ["only between proofs", row 5](Trulic.Cli.ComparePolicy.md#/functions/NewAssumptions/verify/1/row/5)
- `!same -> same` (occurrence 1) caught by `Trulic.Cli.ComparePolicy.NewAssumptions` ["only between proofs", row 1](Trulic.Cli.ComparePolicy.md#/functions/NewAssumptions/verify/1/row/1), `Trulic.Cli.ComparePolicy.NewAssumptions` ["only between proofs", row 2](Trulic.Cli.ComparePolicy.md#/functions/NewAssumptions/verify/1/row/2)

<a id="/declarations/function/46696e64696e674f66446f6d61696e"></a>

### `pure FindingOfDomain`(domain: [Domain](Trulic.Cli.ComparePolicy.md#/declarations/enum/446f6d61696e), affectsLaw: `Boolean`): [Finding](Trulic.Cli.ComparePolicy.md#/declarations/enum/46696e64696e67)

A change to a type costs evidence only when a law depends on it.

**Rule:** decision table

| `domain` | `affectsLaw` | result | shown by |
|---|---|---|---|
| `Narrower` | `true` | `Finding.Lost` | ["which laws lose inputs", row 1](Trulic.Cli.ComparePolicy.md#/functions/FindingOfDomain/verify/1/row/1) |
| `Unknown` | `true` | `Finding.Unmatched` | ["which laws lose inputs", row 2](Trulic.Cli.ComparePolicy.md#/functions/FindingOfDomain/verify/1/row/2) |
| `_` | `_` | `Finding.Changed` | ["which laws lose inputs", row 3](Trulic.Cli.ComparePolicy.md#/functions/FindingOfDomain/verify/1/row/3), ["which laws lose inputs", row 4](Trulic.Cli.ComparePolicy.md#/functions/FindingOfDomain/verify/1/row/4), ["which laws lose inputs", row 5](Trulic.Cli.ComparePolicy.md#/functions/FindingOfDomain/verify/1/row/5), ["which laws lose inputs", row 6](Trulic.Cli.ComparePolicy.md#/functions/FindingOfDomain/verify/1/row/6), ["which laws lose inputs", row 7](Trulic.Cli.ComparePolicy.md#/functions/FindingOfDomain/verify/1/row/7), ["which laws lose inputs", row 8](Trulic.Cli.ComparePolicy.md#/functions/FindingOfDomain/verify/1/row/8) |

**Verified behaviors:**

- **which laws lose inputs** _[verified]_ — listed examples checked
  - <a id="/functions/FindingOfDomain/verify/1/row/1"></a>`(Domain.Narrower, true)` == Finding.Lost _[verified]_ — returned a value
  - <a id="/functions/FindingOfDomain/verify/1/row/2"></a>`(Domain.Unknown, true)` == Finding.Unmatched _[verified]_ — returned a value
  - <a id="/functions/FindingOfDomain/verify/1/row/3"></a>`(Domain.Wider, true)` == Finding.Changed _[verified]_ — returned a value
  - <a id="/functions/FindingOfDomain/verify/1/row/4"></a>`(Domain.Same, true)` == Finding.Changed _[verified]_ — returned a value
  - <a id="/functions/FindingOfDomain/verify/1/row/5"></a>`(Domain.Narrower, false)` == Finding.Changed _[verified]_ — returned a value
  - <a id="/functions/FindingOfDomain/verify/1/row/6"></a>`(Domain.Unknown, false)` == Finding.Changed _[verified]_ — returned a value
  - <a id="/functions/FindingOfDomain/verify/1/row/7"></a>`(Domain.Wider, false)` == Finding.Changed _[verified]_ — returned a value
  - <a id="/functions/FindingOfDomain/verify/1/row/8"></a>`(Domain.Same, false)` == Finding.Changed _[verified]_ — returned a value

**Evidence:** 3 outcomes · 3 by rows · CC 3

**Mutation:** 3 changes · 3 caught by examples

- `Finding.Lost -> Finding.Changed` (occurrence 1) caught by `Trulic.Cli.ComparePolicy.FindingOfDomain` ["which laws lose inputs", row 1](Trulic.Cli.ComparePolicy.md#/functions/FindingOfDomain/verify/1/row/1)
- `Finding.Unmatched -> Finding.Kept` (occurrence 1) caught by `Trulic.Cli.ComparePolicy.FindingOfDomain` ["which laws lose inputs", row 2](Trulic.Cli.ComparePolicy.md#/functions/FindingOfDomain/verify/1/row/2)
- `Finding.Changed -> Finding.Unmatched` (occurrence 1) caught by `Trulic.Cli.ComparePolicy.FindingOfDomain` ["which laws lose inputs", row 3](Trulic.Cli.ComparePolicy.md#/functions/FindingOfDomain/verify/1/row/3), `Trulic.Cli.ComparePolicy.FindingOfDomain` ["which laws lose inputs", row 4](Trulic.Cli.ComparePolicy.md#/functions/FindingOfDomain/verify/1/row/4), `Trulic.Cli.ComparePolicy.FindingOfDomain` ["which laws lose inputs", row 5](Trulic.Cli.ComparePolicy.md#/functions/FindingOfDomain/verify/1/row/5), `Trulic.Cli.ComparePolicy.FindingOfDomain` ["which laws lose inputs", row 6](Trulic.Cli.ComparePolicy.md#/functions/FindingOfDomain/verify/1/row/6), `Trulic.Cli.ComparePolicy.FindingOfDomain` ["which laws lose inputs", row 7](Trulic.Cli.ComparePolicy.md#/functions/FindingOfDomain/verify/1/row/7), `Trulic.Cli.ComparePolicy.FindingOfDomain` ["which laws lose inputs", row 8](Trulic.Cli.ComparePolicy.md#/functions/FindingOfDomain/verify/1/row/8)

## Unions

<a id="/declarations/union/5374616e64696e67"></a>

### `Standing`

What a build established about a claim.

- **`Checked`** — An example ran and gave the result that it states.
- **`Proven`**
- **`Sampled`(Cases: `Integer`)** — The law held on this many inputs.
- **`Open`** — Refused, unverified, skipped or never run.

## Enums

<a id="/declarations/enum/446f6d61696e"></a>

### `Domain`

The inputs that a law covers in the new build, against the old one.

| Member | Value | Wire string | Description |
|---|---|---|---|
| `Same` | 0 | `Same` | — |
| `Narrower` | 1 | `Narrower` | — |
| `Wider` | 2 | `Wider` | — |
| `Unknown` | 3 | `Unknown` | Neither set of conditions contains the other. |

<a id="/declarations/enum/46696e64696e67"></a>

### `Finding`

| Member | Value | Wire string | Description |
|---|---|---|---|
| `Kept` | 0 | `Kept` | — |
| `Lost` | 1 | `Lost` | — |
| `Changed` | 2 | `Changed` | The rule gives another result, and the claim states it. |
| `Unmatched` | 3 | `Unmatched` | The two claims cannot be compared. |

<a id="/declarations/enum/56617269616e745374616e64696e67"></a>

### `VariantStanding`

How a build dealt with one mutation of a rule.

| Member | Value | Wire string | Description |
|---|---|---|---|
| `Caught` | 0 | `Caught` | A row, a proof, an analysis or a defect told the variant from the rule. |
| `Equivalent` | 1 | `Equivalent` | The variant gives the result of the rule for every input. |
| `SampledCredit` | 2 | `SampledCredit` | An earlier Trulic counted agreement on samples as equivalence. |
| `Unresolved` | 3 | `Unresolved` | Nothing told the variant from the rule. |

<a id="/declarations/enum/436f6d70617265526f757465"></a>

### `CompareRoute`

| Member | Value | Wire string |
|---|---|---|
| `Unchanged` | 0 | `Unchanged` |
| `Rules` | 1 | `Rules` |
| `Revisions` | 2 | `Revisions` |
| `Change` | 3 | `Change` |
| `Documents` | 4 | `Documents` |
| `Help` | 5 | `Help` |

## Verification work

- `Trulic.Cli.ComparePolicy.Weaker` at 84:3 · proven. Independent check confirms the solver result on the inputs it checked. Sample attempts 200, excluded 0, lost 0. Completed checks per assertion #1 = 200. Evaluator calls 200, reused observations 0.
- `Trulic.Cli.ComparePolicy.DomainOf` arguments · routine check · reached the input budget. Distinct inputs 30 of 30, checked 30, excluded 0, lost 0. Evaluator calls 30. Evaluator only. Sources Example 5, Boundary 14, Draw 14. Independent draws 3. Generator 5, seed 42.
- `Trulic.Cli.ComparePolicy.Weaker` arguments · routine check · reached the input budget. Distinct inputs 30 of 30, checked 30, excluded 0, lost 0. Evaluator calls 30. Evaluator only. Sources Example 10, Trace 3, Boundary 19, Draw 6. Independent draws 3. Generator 5, seed 42.
- `Trulic.Cli.ComparePolicy.FindingOf` arguments · routine check · reached the input budget. Distinct inputs 30 of 30, checked 30, excluded 0, lost 0. Evaluator calls 30. Evaluator only. Sources Example 10, Boundary 17, Draw 3. Independent draws 3. Generator 5, seed 42.
- `Trulic.Cli.ComparePolicy.Fails` arguments · routine check · reached the input budget. Distinct inputs 30 of 30, checked 30, excluded 0, lost 0. Evaluator calls 30. Evaluator only. Sources Example 3, Boundary 13, Draw 16. Independent draws 3. Generator 5, seed 42.
- `Trulic.Cli.ComparePolicy.Route` arguments · routine check · reached the input budget. Distinct inputs 30 of 30, checked 30, excluded 0, lost 0. Evaluator calls 30. Evaluator only. Sources Example 10, Boundary 14, Draw 8. Independent draws 3. Generator 5, seed 42.
- `Trulic.Cli.ComparePolicy.Strength` arguments · routine check · reached the input budget. Distinct inputs 30 of 30, checked 30, excluded 0, lost 0. Evaluator calls 30. Evaluator only. Sources Example 4, Boundary 18, Draw 29. Independent draws 3. Generator 5, seed 42.
- `Trulic.Cli.ComparePolicy.Weaker` claim at 84:3, assertion 1 bindings · proof control on prior inputs only · checked only the available bindings. Distinct inputs 12 of 30, checked 12, excluded 0, lost 0. Evaluator calls 12. Evaluator only. Sources Example 4, Trace 2, Boundary 10, Draw 5. Independent draws 0. Generator 5, seed 42.
- `Trulic.Cli.ComparePolicy.FindingOfExpectation` arguments · routine check · checked the full admitted domain. Population 8 before admission. Distinct inputs 8 of 8, checked 8, excluded 0, lost 0. Evaluator calls 8. Evaluator only. Sources Example 5, Enumeration 5, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Cli.ComparePolicy.LosesVariant` arguments · routine check · checked the full admitted domain. Population 16 before admission. Distinct inputs 16 of 16, checked 16, excluded 0, lost 0. Evaluator calls 16. Evaluator only. Sources Example 8, Enumeration 12, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Cli.ComparePolicy.NewAssumptions` arguments · routine check · checked the full admitted domain. Population 16 before admission. Distinct inputs 16 of 16, checked 16, excluded 0, lost 0. Evaluator calls 16. Evaluator only. Sources Example 5, Enumeration 15, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Cli.ComparePolicy.FindingOfDomain` arguments · routine check · checked the full admitted domain. Population 8 before admission. Distinct inputs 8 of 8, checked 8, excluded 0, lost 0. Evaluator calls 8. Evaluator only. Sources Example 8, Draw 1. Independent draws 1. Generator 5, seed 42.
- Exploration · questions 11, failures 0, unresolved 6.
- Inputs from the budget 228. Evaluator calls 240, emitted calls 0, reused observations 0.
- Engine agreements 0, shared defects 0, disagreements 0. Lost inputs 0.
- Claim samples 1 · evaluator calls 200, reused observations 0.

Exploration does not prove a claim. Counts exclude fresh confirmation, reduction and draft comparisons. One input can have several sources.

<a id="/evidence"></a>

## Module evidence

**Evidence:** 38 outcomes · 38 by rows · CC 40

**Mutation:** 66 changes · 62 caught by examples · 4 proved equivalent

## Trust

No trust entries.

