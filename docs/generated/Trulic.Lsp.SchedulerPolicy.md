# Module: Trulic.Lsp.SchedulerPolicy

[Source file](../../src/Trulic.Lsp/SchedulerPolicy.trulic)

_Project: `src/Trulic.Lsp`_

## Scenarios

- an edit invalidates only the affected work · `NeedsCheck` · verified
- an implementation path changes · `RefreshRow` · verified
- refresh diagnostics once · `RunInstant` · verified
- cancelled siblings · `Salvage` · verified
- a stopped run keeps its answers · `OnStop` · verified

**Evidence in this build** · source `ce2af32e5d02`

- **Build:** passed
- **Examples:** 27 passed ([NeedsCheck](Trulic.Lsp.SchedulerPolicy.md#/declarations/function/4e65656473436865636b) 7, [RefreshRow](Trulic.Lsp.SchedulerPolicy.md#/declarations/function/52656672657368526f77) 4, [RunInstant](Trulic.Lsp.SchedulerPolicy.md#/declarations/function/52756e496e7374616e74) 4, [Salvage](Trulic.Lsp.SchedulerPolicy.md#/declarations/function/53616c76616765) 4, [OnStop](Trulic.Lsp.SchedulerPolicy.md#/declarations/function/4f6e53746f70) 8)
- **Claims about all inputs:** none
- **Outcomes:** 5 of 5 with passing evidence (5 by examples: [OnStop](Trulic.Lsp.SchedulerPolicy.md#/declarations/function/4f6e53746f70) 5)
- **Would we notice a change?** [30 changes](Trulic.Lsp.SchedulerPolicy.md#/evidence) · 25 detected · 5 equivalent
- **Assumptions and limits:** none listed in the trust report

## Private

Only this module uses these declarations: another module cannot import them, and the host cannot call or name them.

<a id="/declarations/enum/576f726b"></a>

### `private enum Work`

| Member | Value | Wire string |
|---|---|---|
| `Verify` | 0 | `Verify` |
| `Forall` | 1 | `Forall` |
| `ModuleVc` | 2 | `ModuleVc` |
| `DeadOutcomes` | 3 | `DeadOutcomes` |

<a id="/declarations/enum/5265636f76657279"></a>

### `private enum Recovery`

| Member | Value | Wire string |
|---|---|---|
| `Complete` | 0 | `Complete` |
| `RetryRow` | 1 | `RetryRow` |
| `RetryProof` | 2 | `RetryProof` |
| `RetryDeadOutcomes` | 3 | `RetryDeadOutcomes` |

<a id="/declarations/function/4e65656473436865636b"></a>

### `private pure NeedsCheck`(affected: `Boolean`, sameEntry: `Boolean`, refreshFailures: `Boolean`, row: `Boolean`, failedTarget: `Boolean`, stopped: `Boolean`): `Boolean`

A change can move a failure's location without changing its logic.

**Rule:** `affected || !sameEntry || refreshFailures && row && failedTarget || stopped`

**Verified behaviors:**

- **an edit invalidates only the affected work** _[verified]_ — listed examples checked
  - <a id="/functions/NeedsCheck/verify/1/row/1"></a>`(affected: false, sameEntry: true, refreshFailures: false, row: true, failedTarget: true, stopped: false)` == false _[verified]_ — returned a value
  - <a id="/functions/NeedsCheck/verify/1/row/2"></a>`(affected: true, sameEntry: true, refreshFailures: false, row: false, failedTarget: false, stopped: false)` == true _[verified]_ — returned a value
  - <a id="/functions/NeedsCheck/verify/1/row/3"></a>`(affected: false, sameEntry: false, refreshFailures: false, row: false, failedTarget: false, stopped: false)` == true _[verified]_ — returned a value
  - <a id="/functions/NeedsCheck/verify/1/row/4"></a>`(affected: false, sameEntry: true, refreshFailures: true, row: true, failedTarget: true, stopped: false)` == true _[verified]_ — returned a value
  - <a id="/functions/NeedsCheck/verify/1/row/5"></a>`(affected: false, sameEntry: true, refreshFailures: true, row: false, failedTarget: true, stopped: false)` == false _[verified]_ — returned a value
  - <a id="/functions/NeedsCheck/verify/1/row/6"></a>`(affected: false, sameEntry: true, refreshFailures: true, row: true, failedTarget: false, stopped: false)` == false _[verified]_ — returned a value
  - <a id="/functions/NeedsCheck/verify/1/row/7"></a>`(affected: false, sameEntry: true, refreshFailures: false, row: true, failedTarget: false, stopped: true)` == true _[verified]_ — returned a value

**Evidence:** no branch outcomes to cover · CC 1

**Mutation:** 11 changes · 9 caught by examples · 2 proved equivalent

- `(affected: Boolean, sameEntry: Boolean) -> (sameEntry: Boolean, affected: Boolean)` (occurrence 1) caught by `Trulic.Lsp.SchedulerPolicy.NeedsCheck` ["an edit invalidates only the affected work", row 1](Trulic.Lsp.SchedulerPolicy.md#/functions/NeedsCheck/verify/1/row/1), `Trulic.Lsp.SchedulerPolicy.NeedsCheck` ["an edit invalidates only the affected work", row 5](Trulic.Lsp.SchedulerPolicy.md#/functions/NeedsCheck/verify/1/row/5), `Trulic.Lsp.SchedulerPolicy.NeedsCheck` ["an edit invalidates only the affected work", row 6](Trulic.Lsp.SchedulerPolicy.md#/functions/NeedsCheck/verify/1/row/6)
- `(sameEntry: Boolean, refreshFailures: Boolean) -> (refreshFailures: Boolean, sameEntry: Boolean)` (occurrence 1) caught by `Trulic.Lsp.SchedulerPolicy.NeedsCheck` ["an edit invalidates only the affected work", row 1](Trulic.Lsp.SchedulerPolicy.md#/functions/NeedsCheck/verify/1/row/1)
- `(failedTarget: Boolean, stopped: Boolean) -> (stopped: Boolean, failedTarget: Boolean)` (occurrence 1) caught by `Trulic.Lsp.SchedulerPolicy.NeedsCheck` ["an edit invalidates only the affected work", row 1](Trulic.Lsp.SchedulerPolicy.md#/functions/NeedsCheck/verify/1/row/1), `Trulic.Lsp.SchedulerPolicy.NeedsCheck` ["an edit invalidates only the affected work", row 5](Trulic.Lsp.SchedulerPolicy.md#/functions/NeedsCheck/verify/1/row/5), `Trulic.Lsp.SchedulerPolicy.NeedsCheck` ["an edit invalidates only the affected work", row 7](Trulic.Lsp.SchedulerPolicy.md#/functions/NeedsCheck/verify/1/row/7)
- `|| -> &&` (occurrence 1) caught by `Trulic.Lsp.SchedulerPolicy.NeedsCheck` ["an edit invalidates only the affected work", row 2](Trulic.Lsp.SchedulerPolicy.md#/functions/NeedsCheck/verify/1/row/2), `Trulic.Lsp.SchedulerPolicy.NeedsCheck` ["an edit invalidates only the affected work", row 3](Trulic.Lsp.SchedulerPolicy.md#/functions/NeedsCheck/verify/1/row/3), `Trulic.Lsp.SchedulerPolicy.NeedsCheck` ["an edit invalidates only the affected work", row 4](Trulic.Lsp.SchedulerPolicy.md#/functions/NeedsCheck/verify/1/row/4), `Trulic.Lsp.SchedulerPolicy.NeedsCheck` ["an edit invalidates only the affected work", row 7](Trulic.Lsp.SchedulerPolicy.md#/functions/NeedsCheck/verify/1/row/7)
- `|| -> &&` (occurrence 2) caught by `Trulic.Lsp.SchedulerPolicy.NeedsCheck` ["an edit invalidates only the affected work", row 2](Trulic.Lsp.SchedulerPolicy.md#/functions/NeedsCheck/verify/1/row/2), `Trulic.Lsp.SchedulerPolicy.NeedsCheck` ["an edit invalidates only the affected work", row 3](Trulic.Lsp.SchedulerPolicy.md#/functions/NeedsCheck/verify/1/row/3), `Trulic.Lsp.SchedulerPolicy.NeedsCheck` ["an edit invalidates only the affected work", row 4](Trulic.Lsp.SchedulerPolicy.md#/functions/NeedsCheck/verify/1/row/4)
- `|| -> &&` (occurrence 3) caught by `Trulic.Lsp.SchedulerPolicy.NeedsCheck` ["an edit invalidates only the affected work", row 2](Trulic.Lsp.SchedulerPolicy.md#/functions/NeedsCheck/verify/1/row/2), `Trulic.Lsp.SchedulerPolicy.NeedsCheck` ["an edit invalidates only the affected work", row 3](Trulic.Lsp.SchedulerPolicy.md#/functions/NeedsCheck/verify/1/row/3)
- `!sameEntry -> sameEntry` (occurrence 1) caught by `Trulic.Lsp.SchedulerPolicy.NeedsCheck` ["an edit invalidates only the affected work", row 1](Trulic.Lsp.SchedulerPolicy.md#/functions/NeedsCheck/verify/1/row/1), `Trulic.Lsp.SchedulerPolicy.NeedsCheck` ["an edit invalidates only the affected work", row 3](Trulic.Lsp.SchedulerPolicy.md#/functions/NeedsCheck/verify/1/row/3), `Trulic.Lsp.SchedulerPolicy.NeedsCheck` ["an edit invalidates only the affected work", row 5](Trulic.Lsp.SchedulerPolicy.md#/functions/NeedsCheck/verify/1/row/5), `Trulic.Lsp.SchedulerPolicy.NeedsCheck` ["an edit invalidates only the affected work", row 6](Trulic.Lsp.SchedulerPolicy.md#/functions/NeedsCheck/verify/1/row/6)
- `&& -> ||` (occurrence 1) caught by `Trulic.Lsp.SchedulerPolicy.NeedsCheck` ["an edit invalidates only the affected work", row 1](Trulic.Lsp.SchedulerPolicy.md#/functions/NeedsCheck/verify/1/row/1), `Trulic.Lsp.SchedulerPolicy.NeedsCheck` ["an edit invalidates only the affected work", row 5](Trulic.Lsp.SchedulerPolicy.md#/functions/NeedsCheck/verify/1/row/5), `Trulic.Lsp.SchedulerPolicy.NeedsCheck` ["an edit invalidates only the affected work", row 6](Trulic.Lsp.SchedulerPolicy.md#/functions/NeedsCheck/verify/1/row/6)
- `&& -> ||` (occurrence 2) caught by `Trulic.Lsp.SchedulerPolicy.NeedsCheck` ["an edit invalidates only the affected work", row 1](Trulic.Lsp.SchedulerPolicy.md#/functions/NeedsCheck/verify/1/row/1), `Trulic.Lsp.SchedulerPolicy.NeedsCheck` ["an edit invalidates only the affected work", row 5](Trulic.Lsp.SchedulerPolicy.md#/functions/NeedsCheck/verify/1/row/5)

<a id="/declarations/function/52656672657368526f77"></a>

### `private pure RefreshRow`(pathsChanged: `Boolean`, row: `Boolean`, instant: `Boolean`): `Boolean`

After an implementation path changes, also run the unchanged instant rows.

**Rule:** `pathsChanged && row && instant`

**Verified behaviors:**

- **an implementation path changes** _[verified]_ — listed examples checked
  - `(pathsChanged: true, row: true, instant: true)` == true _[verified]_ — returned a value
  - <a id="/functions/RefreshRow/verify/1/row/2"></a>`(pathsChanged: false, row: true, instant: true)` == false _[verified]_ — returned a value
  - <a id="/functions/RefreshRow/verify/1/row/3"></a>`(pathsChanged: true, row: false, instant: true)` == false _[verified]_ — returned a value
  - <a id="/functions/RefreshRow/verify/1/row/4"></a>`(pathsChanged: true, row: true, instant: false)` == false _[verified]_ — returned a value

**Evidence:** no branch outcomes to cover · CC 1

**Mutation:** 4 changes · 2 caught by examples · 2 proved equivalent

- `&& -> ||` (occurrence 1) caught by `Trulic.Lsp.SchedulerPolicy.RefreshRow` ["an implementation path changes", row 2](Trulic.Lsp.SchedulerPolicy.md#/functions/RefreshRow/verify/1/row/2), `Trulic.Lsp.SchedulerPolicy.RefreshRow` ["an implementation path changes", row 3](Trulic.Lsp.SchedulerPolicy.md#/functions/RefreshRow/verify/1/row/3), `Trulic.Lsp.SchedulerPolicy.RefreshRow` ["an implementation path changes", row 4](Trulic.Lsp.SchedulerPolicy.md#/functions/RefreshRow/verify/1/row/4)
- `&& -> ||` (occurrence 2) caught by `Trulic.Lsp.SchedulerPolicy.RefreshRow` ["an implementation path changes", row 2](Trulic.Lsp.SchedulerPolicy.md#/functions/RefreshRow/verify/1/row/2), `Trulic.Lsp.SchedulerPolicy.RefreshRow` ["an implementation path changes", row 3](Trulic.Lsp.SchedulerPolicy.md#/functions/RefreshRow/verify/1/row/3)

<a id="/declarations/function/52756e496e7374616e74"></a>

### `private pure RunInstant`(hasRows: `Boolean`, refreshDiagnostics: `Boolean`, hasAsync: `Boolean`): `Boolean`

An empty run refreshes host diagnostics when no other work will run.

**Rule:** `hasRows || refreshDiagnostics && !hasAsync`

**Verified behaviors:**

- **refresh diagnostics once** _[verified]_ — listed examples checked
  - <a id="/functions/RunInstant/verify/1/row/1"></a>`(hasRows: true, refreshDiagnostics: false, hasAsync: true)` == true _[verified]_ — returned a value
  - <a id="/functions/RunInstant/verify/1/row/2"></a>`(hasRows: false, refreshDiagnostics: true, hasAsync: false)` == true _[verified]_ — returned a value
  - <a id="/functions/RunInstant/verify/1/row/3"></a>`(hasRows: false, refreshDiagnostics: true, hasAsync: true)` == false _[verified]_ — returned a value
  - <a id="/functions/RunInstant/verify/1/row/4"></a>`(hasRows: false, refreshDiagnostics: false, hasAsync: false)` == false _[verified]_ — returned a value

**Evidence:** no branch outcomes to cover · CC 1

**Mutation:** 5 changes · 5 caught by examples

- `(hasRows: Boolean, refreshDiagnostics: Boolean) -> (refreshDiagnostics: Boolean, hasRows: Boolean)` (occurrence 1) caught by `Trulic.Lsp.SchedulerPolicy.RunInstant` ["refresh diagnostics once", row 1](Trulic.Lsp.SchedulerPolicy.md#/functions/RunInstant/verify/1/row/1), `Trulic.Lsp.SchedulerPolicy.RunInstant` ["refresh diagnostics once", row 3](Trulic.Lsp.SchedulerPolicy.md#/functions/RunInstant/verify/1/row/3)
- `(refreshDiagnostics: Boolean, hasAsync: Boolean) -> (hasAsync: Boolean, refreshDiagnostics: Boolean)` (occurrence 1) caught by `Trulic.Lsp.SchedulerPolicy.RunInstant` ["refresh diagnostics once", row 2](Trulic.Lsp.SchedulerPolicy.md#/functions/RunInstant/verify/1/row/2)
- `|| -> &&` (occurrence 1) caught by `Trulic.Lsp.SchedulerPolicy.RunInstant` ["refresh diagnostics once", row 1](Trulic.Lsp.SchedulerPolicy.md#/functions/RunInstant/verify/1/row/1), `Trulic.Lsp.SchedulerPolicy.RunInstant` ["refresh diagnostics once", row 2](Trulic.Lsp.SchedulerPolicy.md#/functions/RunInstant/verify/1/row/2)
- `&& -> ||` (occurrence 1) caught by `Trulic.Lsp.SchedulerPolicy.RunInstant` ["refresh diagnostics once", row 3](Trulic.Lsp.SchedulerPolicy.md#/functions/RunInstant/verify/1/row/3), `Trulic.Lsp.SchedulerPolicy.RunInstant` ["refresh diagnostics once", row 4](Trulic.Lsp.SchedulerPolicy.md#/functions/RunInstant/verify/1/row/4)
- `!hasAsync -> hasAsync` (occurrence 1) caught by `Trulic.Lsp.SchedulerPolicy.RunInstant` ["refresh diagnostics once", row 2](Trulic.Lsp.SchedulerPolicy.md#/functions/RunInstant/verify/1/row/2), `Trulic.Lsp.SchedulerPolicy.RunInstant` ["refresh diagnostics once", row 3](Trulic.Lsp.SchedulerPolicy.md#/functions/RunInstant/verify/1/row/3)

<a id="/declarations/function/53616c76616765"></a>

### `private pure Salvage`(affected: `Boolean`, scheduled: `Boolean`): `Boolean`

Restart cancelled work only if the edit has no replacement for it.

**Rule:** `!affected && !scheduled`

**Verified behaviors:**

- **cancelled siblings** _[verified]_ — listed examples checked
  - <a id="/functions/Salvage/verify/1/row/1"></a>`(affected: false, scheduled: false)` == true _[verified]_ — returned a value
  - <a id="/functions/Salvage/verify/1/row/2"></a>`(affected: true, scheduled: false)` == false _[verified]_ — returned a value
  - <a id="/functions/Salvage/verify/1/row/3"></a>`(affected: false, scheduled: true)` == false _[verified]_ — returned a value
  - `(affected: true, scheduled: true)` == false _[verified]_ — returned a value

**Evidence:** no branch outcomes to cover · CC 1

**Mutation:** 4 changes · 3 caught by examples · 1 proved equivalent

- `&& -> ||` (occurrence 1) caught by `Trulic.Lsp.SchedulerPolicy.Salvage` ["cancelled siblings", row 2](Trulic.Lsp.SchedulerPolicy.md#/functions/Salvage/verify/1/row/2), `Trulic.Lsp.SchedulerPolicy.Salvage` ["cancelled siblings", row 3](Trulic.Lsp.SchedulerPolicy.md#/functions/Salvage/verify/1/row/3)
- `!affected -> affected` (occurrence 1) caught by `Trulic.Lsp.SchedulerPolicy.Salvage` ["cancelled siblings", row 1](Trulic.Lsp.SchedulerPolicy.md#/functions/Salvage/verify/1/row/1), `Trulic.Lsp.SchedulerPolicy.Salvage` ["cancelled siblings", row 2](Trulic.Lsp.SchedulerPolicy.md#/functions/Salvage/verify/1/row/2)
- `!scheduled -> scheduled` (occurrence 1) caught by `Trulic.Lsp.SchedulerPolicy.Salvage` ["cancelled siblings", row 1](Trulic.Lsp.SchedulerPolicy.md#/functions/Salvage/verify/1/row/1), `Trulic.Lsp.SchedulerPolicy.Salvage` ["cancelled siblings", row 3](Trulic.Lsp.SchedulerPolicy.md#/functions/Salvage/verify/1/row/3)

<a id="/declarations/function/4f6e53746f70"></a>

### `private pure OnStop`(work: [Work](Trulic.Lsp.SchedulerPolicy.md#/declarations/enum/576f726b), answered: `Boolean`): [Recovery](Trulic.Lsp.SchedulerPolicy.md#/declarations/enum/5265636f76657279)

Dead outcomes have no result to display. Withdraw a stopped proof
before the next attempt. An unanswered row runs on the next edit.

**Rule:** decision table

| `work` | `answered` | result | shown by |
|---|---|---|---|
| `DeadOutcomes` | `_` | `Recovery.RetryDeadOutcomes` | ["a stopped run keeps its answers", row 1](Trulic.Lsp.SchedulerPolicy.md#/functions/OnStop/verify/1/row/1), ["a stopped run keeps its answers", row 2](Trulic.Lsp.SchedulerPolicy.md#/functions/OnStop/verify/1/row/2) |
| `_` | `true` | `Recovery.Complete` | ["a stopped run keeps its answers", row 3](Trulic.Lsp.SchedulerPolicy.md#/functions/OnStop/verify/1/row/3), ["a stopped run keeps its answers", row 5](Trulic.Lsp.SchedulerPolicy.md#/functions/OnStop/verify/1/row/5), ["a stopped run keeps its answers", row 7](Trulic.Lsp.SchedulerPolicy.md#/functions/OnStop/verify/1/row/7) |
| `Verify` | `false` | `Recovery.RetryRow` | ["a stopped run keeps its answers", row 4](Trulic.Lsp.SchedulerPolicy.md#/functions/OnStop/verify/1/row/4) |
| `Forall` | `false` | `Recovery.RetryProof` | ["a stopped run keeps its answers", row 6](Trulic.Lsp.SchedulerPolicy.md#/functions/OnStop/verify/1/row/6) |
| `ModuleVc` | `false` | `Recovery.RetryProof` | ["a stopped run keeps its answers", row 8](Trulic.Lsp.SchedulerPolicy.md#/functions/OnStop/verify/1/row/8) |

**Verified behaviors:**

- **a stopped run keeps its answers** _[verified]_ — listed examples checked
  - <a id="/functions/OnStop/verify/1/row/1"></a>`(Work.DeadOutcomes, true)` == Recovery.RetryDeadOutcomes _[verified]_ — returned a value
  - <a id="/functions/OnStop/verify/1/row/2"></a>`(Work.DeadOutcomes, false)` == Recovery.RetryDeadOutcomes _[verified]_ — returned a value
  - <a id="/functions/OnStop/verify/1/row/3"></a>`(Work.Verify, true)` == Recovery.Complete _[verified]_ — returned a value
  - <a id="/functions/OnStop/verify/1/row/4"></a>`(Work.Verify, false)` == Recovery.RetryRow _[verified]_ — returned a value
  - <a id="/functions/OnStop/verify/1/row/5"></a>`(Work.Forall, true)` == Recovery.Complete _[verified]_ — returned a value
  - <a id="/functions/OnStop/verify/1/row/6"></a>`(Work.Forall, false)` == Recovery.RetryProof _[verified]_ — returned a value
  - <a id="/functions/OnStop/verify/1/row/7"></a>`(Work.ModuleVc, true)` == Recovery.Complete _[verified]_ — returned a value
  - <a id="/functions/OnStop/verify/1/row/8"></a>`(Work.ModuleVc, false)` == Recovery.RetryProof _[verified]_ — returned a value

**Evidence:** 5 outcomes · 5 by rows · CC 5

**Mutation:** 6 changes · 6 caught by examples

- `(DeadOutcomes, _); (_, true) -> (_, true); (DeadOutcomes, _)` (occurrence 1) caught by `Trulic.Lsp.SchedulerPolicy.OnStop` ["a stopped run keeps its answers", row 1](Trulic.Lsp.SchedulerPolicy.md#/functions/OnStop/verify/1/row/1)
- `Recovery.RetryDeadOutcomes -> Recovery.Complete` (occurrence 1) caught by `Trulic.Lsp.SchedulerPolicy.OnStop` ["a stopped run keeps its answers", row 1](Trulic.Lsp.SchedulerPolicy.md#/functions/OnStop/verify/1/row/1), `Trulic.Lsp.SchedulerPolicy.OnStop` ["a stopped run keeps its answers", row 2](Trulic.Lsp.SchedulerPolicy.md#/functions/OnStop/verify/1/row/2)
- `Recovery.Complete -> Recovery.RetryRow` (occurrence 1) caught by `Trulic.Lsp.SchedulerPolicy.OnStop` ["a stopped run keeps its answers", row 3](Trulic.Lsp.SchedulerPolicy.md#/functions/OnStop/verify/1/row/3), `Trulic.Lsp.SchedulerPolicy.OnStop` ["a stopped run keeps its answers", row 5](Trulic.Lsp.SchedulerPolicy.md#/functions/OnStop/verify/1/row/5), `Trulic.Lsp.SchedulerPolicy.OnStop` ["a stopped run keeps its answers", row 7](Trulic.Lsp.SchedulerPolicy.md#/functions/OnStop/verify/1/row/7)
- `Recovery.RetryRow -> Recovery.RetryProof` (occurrence 1) caught by `Trulic.Lsp.SchedulerPolicy.OnStop` ["a stopped run keeps its answers", row 4](Trulic.Lsp.SchedulerPolicy.md#/functions/OnStop/verify/1/row/4)
- `Recovery.RetryProof -> Recovery.RetryDeadOutcomes` (occurrence 1) caught by `Trulic.Lsp.SchedulerPolicy.OnStop` ["a stopped run keeps its answers", row 6](Trulic.Lsp.SchedulerPolicy.md#/functions/OnStop/verify/1/row/6)
- `Recovery.RetryProof -> Recovery.RetryDeadOutcomes` (occurrence 2) caught by `Trulic.Lsp.SchedulerPolicy.OnStop` ["a stopped run keeps its answers", row 8](Trulic.Lsp.SchedulerPolicy.md#/functions/OnStop/verify/1/row/8)

## Verification work

- `Trulic.Lsp.SchedulerPolicy.NeedsCheck` arguments · routine check · checked the full admitted domain. Population 64 before admission. Distinct inputs 64 of 64, checked 64, excluded 0, lost 0. Evaluator calls 64. Evaluator only. Sources Example 7, Enumeration 64, Draw 6. Independent draws 6. Generator 5, seed 42.
- `Trulic.Lsp.SchedulerPolicy.RefreshRow` arguments · routine check · checked the full admitted domain. Population 8 before admission. Distinct inputs 8 of 8, checked 8, excluded 0, lost 0. Evaluator calls 8. Evaluator only. Sources Example 4, Enumeration 5, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Lsp.SchedulerPolicy.RunInstant` arguments · routine check · checked the full admitted domain. Population 8 before admission. Distinct inputs 8 of 8, checked 8, excluded 0, lost 0. Evaluator calls 8. Evaluator only. Sources Example 4, Enumeration 8, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Lsp.SchedulerPolicy.Salvage` arguments · routine check · checked the full admitted domain. Population 4 before admission. Distinct inputs 4 of 4, checked 4, excluded 0, lost 0. Evaluator calls 4. Evaluator only. Sources Example 4, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Lsp.SchedulerPolicy.OnStop` arguments · routine check · checked the full admitted domain. Population 8 before admission. Distinct inputs 8 of 8, checked 8, excluded 0, lost 0. Evaluator calls 8. Evaluator only. Sources Example 8, Draw 1. Independent draws 1. Generator 5, seed 42.
- Exploration · questions 5, failures 0, unresolved 0.
- Inputs from the budget 92. Evaluator calls 92, emitted calls 0, reused observations 0.
- Engine agreements 0, shared defects 0, disagreements 0. Lost inputs 0.

Exploration does not prove a claim. Counts exclude fresh confirmation, reduction and draft comparisons. One input can have several sources.

<a id="/evidence"></a>

## Module evidence

**Evidence:** 5 outcomes · 5 by rows · CC 9

**Mutation:** 30 changes · 25 caught by examples · 5 proved equivalent

## Trust

No trust entries.

