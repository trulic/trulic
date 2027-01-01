# Module: Trulic.Compiler.Lowering.TransitionPolicy

[Source file](../../src/Trulic.Compiler/Lowering/TransitionPolicy.trulic)

_Project: `src/Trulic.Compiler`_

## Scenarios

- each command must have its own name · `GeneratesCommands` · verified
- a concrete record with an initializer · `GeneratesInitial` · verified
- command replay needs an initial record, a seed or a creation step · `Plan` · verified

**Evidence in this build** · source `c4d4bd6c87c9`

- **Build:** passed
- **Examples:** 15 passed ([GeneratesCommands](Trulic.Compiler.Lowering.TransitionPolicy.md#/declarations/function/47656e657261746573436f6d6d616e6473) 5, [GeneratesInitial](Trulic.Compiler.Lowering.TransitionPolicy.md#/declarations/function/47656e657261746573496e697469616c) 3, [Plan](Trulic.Compiler.Lowering.TransitionPolicy.md#/declarations/function/506c616e) 7)
- **Claims about all inputs:** none
- **Outcomes:** no branch outcomes to cover
- **Would we notice a change?** [30 changes](Trulic.Compiler.Lowering.TransitionPolicy.md#/evidence) · 29 detected · 1 equivalent
- **Assumptions and limits:** none listed in the trust report

## Private

Only this module uses these declarations: another module cannot import them, and the host cannot call or name them.

<a id="/declarations/shape/426c6f636b506c616e"></a>

### `private shape BlockPlan`

| Field | Type |
|-------|------|
| `IsTerminal` | `Boolean` |
| `InitialRecord` | `Boolean` |
| `SeedState` | `Boolean` |
| `Commands` | `Boolean` |
| `CommandReplay` | `Boolean` |
| `Facts` | `Boolean` |

<a id="/declarations/function/47656e657261746573436f6d6d616e6473"></a>

### `private pure GeneratesCommands`(generic: `Boolean`, hasEntries: `Boolean`, distinctNames: `Boolean`, decorated: `Boolean`): `Boolean`

**Rule:** `!generic && hasEntries && distinctNames && !decorated`

**Verified behaviors:**

- **each command must have its own name** _[verified]_ — listed examples checked
  - <a id="/functions/GeneratesCommands/verify/1/row/1"></a>`(generic: false, hasEntries: true, distinctNames: true, decorated: false)` == true _[verified]_ — returned a value
  - <a id="/functions/GeneratesCommands/verify/1/row/2"></a>`(generic: true, hasEntries: true, distinctNames: true, decorated: false)` == false _[verified]_ — returned a value
  - <a id="/functions/GeneratesCommands/verify/1/row/3"></a>`(generic: false, hasEntries: false, distinctNames: true, decorated: false)` == false _[verified]_ — returned a value
  - <a id="/functions/GeneratesCommands/verify/1/row/4"></a>`(generic: false, hasEntries: true, distinctNames: false, decorated: false)` == false _[verified]_ — returned a value
  - <a id="/functions/GeneratesCommands/verify/1/row/5"></a>`(generic: false, hasEntries: true, distinctNames: true, decorated: true)` == false _[verified]_ — returned a value

**Evidence:** no branch outcomes to cover · CC 1

**Mutation:** 8 changes · 7 caught by examples · 1 proved equivalent

- `(generic: Boolean, hasEntries: Boolean) -> (hasEntries: Boolean, generic: Boolean)` (occurrence 1) caught by `Trulic.Compiler.Lowering.TransitionPolicy.GeneratesCommands` ["each command must have its own name", row 1](Trulic.Compiler.Lowering.TransitionPolicy.md#/functions/GeneratesCommands/verify/1/row/1)
- `(distinctNames: Boolean, decorated: Boolean) -> (decorated: Boolean, distinctNames: Boolean)` (occurrence 1) caught by `Trulic.Compiler.Lowering.TransitionPolicy.GeneratesCommands` ["each command must have its own name", row 1](Trulic.Compiler.Lowering.TransitionPolicy.md#/functions/GeneratesCommands/verify/1/row/1)
- `&& -> ||` (occurrence 1) caught by `Trulic.Compiler.Lowering.TransitionPolicy.GeneratesCommands` ["each command must have its own name", row 2](Trulic.Compiler.Lowering.TransitionPolicy.md#/functions/GeneratesCommands/verify/1/row/2), `Trulic.Compiler.Lowering.TransitionPolicy.GeneratesCommands` ["each command must have its own name", row 3](Trulic.Compiler.Lowering.TransitionPolicy.md#/functions/GeneratesCommands/verify/1/row/3), `Trulic.Compiler.Lowering.TransitionPolicy.GeneratesCommands` ["each command must have its own name", row 4](Trulic.Compiler.Lowering.TransitionPolicy.md#/functions/GeneratesCommands/verify/1/row/4), `Trulic.Compiler.Lowering.TransitionPolicy.GeneratesCommands` ["each command must have its own name", row 5](Trulic.Compiler.Lowering.TransitionPolicy.md#/functions/GeneratesCommands/verify/1/row/5)
- `&& -> ||` (occurrence 2) caught by `Trulic.Compiler.Lowering.TransitionPolicy.GeneratesCommands` ["each command must have its own name", row 2](Trulic.Compiler.Lowering.TransitionPolicy.md#/functions/GeneratesCommands/verify/1/row/2), `Trulic.Compiler.Lowering.TransitionPolicy.GeneratesCommands` ["each command must have its own name", row 3](Trulic.Compiler.Lowering.TransitionPolicy.md#/functions/GeneratesCommands/verify/1/row/3), `Trulic.Compiler.Lowering.TransitionPolicy.GeneratesCommands` ["each command must have its own name", row 4](Trulic.Compiler.Lowering.TransitionPolicy.md#/functions/GeneratesCommands/verify/1/row/4)
- `&& -> ||` (occurrence 3) caught by `Trulic.Compiler.Lowering.TransitionPolicy.GeneratesCommands` ["each command must have its own name", row 2](Trulic.Compiler.Lowering.TransitionPolicy.md#/functions/GeneratesCommands/verify/1/row/2), `Trulic.Compiler.Lowering.TransitionPolicy.GeneratesCommands` ["each command must have its own name", row 3](Trulic.Compiler.Lowering.TransitionPolicy.md#/functions/GeneratesCommands/verify/1/row/3)
- `!generic -> generic` (occurrence 1) caught by `Trulic.Compiler.Lowering.TransitionPolicy.GeneratesCommands` ["each command must have its own name", row 1](Trulic.Compiler.Lowering.TransitionPolicy.md#/functions/GeneratesCommands/verify/1/row/1), `Trulic.Compiler.Lowering.TransitionPolicy.GeneratesCommands` ["each command must have its own name", row 2](Trulic.Compiler.Lowering.TransitionPolicy.md#/functions/GeneratesCommands/verify/1/row/2)
- `!decorated -> decorated` (occurrence 1) caught by `Trulic.Compiler.Lowering.TransitionPolicy.GeneratesCommands` ["each command must have its own name", row 1](Trulic.Compiler.Lowering.TransitionPolicy.md#/functions/GeneratesCommands/verify/1/row/1), `Trulic.Compiler.Lowering.TransitionPolicy.GeneratesCommands` ["each command must have its own name", row 5](Trulic.Compiler.Lowering.TransitionPolicy.md#/functions/GeneratesCommands/verify/1/row/5)

<a id="/declarations/function/47656e657261746573496e697469616c"></a>

### `private pure GeneratesInitial`(generic: `Boolean`, recordInitializer: `Boolean`): `Boolean`

**Rule:** `!generic && recordInitializer`

**Verified behaviors:**

- **a concrete record with an initializer** _[verified]_ — listed examples checked
  - <a id="/functions/GeneratesInitial/verify/1/row/1"></a>`(generic: false, recordInitializer: true)` == true _[verified]_ — returned a value
  - <a id="/functions/GeneratesInitial/verify/1/row/2"></a>`(generic: true, recordInitializer: true)` == false _[verified]_ — returned a value
  - <a id="/functions/GeneratesInitial/verify/1/row/3"></a>`(generic: false, recordInitializer: false)` == false _[verified]_ — returned a value

**Evidence:** no branch outcomes to cover · CC 1

**Mutation:** 3 changes · 3 caught by examples

- `(generic: Boolean, recordInitializer: Boolean) -> (recordInitializer: Boolean, generic: Boolean)` (occurrence 1) caught by `Trulic.Compiler.Lowering.TransitionPolicy.GeneratesInitial` ["a concrete record with an initializer", row 1](Trulic.Compiler.Lowering.TransitionPolicy.md#/functions/GeneratesInitial/verify/1/row/1)
- `&& -> ||` (occurrence 1) caught by `Trulic.Compiler.Lowering.TransitionPolicy.GeneratesInitial` ["a concrete record with an initializer", row 2](Trulic.Compiler.Lowering.TransitionPolicy.md#/functions/GeneratesInitial/verify/1/row/2), `Trulic.Compiler.Lowering.TransitionPolicy.GeneratesInitial` ["a concrete record with an initializer", row 3](Trulic.Compiler.Lowering.TransitionPolicy.md#/functions/GeneratesInitial/verify/1/row/3)
- `!generic -> generic` (occurrence 1) caught by `Trulic.Compiler.Lowering.TransitionPolicy.GeneratesInitial` ["a concrete record with an initializer", row 1](Trulic.Compiler.Lowering.TransitionPolicy.md#/functions/GeneratesInitial/verify/1/row/1), `Trulic.Compiler.Lowering.TransitionPolicy.GeneratesInitial` ["a concrete record with an initializer", row 2](Trulic.Compiler.Lowering.TransitionPolicy.md#/functions/GeneratesInitial/verify/1/row/2)

<a id="/declarations/function/506c616e"></a>

### `private pure Plan`(whole: `Boolean`, initial: `Boolean`, field: `Boolean`, state: `Boolean`, commands: `Boolean`, creation: `Boolean`, generic: `Boolean`, handles: `Boolean`): [BlockPlan](Trulic.Compiler.Lowering.TransitionPolicy.md#/declarations/shape/426c6f636b506c616e)

**Calculations**

- `seed` = `!initial && !field && state`

**Rule:**

```trulic
BlockPlan {
    IsTerminal: !whole
    InitialRecord: initial
    SeedState: seed
    Commands: commands
    CommandReplay: commands && (initial || seed || !field && creation)
    Facts: !generic && handles
}
```

**Verified behaviors:**

- **command replay needs an initial record, a seed or a creation step** _[verified]_ — listed examples checked
  - <a id="/functions/Plan/verify/1/row/1"></a>`(whole: true, initial: true, field: false, state: true, commands: true, creation: false, generic: false, handles: false)` == BlockPlan { IsTerminal: false, InitialRecord: true, SeedState: false, Commands: true, CommandReplay: true, Facts: false } _[verified]_ — returned a value
    - checks `result.IsTerminal`, `result.InitialRecord`, `result.SeedState`, `result.Commands`, `result.CommandReplay`, `result.Facts`
  - <a id="/functions/Plan/verify/1/row/2"></a>`(whole: false, initial: false, field: false, state: true, commands: true, creation: false, generic: false, handles: true)` == BlockPlan { IsTerminal: true, InitialRecord: false, SeedState: true, Commands: true, CommandReplay: true, Facts: true } _[verified]_ — returned a value
    - checks `result.IsTerminal`, `result.InitialRecord`, `result.SeedState`, `result.Commands`, `result.CommandReplay`, `result.Facts`
  - <a id="/functions/Plan/verify/1/row/3"></a>`(whole: false, initial: false, field: false, state: false, commands: true, creation: true, generic: false, handles: false)` == BlockPlan { IsTerminal: true, InitialRecord: false, SeedState: false, Commands: true, CommandReplay: true, Facts: false } _[verified]_ — returned a value
    - checks `result.IsTerminal`, `result.InitialRecord`, `result.SeedState`, `result.Commands`, `result.CommandReplay`, `result.Facts`
  - <a id="/functions/Plan/verify/1/row/4"></a>`(whole: false, initial: false, field: true, state: true, commands: true, creation: true, generic: false, handles: false)` == BlockPlan { IsTerminal: true, InitialRecord: false, SeedState: false, Commands: true, CommandReplay: false, Facts: false } _[verified]_ — returned a value
    - checks `result.IsTerminal`, `result.InitialRecord`, `result.SeedState`, `result.Commands`, `result.CommandReplay`, `result.Facts`
  - <a id="/functions/Plan/verify/1/row/5"></a>`(whole: false, initial: false, field: false, state: false, commands: true, creation: false, generic: false, handles: false)` == BlockPlan { IsTerminal: true, InitialRecord: false, SeedState: false, Commands: true, CommandReplay: false, Facts: false } _[verified]_ — returned a value
    - checks `result.IsTerminal`, `result.InitialRecord`, `result.SeedState`, `result.Commands`, `result.CommandReplay`, `result.Facts`
  - <a id="/functions/Plan/verify/1/row/6"></a>`(whole: false, initial: false, field: false, state: true, commands: false, creation: false, generic: true, handles: true)` == BlockPlan { IsTerminal: true, InitialRecord: false, SeedState: true, Commands: false, CommandReplay: false, Facts: false } _[verified]_ — returned a value
    - checks `result.IsTerminal`, `result.InitialRecord`, `result.SeedState`, `result.Commands`, `result.CommandReplay`, `result.Facts`
  - <a id="/functions/Plan/verify/1/row/7"></a>`(whole: true, initial: false, field: false, state: false, commands: false, creation: false, generic: false, handles: true)` == BlockPlan { IsTerminal: false, InitialRecord: false, SeedState: false, Commands: false, CommandReplay: false, Facts: true } _[verified]_ — returned a value
    - checks `result.IsTerminal`, `result.InitialRecord`, `result.SeedState`, `result.Commands`, `result.CommandReplay`, `result.Facts`

**Evidence:** no branch outcomes to cover · CC 1

**Mutation:** 19 changes · 19 caught by examples

- `(whole: Boolean, initial: Boolean) -> (initial: Boolean, whole: Boolean)` (occurrence 1) caught by `Trulic.Compiler.Lowering.TransitionPolicy.Plan` ["command replay needs an initial record, a seed or a creation step", row 7](Trulic.Compiler.Lowering.TransitionPolicy.md#/functions/Plan/verify/1/row/7)
- `(initial: Boolean, field: Boolean) -> (field: Boolean, initial: Boolean)` (occurrence 1) caught by `Trulic.Compiler.Lowering.TransitionPolicy.Plan` ["command replay needs an initial record, a seed or a creation step", row 1](Trulic.Compiler.Lowering.TransitionPolicy.md#/functions/Plan/verify/1/row/1), `Trulic.Compiler.Lowering.TransitionPolicy.Plan` ["command replay needs an initial record, a seed or a creation step", row 4](Trulic.Compiler.Lowering.TransitionPolicy.md#/functions/Plan/verify/1/row/4)
- `(field: Boolean, state: Boolean) -> (state: Boolean, field: Boolean)` (occurrence 1) caught by `Trulic.Compiler.Lowering.TransitionPolicy.Plan` ["command replay needs an initial record, a seed or a creation step", row 2](Trulic.Compiler.Lowering.TransitionPolicy.md#/functions/Plan/verify/1/row/2), `Trulic.Compiler.Lowering.TransitionPolicy.Plan` ["command replay needs an initial record, a seed or a creation step", row 6](Trulic.Compiler.Lowering.TransitionPolicy.md#/functions/Plan/verify/1/row/6)
- `(state: Boolean, commands: Boolean) -> (commands: Boolean, state: Boolean)` (occurrence 1) caught by `Trulic.Compiler.Lowering.TransitionPolicy.Plan` ["command replay needs an initial record, a seed or a creation step", row 3](Trulic.Compiler.Lowering.TransitionPolicy.md#/functions/Plan/verify/1/row/3), `Trulic.Compiler.Lowering.TransitionPolicy.Plan` ["command replay needs an initial record, a seed or a creation step", row 5](Trulic.Compiler.Lowering.TransitionPolicy.md#/functions/Plan/verify/1/row/5), `Trulic.Compiler.Lowering.TransitionPolicy.Plan` ["command replay needs an initial record, a seed or a creation step", row 6](Trulic.Compiler.Lowering.TransitionPolicy.md#/functions/Plan/verify/1/row/6)
- `(commands: Boolean, creation: Boolean) -> (creation: Boolean, commands: Boolean)` (occurrence 1) caught by `Trulic.Compiler.Lowering.TransitionPolicy.Plan` ["command replay needs an initial record, a seed or a creation step", row 1](Trulic.Compiler.Lowering.TransitionPolicy.md#/functions/Plan/verify/1/row/1), `Trulic.Compiler.Lowering.TransitionPolicy.Plan` ["command replay needs an initial record, a seed or a creation step", row 2](Trulic.Compiler.Lowering.TransitionPolicy.md#/functions/Plan/verify/1/row/2), `Trulic.Compiler.Lowering.TransitionPolicy.Plan` ["command replay needs an initial record, a seed or a creation step", row 5](Trulic.Compiler.Lowering.TransitionPolicy.md#/functions/Plan/verify/1/row/5)
- `(creation: Boolean, generic: Boolean) -> (generic: Boolean, creation: Boolean)` (occurrence 1) caught by `Trulic.Compiler.Lowering.TransitionPolicy.Plan` ["command replay needs an initial record, a seed or a creation step", row 3](Trulic.Compiler.Lowering.TransitionPolicy.md#/functions/Plan/verify/1/row/3), `Trulic.Compiler.Lowering.TransitionPolicy.Plan` ["command replay needs an initial record, a seed or a creation step", row 6](Trulic.Compiler.Lowering.TransitionPolicy.md#/functions/Plan/verify/1/row/6)
- `(generic: Boolean, handles: Boolean) -> (handles: Boolean, generic: Boolean)` (occurrence 1) caught by `Trulic.Compiler.Lowering.TransitionPolicy.Plan` ["command replay needs an initial record, a seed or a creation step", row 2](Trulic.Compiler.Lowering.TransitionPolicy.md#/functions/Plan/verify/1/row/2), `Trulic.Compiler.Lowering.TransitionPolicy.Plan` ["command replay needs an initial record, a seed or a creation step", row 7](Trulic.Compiler.Lowering.TransitionPolicy.md#/functions/Plan/verify/1/row/7)
- `&& -> ||` (occurrence 1) caught by `Trulic.Compiler.Lowering.TransitionPolicy.Plan` ["command replay needs an initial record, a seed or a creation step", row 1](Trulic.Compiler.Lowering.TransitionPolicy.md#/functions/Plan/verify/1/row/1), `Trulic.Compiler.Lowering.TransitionPolicy.Plan` ["command replay needs an initial record, a seed or a creation step", row 3](Trulic.Compiler.Lowering.TransitionPolicy.md#/functions/Plan/verify/1/row/3), `Trulic.Compiler.Lowering.TransitionPolicy.Plan` ["command replay needs an initial record, a seed or a creation step", row 4](Trulic.Compiler.Lowering.TransitionPolicy.md#/functions/Plan/verify/1/row/4), `Trulic.Compiler.Lowering.TransitionPolicy.Plan` ["command replay needs an initial record, a seed or a creation step", row 5](Trulic.Compiler.Lowering.TransitionPolicy.md#/functions/Plan/verify/1/row/5), `Trulic.Compiler.Lowering.TransitionPolicy.Plan` ["command replay needs an initial record, a seed or a creation step", row 7](Trulic.Compiler.Lowering.TransitionPolicy.md#/functions/Plan/verify/1/row/7)
- `&& -> ||` (occurrence 2) caught by `Trulic.Compiler.Lowering.TransitionPolicy.Plan` ["command replay needs an initial record, a seed or a creation step", row 1](Trulic.Compiler.Lowering.TransitionPolicy.md#/functions/Plan/verify/1/row/1), `Trulic.Compiler.Lowering.TransitionPolicy.Plan` ["command replay needs an initial record, a seed or a creation step", row 4](Trulic.Compiler.Lowering.TransitionPolicy.md#/functions/Plan/verify/1/row/4)
- `!initial -> initial` (occurrence 1) caught by `Trulic.Compiler.Lowering.TransitionPolicy.Plan` ["command replay needs an initial record, a seed or a creation step", row 1](Trulic.Compiler.Lowering.TransitionPolicy.md#/functions/Plan/verify/1/row/1), `Trulic.Compiler.Lowering.TransitionPolicy.Plan` ["command replay needs an initial record, a seed or a creation step", row 2](Trulic.Compiler.Lowering.TransitionPolicy.md#/functions/Plan/verify/1/row/2), `Trulic.Compiler.Lowering.TransitionPolicy.Plan` ["command replay needs an initial record, a seed or a creation step", row 6](Trulic.Compiler.Lowering.TransitionPolicy.md#/functions/Plan/verify/1/row/6)
- `!field -> field` (occurrence 1) caught by `Trulic.Compiler.Lowering.TransitionPolicy.Plan` ["command replay needs an initial record, a seed or a creation step", row 2](Trulic.Compiler.Lowering.TransitionPolicy.md#/functions/Plan/verify/1/row/2), `Trulic.Compiler.Lowering.TransitionPolicy.Plan` ["command replay needs an initial record, a seed or a creation step", row 4](Trulic.Compiler.Lowering.TransitionPolicy.md#/functions/Plan/verify/1/row/4), `Trulic.Compiler.Lowering.TransitionPolicy.Plan` ["command replay needs an initial record, a seed or a creation step", row 6](Trulic.Compiler.Lowering.TransitionPolicy.md#/functions/Plan/verify/1/row/6)
- `!whole -> whole` (occurrence 1) caught by `Trulic.Compiler.Lowering.TransitionPolicy.Plan` ["command replay needs an initial record, a seed or a creation step", row 1](Trulic.Compiler.Lowering.TransitionPolicy.md#/functions/Plan/verify/1/row/1), `Trulic.Compiler.Lowering.TransitionPolicy.Plan` ["command replay needs an initial record, a seed or a creation step", row 2](Trulic.Compiler.Lowering.TransitionPolicy.md#/functions/Plan/verify/1/row/2), `Trulic.Compiler.Lowering.TransitionPolicy.Plan` ["command replay needs an initial record, a seed or a creation step", row 3](Trulic.Compiler.Lowering.TransitionPolicy.md#/functions/Plan/verify/1/row/3), `Trulic.Compiler.Lowering.TransitionPolicy.Plan` ["command replay needs an initial record, a seed or a creation step", row 4](Trulic.Compiler.Lowering.TransitionPolicy.md#/functions/Plan/verify/1/row/4), `Trulic.Compiler.Lowering.TransitionPolicy.Plan` ["command replay needs an initial record, a seed or a creation step", row 5](Trulic.Compiler.Lowering.TransitionPolicy.md#/functions/Plan/verify/1/row/5), `Trulic.Compiler.Lowering.TransitionPolicy.Plan` ["command replay needs an initial record, a seed or a creation step", row 6](Trulic.Compiler.Lowering.TransitionPolicy.md#/functions/Plan/verify/1/row/6), `Trulic.Compiler.Lowering.TransitionPolicy.Plan` ["command replay needs an initial record, a seed or a creation step", row 7](Trulic.Compiler.Lowering.TransitionPolicy.md#/functions/Plan/verify/1/row/7)
- `&& -> ||` (occurrence 3) caught by `Trulic.Compiler.Lowering.TransitionPolicy.Plan` ["command replay needs an initial record, a seed or a creation step", row 4](Trulic.Compiler.Lowering.TransitionPolicy.md#/functions/Plan/verify/1/row/4), `Trulic.Compiler.Lowering.TransitionPolicy.Plan` ["command replay needs an initial record, a seed or a creation step", row 5](Trulic.Compiler.Lowering.TransitionPolicy.md#/functions/Plan/verify/1/row/5), `Trulic.Compiler.Lowering.TransitionPolicy.Plan` ["command replay needs an initial record, a seed or a creation step", row 6](Trulic.Compiler.Lowering.TransitionPolicy.md#/functions/Plan/verify/1/row/6)
- `|| -> &&` (occurrence 1) caught by `Trulic.Compiler.Lowering.TransitionPolicy.Plan` ["command replay needs an initial record, a seed or a creation step", row 1](Trulic.Compiler.Lowering.TransitionPolicy.md#/functions/Plan/verify/1/row/1), `Trulic.Compiler.Lowering.TransitionPolicy.Plan` ["command replay needs an initial record, a seed or a creation step", row 2](Trulic.Compiler.Lowering.TransitionPolicy.md#/functions/Plan/verify/1/row/2), `Trulic.Compiler.Lowering.TransitionPolicy.Plan` ["command replay needs an initial record, a seed or a creation step", row 3](Trulic.Compiler.Lowering.TransitionPolicy.md#/functions/Plan/verify/1/row/3)
- `|| -> &&` (occurrence 2) caught by `Trulic.Compiler.Lowering.TransitionPolicy.Plan` ["command replay needs an initial record, a seed or a creation step", row 1](Trulic.Compiler.Lowering.TransitionPolicy.md#/functions/Plan/verify/1/row/1), `Trulic.Compiler.Lowering.TransitionPolicy.Plan` ["command replay needs an initial record, a seed or a creation step", row 2](Trulic.Compiler.Lowering.TransitionPolicy.md#/functions/Plan/verify/1/row/2)
- `&& -> ||` (occurrence 4) caught by `Trulic.Compiler.Lowering.TransitionPolicy.Plan` ["command replay needs an initial record, a seed or a creation step", row 4](Trulic.Compiler.Lowering.TransitionPolicy.md#/functions/Plan/verify/1/row/4), `Trulic.Compiler.Lowering.TransitionPolicy.Plan` ["command replay needs an initial record, a seed or a creation step", row 5](Trulic.Compiler.Lowering.TransitionPolicy.md#/functions/Plan/verify/1/row/5)
- `!field -> field` (occurrence 2) caught by `Trulic.Compiler.Lowering.TransitionPolicy.Plan` ["command replay needs an initial record, a seed or a creation step", row 3](Trulic.Compiler.Lowering.TransitionPolicy.md#/functions/Plan/verify/1/row/3), `Trulic.Compiler.Lowering.TransitionPolicy.Plan` ["command replay needs an initial record, a seed or a creation step", row 4](Trulic.Compiler.Lowering.TransitionPolicy.md#/functions/Plan/verify/1/row/4)
- `&& -> ||` (occurrence 5) caught by `Trulic.Compiler.Lowering.TransitionPolicy.Plan` ["command replay needs an initial record, a seed or a creation step", row 1](Trulic.Compiler.Lowering.TransitionPolicy.md#/functions/Plan/verify/1/row/1), `Trulic.Compiler.Lowering.TransitionPolicy.Plan` ["command replay needs an initial record, a seed or a creation step", row 3](Trulic.Compiler.Lowering.TransitionPolicy.md#/functions/Plan/verify/1/row/3), `Trulic.Compiler.Lowering.TransitionPolicy.Plan` ["command replay needs an initial record, a seed or a creation step", row 4](Trulic.Compiler.Lowering.TransitionPolicy.md#/functions/Plan/verify/1/row/4), `Trulic.Compiler.Lowering.TransitionPolicy.Plan` ["command replay needs an initial record, a seed or a creation step", row 5](Trulic.Compiler.Lowering.TransitionPolicy.md#/functions/Plan/verify/1/row/5), `Trulic.Compiler.Lowering.TransitionPolicy.Plan` ["command replay needs an initial record, a seed or a creation step", row 6](Trulic.Compiler.Lowering.TransitionPolicy.md#/functions/Plan/verify/1/row/6)
- `!generic -> generic` (occurrence 1) caught by `Trulic.Compiler.Lowering.TransitionPolicy.Plan` ["command replay needs an initial record, a seed or a creation step", row 2](Trulic.Compiler.Lowering.TransitionPolicy.md#/functions/Plan/verify/1/row/2), `Trulic.Compiler.Lowering.TransitionPolicy.Plan` ["command replay needs an initial record, a seed or a creation step", row 6](Trulic.Compiler.Lowering.TransitionPolicy.md#/functions/Plan/verify/1/row/6), `Trulic.Compiler.Lowering.TransitionPolicy.Plan` ["command replay needs an initial record, a seed or a creation step", row 7](Trulic.Compiler.Lowering.TransitionPolicy.md#/functions/Plan/verify/1/row/7)

## Verification work

- `Trulic.Compiler.Lowering.TransitionPolicy.GeneratesCommands` arguments · routine check · reached the input budget. Population 16 before admission. Distinct inputs 10 of 10, checked 10, excluded 0, lost 0. Evaluator calls 10. Evaluator only. Sources Example 5, Boundary 5, Draw 7. Independent draws 1. Generator 5, seed 42.
- `Trulic.Compiler.Lowering.TransitionPolicy.Plan` arguments · routine check · reached the input budget. Population 256 before admission. Distinct inputs 10 of 10, checked 10, excluded 0, lost 0. Evaluator calls 10. Evaluator only. Sources Example 7, Boundary 2, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Compiler.Lowering.TransitionPolicy.GeneratesInitial` arguments · routine check · checked the full admitted domain. Population 4 before admission. Distinct inputs 4 of 4, checked 4, excluded 0, lost 0. Evaluator calls 4. Evaluator only. Sources Example 3, Enumeration 2, Draw 1. Independent draws 1. Generator 5, seed 42.
- Exploration · questions 3, failures 0, unresolved 2.
- Inputs from the budget 24. Evaluator calls 24, emitted calls 0, reused observations 0.
- Engine agreements 0, shared defects 0, disagreements 0. Lost inputs 0.

Exploration does not prove a claim. Counts exclude fresh confirmation, reduction and draft comparisons. One input can have several sources.

<a id="/evidence"></a>

## Module evidence

**Evidence:** no branch outcomes to cover · CC 3

**Mutation:** 30 changes · 29 caught by examples · 1 proved equivalent

## Trust

No trust entries.

