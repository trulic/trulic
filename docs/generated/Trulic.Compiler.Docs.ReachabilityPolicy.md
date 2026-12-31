# Module: Trulic.Compiler.Docs.ReachabilityPolicy

[Source file](../../src/Trulic.Compiler/Docs/ReachabilityPolicy.trulic)

_Project: `src/Trulic.Compiler`_

## Rationale

> The guide says that a state cannot occur only when a search took every
> history of the machine. A smaller search leaves a state that it missed open.

## Guarantees

- each search shows the states that it reached · `Answer` · proven

## Scenarios

- a search that ends covers the machine · `Extent` · verified
- a search that stops early covers its last full depth · `Extent` · verified
- a gap leaves a sample · `Extent` · verified
- no search · `Extent` · verified
- only a full search rules a state out · `Answer` · verified

**Evidence in this build** · source `d32855b5b0b0`

- **Build:** passed
- **Examples:** 11 passed ([Extent](Trulic.Compiler.Docs.ReachabilityPolicy.md#/declarations/function/457874656e74) 7, [Answer](Trulic.Compiler.Docs.ReachabilityPolicy.md#/declarations/function/416e73776572) 4)
- **Claims about all inputs:** 1 proven: [Answer “each search shows the states that it reached”](Trulic.Compiler.Docs.ReachabilityPolicy.md#/functions/Answer/forall/1) `forall (search)`
- **Outcomes:** 12 of 12 with passing evidence (11 by examples: [Extent](Trulic.Compiler.Docs.ReachabilityPolicy.md#/declarations/function/457874656e74) 8, [Answer](Trulic.Compiler.Docs.ReachabilityPolicy.md#/declarations/function/416e73776572) 3 · 1 by proof: [Answer](Trulic.Compiler.Docs.ReachabilityPolicy.md#/declarations/function/416e73776572) 1)
- **Would we notice a change?** [18 changes](Trulic.Compiler.Docs.ReachabilityPolicy.md#/evidence) · 18 detected
- **Assumptions and limits:** none listed in the trust report

## Functions

<a id="/declarations/function/457874656e74"></a>

### `pure Extent`(started: `Boolean`, finished: `Boolean`, gap: `Boolean`, depth: `Integer`): [ReachSearch](Trulic.Compiler.Docs.ReachabilityPolicy.md#/declarations/enum/5265616368536561726368)

The search took every history of at most `depth` steps. With a `gap`, it
left out an input or a command, so even one step can lead somewhere else.

**Rule:**

<details><summary>Source</summary>

```trulic
{
    if (!started) {
        return ReachSearch.NotRun
    }
    if (gap) {
        return ReachSearch.Sampled
    }
    if (finished) {
        return ReachSearch.Complete
    }
    return depth > 0 ? ReachSearch.Bounded : ReachSearch.Sampled
}
```

</details>

**Verified behaviors:**

- **a search that ends covers the machine** _[verified]_ — listed examples checked
  - <a id="/functions/Extent/verify/1/row/1"></a>`(started: true, finished: true, gap: false, depth: 4)` == ReachSearch.Complete _[verified]_ — returned a value
  - <a id="/functions/Extent/verify/1/row/2"></a>`(started: true, finished: true, gap: false, depth: 0)` == ReachSearch.Complete _[verified]_ — returned a value
- **a search that stops early covers its last full depth** _[verified]_ — listed examples checked
  - <a id="/functions/Extent/verify/2/row/1"></a>`(started: true, finished: false, gap: false, depth: 1)` == ReachSearch.Bounded _[verified]_ — returned a value
  - <a id="/functions/Extent/verify/2/row/2"></a>`(started: true, finished: false, gap: false, depth: 0)` == ReachSearch.Sampled _[verified]_ — returned a value
- **a gap leaves a sample** _[verified]_ — listed examples checked
  - <a id="/functions/Extent/verify/3/row/1"></a>`(started: true, finished: true, gap: true, depth: 4)` == ReachSearch.Sampled _[verified]_ — returned a value
  - <a id="/functions/Extent/verify/3/row/2"></a>`(started: true, finished: false, gap: true, depth: 4)` == ReachSearch.Sampled _[verified]_ — returned a value
- **no search** _[verified]_ — listed examples checked
  - <a id="/functions/Extent/verify/4/row/1"></a>`(started: false, finished: true, gap: false, depth: 4)` == ReachSearch.NotRun _[verified]_ — returned a value

**Generated questions**

Ask the policy owner for the expected result. Each replay shows what the current rule does.

- <a id="/declarations/function/457874656e74/questions/C267F99A63A9068789A98CF617DA2EF50BCF851B1CB0A435FE6ACBB03DF65385"></a>**Should Extent return a value when depth is -1?**
  `Extent(true, false, false, -1)` returned `ReachSearch.Sampled`. Based on ["a search that stops early covers its last full depth", row 1](Trulic.Compiler.Docs.ReachabilityPolicy.md#/functions/Extent/verify/2/row/1).

**Evidence:** 8 outcomes · 8 by rows · CC 5

**Mutation:** 12 changes · 12 caught by examples

- `(started: Boolean, finished: Boolean) -> (finished: Boolean, started: Boolean)` (occurrence 1) caught by `Trulic.Compiler.Docs.ReachabilityPolicy.Extent` ["a gap leaves a sample", row 2](Trulic.Compiler.Docs.ReachabilityPolicy.md#/functions/Extent/verify/3/row/2), `Trulic.Compiler.Docs.ReachabilityPolicy.Extent` ["a search that stops early covers its last full depth", row 1](Trulic.Compiler.Docs.ReachabilityPolicy.md#/functions/Extent/verify/2/row/1), `Trulic.Compiler.Docs.ReachabilityPolicy.Extent` ["a search that stops early covers its last full depth", row 2](Trulic.Compiler.Docs.ReachabilityPolicy.md#/functions/Extent/verify/2/row/2), `Trulic.Compiler.Docs.ReachabilityPolicy.Extent` ["no search", row 1](Trulic.Compiler.Docs.ReachabilityPolicy.md#/functions/Extent/verify/4/row/1)
- `(finished: Boolean, gap: Boolean) -> (gap: Boolean, finished: Boolean)` (occurrence 1) caught by `Trulic.Compiler.Docs.ReachabilityPolicy.Extent` ["a gap leaves a sample", row 2](Trulic.Compiler.Docs.ReachabilityPolicy.md#/functions/Extent/verify/3/row/2), `Trulic.Compiler.Docs.ReachabilityPolicy.Extent` ["a search that ends covers the machine", row 1](Trulic.Compiler.Docs.ReachabilityPolicy.md#/functions/Extent/verify/1/row/1), `Trulic.Compiler.Docs.ReachabilityPolicy.Extent` ["a search that ends covers the machine", row 2](Trulic.Compiler.Docs.ReachabilityPolicy.md#/functions/Extent/verify/1/row/2)
- `if (!started) { … } -> (removed)` (occurrence 1) caught by `Trulic.Compiler.Docs.ReachabilityPolicy.Extent` ["no search", row 1](Trulic.Compiler.Docs.ReachabilityPolicy.md#/functions/Extent/verify/4/row/1)
- `!started -> started` (occurrence 1) caught by `Trulic.Compiler.Docs.ReachabilityPolicy.Extent` ["a gap leaves a sample", row 1](Trulic.Compiler.Docs.ReachabilityPolicy.md#/functions/Extent/verify/3/row/1), `Trulic.Compiler.Docs.ReachabilityPolicy.Extent` ["a gap leaves a sample", row 2](Trulic.Compiler.Docs.ReachabilityPolicy.md#/functions/Extent/verify/3/row/2), `Trulic.Compiler.Docs.ReachabilityPolicy.Extent` ["a search that ends covers the machine", row 1](Trulic.Compiler.Docs.ReachabilityPolicy.md#/functions/Extent/verify/1/row/1), `Trulic.Compiler.Docs.ReachabilityPolicy.Extent` ["a search that ends covers the machine", row 2](Trulic.Compiler.Docs.ReachabilityPolicy.md#/functions/Extent/verify/1/row/2), `Trulic.Compiler.Docs.ReachabilityPolicy.Extent` ["a search that stops early covers its last full depth", row 1](Trulic.Compiler.Docs.ReachabilityPolicy.md#/functions/Extent/verify/2/row/1), `Trulic.Compiler.Docs.ReachabilityPolicy.Extent` ["a search that stops early covers its last full depth", row 2](Trulic.Compiler.Docs.ReachabilityPolicy.md#/functions/Extent/verify/2/row/2), `Trulic.Compiler.Docs.ReachabilityPolicy.Extent` ["no search", row 1](Trulic.Compiler.Docs.ReachabilityPolicy.md#/functions/Extent/verify/4/row/1)
- `ReachSearch.NotRun -> ReachSearch.Sampled` (occurrence 1) caught by `Trulic.Compiler.Docs.ReachabilityPolicy.Extent` ["no search", row 1](Trulic.Compiler.Docs.ReachabilityPolicy.md#/functions/Extent/verify/4/row/1)
- `if (gap) { … } -> (removed)` (occurrence 1) caught by `Trulic.Compiler.Docs.ReachabilityPolicy.Extent` ["a gap leaves a sample", row 1](Trulic.Compiler.Docs.ReachabilityPolicy.md#/functions/Extent/verify/3/row/1), `Trulic.Compiler.Docs.ReachabilityPolicy.Extent` ["a gap leaves a sample", row 2](Trulic.Compiler.Docs.ReachabilityPolicy.md#/functions/Extent/verify/3/row/2)
- `ReachSearch.Sampled -> ReachSearch.Bounded` (occurrence 1) caught by `Trulic.Compiler.Docs.ReachabilityPolicy.Extent` ["a gap leaves a sample", row 1](Trulic.Compiler.Docs.ReachabilityPolicy.md#/functions/Extent/verify/3/row/1), `Trulic.Compiler.Docs.ReachabilityPolicy.Extent` ["a gap leaves a sample", row 2](Trulic.Compiler.Docs.ReachabilityPolicy.md#/functions/Extent/verify/3/row/2)
- `if (finished) { … } -> (removed)` (occurrence 1) caught by `Trulic.Compiler.Docs.ReachabilityPolicy.Extent` ["a search that ends covers the machine", row 1](Trulic.Compiler.Docs.ReachabilityPolicy.md#/functions/Extent/verify/1/row/1), `Trulic.Compiler.Docs.ReachabilityPolicy.Extent` ["a search that ends covers the machine", row 2](Trulic.Compiler.Docs.ReachabilityPolicy.md#/functions/Extent/verify/1/row/2)
- `ReachSearch.Complete -> ReachSearch.NotRun` (occurrence 1) caught by `Trulic.Compiler.Docs.ReachabilityPolicy.Extent` ["a search that ends covers the machine", row 1](Trulic.Compiler.Docs.ReachabilityPolicy.md#/functions/Extent/verify/1/row/1), `Trulic.Compiler.Docs.ReachabilityPolicy.Extent` ["a search that ends covers the machine", row 2](Trulic.Compiler.Docs.ReachabilityPolicy.md#/functions/Extent/verify/1/row/2)
- `> -> >=` (occurrence 1) caught by `Trulic.Compiler.Docs.ReachabilityPolicy.Extent` ["a search that stops early covers its last full depth", row 2](Trulic.Compiler.Docs.ReachabilityPolicy.md#/functions/Extent/verify/2/row/2)
- `ReachSearch.Bounded -> ReachSearch.Complete` (occurrence 1) caught by `Trulic.Compiler.Docs.ReachabilityPolicy.Extent` ["a search that stops early covers its last full depth", row 1](Trulic.Compiler.Docs.ReachabilityPolicy.md#/functions/Extent/verify/2/row/1)
- `ReachSearch.Sampled -> ReachSearch.Bounded` (occurrence 2) caught by `Trulic.Compiler.Docs.ReachabilityPolicy.Extent` ["a search that stops early covers its last full depth", row 2](Trulic.Compiler.Docs.ReachabilityPolicy.md#/functions/Extent/verify/2/row/2)

<a id="/declarations/function/416e73776572"></a>

### `pure Answer`(search: [ReachSearch](Trulic.Compiler.Docs.ReachabilityPolicy.md#/declarations/enum/5265616368536561726368), reached: `Boolean`): [ReachAnswer](Trulic.Compiler.Docs.ReachabilityPolicy.md#/declarations/enum/5265616368416e73776572)

**Rule:** conditional

| when | result | shown by |
|---|---|---|
| reached is true (`reached`) | `ReachAnswer.Occurs` | no row; ["each search shows the states that it reached", proof](Trulic.Compiler.Docs.ReachabilityPolicy.md#/functions/Answer/forall/1) |
| reached is false | `search == ReachSearch.Complete ? ReachAnswer.CannotOccur : ReachAnswer.NotReached` | ["only a full search rules a state out", row 1](Trulic.Compiler.Docs.ReachabilityPolicy.md#/functions/Answer/verify/1/row/1), ["only a full search rules a state out", row 2](Trulic.Compiler.Docs.ReachabilityPolicy.md#/functions/Answer/verify/1/row/2), ["only a full search rules a state out", row 3](Trulic.Compiler.Docs.ReachabilityPolicy.md#/functions/Answer/verify/1/row/3), ["only a full search rules a state out", row 4](Trulic.Compiler.Docs.ReachabilityPolicy.md#/functions/Answer/verify/1/row/4) |

**Verified behaviors:**

- **only a full search rules a state out** _[verified]_ — listed examples checked
  - <a id="/functions/Answer/verify/1/row/1"></a>`(search: ReachSearch.Complete, reached: false)` == ReachAnswer.CannotOccur _[verified]_ — returned a value
  - <a id="/functions/Answer/verify/1/row/2"></a>`(search: ReachSearch.Bounded, reached: false)` == ReachAnswer.NotReached _[verified]_ — returned a value
  - <a id="/functions/Answer/verify/1/row/3"></a>`(search: ReachSearch.Sampled, reached: false)` == ReachAnswer.NotReached _[verified]_ — returned a value
  - <a id="/functions/Answer/verify/1/row/4"></a>`(search: ReachSearch.NotRun, reached: false)` == ReachAnswer.NotReached _[verified]_ — returned a value

**Claims about all inputs:**

- <a id="/functions/Answer/forall/1"></a>**each search shows the states that it reached** _[proven]_ — proved for every input in the stated scope; value comparisons assume applicable preconditions — `forall (search)`
  - `(search, true)` == ReachAnswer.Occurs — inferred: `search: ReachSearch`

**Evidence:** 4 outcomes · 3 by rows · 1 by proof · CC 3

**Mutation:** 6 changes · 4 caught by examples · 2 affected verified claims

- `== -> !=` (occurrence 1) caught by `Trulic.Compiler.Docs.ReachabilityPolicy.Answer` ["only a full search rules a state out", row 1](Trulic.Compiler.Docs.ReachabilityPolicy.md#/functions/Answer/verify/1/row/1), `Trulic.Compiler.Docs.ReachabilityPolicy.Answer` ["only a full search rules a state out", row 2](Trulic.Compiler.Docs.ReachabilityPolicy.md#/functions/Answer/verify/1/row/2), `Trulic.Compiler.Docs.ReachabilityPolicy.Answer` ["only a full search rules a state out", row 3](Trulic.Compiler.Docs.ReachabilityPolicy.md#/functions/Answer/verify/1/row/3), `Trulic.Compiler.Docs.ReachabilityPolicy.Answer` ["only a full search rules a state out", row 4](Trulic.Compiler.Docs.ReachabilityPolicy.md#/functions/Answer/verify/1/row/4)
- `ReachSearch.Complete -> ReachSearch.NotRun` (occurrence 1) caught by `Trulic.Compiler.Docs.ReachabilityPolicy.Answer` ["only a full search rules a state out", row 1](Trulic.Compiler.Docs.ReachabilityPolicy.md#/functions/Answer/verify/1/row/1), `Trulic.Compiler.Docs.ReachabilityPolicy.Answer` ["only a full search rules a state out", row 4](Trulic.Compiler.Docs.ReachabilityPolicy.md#/functions/Answer/verify/1/row/4)
- `ReachAnswer.CannotOccur -> ReachAnswer.NotReached` (occurrence 1) caught by `Trulic.Compiler.Docs.ReachabilityPolicy.Answer` ["only a full search rules a state out", row 1](Trulic.Compiler.Docs.ReachabilityPolicy.md#/functions/Answer/verify/1/row/1)
- `ReachAnswer.NotReached -> ReachAnswer.Occurs` (occurrence 1) caught by `Trulic.Compiler.Docs.ReachabilityPolicy.Answer` ["only a full search rules a state out", row 2](Trulic.Compiler.Docs.ReachabilityPolicy.md#/functions/Answer/verify/1/row/2), `Trulic.Compiler.Docs.ReachabilityPolicy.Answer` ["only a full search rules a state out", row 3](Trulic.Compiler.Docs.ReachabilityPolicy.md#/functions/Answer/verify/1/row/3), `Trulic.Compiler.Docs.ReachabilityPolicy.Answer` ["only a full search rules a state out", row 4](Trulic.Compiler.Docs.ReachabilityPolicy.md#/functions/Answer/verify/1/row/4)

## Enums

<a id="/declarations/enum/5265616368536561726368"></a>

### `ReachSearch`

How far a search went from the legal entries of one machine.

| Member | Value | Wire string |
|---|---|---|
| `NotRun` | 0 | `NotRun` |
| `Sampled` | 1 | `Sampled` |
| `Bounded` | 2 | `Bounded` |
| `Complete` | 3 | `Complete` |

<a id="/declarations/enum/5265616368416e73776572"></a>

### `ReachAnswer`

What a search says about one declared state.

| Member | Value | Wire string |
|---|---|---|
| `Occurs` | 0 | `Occurs` |
| `CannotOccur` | 1 | `CannotOccur` |
| `NotReached` | 2 | `NotReached` |

## Verification work

- `Trulic.Compiler.Docs.ReachabilityPolicy.Answer` at 66:3 · proven. Independent check confirms the solver result on the inputs it checked. The evaluator confirmed a solver input for assertion 1.
- `Trulic.Compiler.Docs.ReachabilityPolicy.Extent` arguments · routine check · reached the input budget. Distinct inputs 15 of 15, checked 15, excluded 0, lost 0. Evaluator calls 15. Evaluator only. Sources Example 7, Boundary 7, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Compiler.Docs.ReachabilityPolicy.Answer` arguments · routine check · checked the full admitted domain. Population 8 before admission. Distinct inputs 8 of 8, checked 8, excluded 0, lost 0. Evaluator calls 8. Evaluator only. Sources Example 4, Enumeration 8, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Compiler.Docs.ReachabilityPolicy.Answer` claim at 66:3, assertion 1 bindings · proof control on prior inputs only · checked the full admitted domain. Population 4 before admission. Distinct inputs 4 of 8, checked 4, excluded 0, lost 0. Evaluator calls 4. Evaluator only. Sources Example 4, Enumeration 4, Draw 1. Independent draws 0. Generator 5, seed 42.
- Exploration · questions 3, failures 0, unresolved 1.
- Inputs from the budget 23. Evaluator calls 27, emitted calls 0, reused observations 0.
- Engine agreements 0, shared defects 0, disagreements 0. Lost inputs 0.

Exploration does not prove a claim. Counts exclude fresh confirmation, reduction and draft comparisons. One input can have several sources.

<a id="/evidence"></a>

## Module evidence

**Evidence:** 12 outcomes · 11 by rows · 1 by proof · CC 8

**Mutation:** 18 changes · 16 caught by examples · 2 affected verified claims

## Trust

No trust entries.

