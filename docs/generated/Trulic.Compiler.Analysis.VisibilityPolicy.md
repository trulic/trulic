# Module: Trulic.Compiler.Analysis.VisibilityPolicy

[Source file](../../src/Trulic.Compiler/Analysis/VisibilityPolicy.trulic)

_Project: `src/Trulic.Compiler`_

## Scenarios

- import visibility · `IsImportable` · verified
- host visibility · `EmitsPublic` · verified
- emitted accessibility · `CSharpAccessibility` · verified
- documented visibility · `DocName` · verified

**Evidence in this build** · source `6fbde467a6ef`

- **Build:** passed
- **Examples:** 12 passed ([IsImportable](Trulic.Compiler.Analysis.VisibilityPolicy.md#/declarations/function/4973496d706f727461626c65) 3, [EmitsPublic](Trulic.Compiler.Analysis.VisibilityPolicy.md#/declarations/function/456d6974735075626c6963) 3, [CSharpAccessibility](Trulic.Compiler.Analysis.VisibilityPolicy.md#/declarations/function/4353686172704163636573736962696c697479) 3, [DocName](Trulic.Compiler.Analysis.VisibilityPolicy.md#/declarations/function/446f634e616d65) 3)
- **Claims about all inputs:** none
- **Outcomes:** 5 of 5 with passing evidence (5 by examples: [CSharpAccessibility](Trulic.Compiler.Analysis.VisibilityPolicy.md#/declarations/function/4353686172704163636573736962696c697479) 2, [DocName](Trulic.Compiler.Analysis.VisibilityPolicy.md#/declarations/function/446f634e616d65) 3)
- **Would we notice a change?** [5 changes](Trulic.Compiler.Analysis.VisibilityPolicy.md#/evidence) · 5 detected
- **Assumptions and limits:** none listed in the trust report

## Private

Only this module uses these declarations: another module cannot import them, and the host cannot call or name them.

<a id="/declarations/enum/4465636c61726174696f6e5669736962696c697479"></a>

### `private enum DeclarationVisibility`

Who can reach a declaration.

| Member | Value | Wire string |
|---|---|---|
| `Public` | 0 | `Public` |
| `Internal` | 1 | `Internal` |
| `Private` | 2 | `Private` |

<a id="/declarations/function/4973496d706f727461626c65"></a>

### `private pure IsImportable`(value: [DeclarationVisibility](Trulic.Compiler.Analysis.VisibilityPolicy.md#/declarations/enum/4465636c61726174696f6e5669736962696c697479)): `Boolean`

Whether another Trulic module can import the declaration.

**Rule:** `value != DeclarationVisibility.Private`

**Verified behaviors:**

- **import visibility** _[verified]_ — listed examples checked
  - <a id="/functions/IsImportable/verify/1/row/1"></a>`DeclarationVisibility.Public` == true _[verified]_ — returned a value
  - <a id="/functions/IsImportable/verify/1/row/2"></a>`DeclarationVisibility.Internal` == true _[verified]_ — returned a value
  - <a id="/functions/IsImportable/verify/1/row/3"></a>`DeclarationVisibility.Private` == false _[verified]_ — returned a value

**Evidence:** no branch outcomes to cover · CC 1

**Mutation:** 2 changes · 2 caught by examples

- `!= -> ==` (occurrence 1) caught by `Trulic.Compiler.Analysis.VisibilityPolicy.IsImportable` ["import visibility", row 1](Trulic.Compiler.Analysis.VisibilityPolicy.md#/functions/IsImportable/verify/1/row/1), `Trulic.Compiler.Analysis.VisibilityPolicy.IsImportable` ["import visibility", row 2](Trulic.Compiler.Analysis.VisibilityPolicy.md#/functions/IsImportable/verify/1/row/2), `Trulic.Compiler.Analysis.VisibilityPolicy.IsImportable` ["import visibility", row 3](Trulic.Compiler.Analysis.VisibilityPolicy.md#/functions/IsImportable/verify/1/row/3)
- `DeclarationVisibility.Private -> DeclarationVisibility.Public` (occurrence 1) caught by `Trulic.Compiler.Analysis.VisibilityPolicy.IsImportable` ["import visibility", row 1](Trulic.Compiler.Analysis.VisibilityPolicy.md#/functions/IsImportable/verify/1/row/1), `Trulic.Compiler.Analysis.VisibilityPolicy.IsImportable` ["import visibility", row 3](Trulic.Compiler.Analysis.VisibilityPolicy.md#/functions/IsImportable/verify/1/row/3)

<a id="/declarations/function/456d6974735075626c6963"></a>

### `private pure EmitsPublic`(value: [DeclarationVisibility](Trulic.Compiler.Analysis.VisibilityPolicy.md#/declarations/enum/4465636c61726174696f6e5669736962696c697479)): `Boolean`

Whether the host can name the emitted declaration.

**Rule:** `value == DeclarationVisibility.Public`

**Called by Trulic functions:** [Trulic.Compiler.Analysis.VisibilityPolicy.CSharpAccessibility](Trulic.Compiler.Analysis.VisibilityPolicy.md#/declarations/function/4353686172704163636573736962696c697479)

**Verified behaviors:**

- **host visibility** _[verified]_ — listed examples checked
  - <a id="/functions/EmitsPublic/verify/1/row/1"></a>`DeclarationVisibility.Public` == true _[verified]_ — returned a value
  - <a id="/functions/EmitsPublic/verify/1/row/2"></a>`DeclarationVisibility.Internal` == false _[verified]_ — returned a value
  - <a id="/functions/EmitsPublic/verify/1/row/3"></a>`DeclarationVisibility.Private` == false _[verified]_ — returned a value

**Evidence:** no branch outcomes to cover · CC 1

**Mutation:** 2 changes · 2 caught by examples

- `== -> !=` (occurrence 1) caught by `Trulic.Compiler.Analysis.VisibilityPolicy.CSharpAccessibility` ["emitted accessibility", row 1](Trulic.Compiler.Analysis.VisibilityPolicy.md#/functions/CSharpAccessibility/verify/1/row/1), `Trulic.Compiler.Analysis.VisibilityPolicy.CSharpAccessibility` ["emitted accessibility", row 2](Trulic.Compiler.Analysis.VisibilityPolicy.md#/functions/CSharpAccessibility/verify/1/row/2), `Trulic.Compiler.Analysis.VisibilityPolicy.CSharpAccessibility` ["emitted accessibility", row 3](Trulic.Compiler.Analysis.VisibilityPolicy.md#/functions/CSharpAccessibility/verify/1/row/3), `Trulic.Compiler.Analysis.VisibilityPolicy.EmitsPublic` ["host visibility", row 1](Trulic.Compiler.Analysis.VisibilityPolicy.md#/functions/EmitsPublic/verify/1/row/1), `Trulic.Compiler.Analysis.VisibilityPolicy.EmitsPublic` ["host visibility", row 2](Trulic.Compiler.Analysis.VisibilityPolicy.md#/functions/EmitsPublic/verify/1/row/2), `Trulic.Compiler.Analysis.VisibilityPolicy.EmitsPublic` ["host visibility", row 3](Trulic.Compiler.Analysis.VisibilityPolicy.md#/functions/EmitsPublic/verify/1/row/3)
- `DeclarationVisibility.Public -> DeclarationVisibility.Internal` (occurrence 1) caught by `Trulic.Compiler.Analysis.VisibilityPolicy.CSharpAccessibility` ["emitted accessibility", row 1](Trulic.Compiler.Analysis.VisibilityPolicy.md#/functions/CSharpAccessibility/verify/1/row/1), `Trulic.Compiler.Analysis.VisibilityPolicy.CSharpAccessibility` ["emitted accessibility", row 2](Trulic.Compiler.Analysis.VisibilityPolicy.md#/functions/CSharpAccessibility/verify/1/row/2), `Trulic.Compiler.Analysis.VisibilityPolicy.EmitsPublic` ["host visibility", row 1](Trulic.Compiler.Analysis.VisibilityPolicy.md#/functions/EmitsPublic/verify/1/row/1), `Trulic.Compiler.Analysis.VisibilityPolicy.EmitsPublic` ["host visibility", row 2](Trulic.Compiler.Analysis.VisibilityPolicy.md#/functions/EmitsPublic/verify/1/row/2)

<a id="/declarations/function/4353686172704163636573736962696c697479"></a>

### `private pure CSharpAccessibility`(value: [DeclarationVisibility](Trulic.Compiler.Analysis.VisibilityPolicy.md#/declarations/enum/4465636c61726174696f6e5669736962696c697479)): `String`

The accessibility keyword of the emitted declaration.

**Rule:** conditional

| when | result | shown by |
|---|---|---|
| `EmitsPublic(value)` | `"public"` | ["emitted accessibility", row 1](Trulic.Compiler.Analysis.VisibilityPolicy.md#/functions/CSharpAccessibility/verify/1/row/1) |
| _otherwise_ | `"internal"` | ["emitted accessibility", row 2](Trulic.Compiler.Analysis.VisibilityPolicy.md#/functions/CSharpAccessibility/verify/1/row/2), ["emitted accessibility", row 3](Trulic.Compiler.Analysis.VisibilityPolicy.md#/functions/CSharpAccessibility/verify/1/row/3) |

**Calls:** [Trulic.Compiler.Analysis.VisibilityPolicy.EmitsPublic](Trulic.Compiler.Analysis.VisibilityPolicy.md#/declarations/function/456d6974735075626c6963)

**Verified behaviors:**

- **emitted accessibility** _[verified]_ — listed examples checked
  - <a id="/functions/CSharpAccessibility/verify/1/row/1"></a>`DeclarationVisibility.Public` == "public" _[verified]_ — returned `"public"`
  - <a id="/functions/CSharpAccessibility/verify/1/row/2"></a>`DeclarationVisibility.Internal` == "internal" _[verified]_ — returned `"internal"`
  - <a id="/functions/CSharpAccessibility/verify/1/row/3"></a>`DeclarationVisibility.Private` == "internal" _[verified]_ — returned `"internal"`

**Evidence:** 2 outcomes · 2 by rows · CC 2

**Mutation:** 1 change · 1 caught by examples

- `EmitsPublic(value) ? … -> !EmitsPublic(value) ? …` (occurrence 1) caught by `Trulic.Compiler.Analysis.VisibilityPolicy.CSharpAccessibility` ["emitted accessibility", row 1](Trulic.Compiler.Analysis.VisibilityPolicy.md#/functions/CSharpAccessibility/verify/1/row/1), `Trulic.Compiler.Analysis.VisibilityPolicy.CSharpAccessibility` ["emitted accessibility", row 2](Trulic.Compiler.Analysis.VisibilityPolicy.md#/functions/CSharpAccessibility/verify/1/row/2), `Trulic.Compiler.Analysis.VisibilityPolicy.CSharpAccessibility` ["emitted accessibility", row 3](Trulic.Compiler.Analysis.VisibilityPolicy.md#/functions/CSharpAccessibility/verify/1/row/3)

<a id="/declarations/function/446f634e616d65"></a>

### `private pure DocName`(value: [DeclarationVisibility](Trulic.Compiler.Analysis.VisibilityPolicy.md#/declarations/enum/4465636c61726174696f6e5669736962696c697479)): `String`

The visibility recorded in documentation.

**Rule:** cases of `value`

| case | result | shown by |
|---|---|---|
| `DeclarationVisibility.Public` | `"public"` | ["documented visibility", row 1](Trulic.Compiler.Analysis.VisibilityPolicy.md#/functions/DocName/verify/1/row/1) |
| `DeclarationVisibility.Internal` | `"internal"` | ["documented visibility", row 2](Trulic.Compiler.Analysis.VisibilityPolicy.md#/functions/DocName/verify/1/row/2) |
| `DeclarationVisibility.Private` | `"private"` | ["documented visibility", row 3](Trulic.Compiler.Analysis.VisibilityPolicy.md#/functions/DocName/verify/1/row/3) |

**Verified behaviors:**

- **documented visibility** _[verified]_ — listed examples checked
  - <a id="/functions/DocName/verify/1/row/1"></a>`DeclarationVisibility.Public` == "public" _[verified]_ — returned `"public"`
  - <a id="/functions/DocName/verify/1/row/2"></a>`DeclarationVisibility.Internal` == "internal" _[verified]_ — returned `"internal"`
  - <a id="/functions/DocName/verify/1/row/3"></a>`DeclarationVisibility.Private` == "private" _[verified]_ — returned `"private"`

**Evidence:** 3 outcomes · 3 by rows · CC 3

**Mutation:** No changes tested

## Verification work

- `Trulic.Compiler.Analysis.VisibilityPolicy.IsImportable` arguments · routine check · checked the full admitted domain. Population 3 before admission. Distinct inputs 3 of 3, checked 3, excluded 0, lost 0. Evaluator calls 3. Evaluator only. Sources Example 3, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Compiler.Analysis.VisibilityPolicy.EmitsPublic` arguments · routine check · checked the full admitted domain. Population 3 before admission. Distinct inputs 3 of 3, checked 3, excluded 0, lost 0. Evaluator calls 3. Evaluator only. Sources Example 3, Trace 1, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Compiler.Analysis.VisibilityPolicy.CSharpAccessibility` arguments · routine check · checked the full admitted domain. Population 3 before admission. Distinct inputs 3 of 3, checked 3, excluded 0, lost 0. Evaluator calls 3. Evaluator only. Sources Example 3, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Compiler.Analysis.VisibilityPolicy.DocName` arguments · routine check · checked the full admitted domain. Population 3 before admission. Distinct inputs 3 of 3, checked 3, excluded 0, lost 0. Evaluator calls 3. Evaluator only. Sources Example 3, Draw 1. Independent draws 1. Generator 5, seed 42.
- Exploration · questions 4, failures 0, unresolved 0.
- Inputs from the budget 12. Evaluator calls 12, emitted calls 0, reused observations 0.
- Engine agreements 0, shared defects 0, disagreements 0. Lost inputs 0.

Exploration does not prove a claim. Counts exclude fresh confirmation, reduction and draft comparisons. One input can have several sources.

<a id="/evidence"></a>

## Module evidence

**Evidence:** 5 outcomes · 5 by rows · CC 7

**Mutation:** 5 changes · 5 caught by examples

## Trust

No trust entries.

