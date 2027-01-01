# Module: Trulic.Compiler.Hir.OverloadPolicy

[Source file](../../src/Trulic.Compiler/Hir/OverloadPolicy.trulic)

_Project: `src/Trulic.Compiler`_

## Scenarios

- a closer input has a higher rank · `Rank` · verified
- conversion direction breaks a tie between implicit conversions · `Closer` · verified
- no worse on any input and better on one · `Prefer` · verified

**Evidence in this build** · source `ae7f33a8fe28`

- **Build:** passed
- **Examples:** 22 passed ([Rank](Trulic.Compiler.Hir.OverloadPolicy.md#/declarations/function/52616e6b) 5, [Closer](Trulic.Compiler.Hir.OverloadPolicy.md#/declarations/function/436c6f736572) 10, [Prefer](Trulic.Compiler.Hir.OverloadPolicy.md#/declarations/function/507265666572) 7)
- **Claims about all inputs:** none
- **Outcomes:** 11 of 11 with passing evidence (11 by examples: [Rank](Trulic.Compiler.Hir.OverloadPolicy.md#/declarations/function/52616e6b) 5, [Prefer](Trulic.Compiler.Hir.OverloadPolicy.md#/declarations/function/507265666572) 6)
- **Would we notice a change?** [22 changes](Trulic.Compiler.Hir.OverloadPolicy.md#/evidence) · 21 detected · 1 equivalent
- **Assumptions and limits:** none listed in the trust report

## Private

Only this module uses these declarations: another module cannot import them, and the host cannot call or name them.

<a id="/declarations/enum/496e707574466974"></a>

### `private enum InputFit`

A host call can supply an open slot, build a value with a cast, convert it implicitly or pass its exact type.

| Member | Value | Wire string |
|---|---|---|
| `NoFit` | 0 | `NoFit` |
| `Open` | 1 | `Open` |
| `Lands` | 2 | `Lands` |
| `Converts` | 3 | `Converts` |
| `Exact` | 4 | `Exact` |

<a id="/declarations/function/52616e6b"></a>

### `private pure Rank`(fit: [InputFit](Trulic.Compiler.Hir.OverloadPolicy.md#/declarations/enum/496e707574466974)): `Integer`

**Rule:** cases of `fit`

| case | result | shown by |
|---|---|---|
| `InputFit.NoFit` | `0` | ["a closer input has a higher rank", row 1](Trulic.Compiler.Hir.OverloadPolicy.md#/functions/Rank/verify/1/row/1) |
| `InputFit.Open` | `1` | ["conversion direction breaks a tie between implicit conversions", row 5](Trulic.Compiler.Hir.OverloadPolicy.md#/functions/Closer/verify/1/row/5), ["a closer input has a higher rank", row 2](Trulic.Compiler.Hir.OverloadPolicy.md#/functions/Rank/verify/1/row/2) |
| `InputFit.Lands` | `2` | ["conversion direction breaks a tie between implicit conversions", row 3](Trulic.Compiler.Hir.OverloadPolicy.md#/functions/Closer/verify/1/row/3), ["conversion direction breaks a tie between implicit conversions", row 4](Trulic.Compiler.Hir.OverloadPolicy.md#/functions/Closer/verify/1/row/4), ["a closer input has a higher rank", row 3](Trulic.Compiler.Hir.OverloadPolicy.md#/functions/Rank/verify/1/row/3) |
| `InputFit.Converts` | `3` | ["conversion direction breaks a tie between implicit conversions", row 1](Trulic.Compiler.Hir.OverloadPolicy.md#/functions/Closer/verify/1/row/1), ["conversion direction breaks a tie between implicit conversions", row 2](Trulic.Compiler.Hir.OverloadPolicy.md#/functions/Closer/verify/1/row/2), ["conversion direction breaks a tie between implicit conversions", row 3](Trulic.Compiler.Hir.OverloadPolicy.md#/functions/Closer/verify/1/row/3), ["conversion direction breaks a tie between implicit conversions", row 4](Trulic.Compiler.Hir.OverloadPolicy.md#/functions/Closer/verify/1/row/4), ["conversion direction breaks a tie between implicit conversions", row 6](Trulic.Compiler.Hir.OverloadPolicy.md#/functions/Closer/verify/1/row/6), ["conversion direction breaks a tie between implicit conversions", row 7](Trulic.Compiler.Hir.OverloadPolicy.md#/functions/Closer/verify/1/row/7), ["conversion direction breaks a tie between implicit conversions", row 8](Trulic.Compiler.Hir.OverloadPolicy.md#/functions/Closer/verify/1/row/8), ["conversion direction breaks a tie between implicit conversions", row 9](Trulic.Compiler.Hir.OverloadPolicy.md#/functions/Closer/verify/1/row/9), ["a closer input has a higher rank", row 4](Trulic.Compiler.Hir.OverloadPolicy.md#/functions/Rank/verify/1/row/4) |
| `InputFit.Exact` | `4` | ["conversion direction breaks a tie between implicit conversions", row 1](Trulic.Compiler.Hir.OverloadPolicy.md#/functions/Closer/verify/1/row/1), ["conversion direction breaks a tie between implicit conversions", row 10](Trulic.Compiler.Hir.OverloadPolicy.md#/functions/Closer/verify/1/row/10), ["conversion direction breaks a tie between implicit conversions", row 2](Trulic.Compiler.Hir.OverloadPolicy.md#/functions/Closer/verify/1/row/2), ["a closer input has a higher rank", row 5](Trulic.Compiler.Hir.OverloadPolicy.md#/functions/Rank/verify/1/row/5) |

**Called by Trulic functions:** [Trulic.Compiler.Hir.OverloadPolicy.Closer](Trulic.Compiler.Hir.OverloadPolicy.md#/declarations/function/436c6f736572)

**Verified behaviors:**

- **a closer input has a higher rank** _[verified]_ — listed examples checked
  - <a id="/functions/Rank/verify/1/row/1"></a>`InputFit.NoFit` == 0 _[verified]_ — returned `0`
  - <a id="/functions/Rank/verify/1/row/2"></a>`InputFit.Open` == 1 _[verified]_ — returned `1`
  - <a id="/functions/Rank/verify/1/row/3"></a>`InputFit.Lands` == 2 _[verified]_ — returned `2`
  - <a id="/functions/Rank/verify/1/row/4"></a>`InputFit.Converts` == 3 _[verified]_ — returned `3`
  - <a id="/functions/Rank/verify/1/row/5"></a>`InputFit.Exact` == 4 _[verified]_ — returned `4`

**Discovered limits**

Trulic found these limits in the current code. The author does not require them.

- Every result is at most 4.
- Every result is at least 0.

_Proven for every input that the rule accepts, and checked by running 1 input. This does not show that any input reaches 4 or 0._

**Evidence:** 5 outcomes · 5 by rows · CC 5

**Mutation:** No changes tested

<a id="/declarations/function/436c6f736572"></a>

### `private pure Closer`(left: [InputFit](Trulic.Compiler.Hir.OverloadPolicy.md#/declarations/enum/496e707574466974), right: [InputFit](Trulic.Compiler.Hir.OverloadPolicy.md#/declarations/enum/496e707574466974), forward: `Boolean`, backward: `Boolean`): `Boolean`

If both slots accept an implicit conversion, prefer the slot that converts to the other alone.

**Rule:** `Rank(left) > Rank(right) || left == InputFit.Converts && right == InputFit.Converts && forward && !backward`

**Calls:** [Trulic.Compiler.Hir.OverloadPolicy.Rank](Trulic.Compiler.Hir.OverloadPolicy.md#/declarations/function/52616e6b)

**Verified behaviors:**

- **conversion direction breaks a tie between implicit conversions** _[verified]_ — listed examples checked
  - <a id="/functions/Closer/verify/1/row/1"></a>`(left: InputFit.Exact, right: InputFit.Converts, forward: false, backward: false)` == true _[verified]_ — returned a value
  - <a id="/functions/Closer/verify/1/row/2"></a>`(left: InputFit.Converts, right: InputFit.Exact, forward: true, backward: false)` == false _[verified]_ — returned a value
  - <a id="/functions/Closer/verify/1/row/3"></a>`(left: InputFit.Lands, right: InputFit.Converts, forward: true, backward: false)` == false _[verified]_ — returned a value
  - <a id="/functions/Closer/verify/1/row/4"></a>`(left: InputFit.Converts, right: InputFit.Lands, forward: false, backward: false)` == true _[verified]_ — returned a value
  - <a id="/functions/Closer/verify/1/row/5"></a>`(left: InputFit.Open, right: InputFit.Open, forward: true, backward: false)` == false _[verified]_ — returned a value
  - <a id="/functions/Closer/verify/1/row/6"></a>`(left: InputFit.Converts, right: InputFit.Converts, forward: true, backward: false)` == true _[verified]_ — returned a value
  - <a id="/functions/Closer/verify/1/row/7"></a>`(left: InputFit.Converts, right: InputFit.Converts, forward: true, backward: true)` == false _[verified]_ — returned a value
  - <a id="/functions/Closer/verify/1/row/8"></a>`(left: InputFit.Converts, right: InputFit.Converts, forward: false, backward: true)` == false _[verified]_ — returned a value
  - <a id="/functions/Closer/verify/1/row/9"></a>`(left: InputFit.Converts, right: InputFit.Converts, forward: false, backward: false)` == false _[verified]_ — returned a value
  - <a id="/functions/Closer/verify/1/row/10"></a>`(left: InputFit.Exact, right: InputFit.Exact, forward: true, backward: false)` == false _[verified]_ — returned a value

**Evidence:** no branch outcomes to cover · CC 1

**Mutation:** 12 changes · 12 caught by examples

- `(left: InputFit, right: InputFit) -> (right: InputFit, left: InputFit)` (occurrence 1) caught by `Trulic.Compiler.Hir.OverloadPolicy.Closer` ["conversion direction breaks a tie between implicit conversions", row 1](Trulic.Compiler.Hir.OverloadPolicy.md#/functions/Closer/verify/1/row/1), `Trulic.Compiler.Hir.OverloadPolicy.Closer` ["conversion direction breaks a tie between implicit conversions", row 2](Trulic.Compiler.Hir.OverloadPolicy.md#/functions/Closer/verify/1/row/2), `Trulic.Compiler.Hir.OverloadPolicy.Closer` ["conversion direction breaks a tie between implicit conversions", row 3](Trulic.Compiler.Hir.OverloadPolicy.md#/functions/Closer/verify/1/row/3), `Trulic.Compiler.Hir.OverloadPolicy.Closer` ["conversion direction breaks a tie between implicit conversions", row 4](Trulic.Compiler.Hir.OverloadPolicy.md#/functions/Closer/verify/1/row/4)
- `(forward: Boolean, backward: Boolean) -> (backward: Boolean, forward: Boolean)` (occurrence 1) caught by `Trulic.Compiler.Hir.OverloadPolicy.Closer` ["conversion direction breaks a tie between implicit conversions", row 6](Trulic.Compiler.Hir.OverloadPolicy.md#/functions/Closer/verify/1/row/6), `Trulic.Compiler.Hir.OverloadPolicy.Closer` ["conversion direction breaks a tie between implicit conversions", row 8](Trulic.Compiler.Hir.OverloadPolicy.md#/functions/Closer/verify/1/row/8)
- `|| -> &&` (occurrence 1) caught by `Trulic.Compiler.Hir.OverloadPolicy.Closer` ["conversion direction breaks a tie between implicit conversions", row 1](Trulic.Compiler.Hir.OverloadPolicy.md#/functions/Closer/verify/1/row/1), `Trulic.Compiler.Hir.OverloadPolicy.Closer` ["conversion direction breaks a tie between implicit conversions", row 4](Trulic.Compiler.Hir.OverloadPolicy.md#/functions/Closer/verify/1/row/4), `Trulic.Compiler.Hir.OverloadPolicy.Closer` ["conversion direction breaks a tie between implicit conversions", row 6](Trulic.Compiler.Hir.OverloadPolicy.md#/functions/Closer/verify/1/row/6)
- `> -> >=` (occurrence 1) caught by `Trulic.Compiler.Hir.OverloadPolicy.Closer` ["conversion direction breaks a tie between implicit conversions", row 10](Trulic.Compiler.Hir.OverloadPolicy.md#/functions/Closer/verify/1/row/10), `Trulic.Compiler.Hir.OverloadPolicy.Closer` ["conversion direction breaks a tie between implicit conversions", row 5](Trulic.Compiler.Hir.OverloadPolicy.md#/functions/Closer/verify/1/row/5), `Trulic.Compiler.Hir.OverloadPolicy.Closer` ["conversion direction breaks a tie between implicit conversions", row 7](Trulic.Compiler.Hir.OverloadPolicy.md#/functions/Closer/verify/1/row/7), `Trulic.Compiler.Hir.OverloadPolicy.Closer` ["conversion direction breaks a tie between implicit conversions", row 8](Trulic.Compiler.Hir.OverloadPolicy.md#/functions/Closer/verify/1/row/8), `Trulic.Compiler.Hir.OverloadPolicy.Closer` ["conversion direction breaks a tie between implicit conversions", row 9](Trulic.Compiler.Hir.OverloadPolicy.md#/functions/Closer/verify/1/row/9)
- `&& -> ||` (occurrence 1) caught by `Trulic.Compiler.Hir.OverloadPolicy.Closer` ["conversion direction breaks a tie between implicit conversions", row 10](Trulic.Compiler.Hir.OverloadPolicy.md#/functions/Closer/verify/1/row/10), `Trulic.Compiler.Hir.OverloadPolicy.Closer` ["conversion direction breaks a tie between implicit conversions", row 2](Trulic.Compiler.Hir.OverloadPolicy.md#/functions/Closer/verify/1/row/2), `Trulic.Compiler.Hir.OverloadPolicy.Closer` ["conversion direction breaks a tie between implicit conversions", row 3](Trulic.Compiler.Hir.OverloadPolicy.md#/functions/Closer/verify/1/row/3), `Trulic.Compiler.Hir.OverloadPolicy.Closer` ["conversion direction breaks a tie between implicit conversions", row 5](Trulic.Compiler.Hir.OverloadPolicy.md#/functions/Closer/verify/1/row/5), `Trulic.Compiler.Hir.OverloadPolicy.Closer` ["conversion direction breaks a tie between implicit conversions", row 7](Trulic.Compiler.Hir.OverloadPolicy.md#/functions/Closer/verify/1/row/7), `Trulic.Compiler.Hir.OverloadPolicy.Closer` ["conversion direction breaks a tie between implicit conversions", row 9](Trulic.Compiler.Hir.OverloadPolicy.md#/functions/Closer/verify/1/row/9)
- `&& -> ||` (occurrence 2) caught by `Trulic.Compiler.Hir.OverloadPolicy.Closer` ["conversion direction breaks a tie between implicit conversions", row 10](Trulic.Compiler.Hir.OverloadPolicy.md#/functions/Closer/verify/1/row/10), `Trulic.Compiler.Hir.OverloadPolicy.Closer` ["conversion direction breaks a tie between implicit conversions", row 2](Trulic.Compiler.Hir.OverloadPolicy.md#/functions/Closer/verify/1/row/2), `Trulic.Compiler.Hir.OverloadPolicy.Closer` ["conversion direction breaks a tie between implicit conversions", row 3](Trulic.Compiler.Hir.OverloadPolicy.md#/functions/Closer/verify/1/row/3), `Trulic.Compiler.Hir.OverloadPolicy.Closer` ["conversion direction breaks a tie between implicit conversions", row 5](Trulic.Compiler.Hir.OverloadPolicy.md#/functions/Closer/verify/1/row/5), `Trulic.Compiler.Hir.OverloadPolicy.Closer` ["conversion direction breaks a tie between implicit conversions", row 9](Trulic.Compiler.Hir.OverloadPolicy.md#/functions/Closer/verify/1/row/9)
- `&& -> ||` (occurrence 3) caught by `Trulic.Compiler.Hir.OverloadPolicy.Closer` ["conversion direction breaks a tie between implicit conversions", row 2](Trulic.Compiler.Hir.OverloadPolicy.md#/functions/Closer/verify/1/row/2), `Trulic.Compiler.Hir.OverloadPolicy.Closer` ["conversion direction breaks a tie between implicit conversions", row 3](Trulic.Compiler.Hir.OverloadPolicy.md#/functions/Closer/verify/1/row/3)
- `== -> !=` (occurrence 1) caught by `Trulic.Compiler.Hir.OverloadPolicy.Closer` ["conversion direction breaks a tie between implicit conversions", row 3](Trulic.Compiler.Hir.OverloadPolicy.md#/functions/Closer/verify/1/row/3), `Trulic.Compiler.Hir.OverloadPolicy.Closer` ["conversion direction breaks a tie between implicit conversions", row 6](Trulic.Compiler.Hir.OverloadPolicy.md#/functions/Closer/verify/1/row/6)
- `InputFit.Converts -> InputFit.Exact` (occurrence 1) caught by `Trulic.Compiler.Hir.OverloadPolicy.Closer` ["conversion direction breaks a tie between implicit conversions", row 6](Trulic.Compiler.Hir.OverloadPolicy.md#/functions/Closer/verify/1/row/6)
- `== -> !=` (occurrence 2) caught by `Trulic.Compiler.Hir.OverloadPolicy.Closer` ["conversion direction breaks a tie between implicit conversions", row 2](Trulic.Compiler.Hir.OverloadPolicy.md#/functions/Closer/verify/1/row/2), `Trulic.Compiler.Hir.OverloadPolicy.Closer` ["conversion direction breaks a tie between implicit conversions", row 6](Trulic.Compiler.Hir.OverloadPolicy.md#/functions/Closer/verify/1/row/6)
- `InputFit.Converts -> InputFit.Exact` (occurrence 2) caught by `Trulic.Compiler.Hir.OverloadPolicy.Closer` ["conversion direction breaks a tie between implicit conversions", row 2](Trulic.Compiler.Hir.OverloadPolicy.md#/functions/Closer/verify/1/row/2), `Trulic.Compiler.Hir.OverloadPolicy.Closer` ["conversion direction breaks a tie between implicit conversions", row 6](Trulic.Compiler.Hir.OverloadPolicy.md#/functions/Closer/verify/1/row/6)
- `!backward -> backward` (occurrence 1) caught by `Trulic.Compiler.Hir.OverloadPolicy.Closer` ["conversion direction breaks a tie between implicit conversions", row 6](Trulic.Compiler.Hir.OverloadPolicy.md#/functions/Closer/verify/1/row/6), `Trulic.Compiler.Hir.OverloadPolicy.Closer` ["conversion direction breaks a tie between implicit conversions", row 7](Trulic.Compiler.Hir.OverloadPolicy.md#/functions/Closer/verify/1/row/7)

<a id="/declarations/function/507265666572"></a>

### `private pure Prefer`(closerLeft: `Boolean`, closerRight: `Boolean`, sameSlots: `Boolean`, writtenLeft: `Boolean`, writtenRight: `Boolean`): `Boolean`

A written parameter beats an inferred parameter only for identical slots with no closer input.

**Rule:** conditional

| when | result | shown by |
|---|---|---|
| `closerLeft \|\| closerRight` | `!closerRight` | ["no worse on any input and better on one", row 1](Trulic.Compiler.Hir.OverloadPolicy.md#/functions/Prefer/verify/1/row/1), ["no worse on any input and better on one", row 2](Trulic.Compiler.Hir.OverloadPolicy.md#/functions/Prefer/verify/1/row/2), ["no worse on any input and better on one", row 3](Trulic.Compiler.Hir.OverloadPolicy.md#/functions/Prefer/verify/1/row/3) |
| _otherwise_ | `sameSlots && writtenLeft && !writtenRight` | ["no worse on any input and better on one", row 4](Trulic.Compiler.Hir.OverloadPolicy.md#/functions/Prefer/verify/1/row/4), ["no worse on any input and better on one", row 5](Trulic.Compiler.Hir.OverloadPolicy.md#/functions/Prefer/verify/1/row/5), ["no worse on any input and better on one", row 6](Trulic.Compiler.Hir.OverloadPolicy.md#/functions/Prefer/verify/1/row/6), ["no worse on any input and better on one", row 7](Trulic.Compiler.Hir.OverloadPolicy.md#/functions/Prefer/verify/1/row/7) |

**Verified behaviors:**

- **no worse on any input and better on one** _[verified]_ — listed examples checked
  - <a id="/functions/Prefer/verify/1/row/1"></a>`(closerLeft: true, closerRight: false, sameSlots: false, writtenLeft: false, writtenRight: true)` == true _[verified]_ — returned a value
  - <a id="/functions/Prefer/verify/1/row/2"></a>`(closerLeft: true, closerRight: true, sameSlots: true, writtenLeft: true, writtenRight: false)` == false _[verified]_ — returned a value
  - <a id="/functions/Prefer/verify/1/row/3"></a>`(closerLeft: false, closerRight: true, sameSlots: true, writtenLeft: true, writtenRight: false)` == false _[verified]_ — returned a value
  - <a id="/functions/Prefer/verify/1/row/4"></a>`(closerLeft: false, closerRight: false, sameSlots: true, writtenLeft: true, writtenRight: false)` == true _[verified]_ — returned a value
  - <a id="/functions/Prefer/verify/1/row/5"></a>`(closerLeft: false, closerRight: false, sameSlots: true, writtenLeft: true, writtenRight: true)` == false _[verified]_ — returned a value
  - <a id="/functions/Prefer/verify/1/row/6"></a>`(closerLeft: false, closerRight: false, sameSlots: true, writtenLeft: false, writtenRight: false)` == false _[verified]_ — returned a value
  - <a id="/functions/Prefer/verify/1/row/7"></a>`(closerLeft: false, closerRight: false, sameSlots: false, writtenLeft: true, writtenRight: false)` == false _[verified]_ — returned a value

**Evidence:** 6 outcomes · 6 by rows · CC 3

**Mutation:** 10 changes · 9 caught by examples · 1 proved equivalent

- `(closerLeft: Boolean, closerRight: Boolean) -> (closerRight: Boolean, closerLeft: Boolean)` (occurrence 1) caught by `Trulic.Compiler.Hir.OverloadPolicy.Prefer` ["no worse on any input and better on one", row 1](Trulic.Compiler.Hir.OverloadPolicy.md#/functions/Prefer/verify/1/row/1), `Trulic.Compiler.Hir.OverloadPolicy.Prefer` ["no worse on any input and better on one", row 3](Trulic.Compiler.Hir.OverloadPolicy.md#/functions/Prefer/verify/1/row/3)
- `(closerRight: Boolean, sameSlots: Boolean) -> (sameSlots: Boolean, closerRight: Boolean)` (occurrence 1) caught by `Trulic.Compiler.Hir.OverloadPolicy.Prefer` ["no worse on any input and better on one", row 4](Trulic.Compiler.Hir.OverloadPolicy.md#/functions/Prefer/verify/1/row/4)
- `(writtenLeft: Boolean, writtenRight: Boolean) -> (writtenRight: Boolean, writtenLeft: Boolean)` (occurrence 1) caught by `Trulic.Compiler.Hir.OverloadPolicy.Prefer` ["no worse on any input and better on one", row 4](Trulic.Compiler.Hir.OverloadPolicy.md#/functions/Prefer/verify/1/row/4)
- `if (closerLeft || closerRight) { … } -> (removed)` (occurrence 1) caught by `Trulic.Compiler.Hir.OverloadPolicy.Prefer` ["no worse on any input and better on one", row 1](Trulic.Compiler.Hir.OverloadPolicy.md#/functions/Prefer/verify/1/row/1), `Trulic.Compiler.Hir.OverloadPolicy.Prefer` ["no worse on any input and better on one", row 2](Trulic.Compiler.Hir.OverloadPolicy.md#/functions/Prefer/verify/1/row/2), `Trulic.Compiler.Hir.OverloadPolicy.Prefer` ["no worse on any input and better on one", row 3](Trulic.Compiler.Hir.OverloadPolicy.md#/functions/Prefer/verify/1/row/3)
- `|| -> &&` (occurrence 1) caught by `Trulic.Compiler.Hir.OverloadPolicy.Prefer` ["no worse on any input and better on one", row 1](Trulic.Compiler.Hir.OverloadPolicy.md#/functions/Prefer/verify/1/row/1), `Trulic.Compiler.Hir.OverloadPolicy.Prefer` ["no worse on any input and better on one", row 3](Trulic.Compiler.Hir.OverloadPolicy.md#/functions/Prefer/verify/1/row/3)
- `!closerRight -> closerRight` (occurrence 1) caught by `Trulic.Compiler.Hir.OverloadPolicy.Prefer` ["no worse on any input and better on one", row 1](Trulic.Compiler.Hir.OverloadPolicy.md#/functions/Prefer/verify/1/row/1), `Trulic.Compiler.Hir.OverloadPolicy.Prefer` ["no worse on any input and better on one", row 2](Trulic.Compiler.Hir.OverloadPolicy.md#/functions/Prefer/verify/1/row/2), `Trulic.Compiler.Hir.OverloadPolicy.Prefer` ["no worse on any input and better on one", row 3](Trulic.Compiler.Hir.OverloadPolicy.md#/functions/Prefer/verify/1/row/3)
- `&& -> ||` (occurrence 1) caught by `Trulic.Compiler.Hir.OverloadPolicy.Prefer` ["no worse on any input and better on one", row 5](Trulic.Compiler.Hir.OverloadPolicy.md#/functions/Prefer/verify/1/row/5), `Trulic.Compiler.Hir.OverloadPolicy.Prefer` ["no worse on any input and better on one", row 6](Trulic.Compiler.Hir.OverloadPolicy.md#/functions/Prefer/verify/1/row/6), `Trulic.Compiler.Hir.OverloadPolicy.Prefer` ["no worse on any input and better on one", row 7](Trulic.Compiler.Hir.OverloadPolicy.md#/functions/Prefer/verify/1/row/7)
- `&& -> ||` (occurrence 2) caught by `Trulic.Compiler.Hir.OverloadPolicy.Prefer` ["no worse on any input and better on one", row 6](Trulic.Compiler.Hir.OverloadPolicy.md#/functions/Prefer/verify/1/row/6), `Trulic.Compiler.Hir.OverloadPolicy.Prefer` ["no worse on any input and better on one", row 7](Trulic.Compiler.Hir.OverloadPolicy.md#/functions/Prefer/verify/1/row/7)
- `!writtenRight -> writtenRight` (occurrence 1) caught by `Trulic.Compiler.Hir.OverloadPolicy.Prefer` ["no worse on any input and better on one", row 4](Trulic.Compiler.Hir.OverloadPolicy.md#/functions/Prefer/verify/1/row/4), `Trulic.Compiler.Hir.OverloadPolicy.Prefer` ["no worse on any input and better on one", row 5](Trulic.Compiler.Hir.OverloadPolicy.md#/functions/Prefer/verify/1/row/5)

## Verification work

- `Trulic.Compiler.Hir.OverloadPolicy.Closer` arguments · routine check · reached the input budget. Population 100 before admission. Distinct inputs 10 of 10, checked 10, excluded 0, lost 0. Evaluator calls 10. Evaluator only. Sources Example 9, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Compiler.Hir.OverloadPolicy.Prefer` arguments · routine check · reached the input budget. Population 32 before admission. Distinct inputs 10 of 10, checked 10, excluded 0, lost 0. Evaluator calls 10. Evaluator only. Sources Example 7, Boundary 4, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Compiler.Hir.OverloadPolicy.Rank` arguments · routine check · checked the full admitted domain. Population 5 before admission. Distinct inputs 5 of 5, checked 5, excluded 0, lost 0. Evaluator calls 5. Evaluator only. Sources Example 5, Trace 1, Draw 1. Independent draws 1. Generator 5, seed 42.
- Exploration · questions 3, failures 0, unresolved 2.
- Inputs from the budget 25. Evaluator calls 25, emitted calls 0, reused observations 0.
- Engine agreements 0, shared defects 0, disagreements 0. Lost inputs 0.

Exploration does not prove a claim. Counts exclude fresh confirmation, reduction and draft comparisons. One input can have several sources.

<a id="/evidence"></a>

## Module evidence

**Evidence:** 11 outcomes · 11 by rows · CC 9

**Mutation:** 22 changes · 21 caught by examples · 1 proved equivalent

## Trust

No trust entries.

