# Module: Trulic.Compiler.Analysis.IdentityPolicy

[Source file](../../src/Trulic.Compiler/Analysis/IdentityPolicy.trulic)

_Project: `src/Trulic.Compiler`_

## Scenarios

- field names match exactly and retain declaration order · `SelectIdentity` · verified
- an explicit identity can use a different order · `SelectIdentity` · verified
- specific errors precede the general restriction · `FieldKind` · verified

**Evidence in this build** · source `ae7f33a8fe28`

- **Build:** passed
- **Examples:** 14 passed ([SelectIdentity](Trulic.Compiler.Analysis.IdentityPolicy.md#/declarations/function/53656c6563744964656e74697479) 8, [FieldKind](Trulic.Compiler.Analysis.IdentityPolicy.md#/declarations/function/4669656c644b696e64) 6)
- **Claims about all inputs:** none
- **Outcomes:** 14 of 14 with passing evidence (14 by examples: [SelectIdentity](Trulic.Compiler.Analysis.IdentityPolicy.md#/declarations/function/53656c6563744964656e74697479) 7, [FieldKind](Trulic.Compiler.Analysis.IdentityPolicy.md#/declarations/function/4669656c644b696e64) 7)
- **Would we notice a change?** [19 changes](Trulic.Compiler.Analysis.IdentityPolicy.md#/evidence) · 19 detected
- **Assumptions and limits:** none listed in the trust report

## Private

Only this module uses these declarations: another module cannot import them, and the host cannot call or name them.

<a id="/declarations/union/4964656e7469747953656c656374696f6e"></a>

### `private union IdentitySelection`

- **`Selected`(Names: `List<String>`)**
- **`Missing`(Names: `List<String>`)**
- **`Ambiguous`(Names: `List<String>`)**
- **`NoIdentity`**

<a id="/declarations/enum/4964656e746974794669656c64"></a>

### `private enum IdentityField`

| Member | Value | Wire string |
|---|---|---|
| `Scalar` | 0 | `Scalar` |
| `Optional` | 1 | `Optional` |
| `Collection` | 2 | `Collection` |
| `Generic` | 3 | `Generic` |

<a id="/declarations/shape/4964656e746974794b6579"></a>

### `private shape IdentityKey`

| Field | Type |
|-------|------|
| `Name` | `String` |
| `Found` | `Boolean` |

<a id="/declarations/function/53656c6563744964656e74697479"></a>

### `private pure SelectIdentity`(owner: `String`, fields: `List<String>`, declared: Option\<List\<[IdentityKey](Trulic.Compiler.Analysis.IdentityPolicy.md#/declarations/shape/4964656e746974794b6579)\>\>): [IdentitySelection](Trulic.Compiler.Analysis.IdentityPolicy.md#/declarations/union/4964656e7469747953656c656374696f6e)

An explicit identity takes precedence. Only inference needs the list of fields in declaration order.

**Rule:**

<details><summary>Source</summary>

```trulic
{
    if (declared != None) {
        let absent = declared.filter(key => !key.Found).map(key => key.Name)
        if (absent.Length > 0) {
            return IdentitySelection.Missing(absent)
        }
        return IdentitySelection.Selected(declared.map(key => key.Name))
    }
    let conventional = owner + "Id"
    let candidates = fields.filter(name => name == "Id" || name == conventional)
    return match candidates.Length {
        0 => IdentitySelection.NoIdentity
        1 => IdentitySelection.Selected(candidates)
        _ => IdentitySelection.Ambiguous(candidates)
    }
}
```

</details>

**Verified behaviors:**

- **field names match exactly and retain declaration order** _[verified]_ — listed examples checked
  - <a id="/functions/SelectIdentity/verify/1/row/1"></a>`("Order", ["ID", "OrderID", "ClientId"], None)` == IdentitySelection.NoIdentity — inferred: `None: Option<List<IdentityKey>>` _[verified]_ — returned a value
  - <a id="/functions/SelectIdentity/verify/1/row/2"></a>`("Order", ["Id", "ClientId"], None)` == IdentitySelection.Selected(["Id"]) — inferred: `None: Option<List<IdentityKey>>` _[verified]_ — returned a value
  - <a id="/functions/SelectIdentity/verify/1/row/3"></a>`("Order", ["OrderId"], None)` == IdentitySelection.Selected(["OrderId"]) — inferred: `None: Option<List<IdentityKey>>` _[verified]_ — returned a value
  - <a id="/functions/SelectIdentity/verify/1/row/4"></a>`("Order", ["OrderId", "Id"], None)` == IdentitySelection.Ambiguous(["OrderId", "Id"]) — inferred: `None: Option<List<IdentityKey>>` _[verified]_ — returned a value
  - <a id="/functions/SelectIdentity/verify/1/row/5"></a>`("Order", ["Id", "Id"], None)` == IdentitySelection.Ambiguous(["Id", "Id"]) — inferred: `None: Option<List<IdentityKey>>` _[verified]_ — returned a value
- **an explicit identity can use a different order** _[verified]_ — listed examples checked
  - <a id="/functions/SelectIdentity/verify/2/row/1"></a>`("Order", [], Some([IdentityKey { Name: "Store", Found: true }, IdentityKey { Name: "OrderId", Found: true }]))` == IdentitySelection.Selected(["Store", "OrderId"]) — inferred: `[]: List<String>` _[verified]_ — returned a value
  - <a id="/functions/SelectIdentity/verify/2/row/2"></a>`("Order", [], Some([IdentityKey { Name: "Store", Found: false }, IdentityKey { Name: "Id", Found: true }, IdentityKey { Name: "Number", Found: false }]))` == IdentitySelection.Missing(["Store", "Number"]) — inferred: `[]: List<String>` _[verified]_ — returned a value
  - <a id="/functions/SelectIdentity/verify/2/row/3"></a>`("Order", [], Some([]))` == IdentitySelection.Selected([]) — inferred: `[]: List<String>`, `Some([]): Option<List<IdentityKey>>` _[verified]_ — returned a value

**Evidence:** 7 outcomes · 7 by rows · CC 5

**Mutation:** 12 changes · 11 caught by examples · 1 rejected by the compiler

- `if (declared != None) { … } -> (removed)` (occurrence 1) caught by `Trulic.Compiler.Analysis.IdentityPolicy.SelectIdentity` ["an explicit identity can use a different order", row 1](Trulic.Compiler.Analysis.IdentityPolicy.md#/functions/SelectIdentity/verify/2/row/1), `Trulic.Compiler.Analysis.IdentityPolicy.SelectIdentity` ["an explicit identity can use a different order", row 2](Trulic.Compiler.Analysis.IdentityPolicy.md#/functions/SelectIdentity/verify/2/row/2), `Trulic.Compiler.Analysis.IdentityPolicy.SelectIdentity` ["an explicit identity can use a different order", row 3](Trulic.Compiler.Analysis.IdentityPolicy.md#/functions/SelectIdentity/verify/2/row/3)
- `!key.Found -> key.Found` (occurrence 1) caught by `Trulic.Compiler.Analysis.IdentityPolicy.SelectIdentity` ["an explicit identity can use a different order", row 1](Trulic.Compiler.Analysis.IdentityPolicy.md#/functions/SelectIdentity/verify/2/row/1), `Trulic.Compiler.Analysis.IdentityPolicy.SelectIdentity` ["an explicit identity can use a different order", row 2](Trulic.Compiler.Analysis.IdentityPolicy.md#/functions/SelectIdentity/verify/2/row/2)
- `if (absent.Length > 0) { … } -> (removed)` (occurrence 1) caught by `Trulic.Compiler.Analysis.IdentityPolicy.SelectIdentity` ["an explicit identity can use a different order", row 2](Trulic.Compiler.Analysis.IdentityPolicy.md#/functions/SelectIdentity/verify/2/row/2)
- `> -> >=` (occurrence 1) caught by `Trulic.Compiler.Analysis.IdentityPolicy.SelectIdentity` ["an explicit identity can use a different order", row 1](Trulic.Compiler.Analysis.IdentityPolicy.md#/functions/SelectIdentity/verify/2/row/1), `Trulic.Compiler.Analysis.IdentityPolicy.SelectIdentity` ["an explicit identity can use a different order", row 3](Trulic.Compiler.Analysis.IdentityPolicy.md#/functions/SelectIdentity/verify/2/row/3)
- `IdentitySelection.Missing(absent) -> IdentitySelection.Ambiguous(absent)` (occurrence 1) caught by `Trulic.Compiler.Analysis.IdentityPolicy.SelectIdentity` ["an explicit identity can use a different order", row 2](Trulic.Compiler.Analysis.IdentityPolicy.md#/functions/SelectIdentity/verify/2/row/2)
- `IdentitySelection.Selected(declared.map(key => key.Name)) -> IdentitySelection.Missing(declared.map(key => key.Name))` (occurrence 1) caught by `Trulic.Compiler.Analysis.IdentityPolicy.SelectIdentity` ["an explicit identity can use a different order", row 1](Trulic.Compiler.Analysis.IdentityPolicy.md#/functions/SelectIdentity/verify/2/row/1), `Trulic.Compiler.Analysis.IdentityPolicy.SelectIdentity` ["an explicit identity can use a different order", row 3](Trulic.Compiler.Analysis.IdentityPolicy.md#/functions/SelectIdentity/verify/2/row/3)
- `|| -> &&` (occurrence 1) caught by `Trulic.Compiler.Analysis.IdentityPolicy.SelectIdentity` ["field names match exactly and retain declaration order", row 2](Trulic.Compiler.Analysis.IdentityPolicy.md#/functions/SelectIdentity/verify/1/row/2), `Trulic.Compiler.Analysis.IdentityPolicy.SelectIdentity` ["field names match exactly and retain declaration order", row 3](Trulic.Compiler.Analysis.IdentityPolicy.md#/functions/SelectIdentity/verify/1/row/3), `Trulic.Compiler.Analysis.IdentityPolicy.SelectIdentity` ["field names match exactly and retain declaration order", row 4](Trulic.Compiler.Analysis.IdentityPolicy.md#/functions/SelectIdentity/verify/1/row/4), `Trulic.Compiler.Analysis.IdentityPolicy.SelectIdentity` ["field names match exactly and retain declaration order", row 5](Trulic.Compiler.Analysis.IdentityPolicy.md#/functions/SelectIdentity/verify/1/row/5)
- `== -> !=` (occurrence 1) caught by `Trulic.Compiler.Analysis.IdentityPolicy.SelectIdentity` ["field names match exactly and retain declaration order", row 1](Trulic.Compiler.Analysis.IdentityPolicy.md#/functions/SelectIdentity/verify/1/row/1), `Trulic.Compiler.Analysis.IdentityPolicy.SelectIdentity` ["field names match exactly and retain declaration order", row 2](Trulic.Compiler.Analysis.IdentityPolicy.md#/functions/SelectIdentity/verify/1/row/2), `Trulic.Compiler.Analysis.IdentityPolicy.SelectIdentity` ["field names match exactly and retain declaration order", row 4](Trulic.Compiler.Analysis.IdentityPolicy.md#/functions/SelectIdentity/verify/1/row/4), `Trulic.Compiler.Analysis.IdentityPolicy.SelectIdentity` ["field names match exactly and retain declaration order", row 5](Trulic.Compiler.Analysis.IdentityPolicy.md#/functions/SelectIdentity/verify/1/row/5)
- `== -> !=` (occurrence 2) caught by `Trulic.Compiler.Analysis.IdentityPolicy.SelectIdentity` ["field names match exactly and retain declaration order", row 1](Trulic.Compiler.Analysis.IdentityPolicy.md#/functions/SelectIdentity/verify/1/row/1), `Trulic.Compiler.Analysis.IdentityPolicy.SelectIdentity` ["field names match exactly and retain declaration order", row 2](Trulic.Compiler.Analysis.IdentityPolicy.md#/functions/SelectIdentity/verify/1/row/2), `Trulic.Compiler.Analysis.IdentityPolicy.SelectIdentity` ["field names match exactly and retain declaration order", row 3](Trulic.Compiler.Analysis.IdentityPolicy.md#/functions/SelectIdentity/verify/1/row/3), `Trulic.Compiler.Analysis.IdentityPolicy.SelectIdentity` ["field names match exactly and retain declaration order", row 4](Trulic.Compiler.Analysis.IdentityPolicy.md#/functions/SelectIdentity/verify/1/row/4)
- `IdentitySelection.Selected(candidates) -> IdentitySelection.Missing(candidates)` (occurrence 1) caught by `Trulic.Compiler.Analysis.IdentityPolicy.SelectIdentity` ["field names match exactly and retain declaration order", row 2](Trulic.Compiler.Analysis.IdentityPolicy.md#/functions/SelectIdentity/verify/1/row/2), `Trulic.Compiler.Analysis.IdentityPolicy.SelectIdentity` ["field names match exactly and retain declaration order", row 3](Trulic.Compiler.Analysis.IdentityPolicy.md#/functions/SelectIdentity/verify/1/row/3)
- `IdentitySelection.Ambiguous(candidates) -> IdentitySelection.Selected(candidates)` (occurrence 1) caught by `Trulic.Compiler.Analysis.IdentityPolicy.SelectIdentity` ["field names match exactly and retain declaration order", row 4](Trulic.Compiler.Analysis.IdentityPolicy.md#/functions/SelectIdentity/verify/1/row/4), `Trulic.Compiler.Analysis.IdentityPolicy.SelectIdentity` ["field names match exactly and retain declaration order", row 5](Trulic.Compiler.Analysis.IdentityPolicy.md#/functions/SelectIdentity/verify/1/row/5)

<a id="/declarations/function/4669656c644b696e64"></a>

### `private pure FieldKind`(head: `String`, generic: `Boolean`): [IdentityField](Trulic.Compiler.Analysis.IdentityPolicy.md#/declarations/enum/4964656e746974794669656c64)

**Rule:** cases of `head`

| case | result | shown by |
|---|---|---|
| `"Option"` | `IdentityField.Optional` | ["specific errors precede the general restriction", row 1](Trulic.Compiler.Analysis.IdentityPolicy.md#/functions/FieldKind/verify/1/row/1) |
| `"Set"` | `IdentityField.Collection` | ["specific errors precede the general restriction", row 2](Trulic.Compiler.Analysis.IdentityPolicy.md#/functions/FieldKind/verify/1/row/2) |
| `"List"` | `IdentityField.Collection` | ["specific errors precede the general restriction", row 3](Trulic.Compiler.Analysis.IdentityPolicy.md#/functions/FieldKind/verify/1/row/3) |
| `"Map"` | `IdentityField.Collection` | ["specific errors precede the general restriction", row 4](Trulic.Compiler.Analysis.IdentityPolicy.md#/functions/FieldKind/verify/1/row/4) |
| `_` | `generic ? IdentityField.Generic : IdentityField.Scalar` | ["specific errors precede the general restriction", row 5](Trulic.Compiler.Analysis.IdentityPolicy.md#/functions/FieldKind/verify/1/row/5), ["specific errors precede the general restriction", row 6](Trulic.Compiler.Analysis.IdentityPolicy.md#/functions/FieldKind/verify/1/row/6) |

**Verified behaviors:**

- **specific errors precede the general restriction** _[verified]_ — listed examples checked
  - <a id="/functions/FieldKind/verify/1/row/1"></a>`("Option", true)` == IdentityField.Optional _[verified]_ — returned a value
  - <a id="/functions/FieldKind/verify/1/row/2"></a>`("Set", true)` == IdentityField.Collection _[verified]_ — returned a value
  - <a id="/functions/FieldKind/verify/1/row/3"></a>`("List", true)` == IdentityField.Collection _[verified]_ — returned a value
  - <a id="/functions/FieldKind/verify/1/row/4"></a>`("Map", true)` == IdentityField.Collection _[verified]_ — returned a value
  - <a id="/functions/FieldKind/verify/1/row/5"></a>`("Box", true)` == IdentityField.Generic _[verified]_ — returned a value
  - <a id="/functions/FieldKind/verify/1/row/6"></a>`("OrderId", false)` == IdentityField.Scalar _[verified]_ — returned a value

**Evidence:** 7 outcomes · 7 by rows · CC 6

**Mutation:** 7 changes · 7 caught by examples

- `IdentityField.Optional -> IdentityField.Collection` (occurrence 1) caught by `Trulic.Compiler.Analysis.IdentityPolicy.FieldKind` ["specific errors precede the general restriction", row 1](Trulic.Compiler.Analysis.IdentityPolicy.md#/functions/FieldKind/verify/1/row/1)
- `IdentityField.Collection -> IdentityField.Generic` (occurrence 1) caught by `Trulic.Compiler.Analysis.IdentityPolicy.FieldKind` ["specific errors precede the general restriction", row 2](Trulic.Compiler.Analysis.IdentityPolicy.md#/functions/FieldKind/verify/1/row/2)
- `IdentityField.Collection -> IdentityField.Generic` (occurrence 2) caught by `Trulic.Compiler.Analysis.IdentityPolicy.FieldKind` ["specific errors precede the general restriction", row 3](Trulic.Compiler.Analysis.IdentityPolicy.md#/functions/FieldKind/verify/1/row/3)
- `IdentityField.Collection -> IdentityField.Generic` (occurrence 3) caught by `Trulic.Compiler.Analysis.IdentityPolicy.FieldKind` ["specific errors precede the general restriction", row 4](Trulic.Compiler.Analysis.IdentityPolicy.md#/functions/FieldKind/verify/1/row/4)
- `generic ? … -> !generic ? …` (occurrence 1) caught by `Trulic.Compiler.Analysis.IdentityPolicy.FieldKind` ["specific errors precede the general restriction", row 5](Trulic.Compiler.Analysis.IdentityPolicy.md#/functions/FieldKind/verify/1/row/5), `Trulic.Compiler.Analysis.IdentityPolicy.FieldKind` ["specific errors precede the general restriction", row 6](Trulic.Compiler.Analysis.IdentityPolicy.md#/functions/FieldKind/verify/1/row/6)
- `IdentityField.Generic -> IdentityField.Scalar` (occurrence 1) caught by `Trulic.Compiler.Analysis.IdentityPolicy.FieldKind` ["specific errors precede the general restriction", row 5](Trulic.Compiler.Analysis.IdentityPolicy.md#/functions/FieldKind/verify/1/row/5)
- `IdentityField.Scalar -> IdentityField.Optional` (occurrence 1) caught by `Trulic.Compiler.Analysis.IdentityPolicy.FieldKind` ["specific errors precede the general restriction", row 6](Trulic.Compiler.Analysis.IdentityPolicy.md#/functions/FieldKind/verify/1/row/6)

## Verification work

- `Trulic.Compiler.Analysis.IdentityPolicy.SelectIdentity` arguments · routine check · reached the input budget. Distinct inputs 11 of 11, checked 11, excluded 0, lost 0. Evaluator calls 11. Evaluator only. Sources Example 8, Boundary 2, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Compiler.Analysis.IdentityPolicy.FieldKind` arguments · routine check · reached the input budget. Distinct inputs 11 of 11, checked 11, excluded 0, lost 0. Evaluator calls 11. Evaluator only. Sources Example 6, Boundary 7, Draw 5. Independent draws 1. Generator 5, seed 42.
- Exploration · questions 2, failures 0, unresolved 2.
- Inputs from the budget 22. Evaluator calls 22, emitted calls 0, reused observations 0.
- Engine agreements 0, shared defects 0, disagreements 0. Lost inputs 0.

Exploration does not prove a claim. Counts exclude fresh confirmation, reduction and draft comparisons. One input can have several sources.

<a id="/evidence"></a>

## Module evidence

**Evidence:** 14 outcomes · 14 by rows · CC 11

**Mutation:** 19 changes · 18 caught by examples · 1 rejected by the compiler

## Trust

No trust entries.

