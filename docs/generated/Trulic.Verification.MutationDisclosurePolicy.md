# Module: Trulic.Verification.MutationDisclosurePolicy

_Numeric model: `exact-rational-v1` (language reference §4.8)._

## Rationale

> Which mutation variant edits a generated doc page shows (ADR-0017, #406,
> #1392). An edit prints source: an operator, a rounding mode, a precision
> or parameter names; an expression with the values it writes; or a
> guard's condition. An expression in a value position of a function whose
> return carries a redacting tag can state the returned value, so the page
> shows the placeholder. A condition and a rejection state no returned
> value. The C# adapter finds the edited node and its position in the
> declaration; this module decides. The mutation baseline keeps every edit
> as the run measured it.

## Unions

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
- **`ArgumentTransposition`**
- **`ParameterTransposition`**
- **`RoundingDigitStep`**
- **`VariantValueStep`**
- **`GuardDeletion`**
- **`CheckOperandDrop`**

### `EditText`

What an edit's text prints.

- **`Operator`** — An operator, a rounding mode, a precision or parameter names: no value.
- **`Expression`** — Source with the values it writes.
- **`Guard`** — A guard's condition.

### `EditPosition`

Where the edited source stands in its declaration.

- **`Value`** — A position whose value can reach the declaration's result.
- **`Condition`** — An `if` or `check` condition, an arm's pattern or guard, a table key.
- **`Rejection`** — A rejection and its payload: no returned value.

## Functions

### `pure TextOf(op: EditOperator, byIncrement: Boolean): EditText`

What an edit of `op` prints. A rounding step prints its precision, or the
increment literal of a rounding `by` one.

**Evidence:** 8 outcomes · 8 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 8

**Mutation:** 8 variants · 8 by rows · 0 by defect · 0 by analysis · 0 by proof · 0 equivalent (Z3) · 0 equivalent (Sampled)

**Verified behaviors:**

- **Text per operator** _[verified]_
  - `(EditOperator.RelationalSwap, false)` == EditText.Operator
  - `(EditOperator.ArithmeticSwap, false)` == EditText.Operator
  - `(EditOperator.BooleanConnectiveSwap, false)` == EditText.Operator
  - `(EditOperator.NegationRemoval, false)` == EditText.Expression
  - `(EditOperator.RoundingModeFlip, false)` == EditText.Operator
  - `(EditOperator.RejectionKindSwap, false)` == EditText.Expression
  - `(EditOperator.TableCellFlip, false)` == EditText.Expression
  - `(EditOperator.MatchArmResultStep, false)` == EditText.Expression
  - `(EditOperator.IntrinsicCallReplacement, false)` == EditText.Expression
  - `(EditOperator.CollationCapabilityElision, false)` == EditText.Expression
  - `(EditOperator.ArrowTargetSwap, false)` == EditText.Expression
  - `(EditOperator.ArrowGuardEdit, false)` == EditText.Expression
  - `(EditOperator.ArrowReorder, false)` == EditText.Expression
  - `(EditOperator.ArgumentTransposition, false)` == EditText.Expression
  - `(EditOperator.ParameterTransposition, false)` == EditText.Operator
  - `(EditOperator.RoundingDigitStep, false)` == EditText.Operator
  - `(EditOperator.RoundingDigitStep, true)` == EditText.Expression
  - `(EditOperator.VariantValueStep, false)` == EditText.Expression
  - `(EditOperator.GuardDeletion, false)` == EditText.Guard
  - `(EditOperator.CheckOperandDrop, false)` == EditText.Expression

### `pure ShowsEdit(text: EditText, position: EditPosition, returnRedacts: Boolean): Boolean`

Whether a page shows an edit's text: an expression in a value position
of a function whose return carries a redacting tag reads as the
placeholder; a value at a tagged field is masked apart from this.

**Evidence:** 2 outcomes · 2 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 2

**Mutation:** 2 variants · 2 by rows · 0 by defect · 0 by analysis · 0 by proof · 0 equivalent (Z3) · 0 equivalent (Sampled)

**Verified behaviors:**

- **Shown unless it can state a protected result** _[verified]_
  - `(EditText.Expression, EditPosition.Value, true)` == false
  - `(EditText.Expression, EditPosition.Value, false)` == true
  - `(EditText.Expression, EditPosition.Condition, true)` == true
  - `(EditText.Expression, EditPosition.Rejection, true)` == true
  - `(EditText.Operator, EditPosition.Value, true)` == true
  - `(EditText.Guard, EditPosition.Value, true)` == true

## Module evidence

**Evidence:** 10 outcomes · 10 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 10

**Mutation:** 10 variants · 10 by rows · 0 by defect · 0 by analysis · 0 by proof · 0 equivalent (Z3) · 0 equivalent (Sampled)

## Trust

**Totals:** 10 outcomes · 10 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 10; mutation: 10 variants · 10 by rows · 0 by defect · 0 by analysis · 0 by proof · 0 equivalent (Z3) · 0 equivalent (Sampled)

No trust entries.

