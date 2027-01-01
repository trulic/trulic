# Module: Trulic.Compiler.Analysis.ExternPolicy

[Source file](../../src/Trulic.Compiler/Analysis/ExternPolicy.trulic)

_Project: `src/Trulic.Compiler`_

## Scenarios

- only an extern module can bind a file · `MisplacedImplementation` · verified
- the module determines which declarations it admits · `PlacementOf` · verified
- independent problems on one extern · `Inspect` · verified

**Evidence in this build** · source `c4d4bd6c87c9`

- **Build:** passed
- **Examples:** 17 passed ([MisplacedImplementation](Trulic.Compiler.Analysis.ExternPolicy.md#/declarations/function/4d6973706c61636564496d706c656d656e746174696f6e) 3, [PlacementOf](Trulic.Compiler.Analysis.ExternPolicy.md#/declarations/function/506c6163656d656e744f66) 9, [Inspect](Trulic.Compiler.Analysis.ExternPolicy.md#/declarations/function/496e7370656374) 5)
- **Claims about all inputs:** none
- **Outcomes:** 8 of 8 with passing evidence (8 by examples: [PlacementOf](Trulic.Compiler.Analysis.ExternPolicy.md#/declarations/function/506c6163656d656e744f66) 8)
- **Would we notice a change?** [24 changes](Trulic.Compiler.Analysis.ExternPolicy.md#/evidence) · 24 detected
- **Assumptions and limits:** none listed in the trust report

## Private

Only this module uses these declarations: another module cannot import them, and the host cannot call or name them.

<a id="/declarations/enum/506c6163656d656e74"></a>

### `private enum Placement`

| Member | Value | Wire string |
|---|---|---|
| `Allowed` | 0 | `Allowed` |
| `InspectExtern` | 1 | `InspectExtern` |
| `OutsideExtern` | 2 | `OutsideExtern` |
| `ReservedReturn` | 3 | `ReservedReturn` |
| `NonExternMember` | 4 | `NonExternMember` |

<a id="/declarations/shape/45787465726e497373756573"></a>

### `private shape ExternIssues`

| Field | Type |
|-------|------|
| `InvalidChecks` | `Boolean` |
| `MissingVectors` | `Boolean` |
| `MissingReason` | `Boolean` |

<a id="/declarations/function/4d6973706c61636564496d706c656d656e746174696f6e"></a>

### `private pure MisplacedImplementation`(external: `Boolean`, hasImplementation: `Boolean`): `Boolean`

**Rule:** `!external && hasImplementation`

**Verified behaviors:**

- **only an extern module can bind a file** _[verified]_ — listed examples checked
  - <a id="/functions/MisplacedImplementation/verify/1/row/1"></a>`(external: true, hasImplementation: true)` == false _[verified]_ — returned a value
  - <a id="/functions/MisplacedImplementation/verify/1/row/2"></a>`(external: false, hasImplementation: true)` == true _[verified]_ — returned a value
  - <a id="/functions/MisplacedImplementation/verify/1/row/3"></a>`(external: false, hasImplementation: false)` == false _[verified]_ — returned a value

**Evidence:** no branch outcomes to cover · CC 1

**Mutation:** 3 changes · 3 caught by examples

- `(external: Boolean, hasImplementation: Boolean) -> (hasImplementation: Boolean, external: Boolean)` (occurrence 1) caught by `Trulic.Compiler.Analysis.ExternPolicy.MisplacedImplementation` ["only an extern module can bind a file", row 2](Trulic.Compiler.Analysis.ExternPolicy.md#/functions/MisplacedImplementation/verify/1/row/2)
- `&& -> ||` (occurrence 1) caught by `Trulic.Compiler.Analysis.ExternPolicy.MisplacedImplementation` ["only an extern module can bind a file", row 1](Trulic.Compiler.Analysis.ExternPolicy.md#/functions/MisplacedImplementation/verify/1/row/1), `Trulic.Compiler.Analysis.ExternPolicy.MisplacedImplementation` ["only an extern module can bind a file", row 3](Trulic.Compiler.Analysis.ExternPolicy.md#/functions/MisplacedImplementation/verify/1/row/3)
- `!external -> external` (occurrence 1) caught by `Trulic.Compiler.Analysis.ExternPolicy.MisplacedImplementation` ["only an extern module can bind a file", row 1](Trulic.Compiler.Analysis.ExternPolicy.md#/functions/MisplacedImplementation/verify/1/row/1), `Trulic.Compiler.Analysis.ExternPolicy.MisplacedImplementation` ["only an extern module can bind a file", row 2](Trulic.Compiler.Analysis.ExternPolicy.md#/functions/MisplacedImplementation/verify/1/row/2)

<a id="/declarations/function/506c6163656d656e744f66"></a>

### `private pure PlacementOf`(external: `Boolean`, kind: `String`, returnsResult: `Boolean`): [Placement](Trulic.Compiler.Analysis.ExternPolicy.md#/declarations/enum/506c6163656d656e74)

An extern module admits its functions and their result vocabularies.

**Rule:** decision table

| `external` | `kind` | `returnsResult` | result | shown by |
|---|---|---|---|---|
| `true` | `"extern"` | `_` | `Placement.InspectExtern` | ["the module determines which declarations it admits", row 1](Trulic.Compiler.Analysis.ExternPolicy.md#/functions/PlacementOf/verify/1/row/1) |
| `true` | `"error"` | `_` | `Placement.Allowed` | ["the module determines which declarations it admits", row 2](Trulic.Compiler.Analysis.ExternPolicy.md#/functions/PlacementOf/verify/1/row/2) |
| `true` | `"union"` | `_` | `Placement.Allowed` | ["the module determines which declarations it admits", row 3](Trulic.Compiler.Analysis.ExternPolicy.md#/functions/PlacementOf/verify/1/row/3) |
| `true` | `"enum"` | `_` | `Placement.Allowed` | ["the module determines which declarations it admits", row 4](Trulic.Compiler.Analysis.ExternPolicy.md#/functions/PlacementOf/verify/1/row/4) |
| `true` | `_` | `_` | `Placement.NonExternMember` | ["the module determines which declarations it admits", row 5](Trulic.Compiler.Analysis.ExternPolicy.md#/functions/PlacementOf/verify/1/row/5), ["the module determines which declarations it admits", row 6](Trulic.Compiler.Analysis.ExternPolicy.md#/functions/PlacementOf/verify/1/row/6) |
| `false` | `"extern"` | `_` | `Placement.OutsideExtern` | ["the module determines which declarations it admits", row 7](Trulic.Compiler.Analysis.ExternPolicy.md#/functions/PlacementOf/verify/1/row/7) |
| `false` | `_` | `true` | `Placement.ReservedReturn` | ["the module determines which declarations it admits", row 8](Trulic.Compiler.Analysis.ExternPolicy.md#/functions/PlacementOf/verify/1/row/8) |
| `_` | `_` | `_` | `Placement.Allowed` | ["the module determines which declarations it admits", row 9](Trulic.Compiler.Analysis.ExternPolicy.md#/functions/PlacementOf/verify/1/row/9) |

**Verified behaviors:**

- **the module determines which declarations it admits** _[verified]_ — listed examples checked
  - <a id="/functions/PlacementOf/verify/1/row/1"></a>`(external: true, kind: "extern", returnsResult: false)` == Placement.InspectExtern _[verified]_ — returned a value
  - <a id="/functions/PlacementOf/verify/1/row/2"></a>`(external: true, kind: "error", returnsResult: false)` == Placement.Allowed _[verified]_ — returned a value
  - <a id="/functions/PlacementOf/verify/1/row/3"></a>`(external: true, kind: "union", returnsResult: false)` == Placement.Allowed _[verified]_ — returned a value
  - <a id="/functions/PlacementOf/verify/1/row/4"></a>`(external: true, kind: "enum", returnsResult: false)` == Placement.Allowed _[verified]_ — returned a value
  - <a id="/functions/PlacementOf/verify/1/row/5"></a>`(external: true, kind: "shape", returnsResult: false)` == Placement.NonExternMember _[verified]_ — returned a value
  - <a id="/functions/PlacementOf/verify/1/row/6"></a>`(external: true, kind: "pure", returnsResult: true)` == Placement.NonExternMember _[verified]_ — returned a value
  - <a id="/functions/PlacementOf/verify/1/row/7"></a>`(external: false, kind: "extern", returnsResult: true)` == Placement.OutsideExtern _[verified]_ — returned a value
  - <a id="/functions/PlacementOf/verify/1/row/8"></a>`(external: false, kind: "contextual", returnsResult: true)` == Placement.ReservedReturn _[verified]_ — returned a value
  - <a id="/functions/PlacementOf/verify/1/row/9"></a>`(external: false, kind: "pure", returnsResult: false)` == Placement.Allowed _[verified]_ — returned a value

**Evidence:** 8 outcomes · 8 by rows · CC 8

**Mutation:** 9 changes · 9 caught by examples

- `Placement.InspectExtern -> Placement.OutsideExtern` (occurrence 1) caught by `Trulic.Compiler.Analysis.ExternPolicy.PlacementOf` ["the module determines which declarations it admits", row 1](Trulic.Compiler.Analysis.ExternPolicy.md#/functions/PlacementOf/verify/1/row/1)
- `Placement.Allowed -> Placement.InspectExtern` (occurrence 1) caught by `Trulic.Compiler.Analysis.ExternPolicy.PlacementOf` ["the module determines which declarations it admits", row 2](Trulic.Compiler.Analysis.ExternPolicy.md#/functions/PlacementOf/verify/1/row/2)
- `Placement.Allowed -> Placement.InspectExtern` (occurrence 2) caught by `Trulic.Compiler.Analysis.ExternPolicy.PlacementOf` ["the module determines which declarations it admits", row 3](Trulic.Compiler.Analysis.ExternPolicy.md#/functions/PlacementOf/verify/1/row/3)
- `Placement.Allowed -> Placement.InspectExtern` (occurrence 3) caught by `Trulic.Compiler.Analysis.ExternPolicy.PlacementOf` ["the module determines which declarations it admits", row 4](Trulic.Compiler.Analysis.ExternPolicy.md#/functions/PlacementOf/verify/1/row/4)
- `Placement.NonExternMember -> Placement.Allowed` (occurrence 1) caught by `Trulic.Compiler.Analysis.ExternPolicy.PlacementOf` ["the module determines which declarations it admits", row 5](Trulic.Compiler.Analysis.ExternPolicy.md#/functions/PlacementOf/verify/1/row/5), `Trulic.Compiler.Analysis.ExternPolicy.PlacementOf` ["the module determines which declarations it admits", row 6](Trulic.Compiler.Analysis.ExternPolicy.md#/functions/PlacementOf/verify/1/row/6)
- `(false, "extern", _); (false, _, true) -> (false, _, true); (false, "extern", _)` (occurrence 1) caught by `Trulic.Compiler.Analysis.ExternPolicy.PlacementOf` ["the module determines which declarations it admits", row 7](Trulic.Compiler.Analysis.ExternPolicy.md#/functions/PlacementOf/verify/1/row/7)
- `Placement.OutsideExtern -> Placement.ReservedReturn` (occurrence 1) caught by `Trulic.Compiler.Analysis.ExternPolicy.PlacementOf` ["the module determines which declarations it admits", row 7](Trulic.Compiler.Analysis.ExternPolicy.md#/functions/PlacementOf/verify/1/row/7)
- `Placement.ReservedReturn -> Placement.NonExternMember` (occurrence 1) caught by `Trulic.Compiler.Analysis.ExternPolicy.PlacementOf` ["the module determines which declarations it admits", row 8](Trulic.Compiler.Analysis.ExternPolicy.md#/functions/PlacementOf/verify/1/row/8)
- `Placement.Allowed -> Placement.InspectExtern` (occurrence 4) caught by `Trulic.Compiler.Analysis.ExternPolicy.PlacementOf` ["the module determines which declarations it admits", row 9](Trulic.Compiler.Analysis.ExternPolicy.md#/functions/PlacementOf/verify/1/row/9)

<a id="/declarations/function/496e7370656374"></a>

### `private pure Inspect`(hasChecks: `Boolean`, resultPair: `Boolean`, exported: `Boolean`, hasRows: `Boolean`, reason: `Option<String>`): [ExternIssues](Trulic.Compiler.Analysis.ExternPolicy.md#/declarations/shape/45787465726e497373756573)

**Rule:**

```trulic
ExternIssues {
    InvalidChecks: hasChecks && !resultPair
    MissingVectors: exported && !hasRows
    MissingReason: exported && (reason == None || reason.Trim == "")
}
```

**Verified behaviors:**

- **independent problems on one extern** _[verified]_ — listed examples checked
  - <a id="/functions/Inspect/verify/1/row/1"></a>`(hasChecks: true, resultPair: false, exported: true, hasRows: false, reason: None)` == ExternIssues { InvalidChecks: true, MissingVectors: true, MissingReason: true } — inferred: `None: Option<String>` _[verified]_ — returned a value
    - checks `result.InvalidChecks`, `result.MissingVectors`, `result.MissingReason`
  - <a id="/functions/Inspect/verify/1/row/2"></a>`(hasChecks: true, resultPair: true, exported: true, hasRows: true, reason: Some(" "))` == ExternIssues { InvalidChecks: false, MissingVectors: false, MissingReason: true } _[verified]_ — returned a value
    - checks `result.InvalidChecks`, `result.MissingVectors`, `result.MissingReason`
  - <a id="/functions/Inspect/verify/1/row/3"></a>`(hasChecks: false, resultPair: false, exported: true, hasRows: false, reason: Some("audited"))` == ExternIssues { InvalidChecks: false, MissingVectors: true, MissingReason: false } _[verified]_ — returned a value
    - checks `result.InvalidChecks`, `result.MissingVectors`, `result.MissingReason`
  - <a id="/functions/Inspect/verify/1/row/4"></a>`(hasChecks: true, resultPair: false, exported: false, hasRows: false, reason: None)` == ExternIssues { InvalidChecks: true, MissingVectors: false, MissingReason: false } — inferred: `None: Option<String>` _[verified]_ — returned a value
    - checks `result.InvalidChecks`, `result.MissingVectors`, `result.MissingReason`
  - <a id="/functions/Inspect/verify/1/row/5"></a>`(hasChecks: true, resultPair: true, exported: true, hasRows: true, reason: Some("audited"))` == ExternIssues { InvalidChecks: false, MissingVectors: false, MissingReason: false } _[verified]_ — returned a value
    - checks `result.InvalidChecks`, `result.MissingVectors`, `result.MissingReason`

**Evidence:** no branch outcomes to cover · CC 1

**Mutation:** 12 changes · 10 caught by examples · 2 rejected by the compiler

- `(hasChecks: Boolean, resultPair: Boolean) -> (resultPair: Boolean, hasChecks: Boolean)` (occurrence 1) caught by `Trulic.Compiler.Analysis.ExternPolicy.Inspect` ["independent problems on one extern", row 1](Trulic.Compiler.Analysis.ExternPolicy.md#/functions/Inspect/verify/1/row/1), `Trulic.Compiler.Analysis.ExternPolicy.Inspect` ["independent problems on one extern", row 4](Trulic.Compiler.Analysis.ExternPolicy.md#/functions/Inspect/verify/1/row/4)
- `(resultPair: Boolean, exported: Boolean) -> (exported: Boolean, resultPair: Boolean)` (occurrence 1) caught by `Trulic.Compiler.Analysis.ExternPolicy.Inspect` ["independent problems on one extern", row 1](Trulic.Compiler.Analysis.ExternPolicy.md#/functions/Inspect/verify/1/row/1), `Trulic.Compiler.Analysis.ExternPolicy.Inspect` ["independent problems on one extern", row 3](Trulic.Compiler.Analysis.ExternPolicy.md#/functions/Inspect/verify/1/row/3)
- `(exported: Boolean, hasRows: Boolean) -> (hasRows: Boolean, exported: Boolean)` (occurrence 1) caught by `Trulic.Compiler.Analysis.ExternPolicy.Inspect` ["independent problems on one extern", row 1](Trulic.Compiler.Analysis.ExternPolicy.md#/functions/Inspect/verify/1/row/1), `Trulic.Compiler.Analysis.ExternPolicy.Inspect` ["independent problems on one extern", row 3](Trulic.Compiler.Analysis.ExternPolicy.md#/functions/Inspect/verify/1/row/3)
- `&& -> ||` (occurrence 1) caught by `Trulic.Compiler.Analysis.ExternPolicy.Inspect` ["independent problems on one extern", row 2](Trulic.Compiler.Analysis.ExternPolicy.md#/functions/Inspect/verify/1/row/2), `Trulic.Compiler.Analysis.ExternPolicy.Inspect` ["independent problems on one extern", row 3](Trulic.Compiler.Analysis.ExternPolicy.md#/functions/Inspect/verify/1/row/3), `Trulic.Compiler.Analysis.ExternPolicy.Inspect` ["independent problems on one extern", row 5](Trulic.Compiler.Analysis.ExternPolicy.md#/functions/Inspect/verify/1/row/5)
- `!resultPair -> resultPair` (occurrence 1) caught by `Trulic.Compiler.Analysis.ExternPolicy.Inspect` ["independent problems on one extern", row 1](Trulic.Compiler.Analysis.ExternPolicy.md#/functions/Inspect/verify/1/row/1), `Trulic.Compiler.Analysis.ExternPolicy.Inspect` ["independent problems on one extern", row 2](Trulic.Compiler.Analysis.ExternPolicy.md#/functions/Inspect/verify/1/row/2), `Trulic.Compiler.Analysis.ExternPolicy.Inspect` ["independent problems on one extern", row 4](Trulic.Compiler.Analysis.ExternPolicy.md#/functions/Inspect/verify/1/row/4), `Trulic.Compiler.Analysis.ExternPolicy.Inspect` ["independent problems on one extern", row 5](Trulic.Compiler.Analysis.ExternPolicy.md#/functions/Inspect/verify/1/row/5)
- `&& -> ||` (occurrence 2) caught by `Trulic.Compiler.Analysis.ExternPolicy.Inspect` ["independent problems on one extern", row 2](Trulic.Compiler.Analysis.ExternPolicy.md#/functions/Inspect/verify/1/row/2), `Trulic.Compiler.Analysis.ExternPolicy.Inspect` ["independent problems on one extern", row 4](Trulic.Compiler.Analysis.ExternPolicy.md#/functions/Inspect/verify/1/row/4), `Trulic.Compiler.Analysis.ExternPolicy.Inspect` ["independent problems on one extern", row 5](Trulic.Compiler.Analysis.ExternPolicy.md#/functions/Inspect/verify/1/row/5)
- `!hasRows -> hasRows` (occurrence 1) caught by `Trulic.Compiler.Analysis.ExternPolicy.Inspect` ["independent problems on one extern", row 1](Trulic.Compiler.Analysis.ExternPolicy.md#/functions/Inspect/verify/1/row/1), `Trulic.Compiler.Analysis.ExternPolicy.Inspect` ["independent problems on one extern", row 2](Trulic.Compiler.Analysis.ExternPolicy.md#/functions/Inspect/verify/1/row/2), `Trulic.Compiler.Analysis.ExternPolicy.Inspect` ["independent problems on one extern", row 3](Trulic.Compiler.Analysis.ExternPolicy.md#/functions/Inspect/verify/1/row/3), `Trulic.Compiler.Analysis.ExternPolicy.Inspect` ["independent problems on one extern", row 5](Trulic.Compiler.Analysis.ExternPolicy.md#/functions/Inspect/verify/1/row/5)
- `&& -> ||` (occurrence 3) caught by `Trulic.Compiler.Analysis.ExternPolicy.Inspect` ["independent problems on one extern", row 3](Trulic.Compiler.Analysis.ExternPolicy.md#/functions/Inspect/verify/1/row/3), `Trulic.Compiler.Analysis.ExternPolicy.Inspect` ["independent problems on one extern", row 4](Trulic.Compiler.Analysis.ExternPolicy.md#/functions/Inspect/verify/1/row/4), `Trulic.Compiler.Analysis.ExternPolicy.Inspect` ["independent problems on one extern", row 5](Trulic.Compiler.Analysis.ExternPolicy.md#/functions/Inspect/verify/1/row/5)
- `== -> !=` (occurrence 2) caught by `Trulic.Compiler.Analysis.ExternPolicy.Inspect` ["independent problems on one extern", row 2](Trulic.Compiler.Analysis.ExternPolicy.md#/functions/Inspect/verify/1/row/2), `Trulic.Compiler.Analysis.ExternPolicy.Inspect` ["independent problems on one extern", row 3](Trulic.Compiler.Analysis.ExternPolicy.md#/functions/Inspect/verify/1/row/3), `Trulic.Compiler.Analysis.ExternPolicy.Inspect` ["independent problems on one extern", row 5](Trulic.Compiler.Analysis.ExternPolicy.md#/functions/Inspect/verify/1/row/5)
- `reason.Trim -> reason` (occurrence 1) caught by `Trulic.Compiler.Analysis.ExternPolicy.Inspect` ["independent problems on one extern", row 2](Trulic.Compiler.Analysis.ExternPolicy.md#/functions/Inspect/verify/1/row/2)

## Verification work

- `Trulic.Compiler.Analysis.ExternPolicy.PlacementOf` arguments · routine check · reached the input budget. Distinct inputs 11 of 11, checked 11, excluded 0, lost 0. Evaluator calls 11. Evaluator only. Sources Example 9, Boundary 1, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Compiler.Analysis.ExternPolicy.Inspect` arguments · routine check · reached the input budget. Distinct inputs 11 of 11, checked 11, excluded 0, lost 0. Evaluator calls 11. Evaluator only. Sources Example 5, Boundary 7, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Compiler.Analysis.ExternPolicy.MisplacedImplementation` arguments · routine check · checked the full admitted domain. Population 4 before admission. Distinct inputs 4 of 4, checked 4, excluded 0, lost 0. Evaluator calls 4. Evaluator only. Sources Example 3, Enumeration 2, Draw 1. Independent draws 1. Generator 5, seed 42.
- Exploration · questions 3, failures 0, unresolved 2.
- Inputs from the budget 26. Evaluator calls 26, emitted calls 0, reused observations 0.
- Engine agreements 0, shared defects 0, disagreements 0. Lost inputs 0.

Exploration does not prove a claim. Counts exclude fresh confirmation, reduction and draft comparisons. One input can have several sources.

<a id="/evidence"></a>

## Module evidence

**Evidence:** 8 outcomes · 8 by rows · CC 10

**Mutation:** 24 changes · 22 caught by examples · 2 rejected by the compiler

## Trust

No trust entries.

