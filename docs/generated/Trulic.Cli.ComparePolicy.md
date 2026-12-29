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

**Evidence in this build** · source `4536ee6582d7`

- **Build:** passed
- **Examples:** 39 passed ([DomainOf](Trulic.Cli.ComparePolicy.md#/declarations/function/446f6d61696e4f66) 5, [Weaker](Trulic.Cli.ComparePolicy.md#/declarations/function/5765616b6572) 10, [FindingOf](Trulic.Cli.ComparePolicy.md#/declarations/function/46696e64696e674f66) 8, [FindingOfExpectation](Trulic.Cli.ComparePolicy.md#/declarations/function/46696e64696e674f664578706563746174696f6e) 5, [LosesVariant](Trulic.Cli.ComparePolicy.md#/declarations/function/4c6f73657356617269616e74) 8, [Fails](Trulic.Cli.ComparePolicy.md#/declarations/function/4661696c73) 3)
- **Claims about all inputs:** 1 proven: [Weaker “nothing is weaker than itself”](Trulic.Cli.ComparePolicy.md#/functions/Weaker/forall/1) `forall (before)`
- **Outcomes:** 24 of 24 with passing evidence (24 by examples: [DomainOf](Trulic.Cli.ComparePolicy.md#/declarations/function/446f6d61696e4f66) 5, [Weaker](Trulic.Cli.ComparePolicy.md#/declarations/function/5765616b6572) 5, [FindingOf](Trulic.Cli.ComparePolicy.md#/declarations/function/46696e64696e674f66) 5, [FindingOfExpectation](Trulic.Cli.ComparePolicy.md#/declarations/function/46696e64696e674f664578706563746174696f6e) 4, [LosesVariant](Trulic.Cli.ComparePolicy.md#/declarations/function/4c6f73657356617269616e74) 5)
- **Would we notice a change?** [43 changes](Trulic.Cli.ComparePolicy.md#/evidence) · 41 detected · 2 equivalent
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

- <a id="/declarations/function/446f6d61696e4f66/questions/E29BF2E8CD3D5578C57407F014615F07FEDD28C47047D485FCAB70FE6F013B04"></a>**Should DomainOf return a value when added is -1?**
  `DomainOf(true, -1, 0)` returned `Domain.Same`. Based on ["conditions that are new or gone", row 1](Trulic.Cli.ComparePolicy.md#/functions/DomainOf/verify/1/row/1).
- <a id="/declarations/function/446f6d61696e4f66/questions/EF04372F011EBE3B0D5983C9D4C99443F41E7259DAB23717088196670B2764EE"></a>**Should DomainOf return a value when removed is -1?**
  `DomainOf(true, 0, -1)` returned `Domain.Same`. Based on ["conditions that are new or gone", row 1](Trulic.Cli.ComparePolicy.md#/functions/DomainOf/verify/1/row/1).
- <a id="/declarations/function/446f6d61696e4f66/questions/9FE4AA4A4888F2AB1B05246FC1B9D0EAB7D2F7EB4F0C0317CE99A8A652D27BF2"></a>**Should DomainOf return a value when removed is -1?**
  `DomainOf(true, 1, -1)` returned `Domain.Narrower`. Based on ["conditions that are new or gone", row 2](Trulic.Cli.ComparePolicy.md#/functions/DomainOf/verify/1/row/2).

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
| `Open` | `_` | `false` | ["scope before strength", row 1](Trulic.Cli.ComparePolicy.md#/functions/FindingOf/verify/1/row/1), ["scope before strength", row 2](Trulic.Cli.ComparePolicy.md#/functions/FindingOf/verify/1/row/2), ["each pair of results", row 10](Trulic.Cli.ComparePolicy.md#/functions/Weaker/verify/1/row/10); ["nothing is weaker than itself", proof](Trulic.Cli.ComparePolicy.md#/functions/Weaker/forall/1) |
| `_` | `Open` | `true` | ["scope before strength", row 4](Trulic.Cli.ComparePolicy.md#/functions/FindingOf/verify/1/row/4), ["each pair of results", row 3](Trulic.Cli.ComparePolicy.md#/functions/Weaker/verify/1/row/3), ["each pair of results", row 7](Trulic.Cli.ComparePolicy.md#/functions/Weaker/verify/1/row/7), ["each pair of results", row 9](Trulic.Cli.ComparePolicy.md#/functions/Weaker/verify/1/row/9) |
| `Proven` | `Sampled(_)` | `true` | ["scope before strength", row 6](Trulic.Cli.ComparePolicy.md#/functions/FindingOf/verify/1/row/6), ["each pair of results", row 2](Trulic.Cli.ComparePolicy.md#/functions/Weaker/verify/1/row/2) |
| `Sampled(old)` | `Sampled(new)` | `new < old` | ["each pair of results", row 5](Trulic.Cli.ComparePolicy.md#/functions/Weaker/verify/1/row/5), ["each pair of results", row 6](Trulic.Cli.ComparePolicy.md#/functions/Weaker/verify/1/row/6); ["nothing is weaker than itself", proof](Trulic.Cli.ComparePolicy.md#/functions/Weaker/forall/1) |
| `_` | `_` | `false` | ["scope before strength", row 3](Trulic.Cli.ComparePolicy.md#/functions/FindingOf/verify/1/row/3), ["scope before strength", row 5](Trulic.Cli.ComparePolicy.md#/functions/FindingOf/verify/1/row/5), ["scope before strength", row 7](Trulic.Cli.ComparePolicy.md#/functions/FindingOf/verify/1/row/7), ["scope before strength", row 8](Trulic.Cli.ComparePolicy.md#/functions/FindingOf/verify/1/row/8), ["each pair of results", row 1](Trulic.Cli.ComparePolicy.md#/functions/Weaker/verify/1/row/1), ["each pair of results", row 4](Trulic.Cli.ComparePolicy.md#/functions/Weaker/verify/1/row/4), ["each pair of results", row 8](Trulic.Cli.ComparePolicy.md#/functions/Weaker/verify/1/row/8); ["nothing is weaker than itself", proof](Trulic.Cli.ComparePolicy.md#/functions/Weaker/forall/1) |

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

- `(before: Standing, after: Standing) -> (after: Standing, before: Standing)` (occurrence 1) caught by `Trulic.Cli.ComparePolicy.FindingOf` ["scope before strength", row 6](Trulic.Cli.ComparePolicy.md#/functions/FindingOf/verify/1/row/6), `Trulic.Cli.ComparePolicy.Weaker` ["each pair of results", row 2](Trulic.Cli.ComparePolicy.md#/functions/Weaker/verify/1/row/2), `Trulic.Cli.ComparePolicy.Weaker` ["each pair of results", row 3](Trulic.Cli.ComparePolicy.md#/functions/Weaker/verify/1/row/3), `Trulic.Cli.ComparePolicy.Weaker` ["each pair of results", row 4](Trulic.Cli.ComparePolicy.md#/functions/Weaker/verify/1/row/4), `Trulic.Cli.ComparePolicy.Weaker` ["each pair of results", row 6](Trulic.Cli.ComparePolicy.md#/functions/Weaker/verify/1/row/6), `Trulic.Cli.ComparePolicy.Weaker` ["each pair of results", row 7](Trulic.Cli.ComparePolicy.md#/functions/Weaker/verify/1/row/7), `Trulic.Cli.ComparePolicy.Weaker` ["each pair of results", row 9](Trulic.Cli.ComparePolicy.md#/functions/Weaker/verify/1/row/9)
- `(Open, _); (_, Open) -> (_, Open); (Open, _)` (occurrence 1) caught by `Trulic.Cli.ComparePolicy.Weaker` ["each pair of results", row 10](Trulic.Cli.ComparePolicy.md#/functions/Weaker/verify/1/row/10)
- `false -> true` (occurrence 1) caught by `Trulic.Cli.ComparePolicy.Weaker` ["each pair of results", row 10](Trulic.Cli.ComparePolicy.md#/functions/Weaker/verify/1/row/10)
- `true -> false` (occurrence 1) caught by `Trulic.Cli.ComparePolicy.Weaker` ["each pair of results", row 3](Trulic.Cli.ComparePolicy.md#/functions/Weaker/verify/1/row/3), `Trulic.Cli.ComparePolicy.Weaker` ["each pair of results", row 7](Trulic.Cli.ComparePolicy.md#/functions/Weaker/verify/1/row/7), `Trulic.Cli.ComparePolicy.Weaker` ["each pair of results", row 9](Trulic.Cli.ComparePolicy.md#/functions/Weaker/verify/1/row/9)
- `true -> false` (occurrence 2) caught by `Trulic.Cli.ComparePolicy.FindingOf` ["scope before strength", row 6](Trulic.Cli.ComparePolicy.md#/functions/FindingOf/verify/1/row/6), `Trulic.Cli.ComparePolicy.Weaker` ["each pair of results", row 2](Trulic.Cli.ComparePolicy.md#/functions/Weaker/verify/1/row/2)
- `< -> <=` (occurrence 1) caught by `Trulic.Cli.ComparePolicy.Weaker` ["each pair of results", row 5](Trulic.Cli.ComparePolicy.md#/functions/Weaker/verify/1/row/5)
- `false -> true` (occurrence 2) caught by `Trulic.Cli.ComparePolicy.FindingOf` ["scope before strength", row 7](Trulic.Cli.ComparePolicy.md#/functions/FindingOf/verify/1/row/7), `Trulic.Cli.ComparePolicy.FindingOf` ["scope before strength", row 8](Trulic.Cli.ComparePolicy.md#/functions/FindingOf/verify/1/row/8), `Trulic.Cli.ComparePolicy.Weaker` ["each pair of results", row 1](Trulic.Cli.ComparePolicy.md#/functions/Weaker/verify/1/row/1), `Trulic.Cli.ComparePolicy.Weaker` ["each pair of results", row 4](Trulic.Cli.ComparePolicy.md#/functions/Weaker/verify/1/row/4), `Trulic.Cli.ComparePolicy.Weaker` ["each pair of results", row 8](Trulic.Cli.ComparePolicy.md#/functions/Weaker/verify/1/row/8)

<a id="/declarations/function/46696e64696e674f66"></a>

### `pure FindingOf`(domain: [Domain](Trulic.Cli.ComparePolicy.md#/declarations/enum/446f6d61696e), before: [Standing](Trulic.Cli.ComparePolicy.md#/declarations/union/5374616e64696e67), after: [Standing](Trulic.Cli.ComparePolicy.md#/declarations/union/5374616e64696e67)): [Finding](Trulic.Cli.ComparePolicy.md#/declarations/enum/46696e64696e67)

What the command reports for a claim of both builds.

**Calculations**

- `weaker` = `Weaker(before: before, after: after)`

**Rule:** decision table

| `before` | `domain` | `weaker` | result | shown by |
|---|---|---|---|---|
| `Open` | `_` | `_` | `Finding.Kept` | ["scope before strength", row 1](Trulic.Cli.ComparePolicy.md#/functions/FindingOf/verify/1/row/1), ["scope before strength", row 2](Trulic.Cli.ComparePolicy.md#/functions/FindingOf/verify/1/row/2) |
| `_` | `Unknown` | `_` | `Finding.Unmatched` | ["scope before strength", row 3](Trulic.Cli.ComparePolicy.md#/functions/FindingOf/verify/1/row/3), ["scope before strength", row 4](Trulic.Cli.ComparePolicy.md#/functions/FindingOf/verify/1/row/4) |
| `_` | `Narrower` | `_` | `Finding.Lost` | ["scope before strength", row 5](Trulic.Cli.ComparePolicy.md#/functions/FindingOf/verify/1/row/5) |
| `_` | `_` | `true` | `Finding.Lost` | ["scope before strength", row 6](Trulic.Cli.ComparePolicy.md#/functions/FindingOf/verify/1/row/6) |
| `_` | `_` | `false` | `Finding.Kept` | ["scope before strength", row 7](Trulic.Cli.ComparePolicy.md#/functions/FindingOf/verify/1/row/7), ["scope before strength", row 8](Trulic.Cli.ComparePolicy.md#/functions/FindingOf/verify/1/row/8) |

**Calls:** [Trulic.Cli.ComparePolicy.Weaker](Trulic.Cli.ComparePolicy.md#/declarations/function/5765616b6572)

**Verified behaviors:**

- **scope before strength** _[verified]_ — listed examples checked
  - <a id="/functions/FindingOf/verify/1/row/1"></a>`(Domain.Narrower, before: Standing.Open, after: Standing.Open)` == Finding.Kept _[verified]_ — returned a value
  - <a id="/functions/FindingOf/verify/1/row/2"></a>`(Domain.Unknown, before: Standing.Open, after: Standing.Checked)` == Finding.Kept _[verified]_ — returned a value
  - <a id="/functions/FindingOf/verify/1/row/3"></a>`(Domain.Unknown, before: Standing.Proven, after: Standing.Proven)` == Finding.Unmatched _[verified]_ — returned a value
  - <a id="/functions/FindingOf/verify/1/row/4"></a>`(Domain.Unknown, before: Standing.Proven, after: Standing.Open)` == Finding.Unmatched _[verified]_ — returned a value
  - <a id="/functions/FindingOf/verify/1/row/5"></a>`(Domain.Narrower, before: Standing.Proven, after: Standing.Proven)` == Finding.Lost _[verified]_ — returned a value
  - <a id="/functions/FindingOf/verify/1/row/6"></a>`(Domain.Same, before: Standing.Proven, after: Standing.Sampled(200))` == Finding.Lost _[verified]_ — returned a value
  - <a id="/functions/FindingOf/verify/1/row/7"></a>`(Domain.Same, before: Standing.Proven, after: Standing.Proven)` == Finding.Kept _[verified]_ — returned a value
  - <a id="/functions/FindingOf/verify/1/row/8"></a>`(Domain.Wider, before: Standing.Proven, after: Standing.Proven)` == Finding.Kept _[verified]_ — returned a value

**Evidence:** 5 outcomes · 5 by rows · CC 5

**Mutation:** 10 changes · 10 caught by examples

- `(before: Standing, after: Standing) -> (after: Standing, before: Standing)` (occurrence 1) caught by `Trulic.Cli.ComparePolicy.FindingOf` ["scope before strength", row 2](Trulic.Cli.ComparePolicy.md#/functions/FindingOf/verify/1/row/2), `Trulic.Cli.ComparePolicy.FindingOf` ["scope before strength", row 4](Trulic.Cli.ComparePolicy.md#/functions/FindingOf/verify/1/row/4), `Trulic.Cli.ComparePolicy.FindingOf` ["scope before strength", row 6](Trulic.Cli.ComparePolicy.md#/functions/FindingOf/verify/1/row/6)
- `Weaker(before: before, after: after) -> Weaker(before: after, after: before)` (occurrence 1) caught by `Trulic.Cli.ComparePolicy.FindingOf` ["scope before strength", row 6](Trulic.Cli.ComparePolicy.md#/functions/FindingOf/verify/1/row/6)
- `(Open, _, _); (_, Unknown, _) -> (_, Unknown, _); (Open, _, _)` (occurrence 1) caught by `Trulic.Cli.ComparePolicy.FindingOf` ["scope before strength", row 2](Trulic.Cli.ComparePolicy.md#/functions/FindingOf/verify/1/row/2)
- `Finding.Kept -> Finding.Lost` (occurrence 1) caught by `Trulic.Cli.ComparePolicy.FindingOf` ["scope before strength", row 1](Trulic.Cli.ComparePolicy.md#/functions/FindingOf/verify/1/row/1), `Trulic.Cli.ComparePolicy.FindingOf` ["scope before strength", row 2](Trulic.Cli.ComparePolicy.md#/functions/FindingOf/verify/1/row/2)
- `(_, Unknown, _); (_, _, true) -> (_, _, true); (_, Unknown, _)` (occurrence 1) caught by `Trulic.Cli.ComparePolicy.FindingOf` ["scope before strength", row 4](Trulic.Cli.ComparePolicy.md#/functions/FindingOf/verify/1/row/4)
- `Finding.Unmatched -> Finding.Kept` (occurrence 1) caught by `Trulic.Cli.ComparePolicy.FindingOf` ["scope before strength", row 3](Trulic.Cli.ComparePolicy.md#/functions/FindingOf/verify/1/row/3), `Trulic.Cli.ComparePolicy.FindingOf` ["scope before strength", row 4](Trulic.Cli.ComparePolicy.md#/functions/FindingOf/verify/1/row/4)
- `(_, Narrower, _); (_, _, false) -> (_, _, false); (_, Narrower, _)` (occurrence 1) caught by `Trulic.Cli.ComparePolicy.FindingOf` ["scope before strength", row 5](Trulic.Cli.ComparePolicy.md#/functions/FindingOf/verify/1/row/5)
- `Finding.Lost -> Finding.Changed` (occurrence 1) caught by `Trulic.Cli.ComparePolicy.FindingOf` ["scope before strength", row 5](Trulic.Cli.ComparePolicy.md#/functions/FindingOf/verify/1/row/5)
- `Finding.Lost -> Finding.Changed` (occurrence 2) caught by `Trulic.Cli.ComparePolicy.FindingOf` ["scope before strength", row 6](Trulic.Cli.ComparePolicy.md#/functions/FindingOf/verify/1/row/6)
- `Finding.Kept -> Finding.Lost` (occurrence 2) caught by `Trulic.Cli.ComparePolicy.FindingOf` ["scope before strength", row 7](Trulic.Cli.ComparePolicy.md#/functions/FindingOf/verify/1/row/7), `Trulic.Cli.ComparePolicy.FindingOf` ["scope before strength", row 8](Trulic.Cli.ComparePolicy.md#/functions/FindingOf/verify/1/row/8)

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
- <a id="/declarations/function/4661696c73/questions/1388E2B88F6030D91A08A925BEFE1C403B6FDEF8DD3C198B559825A194B4DC3B"></a>**Should Fails return a value when unmatched is -1?**
  `Fails(0, -1)` returned `false`. Based on ["exit code", row 1](Trulic.Cli.ComparePolicy.md#/functions/Fails/verify/1/row/1).
- <a id="/declarations/function/4661696c73/questions/0B9CA3D8D0227CE0E2C4A7C84BDFA41F29EA4836F878FB4A3EFF0260B709F7BF"></a>**Should Fails return a value when lost is -1?**
  `Fails(-1, 1)` returned `true`. Based on ["exit code", row 3](Trulic.Cli.ComparePolicy.md#/functions/Fails/verify/1/row/3).

**Evidence:** no branch outcomes to cover · CC 1

**Mutation:** 4 changes · 3 caught by examples · 1 proved equivalent

- `|| -> &&` (occurrence 1) caught by `Trulic.Cli.ComparePolicy.Fails` ["exit code", row 2](Trulic.Cli.ComparePolicy.md#/functions/Fails/verify/1/row/2), `Trulic.Cli.ComparePolicy.Fails` ["exit code", row 3](Trulic.Cli.ComparePolicy.md#/functions/Fails/verify/1/row/3)
- `> -> >=` (occurrence 1) caught by `Trulic.Cli.ComparePolicy.Fails` ["exit code", row 1](Trulic.Cli.ComparePolicy.md#/functions/Fails/verify/1/row/1)
- `> -> >=` (occurrence 2) caught by `Trulic.Cli.ComparePolicy.Fails` ["exit code", row 1](Trulic.Cli.ComparePolicy.md#/functions/Fails/verify/1/row/1)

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

## Verification work

- `Trulic.Cli.ComparePolicy.Weaker` at 84:3 · proven. Independent check confirms the solver result on the inputs it checked. The evaluator confirmed a solver input for assertion 1.
- `Trulic.Cli.ComparePolicy.DomainOf` arguments · routine check · reached the input budget. Distinct inputs 71 of 71, checked 71, excluded 0, lost 0. Evaluator calls 71. Evaluator only. Sources Example 5, Boundary 14, Draw 55. Independent draws 7. Generator 4, seed 42.
- `Trulic.Cli.ComparePolicy.Weaker` arguments · routine check · reached the input budget. Distinct inputs 71 of 71, checked 71, excluded 0, lost 0. Evaluator calls 71. Evaluator only. Sources Example 10, Trace 5, Boundary 19, Draw 61. Independent draws 7. Generator 4, seed 42.
- `Trulic.Cli.ComparePolicy.FindingOf` arguments · routine check · reached the input budget. Distinct inputs 70 of 70, checked 70, excluded 0, lost 0. Evaluator calls 70. Evaluator only. Sources Example 8, Boundary 22, Draw 50. Independent draws 7. Generator 4, seed 42.
- `Trulic.Cli.ComparePolicy.Fails` arguments · routine check · reached the input budget. Distinct inputs 70 of 70, checked 70, excluded 0, lost 0. Evaluator calls 70. Evaluator only. Sources Example 3, Boundary 13, Draw 56. Independent draws 7. Generator 4, seed 42.
- `Trulic.Cli.ComparePolicy.Weaker` claim at 84:3, assertion 1 bindings · proof control on prior inputs only · checked only the available bindings. Distinct inputs 22 of 71, checked 22, excluded 0, lost 0. Evaluator calls 22. Evaluator only. Sources Example 4, Trace 2, Boundary 10, Draw 21. Independent draws 0. Generator 4, seed 42.
- `Trulic.Cli.ComparePolicy.FindingOfExpectation` arguments · routine check · checked the full admitted domain. Population 8 before admission. Distinct inputs 8 of 8, checked 8, excluded 0, lost 0. Evaluator calls 8. Evaluator only. Sources Example 5, Enumeration 5, Draw 1. Independent draws 1. Generator 4, seed 42.
- `Trulic.Cli.ComparePolicy.LosesVariant` arguments · routine check · checked the full admitted domain. Population 16 before admission. Distinct inputs 16 of 16, checked 16, excluded 0, lost 0. Evaluator calls 16. Evaluator only. Sources Example 8, Enumeration 12, Draw 1. Independent draws 1. Generator 4, seed 42.
- Exploration · questions 7, failures 0, unresolved 4.
- Inputs from the budget 306. Evaluator calls 328, emitted calls 0, reused observations 0.
- Engine agreements 0, shared defects 0, disagreements 0. Lost inputs 0.

Exploration does not prove a claim. Counts exclude fresh confirmation, reduction and draft comparisons. One input can have several sources.

<a id="/evidence"></a>

## Module evidence

**Evidence:** 24 outcomes · 24 by rows · CC 25

**Mutation:** 43 changes · 41 caught by examples · 2 proved equivalent

## Trust

No trust entries.

