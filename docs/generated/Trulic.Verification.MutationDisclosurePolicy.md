# Module: Trulic.Verification.MutationDisclosurePolicy

[Source file](../../src/Trulic.Verification/MutationDisclosurePolicy.trulic)

_Project: `src/Trulic.Verification`_

## Rationale

> Which mutation variant edits a generated doc page shows (ADR-0017, #406,
> #1392). An edit prints source: an operator, a rounding mode, a precision
> or parameter names; an expression with the values it writes; or the
> conditions and patterns that choose. An expression in a value position of a function whose
> return carries a redacting tag can state the returned value, so the page
> shows the placeholder. A condition and a rejection state no returned
> value. The C# adapter finds the edited node and its position in the
> declaration; this module decides. The mutation baseline keeps every edit
> as the run measured it.

## Scenarios

- Text per operator · `TextOf` · verified
- Shown unless it can state a protected result · `ShowsEdit` · verified
- inputs and field values · `HidesText` · verified
- only a row or a defect identifies a catching row · `ShowsCatchingRows` · verified
- a public row that passed · `ShowsReference` · verified

**Evidence in this build** · source `1e4f0e705935`

- **Build:** passed
- **Examples:** 47 passed ([TextOf](Trulic.Verification.MutationDisclosurePolicy.md#/declarations/function/546578744f66) 27, [ShowsEdit](Trulic.Verification.MutationDisclosurePolicy.md#/declarations/function/53686f777345646974) 6, [HidesText](Trulic.Verification.MutationDisclosurePolicy.md#/declarations/function/486964657354657874) 5, [ShowsCatchingRows](Trulic.Verification.MutationDisclosurePolicy.md#/declarations/function/53686f77734361746368696e67526f7773) 5, [ShowsReference](Trulic.Verification.MutationDisclosurePolicy.md#/declarations/function/53686f77735265666572656e6365) 4)
- **Claims about all inputs:** none
- **Outcomes:** 13 of 13 with passing evidence (13 by examples: [TextOf](Trulic.Verification.MutationDisclosurePolicy.md#/declarations/function/546578744f66) 11, [ShowsEdit](Trulic.Verification.MutationDisclosurePolicy.md#/declarations/function/53686f777345646974) 2)
- **Would we notice a change?** [29 changes](Trulic.Verification.MutationDisclosurePolicy.md#/evidence) · 27 detected · 2 equivalent
- **Assumptions and limits:** none listed in the trust report

## Functions

<a id="/declarations/function/546578744f66"></a>

### `pure TextOf`(op: [EditOperator](Trulic.Verification.MutationDisclosurePolicy.md#/declarations/union/456469744f70657261746f72), byIncrement: `Boolean`): [EditText](Trulic.Verification.MutationDisclosurePolicy.md#/declarations/union/4564697454657874)

What an edit of `op` prints. A rounding step prints its precision, or the
increment literal of a rounding `by` one.

**Rule:** decision table

| `op` | `byIncrement` | result | shown by |
|---|---|---|---|
| `RelationalSwap` | `_` | `EditText.Operator` | ["Text per operator", row 1](Trulic.Verification.MutationDisclosurePolicy.md#/functions/TextOf/verify/1/row/1) |
| `ArithmeticSwap` | `_` | `EditText.Operator` | ["Text per operator", row 2](Trulic.Verification.MutationDisclosurePolicy.md#/functions/TextOf/verify/1/row/2) |
| `BooleanConnectiveSwap` | `_` | `EditText.Operator` | ["Text per operator", row 3](Trulic.Verification.MutationDisclosurePolicy.md#/functions/TextOf/verify/1/row/3) |
| `RoundingModeFlip` | `_` | `EditText.Operator` | ["Text per operator", row 5](Trulic.Verification.MutationDisclosurePolicy.md#/functions/TextOf/verify/1/row/5) |
| `ParameterTransposition` | `_` | `EditText.Operator` | ["Text per operator", row 17](Trulic.Verification.MutationDisclosurePolicy.md#/functions/TextOf/verify/1/row/17) |
| `RoundingDigitStep` | `false` | `EditText.Operator` | ["Text per operator", row 18](Trulic.Verification.MutationDisclosurePolicy.md#/functions/TextOf/verify/1/row/18) |
| `GuardDeletion` | `_` | `EditText.Guard` | ["Text per operator", row 21](Trulic.Verification.MutationDisclosurePolicy.md#/functions/TextOf/verify/1/row/21) |
| `ConditionNegation` | `_` | `EditText.Guard` | ["Text per operator", row 23](Trulic.Verification.MutationDisclosurePolicy.md#/functions/TextOf/verify/1/row/23) |
| `ArmReorder` | `_` | `EditText.Guard` | ["Text per operator", row 24](Trulic.Verification.MutationDisclosurePolicy.md#/functions/TextOf/verify/1/row/24) |
| `CheckReorder` | `_` | `EditText.Guard` | ["Text per operator", row 25](Trulic.Verification.MutationDisclosurePolicy.md#/functions/TextOf/verify/1/row/25) |
| `_` | `_` | `EditText.Expression` | ["Text per operator", row 10](Trulic.Verification.MutationDisclosurePolicy.md#/functions/TextOf/verify/1/row/10), ["Text per operator", row 11](Trulic.Verification.MutationDisclosurePolicy.md#/functions/TextOf/verify/1/row/11), ["Text per operator", row 12](Trulic.Verification.MutationDisclosurePolicy.md#/functions/TextOf/verify/1/row/12), ["Text per operator", row 13](Trulic.Verification.MutationDisclosurePolicy.md#/functions/TextOf/verify/1/row/13), ["Text per operator", row 14](Trulic.Verification.MutationDisclosurePolicy.md#/functions/TextOf/verify/1/row/14), ["Text per operator", row 15](Trulic.Verification.MutationDisclosurePolicy.md#/functions/TextOf/verify/1/row/15), ["Text per operator", row 16](Trulic.Verification.MutationDisclosurePolicy.md#/functions/TextOf/verify/1/row/16), ["Text per operator", row 19](Trulic.Verification.MutationDisclosurePolicy.md#/functions/TextOf/verify/1/row/19), ["Text per operator", row 20](Trulic.Verification.MutationDisclosurePolicy.md#/functions/TextOf/verify/1/row/20), ["Text per operator", row 22](Trulic.Verification.MutationDisclosurePolicy.md#/functions/TextOf/verify/1/row/22), ["Text per operator", row 26](Trulic.Verification.MutationDisclosurePolicy.md#/functions/TextOf/verify/1/row/26), ["Text per operator", row 27](Trulic.Verification.MutationDisclosurePolicy.md#/functions/TextOf/verify/1/row/27), ["Text per operator", row 4](Trulic.Verification.MutationDisclosurePolicy.md#/functions/TextOf/verify/1/row/4), ["Text per operator", row 6](Trulic.Verification.MutationDisclosurePolicy.md#/functions/TextOf/verify/1/row/6), ["Text per operator", row 7](Trulic.Verification.MutationDisclosurePolicy.md#/functions/TextOf/verify/1/row/7), ["Text per operator", row 8](Trulic.Verification.MutationDisclosurePolicy.md#/functions/TextOf/verify/1/row/8), ["Text per operator", row 9](Trulic.Verification.MutationDisclosurePolicy.md#/functions/TextOf/verify/1/row/9) |

**Verified behaviors:**

- **Text per operator** _[verified]_ — listed examples checked
  - <a id="/functions/TextOf/verify/1/row/1"></a>`(EditOperator.RelationalSwap, false)` == EditText.Operator _[verified]_ — returned a value
  - <a id="/functions/TextOf/verify/1/row/2"></a>`(EditOperator.ArithmeticSwap, false)` == EditText.Operator _[verified]_ — returned a value
  - <a id="/functions/TextOf/verify/1/row/3"></a>`(EditOperator.BooleanConnectiveSwap, false)` == EditText.Operator _[verified]_ — returned a value
  - <a id="/functions/TextOf/verify/1/row/4"></a>`(EditOperator.NegationRemoval, false)` == EditText.Expression _[verified]_ — returned a value
  - <a id="/functions/TextOf/verify/1/row/5"></a>`(EditOperator.RoundingModeFlip, false)` == EditText.Operator _[verified]_ — returned a value
  - <a id="/functions/TextOf/verify/1/row/6"></a>`(EditOperator.RejectionKindSwap, false)` == EditText.Expression _[verified]_ — returned a value
  - <a id="/functions/TextOf/verify/1/row/7"></a>`(EditOperator.TableCellFlip, false)` == EditText.Expression _[verified]_ — returned a value
  - <a id="/functions/TextOf/verify/1/row/8"></a>`(EditOperator.MatchArmResultStep, false)` == EditText.Expression _[verified]_ — returned a value
  - <a id="/functions/TextOf/verify/1/row/9"></a>`(EditOperator.IntrinsicCallReplacement, false)` == EditText.Expression _[verified]_ — returned a value
  - <a id="/functions/TextOf/verify/1/row/10"></a>`(EditOperator.CollationCapabilityElision, false)` == EditText.Expression _[verified]_ — returned a value
  - <a id="/functions/TextOf/verify/1/row/11"></a>`(EditOperator.ArrowTargetSwap, false)` == EditText.Expression _[verified]_ — returned a value
  - <a id="/functions/TextOf/verify/1/row/12"></a>`(EditOperator.ArrowGuardEdit, false)` == EditText.Expression _[verified]_ — returned a value
  - <a id="/functions/TextOf/verify/1/row/13"></a>`(EditOperator.ArrowReorder, false)` == EditText.Expression _[verified]_ — returned a value
  - <a id="/functions/TextOf/verify/1/row/14"></a>`(EditOperator.EventDeletion, false)` == EditText.Expression _[verified]_ — returned a value
  - <a id="/functions/TextOf/verify/1/row/15"></a>`(EditOperator.EventReorder, false)` == EditText.Expression _[verified]_ — returned a value
  - <a id="/functions/TextOf/verify/1/row/16"></a>`(EditOperator.ArgumentTransposition, false)` == EditText.Expression _[verified]_ — returned a value
  - <a id="/functions/TextOf/verify/1/row/17"></a>`(EditOperator.ParameterTransposition, false)` == EditText.Operator _[verified]_ — returned a value
  - <a id="/functions/TextOf/verify/1/row/18"></a>`(EditOperator.RoundingDigitStep, false)` == EditText.Operator _[verified]_ — returned a value
  - <a id="/functions/TextOf/verify/1/row/19"></a>`(EditOperator.RoundingDigitStep, true)` == EditText.Expression _[verified]_ — returned a value
  - <a id="/functions/TextOf/verify/1/row/20"></a>`(EditOperator.VariantValueStep, false)` == EditText.Expression _[verified]_ — returned a value
  - <a id="/functions/TextOf/verify/1/row/21"></a>`(EditOperator.GuardDeletion, false)` == EditText.Guard _[verified]_ — returned a value
  - <a id="/functions/TextOf/verify/1/row/22"></a>`(EditOperator.CheckOperandDrop, false)` == EditText.Expression _[verified]_ — returned a value
  - <a id="/functions/TextOf/verify/1/row/23"></a>`(EditOperator.ConditionNegation, false)` == EditText.Guard _[verified]_ — returned a value
  - <a id="/functions/TextOf/verify/1/row/24"></a>`(EditOperator.ArmReorder, false)` == EditText.Guard _[verified]_ — returned a value
  - <a id="/functions/TextOf/verify/1/row/25"></a>`(EditOperator.CheckReorder, false)` == EditText.Guard _[verified]_ — returned a value
  - <a id="/functions/TextOf/verify/1/row/26"></a>`(EditOperator.UpdateDeletion, false)` == EditText.Expression _[verified]_ — returned a value
  - <a id="/functions/TextOf/verify/1/row/27"></a>`(EditOperator.UpdateLiteralStep, false)` == EditText.Expression _[verified]_ — returned a value

**Evidence:** 11 outcomes · 11 by rows · CC 11

**Mutation:** 11 changes · 11 caught by examples

- `EditText.Operator -> EditText.Expression` (occurrence 1) caught by `Trulic.Verification.MutationDisclosurePolicy.TextOf` ["Text per operator", row 1](Trulic.Verification.MutationDisclosurePolicy.md#/functions/TextOf/verify/1/row/1)
- `EditText.Operator -> EditText.Expression` (occurrence 2) caught by `Trulic.Verification.MutationDisclosurePolicy.TextOf` ["Text per operator", row 2](Trulic.Verification.MutationDisclosurePolicy.md#/functions/TextOf/verify/1/row/2)
- `EditText.Operator -> EditText.Expression` (occurrence 3) caught by `Trulic.Verification.MutationDisclosurePolicy.TextOf` ["Text per operator", row 3](Trulic.Verification.MutationDisclosurePolicy.md#/functions/TextOf/verify/1/row/3)
- `EditText.Operator -> EditText.Expression` (occurrence 4) caught by `Trulic.Verification.MutationDisclosurePolicy.TextOf` ["Text per operator", row 5](Trulic.Verification.MutationDisclosurePolicy.md#/functions/TextOf/verify/1/row/5)
- `EditText.Operator -> EditText.Expression` (occurrence 5) caught by `Trulic.Verification.MutationDisclosurePolicy.TextOf` ["Text per operator", row 17](Trulic.Verification.MutationDisclosurePolicy.md#/functions/TextOf/verify/1/row/17)
- `EditText.Operator -> EditText.Expression` (occurrence 6) caught by `Trulic.Verification.MutationDisclosurePolicy.TextOf` ["Text per operator", row 18](Trulic.Verification.MutationDisclosurePolicy.md#/functions/TextOf/verify/1/row/18)
- `EditText.Guard -> EditText.Operator` (occurrence 1) caught by `Trulic.Verification.MutationDisclosurePolicy.TextOf` ["Text per operator", row 21](Trulic.Verification.MutationDisclosurePolicy.md#/functions/TextOf/verify/1/row/21)
- `EditText.Guard -> EditText.Operator` (occurrence 2) caught by `Trulic.Verification.MutationDisclosurePolicy.TextOf` ["Text per operator", row 23](Trulic.Verification.MutationDisclosurePolicy.md#/functions/TextOf/verify/1/row/23)
- `EditText.Guard -> EditText.Operator` (occurrence 3) caught by `Trulic.Verification.MutationDisclosurePolicy.TextOf` ["Text per operator", row 24](Trulic.Verification.MutationDisclosurePolicy.md#/functions/TextOf/verify/1/row/24)
- `EditText.Guard -> EditText.Operator` (occurrence 4) caught by `Trulic.Verification.MutationDisclosurePolicy.TextOf` ["Text per operator", row 25](Trulic.Verification.MutationDisclosurePolicy.md#/functions/TextOf/verify/1/row/25)
- `EditText.Expression -> EditText.Guard` (occurrence 1) caught by `Trulic.Verification.MutationDisclosurePolicy.TextOf` ["Text per operator", row 10](Trulic.Verification.MutationDisclosurePolicy.md#/functions/TextOf/verify/1/row/10), `Trulic.Verification.MutationDisclosurePolicy.TextOf` ["Text per operator", row 11](Trulic.Verification.MutationDisclosurePolicy.md#/functions/TextOf/verify/1/row/11), `Trulic.Verification.MutationDisclosurePolicy.TextOf` ["Text per operator", row 12](Trulic.Verification.MutationDisclosurePolicy.md#/functions/TextOf/verify/1/row/12), `Trulic.Verification.MutationDisclosurePolicy.TextOf` ["Text per operator", row 13](Trulic.Verification.MutationDisclosurePolicy.md#/functions/TextOf/verify/1/row/13), `Trulic.Verification.MutationDisclosurePolicy.TextOf` ["Text per operator", row 14](Trulic.Verification.MutationDisclosurePolicy.md#/functions/TextOf/verify/1/row/14), `Trulic.Verification.MutationDisclosurePolicy.TextOf` ["Text per operator", row 15](Trulic.Verification.MutationDisclosurePolicy.md#/functions/TextOf/verify/1/row/15), `Trulic.Verification.MutationDisclosurePolicy.TextOf` ["Text per operator", row 16](Trulic.Verification.MutationDisclosurePolicy.md#/functions/TextOf/verify/1/row/16), `Trulic.Verification.MutationDisclosurePolicy.TextOf` ["Text per operator", row 19](Trulic.Verification.MutationDisclosurePolicy.md#/functions/TextOf/verify/1/row/19), `Trulic.Verification.MutationDisclosurePolicy.TextOf` ["Text per operator", row 20](Trulic.Verification.MutationDisclosurePolicy.md#/functions/TextOf/verify/1/row/20), `Trulic.Verification.MutationDisclosurePolicy.TextOf` ["Text per operator", row 22](Trulic.Verification.MutationDisclosurePolicy.md#/functions/TextOf/verify/1/row/22), `Trulic.Verification.MutationDisclosurePolicy.TextOf` ["Text per operator", row 26](Trulic.Verification.MutationDisclosurePolicy.md#/functions/TextOf/verify/1/row/26), `Trulic.Verification.MutationDisclosurePolicy.TextOf` ["Text per operator", row 27](Trulic.Verification.MutationDisclosurePolicy.md#/functions/TextOf/verify/1/row/27), `Trulic.Verification.MutationDisclosurePolicy.TextOf` ["Text per operator", row 4](Trulic.Verification.MutationDisclosurePolicy.md#/functions/TextOf/verify/1/row/4), `Trulic.Verification.MutationDisclosurePolicy.TextOf` ["Text per operator", row 6](Trulic.Verification.MutationDisclosurePolicy.md#/functions/TextOf/verify/1/row/6), `Trulic.Verification.MutationDisclosurePolicy.TextOf` ["Text per operator", row 7](Trulic.Verification.MutationDisclosurePolicy.md#/functions/TextOf/verify/1/row/7), `Trulic.Verification.MutationDisclosurePolicy.TextOf` ["Text per operator", row 8](Trulic.Verification.MutationDisclosurePolicy.md#/functions/TextOf/verify/1/row/8), `Trulic.Verification.MutationDisclosurePolicy.TextOf` ["Text per operator", row 9](Trulic.Verification.MutationDisclosurePolicy.md#/functions/TextOf/verify/1/row/9)

<a id="/declarations/function/53686f777345646974"></a>

### `pure ShowsEdit`(text: [EditText](Trulic.Verification.MutationDisclosurePolicy.md#/declarations/union/4564697454657874), position: [EditPosition](Trulic.Verification.MutationDisclosurePolicy.md#/declarations/union/45646974506f736974696f6e), returnRedacts: `Boolean`): `Boolean`

Whether a page shows an edit's text: an expression in a value position
of a function whose return carries a redacting tag reads as the
placeholder; a value at a tagged field is masked apart from this.

**Rule:** decision table

| `text` | `position` | `returnRedacts` | result | shown by |
|---|---|---|---|---|
| `Expression` | `Value` | `true` | `false` | ["Shown unless it can state a protected result", row 1](Trulic.Verification.MutationDisclosurePolicy.md#/functions/ShowsEdit/verify/1/row/1) |
| `_` | `_` | `_` | `true` | ["Shown unless it can state a protected result", row 2](Trulic.Verification.MutationDisclosurePolicy.md#/functions/ShowsEdit/verify/1/row/2), ["Shown unless it can state a protected result", row 3](Trulic.Verification.MutationDisclosurePolicy.md#/functions/ShowsEdit/verify/1/row/3), ["Shown unless it can state a protected result", row 4](Trulic.Verification.MutationDisclosurePolicy.md#/functions/ShowsEdit/verify/1/row/4), ["Shown unless it can state a protected result", row 5](Trulic.Verification.MutationDisclosurePolicy.md#/functions/ShowsEdit/verify/1/row/5), ["Shown unless it can state a protected result", row 6](Trulic.Verification.MutationDisclosurePolicy.md#/functions/ShowsEdit/verify/1/row/6) |

**Verified behaviors:**

- **Shown unless it can state a protected result** _[verified]_ — listed examples checked
  - <a id="/functions/ShowsEdit/verify/1/row/1"></a>`(EditText.Expression, EditPosition.Value, true)` == false _[verified]_ — returned `false`
  - <a id="/functions/ShowsEdit/verify/1/row/2"></a>`(EditText.Expression, EditPosition.Value, false)` == true _[verified]_ — returned `true`
  - <a id="/functions/ShowsEdit/verify/1/row/3"></a>`(EditText.Expression, EditPosition.Condition, true)` == true _[verified]_ — returned `true`
  - <a id="/functions/ShowsEdit/verify/1/row/4"></a>`(EditText.Expression, EditPosition.Rejection, true)` == true _[verified]_ — returned `true`
  - <a id="/functions/ShowsEdit/verify/1/row/5"></a>`(EditText.Operator, EditPosition.Value, true)` == true _[verified]_ — returned `true`
  - <a id="/functions/ShowsEdit/verify/1/row/6"></a>`(EditText.Guard, EditPosition.Value, true)` == true _[verified]_ — returned `true`

**Evidence:** 2 outcomes · 2 by rows · CC 2

**Mutation:** 2 changes · 2 caught by examples

- `false -> true` (occurrence 1) caught by `Trulic.Verification.MutationDisclosurePolicy.ShowsEdit` ["Shown unless it can state a protected result", row 1](Trulic.Verification.MutationDisclosurePolicy.md#/functions/ShowsEdit/verify/1/row/1)
- `true -> false` (occurrence 1) caught by `Trulic.Verification.MutationDisclosurePolicy.ShowsEdit` ["Shown unless it can state a protected result", row 2](Trulic.Verification.MutationDisclosurePolicy.md#/functions/ShowsEdit/verify/1/row/2), `Trulic.Verification.MutationDisclosurePolicy.ShowsEdit` ["Shown unless it can state a protected result", row 3](Trulic.Verification.MutationDisclosurePolicy.md#/functions/ShowsEdit/verify/1/row/3), `Trulic.Verification.MutationDisclosurePolicy.ShowsEdit` ["Shown unless it can state a protected result", row 4](Trulic.Verification.MutationDisclosurePolicy.md#/functions/ShowsEdit/verify/1/row/4), `Trulic.Verification.MutationDisclosurePolicy.ShowsEdit` ["Shown unless it can state a protected result", row 5](Trulic.Verification.MutationDisclosurePolicy.md#/functions/ShowsEdit/verify/1/row/5), `Trulic.Verification.MutationDisclosurePolicy.ShowsEdit` ["Shown unless it can state a protected result", row 6](Trulic.Verification.MutationDisclosurePolicy.md#/functions/ShowsEdit/verify/1/row/6)

<a id="/declarations/function/486964657354657874"></a>

### `pure HidesText`(statesInputs: `Boolean`, secret: `Boolean`, protectedSamples: `Boolean`, rendersField: `Boolean`): `Boolean`

Witnesses and suggested rows can repeat the subject's inputs. A field can also appear in the edit itself.

**Rule:** `statesInputs && (secret || protectedSamples) || rendersField`

**Verified behaviors:**

- **inputs and field values** _[verified]_ — listed examples checked
  - <a id="/functions/HidesText/verify/1/row/1"></a>`(statesInputs: true, secret: true, protectedSamples: false, rendersField: false)` == true _[verified]_ — returned a value
  - <a id="/functions/HidesText/verify/1/row/2"></a>`(statesInputs: true, secret: false, protectedSamples: true, rendersField: false)` == true _[verified]_ — returned a value
  - <a id="/functions/HidesText/verify/1/row/3"></a>`(statesInputs: true, secret: false, protectedSamples: false, rendersField: false)` == false _[verified]_ — returned a value
  - <a id="/functions/HidesText/verify/1/row/4"></a>`(statesInputs: false, secret: true, protectedSamples: true, rendersField: false)` == false _[verified]_ — returned a value
  - <a id="/functions/HidesText/verify/1/row/5"></a>`(statesInputs: false, secret: false, protectedSamples: false, rendersField: true)` == true _[verified]_ — returned a value

**Evidence:** no branch outcomes to cover · CC 1

**Mutation:** 6 changes · 5 caught by examples · 1 proved equivalent

- `(statesInputs: Boolean, secret: Boolean) -> (secret: Boolean, statesInputs: Boolean)` (occurrence 1) caught by `Trulic.Verification.MutationDisclosurePolicy.HidesText` ["inputs and field values", row 2](Trulic.Verification.MutationDisclosurePolicy.md#/functions/HidesText/verify/1/row/2), `Trulic.Verification.MutationDisclosurePolicy.HidesText` ["inputs and field values", row 4](Trulic.Verification.MutationDisclosurePolicy.md#/functions/HidesText/verify/1/row/4)
- `(protectedSamples: Boolean, rendersField: Boolean) -> (rendersField: Boolean, protectedSamples: Boolean)` (occurrence 1) caught by `Trulic.Verification.MutationDisclosurePolicy.HidesText` ["inputs and field values", row 4](Trulic.Verification.MutationDisclosurePolicy.md#/functions/HidesText/verify/1/row/4), `Trulic.Verification.MutationDisclosurePolicy.HidesText` ["inputs and field values", row 5](Trulic.Verification.MutationDisclosurePolicy.md#/functions/HidesText/verify/1/row/5)
- `|| -> &&` (occurrence 1) caught by `Trulic.Verification.MutationDisclosurePolicy.HidesText` ["inputs and field values", row 1](Trulic.Verification.MutationDisclosurePolicy.md#/functions/HidesText/verify/1/row/1), `Trulic.Verification.MutationDisclosurePolicy.HidesText` ["inputs and field values", row 2](Trulic.Verification.MutationDisclosurePolicy.md#/functions/HidesText/verify/1/row/2), `Trulic.Verification.MutationDisclosurePolicy.HidesText` ["inputs and field values", row 5](Trulic.Verification.MutationDisclosurePolicy.md#/functions/HidesText/verify/1/row/5)
- `&& -> ||` (occurrence 1) caught by `Trulic.Verification.MutationDisclosurePolicy.HidesText` ["inputs and field values", row 3](Trulic.Verification.MutationDisclosurePolicy.md#/functions/HidesText/verify/1/row/3), `Trulic.Verification.MutationDisclosurePolicy.HidesText` ["inputs and field values", row 4](Trulic.Verification.MutationDisclosurePolicy.md#/functions/HidesText/verify/1/row/4)
- `|| -> &&` (occurrence 2) caught by `Trulic.Verification.MutationDisclosurePolicy.HidesText` ["inputs and field values", row 1](Trulic.Verification.MutationDisclosurePolicy.md#/functions/HidesText/verify/1/row/1), `Trulic.Verification.MutationDisclosurePolicy.HidesText` ["inputs and field values", row 2](Trulic.Verification.MutationDisclosurePolicy.md#/functions/HidesText/verify/1/row/2)

<a id="/declarations/function/53686f77734361746368696e67526f7773"></a>

### `pure ShowsCatchingRows`(byRow: `Boolean`, byDefect: `Boolean`, secret: `Boolean`, visibleEdit: `Boolean`): `Boolean`

Cite the rows that caught a visible edit only when the subject allows evidence.

**Rule:** `(byRow || byDefect) && !secret && visibleEdit`

**Verified behaviors:**

- **only a row or a defect identifies a catching row** _[verified]_ — listed examples checked
  - <a id="/functions/ShowsCatchingRows/verify/1/row/1"></a>`(byRow: true, byDefect: false, secret: false, visibleEdit: true)` == true _[verified]_ — returned a value
  - <a id="/functions/ShowsCatchingRows/verify/1/row/2"></a>`(byRow: false, byDefect: true, secret: false, visibleEdit: true)` == true _[verified]_ — returned a value
  - <a id="/functions/ShowsCatchingRows/verify/1/row/3"></a>`(byRow: false, byDefect: false, secret: false, visibleEdit: true)` == false _[verified]_ — returned a value
  - <a id="/functions/ShowsCatchingRows/verify/1/row/4"></a>`(byRow: true, byDefect: false, secret: true, visibleEdit: true)` == false _[verified]_ — returned a value
  - <a id="/functions/ShowsCatchingRows/verify/1/row/5"></a>`(byRow: false, byDefect: true, secret: false, visibleEdit: false)` == false _[verified]_ — returned a value

**Evidence:** no branch outcomes to cover · CC 1

**Mutation:** 7 changes · 6 caught by examples · 1 proved equivalent

- `(byDefect: Boolean, secret: Boolean) -> (secret: Boolean, byDefect: Boolean)` (occurrence 1) caught by `Trulic.Verification.MutationDisclosurePolicy.ShowsCatchingRows` ["only a row or a defect identifies a catching row", row 2](Trulic.Verification.MutationDisclosurePolicy.md#/functions/ShowsCatchingRows/verify/1/row/2), `Trulic.Verification.MutationDisclosurePolicy.ShowsCatchingRows` ["only a row or a defect identifies a catching row", row 4](Trulic.Verification.MutationDisclosurePolicy.md#/functions/ShowsCatchingRows/verify/1/row/4)
- `(secret: Boolean, visibleEdit: Boolean) -> (visibleEdit: Boolean, secret: Boolean)` (occurrence 1) caught by `Trulic.Verification.MutationDisclosurePolicy.ShowsCatchingRows` ["only a row or a defect identifies a catching row", row 1](Trulic.Verification.MutationDisclosurePolicy.md#/functions/ShowsCatchingRows/verify/1/row/1), `Trulic.Verification.MutationDisclosurePolicy.ShowsCatchingRows` ["only a row or a defect identifies a catching row", row 2](Trulic.Verification.MutationDisclosurePolicy.md#/functions/ShowsCatchingRows/verify/1/row/2)
- `&& -> ||` (occurrence 1) caught by `Trulic.Verification.MutationDisclosurePolicy.ShowsCatchingRows` ["only a row or a defect identifies a catching row", row 3](Trulic.Verification.MutationDisclosurePolicy.md#/functions/ShowsCatchingRows/verify/1/row/3), `Trulic.Verification.MutationDisclosurePolicy.ShowsCatchingRows` ["only a row or a defect identifies a catching row", row 4](Trulic.Verification.MutationDisclosurePolicy.md#/functions/ShowsCatchingRows/verify/1/row/4), `Trulic.Verification.MutationDisclosurePolicy.ShowsCatchingRows` ["only a row or a defect identifies a catching row", row 5](Trulic.Verification.MutationDisclosurePolicy.md#/functions/ShowsCatchingRows/verify/1/row/5)
- `&& -> ||` (occurrence 2) caught by `Trulic.Verification.MutationDisclosurePolicy.ShowsCatchingRows` ["only a row or a defect identifies a catching row", row 3](Trulic.Verification.MutationDisclosurePolicy.md#/functions/ShowsCatchingRows/verify/1/row/3), `Trulic.Verification.MutationDisclosurePolicy.ShowsCatchingRows` ["only a row or a defect identifies a catching row", row 4](Trulic.Verification.MutationDisclosurePolicy.md#/functions/ShowsCatchingRows/verify/1/row/4)
- `|| -> &&` (occurrence 1) caught by `Trulic.Verification.MutationDisclosurePolicy.ShowsCatchingRows` ["only a row or a defect identifies a catching row", row 1](Trulic.Verification.MutationDisclosurePolicy.md#/functions/ShowsCatchingRows/verify/1/row/1), `Trulic.Verification.MutationDisclosurePolicy.ShowsCatchingRows` ["only a row or a defect identifies a catching row", row 2](Trulic.Verification.MutationDisclosurePolicy.md#/functions/ShowsCatchingRows/verify/1/row/2)
- `!secret -> secret` (occurrence 1) caught by `Trulic.Verification.MutationDisclosurePolicy.ShowsCatchingRows` ["only a row or a defect identifies a catching row", row 1](Trulic.Verification.MutationDisclosurePolicy.md#/functions/ShowsCatchingRows/verify/1/row/1), `Trulic.Verification.MutationDisclosurePolicy.ShowsCatchingRows` ["only a row or a defect identifies a catching row", row 2](Trulic.Verification.MutationDisclosurePolicy.md#/functions/ShowsCatchingRows/verify/1/row/2), `Trulic.Verification.MutationDisclosurePolicy.ShowsCatchingRows` ["only a row or a defect identifies a catching row", row 4](Trulic.Verification.MutationDisclosurePolicy.md#/functions/ShowsCatchingRows/verify/1/row/4)

<a id="/declarations/function/53686f77735265666572656e6365"></a>

### `pure ShowsReference`(verified: `Boolean`, secret: `Boolean`): `Boolean`

**Rule:** `verified && !secret`

**Verified behaviors:**

- **a public row that passed** _[verified]_ — listed examples checked
  - <a id="/functions/ShowsReference/verify/1/row/1"></a>`(verified: true, secret: false)` == true _[verified]_ — returned a value
  - <a id="/functions/ShowsReference/verify/1/row/2"></a>`(verified: false, secret: false)` == false _[verified]_ — returned a value
  - <a id="/functions/ShowsReference/verify/1/row/3"></a>`(verified: true, secret: true)` == false _[verified]_ — returned a value
  - <a id="/functions/ShowsReference/verify/1/row/4"></a>`(verified: false, secret: true)` == false _[verified]_ — returned a value

**Evidence:** no branch outcomes to cover · CC 1

**Mutation:** 3 changes · 3 caught by examples

- `(verified: Boolean, secret: Boolean) -> (secret: Boolean, verified: Boolean)` (occurrence 1) caught by `Trulic.Verification.MutationDisclosurePolicy.ShowsReference` ["a public row that passed", row 1](Trulic.Verification.MutationDisclosurePolicy.md#/functions/ShowsReference/verify/1/row/1), `Trulic.Verification.MutationDisclosurePolicy.ShowsReference` ["a public row that passed", row 4](Trulic.Verification.MutationDisclosurePolicy.md#/functions/ShowsReference/verify/1/row/4)
- `&& -> ||` (occurrence 1) caught by `Trulic.Verification.MutationDisclosurePolicy.ShowsReference` ["a public row that passed", row 2](Trulic.Verification.MutationDisclosurePolicy.md#/functions/ShowsReference/verify/1/row/2), `Trulic.Verification.MutationDisclosurePolicy.ShowsReference` ["a public row that passed", row 3](Trulic.Verification.MutationDisclosurePolicy.md#/functions/ShowsReference/verify/1/row/3)
- `!secret -> secret` (occurrence 1) caught by `Trulic.Verification.MutationDisclosurePolicy.ShowsReference` ["a public row that passed", row 1](Trulic.Verification.MutationDisclosurePolicy.md#/functions/ShowsReference/verify/1/row/1), `Trulic.Verification.MutationDisclosurePolicy.ShowsReference` ["a public row that passed", row 3](Trulic.Verification.MutationDisclosurePolicy.md#/functions/ShowsReference/verify/1/row/3)

## Unions

<a id="/declarations/union/456469744f70657261746f72"></a>

### `EditOperator`

The operator of a mutation variant, as the variant generator names it.

- **`RelationalSwap`**
- **`ArithmeticSwap`**
- **`BooleanConnectiveSwap`**
- **`NegationRemoval`**
- **`RoundingModeFlip`**
- **`RejectionKindSwap`**
- **`TableCellFlip`**
- **`MatchArmResultStep`**
- **`IntrinsicCallReplacement`**
- **`CollationCapabilityElision`**
- **`ArrowTargetSwap`**
- **`ArrowGuardEdit`**
- **`ArrowReorder`**
- **`EventDeletion`**
- **`EventReorder`**
- **`ArgumentTransposition`**
- **`ParameterTransposition`**
- **`RoundingDigitStep`**
- **`VariantValueStep`**
- **`GuardDeletion`**
- **`CheckOperandDrop`**
- **`ConditionNegation`**
- **`ArmReorder`**
- **`CheckReorder`**
- **`UpdateDeletion`**
- **`UpdateLiteralStep`**

<a id="/declarations/union/4564697454657874"></a>

### `EditText`

What an edit's text prints.

- **`Operator`** — An operator, a rounding mode, a precision or parameter names: no value.
- **`Expression`** — Source with the values it writes.
- **`Guard`** — A guard's condition, a check's condition or an arm's pattern.

<a id="/declarations/union/45646974506f736974696f6e"></a>

### `EditPosition`

Where the edited source stands in its declaration.

- **`Value`** — A position whose value can reach the declaration's result.
- **`Condition`** — An `if` or `check` condition, an arm's pattern or guard, a table key.
- **`Rejection`** — A rejection and its payload: no returned value.

## Verification work

- `Trulic.Verification.MutationDisclosurePolicy.TextOf` arguments · routine check · reached the input budget. Population 52 before admission. Distinct inputs 20 of 20, checked 20, excluded 0, lost 0. Evaluator calls 20. Evaluator only. Sources Example 18, Draw 2. Independent draws 2. Generator 5, seed 42.
- `Trulic.Verification.MutationDisclosurePolicy.ShowsEdit` arguments · routine check · checked the full admitted domain. Population 18 before admission. Distinct inputs 18 of 18, checked 18, excluded 0, lost 0. Evaluator calls 18. Evaluator only. Sources Example 6, Enumeration 18, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Verification.MutationDisclosurePolicy.HidesText` arguments · routine check · checked the full admitted domain. Population 16 before admission. Distinct inputs 16 of 16, checked 16, excluded 0, lost 0. Evaluator calls 16. Evaluator only. Sources Example 5, Enumeration 16, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Verification.MutationDisclosurePolicy.ShowsCatchingRows` arguments · routine check · checked the full admitted domain. Population 16 before admission. Distinct inputs 16 of 16, checked 16, excluded 0, lost 0. Evaluator calls 16. Evaluator only. Sources Example 5, Enumeration 16, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Verification.MutationDisclosurePolicy.ShowsReference` arguments · routine check · checked the full admitted domain. Population 4 before admission. Distinct inputs 4 of 4, checked 4, excluded 0, lost 0. Evaluator calls 4. Evaluator only. Sources Example 4, Draw 1. Independent draws 1. Generator 5, seed 42.
- Exploration · questions 5, failures 0, unresolved 1.
- Inputs from the budget 74. Evaluator calls 74, emitted calls 0, reused observations 0.
- Engine agreements 0, shared defects 0, disagreements 0. Lost inputs 0.

Exploration does not prove a claim. Counts exclude fresh confirmation, reduction and draft comparisons. One input can have several sources.

<a id="/evidence"></a>

## Module evidence

**Evidence:** 13 outcomes · 13 by rows · CC 16

**Mutation:** 29 changes · 27 caught by examples · 2 proved equivalent

## Trust

No trust entries.

