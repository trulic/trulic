# Module: Trulic.Lsp.LspPolicy

[Source file](../../src/Trulic.Lsp/LspPolicy.trulic)

_Project: `src/Trulic.Lsp`_

## Rationale

> Single source of truth for how Trulic's symbol vocabulary renders in
> the Language Server Protocol: which LSP completion-item kind each
> completion suggestion carries, and which LSP symbol kind each
> declaration gets in the document outline. The handlers call the
> functions generated from this module instead of keeping their own
> switch — the toolchain is its own first adopter.

## Scenarios

- Completion kind rendering · `CompletionRendering` · verified
- Outline symbol rendering · `SymbolRendering` · verified

**Evidence in this build** · source `c4d4bd6c87c9`

- **Build:** passed
- **Examples:** 20 passed ([CompletionRendering](Trulic.Lsp.LspPolicy.md#/declarations/function/436f6d706c6574696f6e52656e646572696e67) 7, [SymbolRendering](Trulic.Lsp.LspPolicy.md#/declarations/function/53796d626f6c52656e646572696e67) 13)
- **Claims about all inputs:** none
- **Outcomes:** 20 of 20 with passing evidence (20 by examples: [CompletionRendering](Trulic.Lsp.LspPolicy.md#/declarations/function/436f6d706c6574696f6e52656e646572696e67) 7, [SymbolRendering](Trulic.Lsp.LspPolicy.md#/declarations/function/53796d626f6c52656e646572696e67) 13)
- **Would we notice a change?** [20 changes](Trulic.Lsp.LspPolicy.md#/evidence) · 20 detected
- **Assumptions and limits:** none listed in the trust report

## Functions

<a id="/declarations/function/436f6d706c6574696f6e52656e646572696e67"></a>

### `pure CompletionRendering`(kind: [CompletionKind](Trulic.Lsp.LspPolicy.md#/declarations/union/436f6d706c6574696f6e4b696e64)): [LspCompletionKind](Trulic.Lsp.LspPolicy.md#/declarations/union/4c7370436f6d706c6574696f6e4b696e64)

How a completion suggestion renders in the LSP vocabulary. Types map
to Class — the closest protocol kind for shapes/entities/unions alike.

**Rule:** cases of `kind`

| case | result | shown by |
|---|---|---|
| `Keyword` | `LspCompletionKind.Keyword` | ["Completion kind rendering", row 1](Trulic.Lsp.LspPolicy.md#/functions/CompletionRendering/verify/1/row/1) |
| `Type` | `LspCompletionKind.Class` | ["Completion kind rendering", row 2](Trulic.Lsp.LspPolicy.md#/functions/CompletionRendering/verify/1/row/2) |
| `Function` | `LspCompletionKind.Function` | ["Completion kind rendering", row 3](Trulic.Lsp.LspPolicy.md#/functions/CompletionRendering/verify/1/row/3) |
| `Constant` | `LspCompletionKind.Constant` | ["Completion kind rendering", row 4](Trulic.Lsp.LspPolicy.md#/functions/CompletionRendering/verify/1/row/4) |
| `Field` | `LspCompletionKind.Field` | ["Completion kind rendering", row 5](Trulic.Lsp.LspPolicy.md#/functions/CompletionRendering/verify/1/row/5) |
| `Variable` | `LspCompletionKind.Variable` | ["Completion kind rendering", row 6](Trulic.Lsp.LspPolicy.md#/functions/CompletionRendering/verify/1/row/6) |
| `EnumMember` | `LspCompletionKind.EnumMember` | ["Completion kind rendering", row 7](Trulic.Lsp.LspPolicy.md#/functions/CompletionRendering/verify/1/row/7) |

**Verified behaviors:**

- **Completion kind rendering** _[verified]_ — listed examples checked
  - <a id="/functions/CompletionRendering/verify/1/row/1"></a>`CompletionKind.Keyword` == LspCompletionKind.Keyword _[verified]_ — returned a value
  - <a id="/functions/CompletionRendering/verify/1/row/2"></a>`CompletionKind.Type` == LspCompletionKind.Class _[verified]_ — returned a value
  - <a id="/functions/CompletionRendering/verify/1/row/3"></a>`CompletionKind.Function` == LspCompletionKind.Function _[verified]_ — returned a value
  - <a id="/functions/CompletionRendering/verify/1/row/4"></a>`CompletionKind.Constant` == LspCompletionKind.Constant _[verified]_ — returned a value
  - <a id="/functions/CompletionRendering/verify/1/row/5"></a>`CompletionKind.Field` == LspCompletionKind.Field _[verified]_ — returned a value
  - <a id="/functions/CompletionRendering/verify/1/row/6"></a>`CompletionKind.Variable` == LspCompletionKind.Variable _[verified]_ — returned a value
  - <a id="/functions/CompletionRendering/verify/1/row/7"></a>`CompletionKind.EnumMember` == LspCompletionKind.EnumMember _[verified]_ — returned a value

**Evidence:** 7 outcomes · 7 by rows · CC 7

**Mutation:** 7 changes · 7 caught by examples

- `LspCompletionKind.Keyword -> LspCompletionKind.Class` (occurrence 1) caught by `Trulic.Lsp.LspPolicy.CompletionRendering` ["Completion kind rendering", row 1](Trulic.Lsp.LspPolicy.md#/functions/CompletionRendering/verify/1/row/1)
- `LspCompletionKind.Class -> LspCompletionKind.Function` (occurrence 1) caught by `Trulic.Lsp.LspPolicy.CompletionRendering` ["Completion kind rendering", row 2](Trulic.Lsp.LspPolicy.md#/functions/CompletionRendering/verify/1/row/2)
- `LspCompletionKind.Function -> LspCompletionKind.Constant` (occurrence 1) caught by `Trulic.Lsp.LspPolicy.CompletionRendering` ["Completion kind rendering", row 3](Trulic.Lsp.LspPolicy.md#/functions/CompletionRendering/verify/1/row/3)
- `LspCompletionKind.Constant -> LspCompletionKind.Field` (occurrence 1) caught by `Trulic.Lsp.LspPolicy.CompletionRendering` ["Completion kind rendering", row 4](Trulic.Lsp.LspPolicy.md#/functions/CompletionRendering/verify/1/row/4)
- `LspCompletionKind.Field -> LspCompletionKind.Variable` (occurrence 1) caught by `Trulic.Lsp.LspPolicy.CompletionRendering` ["Completion kind rendering", row 5](Trulic.Lsp.LspPolicy.md#/functions/CompletionRendering/verify/1/row/5)
- `LspCompletionKind.Variable -> LspCompletionKind.EnumMember` (occurrence 1) caught by `Trulic.Lsp.LspPolicy.CompletionRendering` ["Completion kind rendering", row 6](Trulic.Lsp.LspPolicy.md#/functions/CompletionRendering/verify/1/row/6)
- `LspCompletionKind.EnumMember -> LspCompletionKind.Keyword` (occurrence 1) caught by `Trulic.Lsp.LspPolicy.CompletionRendering` ["Completion kind rendering", row 7](Trulic.Lsp.LspPolicy.md#/functions/CompletionRendering/verify/1/row/7)

<a id="/declarations/function/53796d626f6c52656e646572696e67"></a>

### `pure SymbolRendering`(decl: [OutlineDecl](Trulic.Lsp.LspPolicy.md#/declarations/union/4f75746c696e654465636c)): [LspSymbolKind](Trulic.Lsp.LspPolicy.md#/declarations/union/4c737053796d626f6c4b696e64)

How each outline construct renders as an LSP symbol kind: unions and
error sets are enums (closed variant sets), traits are interfaces,
aliases borrow TypeParameter and tags borrow Key — the protocol has no
closer kinds for those two.

**Rule:** cases of `decl`

| case | result | shown by |
|---|---|---|
| `Module` | `LspSymbolKind.Module` | ["Outline symbol rendering", row 1](Trulic.Lsp.LspPolicy.md#/functions/SymbolRendering/verify/1/row/1) |
| `Shape` | `LspSymbolKind.Class` | ["Outline symbol rendering", row 2](Trulic.Lsp.LspPolicy.md#/functions/SymbolRendering/verify/1/row/2) |
| `Union` | `LspSymbolKind.Enum` | ["Outline symbol rendering", row 3](Trulic.Lsp.LspPolicy.md#/functions/SymbolRendering/verify/1/row/3) |
| `Enum` | `LspSymbolKind.Enum` | ["Outline symbol rendering", row 4](Trulic.Lsp.LspPolicy.md#/functions/SymbolRendering/verify/1/row/4) |
| `Error` | `LspSymbolKind.Enum` | ["Outline symbol rendering", row 5](Trulic.Lsp.LspPolicy.md#/functions/SymbolRendering/verify/1/row/5) |
| `Trait` | `LspSymbolKind.Interface` | ["Outline symbol rendering", row 6](Trulic.Lsp.LspPolicy.md#/functions/SymbolRendering/verify/1/row/6) |
| `Function` | `LspSymbolKind.Function` | ["Outline symbol rendering", row 7](Trulic.Lsp.LspPolicy.md#/functions/SymbolRendering/verify/1/row/7) |
| `Constant` | `LspSymbolKind.Constant` | ["Outline symbol rendering", row 8](Trulic.Lsp.LspPolicy.md#/functions/SymbolRendering/verify/1/row/8) |
| `TypeAlias` | `LspSymbolKind.TypeParameter` | ["Outline symbol rendering", row 9](Trulic.Lsp.LspPolicy.md#/functions/SymbolRendering/verify/1/row/9) |
| `Tag` | `LspSymbolKind.Key` | ["Outline symbol rendering", row 10](Trulic.Lsp.LspPolicy.md#/functions/SymbolRendering/verify/1/row/10) |
| `Field` | `LspSymbolKind.Field` | ["Outline symbol rendering", row 11](Trulic.Lsp.LspPolicy.md#/functions/SymbolRendering/verify/1/row/11) |
| `Variant` | `LspSymbolKind.EnumMember` | ["Outline symbol rendering", row 12](Trulic.Lsp.LspPolicy.md#/functions/SymbolRendering/verify/1/row/12) |
| `Member` | `LspSymbolKind.EnumMember` | ["Outline symbol rendering", row 13](Trulic.Lsp.LspPolicy.md#/functions/SymbolRendering/verify/1/row/13) |

**Verified behaviors:**

- **Outline symbol rendering** _[verified]_ — listed examples checked
  - <a id="/functions/SymbolRendering/verify/1/row/1"></a>`OutlineDecl.Module` == LspSymbolKind.Module _[verified]_ — returned a value
  - <a id="/functions/SymbolRendering/verify/1/row/2"></a>`OutlineDecl.Shape` == LspSymbolKind.Class _[verified]_ — returned a value
  - <a id="/functions/SymbolRendering/verify/1/row/3"></a>`OutlineDecl.Union` == LspSymbolKind.Enum _[verified]_ — returned a value
  - <a id="/functions/SymbolRendering/verify/1/row/4"></a>`OutlineDecl.Enum` == LspSymbolKind.Enum _[verified]_ — returned a value
  - <a id="/functions/SymbolRendering/verify/1/row/5"></a>`OutlineDecl.Error` == LspSymbolKind.Enum _[verified]_ — returned a value
  - <a id="/functions/SymbolRendering/verify/1/row/6"></a>`OutlineDecl.Trait` == LspSymbolKind.Interface _[verified]_ — returned a value
  - <a id="/functions/SymbolRendering/verify/1/row/7"></a>`OutlineDecl.Function` == LspSymbolKind.Function _[verified]_ — returned a value
  - <a id="/functions/SymbolRendering/verify/1/row/8"></a>`OutlineDecl.Constant` == LspSymbolKind.Constant _[verified]_ — returned a value
  - <a id="/functions/SymbolRendering/verify/1/row/9"></a>`OutlineDecl.TypeAlias` == LspSymbolKind.TypeParameter _[verified]_ — returned a value
  - <a id="/functions/SymbolRendering/verify/1/row/10"></a>`OutlineDecl.Tag` == LspSymbolKind.Key _[verified]_ — returned a value
  - <a id="/functions/SymbolRendering/verify/1/row/11"></a>`OutlineDecl.Field` == LspSymbolKind.Field _[verified]_ — returned a value
  - <a id="/functions/SymbolRendering/verify/1/row/12"></a>`OutlineDecl.Variant` == LspSymbolKind.EnumMember _[verified]_ — returned a value
  - <a id="/functions/SymbolRendering/verify/1/row/13"></a>`OutlineDecl.Member` == LspSymbolKind.EnumMember _[verified]_ — returned a value

**Evidence:** 13 outcomes · 13 by rows · CC 13

**Mutation:** 13 changes · 13 caught by examples

- `LspSymbolKind.Module -> LspSymbolKind.Class` (occurrence 1) caught by `Trulic.Lsp.LspPolicy.SymbolRendering` ["Outline symbol rendering", row 1](Trulic.Lsp.LspPolicy.md#/functions/SymbolRendering/verify/1/row/1)
- `LspSymbolKind.Class -> LspSymbolKind.Enum` (occurrence 1) caught by `Trulic.Lsp.LspPolicy.SymbolRendering` ["Outline symbol rendering", row 2](Trulic.Lsp.LspPolicy.md#/functions/SymbolRendering/verify/1/row/2)
- `LspSymbolKind.Enum -> LspSymbolKind.Interface` (occurrence 1) caught by `Trulic.Lsp.LspPolicy.SymbolRendering` ["Outline symbol rendering", row 3](Trulic.Lsp.LspPolicy.md#/functions/SymbolRendering/verify/1/row/3)
- `LspSymbolKind.Enum -> LspSymbolKind.Interface` (occurrence 2) caught by `Trulic.Lsp.LspPolicy.SymbolRendering` ["Outline symbol rendering", row 4](Trulic.Lsp.LspPolicy.md#/functions/SymbolRendering/verify/1/row/4)
- `LspSymbolKind.Enum -> LspSymbolKind.Interface` (occurrence 3) caught by `Trulic.Lsp.LspPolicy.SymbolRendering` ["Outline symbol rendering", row 5](Trulic.Lsp.LspPolicy.md#/functions/SymbolRendering/verify/1/row/5)
- `LspSymbolKind.Interface -> LspSymbolKind.Function` (occurrence 1) caught by `Trulic.Lsp.LspPolicy.SymbolRendering` ["Outline symbol rendering", row 6](Trulic.Lsp.LspPolicy.md#/functions/SymbolRendering/verify/1/row/6)
- `LspSymbolKind.Function -> LspSymbolKind.Constant` (occurrence 1) caught by `Trulic.Lsp.LspPolicy.SymbolRendering` ["Outline symbol rendering", row 7](Trulic.Lsp.LspPolicy.md#/functions/SymbolRendering/verify/1/row/7)
- `LspSymbolKind.Constant -> LspSymbolKind.TypeParameter` (occurrence 1) caught by `Trulic.Lsp.LspPolicy.SymbolRendering` ["Outline symbol rendering", row 8](Trulic.Lsp.LspPolicy.md#/functions/SymbolRendering/verify/1/row/8)
- `LspSymbolKind.TypeParameter -> LspSymbolKind.Key` (occurrence 1) caught by `Trulic.Lsp.LspPolicy.SymbolRendering` ["Outline symbol rendering", row 9](Trulic.Lsp.LspPolicy.md#/functions/SymbolRendering/verify/1/row/9)
- `LspSymbolKind.Key -> LspSymbolKind.Field` (occurrence 1) caught by `Trulic.Lsp.LspPolicy.SymbolRendering` ["Outline symbol rendering", row 10](Trulic.Lsp.LspPolicy.md#/functions/SymbolRendering/verify/1/row/10)
- `LspSymbolKind.Field -> LspSymbolKind.EnumMember` (occurrence 1) caught by `Trulic.Lsp.LspPolicy.SymbolRendering` ["Outline symbol rendering", row 11](Trulic.Lsp.LspPolicy.md#/functions/SymbolRendering/verify/1/row/11)
- `LspSymbolKind.EnumMember -> LspSymbolKind.Module` (occurrence 1) caught by `Trulic.Lsp.LspPolicy.SymbolRendering` ["Outline symbol rendering", row 12](Trulic.Lsp.LspPolicy.md#/functions/SymbolRendering/verify/1/row/12)
- `LspSymbolKind.EnumMember -> LspSymbolKind.Module` (occurrence 2) caught by `Trulic.Lsp.LspPolicy.SymbolRendering` ["Outline symbol rendering", row 13](Trulic.Lsp.LspPolicy.md#/functions/SymbolRendering/verify/1/row/13)

## Unions

<a id="/declarations/union/436f6d706c6574696f6e4b696e64"></a>

### `CompletionKind`

Completion suggestion kinds the Trulic completion engine produces.

- **`Keyword`**
- **`Type`**
- **`Function`**
- **`Constant`**
- **`Field`**
- **`Variable`**
- **`EnumMember`**

<a id="/declarations/union/4c7370436f6d706c6574696f6e4b696e64"></a>

### `LspCompletionKind`

The LSP protocol completion-item kinds Trulic renders to.

- **`Keyword`**
- **`Class`**
- **`Function`**
- **`Constant`**
- **`Field`**
- **`Variable`**
- **`EnumMember`**

<a id="/declarations/union/4f75746c696e654465636c"></a>

### `OutlineDecl`

Trulic constructs that surface in the document outline.

- **`Module`**
- **`Shape`**
- **`Union`**
- **`Enum`**
- **`Error`**
- **`Trait`**
- **`Function`**
- **`Constant`**
- **`TypeAlias`**
- **`Tag`**
- **`Field`**
- **`Variant`**
- **`Member`**

<a id="/declarations/union/4c737053796d626f6c4b696e64"></a>

### `LspSymbolKind`

The LSP protocol symbol kinds the outline uses.

- **`Module`**
- **`Class`**
- **`Enum`**
- **`Interface`**
- **`Function`**
- **`Constant`**
- **`TypeParameter`**
- **`Key`**
- **`Field`**
- **`EnumMember`**

## Verification work

- `Trulic.Lsp.LspPolicy.CompletionRendering` arguments · routine check · checked the full admitted domain. Population 7 before admission. Distinct inputs 7 of 7, checked 7, excluded 0, lost 0. Evaluator calls 7. Evaluator only. Sources Example 7, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Lsp.LspPolicy.SymbolRendering` arguments · routine check · checked the full admitted domain. Population 13 before admission. Distinct inputs 13 of 13, checked 13, excluded 0, lost 0. Evaluator calls 13. Evaluator only. Sources Example 13, Draw 1. Independent draws 1. Generator 5, seed 42.
- Exploration · questions 2, failures 0, unresolved 0.
- Inputs from the budget 20. Evaluator calls 20, emitted calls 0, reused observations 0.
- Engine agreements 0, shared defects 0, disagreements 0. Lost inputs 0.

Exploration does not prove a claim. Counts exclude fresh confirmation, reduction and draft comparisons. One input can have several sources.

<a id="/evidence"></a>

## Module evidence

**Evidence:** 20 outcomes · 20 by rows · CC 20

**Mutation:** 20 changes · 20 caught by examples

## Trust

No trust entries.

