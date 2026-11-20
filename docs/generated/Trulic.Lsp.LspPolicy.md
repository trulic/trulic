# Module: Trulic.Lsp.LspPolicy

## Rationale

> Single source of truth for how Trulic's symbol vocabulary renders in
> the Language Server Protocol: which LSP completion-item kind each
> completion suggestion carries, and which LSP symbol kind each
> declaration gets in the document outline. The handlers call the
> functions generated from this module instead of keeping their own
> switch — the toolchain is its own first adopter.

**Claims:** verified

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
| `Field` | `LspCompletionKind.Field` | ["Completion kind rendering", row 4](Trulic.Lsp.LspPolicy.md#/functions/CompletionRendering/verify/1/row/4) |
| `Variable` | `LspCompletionKind.Variable` | ["Completion kind rendering", row 5](Trulic.Lsp.LspPolicy.md#/functions/CompletionRendering/verify/1/row/5) |
| `EnumMember` | `LspCompletionKind.EnumMember` | ["Completion kind rendering", row 6](Trulic.Lsp.LspPolicy.md#/functions/CompletionRendering/verify/1/row/6) |

**Verified behaviors:**

- **Completion kind rendering** _[verified]_
  - <a id="/functions/CompletionRendering/verify/1/row/1"></a>`CompletionKind.Keyword` == LspCompletionKind.Keyword
  - <a id="/functions/CompletionRendering/verify/1/row/2"></a>`CompletionKind.Type` == LspCompletionKind.Class
  - <a id="/functions/CompletionRendering/verify/1/row/3"></a>`CompletionKind.Function` == LspCompletionKind.Function
  - <a id="/functions/CompletionRendering/verify/1/row/4"></a>`CompletionKind.Field` == LspCompletionKind.Field
  - <a id="/functions/CompletionRendering/verify/1/row/5"></a>`CompletionKind.Variable` == LspCompletionKind.Variable
  - <a id="/functions/CompletionRendering/verify/1/row/6"></a>`CompletionKind.EnumMember` == LspCompletionKind.EnumMember

**Evidence:** 6 outcomes · 6 by rows · CC 6

**Mutation:** 6 variants · 6 by rows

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
| `TypeAlias` | `LspSymbolKind.TypeParameter` | ["Outline symbol rendering", row 8](Trulic.Lsp.LspPolicy.md#/functions/SymbolRendering/verify/1/row/8) |
| `Tag` | `LspSymbolKind.Key` | ["Outline symbol rendering", row 9](Trulic.Lsp.LspPolicy.md#/functions/SymbolRendering/verify/1/row/9) |
| `Field` | `LspSymbolKind.Field` | ["Outline symbol rendering", row 10](Trulic.Lsp.LspPolicy.md#/functions/SymbolRendering/verify/1/row/10) |
| `Variant` | `LspSymbolKind.EnumMember` | ["Outline symbol rendering", row 11](Trulic.Lsp.LspPolicy.md#/functions/SymbolRendering/verify/1/row/11) |
| `Member` | `LspSymbolKind.EnumMember` | ["Outline symbol rendering", row 12](Trulic.Lsp.LspPolicy.md#/functions/SymbolRendering/verify/1/row/12) |

**Verified behaviors:**

- **Outline symbol rendering** _[verified]_
  - <a id="/functions/SymbolRendering/verify/1/row/1"></a>`OutlineDecl.Module` == LspSymbolKind.Module
  - <a id="/functions/SymbolRendering/verify/1/row/2"></a>`OutlineDecl.Shape` == LspSymbolKind.Class
  - <a id="/functions/SymbolRendering/verify/1/row/3"></a>`OutlineDecl.Union` == LspSymbolKind.Enum
  - <a id="/functions/SymbolRendering/verify/1/row/4"></a>`OutlineDecl.Enum` == LspSymbolKind.Enum
  - <a id="/functions/SymbolRendering/verify/1/row/5"></a>`OutlineDecl.Error` == LspSymbolKind.Enum
  - <a id="/functions/SymbolRendering/verify/1/row/6"></a>`OutlineDecl.Trait` == LspSymbolKind.Interface
  - <a id="/functions/SymbolRendering/verify/1/row/7"></a>`OutlineDecl.Function` == LspSymbolKind.Function
  - <a id="/functions/SymbolRendering/verify/1/row/8"></a>`OutlineDecl.TypeAlias` == LspSymbolKind.TypeParameter
  - <a id="/functions/SymbolRendering/verify/1/row/9"></a>`OutlineDecl.Tag` == LspSymbolKind.Key
  - <a id="/functions/SymbolRendering/verify/1/row/10"></a>`OutlineDecl.Field` == LspSymbolKind.Field
  - <a id="/functions/SymbolRendering/verify/1/row/11"></a>`OutlineDecl.Variant` == LspSymbolKind.EnumMember
  - <a id="/functions/SymbolRendering/verify/1/row/12"></a>`OutlineDecl.Member` == LspSymbolKind.EnumMember

**Evidence:** 12 outcomes · 12 by rows · CC 12

**Mutation:** 12 variants · 12 by rows

<a id="/declarations/function/4d75746174696f6e50726f677265737349734c697665"></a>

### `pure MutationProgressIsLive`(processRunning: `Boolean`, secondsSinceUpdate: `Integer`): `Boolean`

Whether a build's mutation progress snapshot still describes a running
build. The build rewrites it at least every 5 seconds, so a snapshot
30 seconds old, or one whose process is gone, is left from a build
that crashed or was killed.

**Rule:** `processRunning && secondsSinceUpdate <= 30`

**Verified behaviors:**

- **process and age** _[verified]_
  - `(processRunning: true, secondsSinceUpdate: 0)` == true
  - `(processRunning: true, secondsSinceUpdate: 30)` == true
  - `(processRunning: true, secondsSinceUpdate: 31)` == false
  - `(processRunning: false, secondsSinceUpdate: 0)` == false

**Evidence:** no decision · CC 1

**Mutation:** 2 variants · 2 by rows

## Unions

<a id="/declarations/union/436f6d706c6574696f6e4b696e64"></a>

### `CompletionKind`

Completion suggestion kinds the Trulic completion engine produces.

- **`Keyword`**
- **`Type`**
- **`Function`**
- **`Field`**
- **`Variable`**
- **`EnumMember`**

<a id="/declarations/union/4c7370436f6d706c6574696f6e4b696e64"></a>

### `LspCompletionKind`

The LSP protocol completion-item kinds Trulic renders to.

- **`Keyword`**
- **`Class`**
- **`Function`**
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
- **`TypeParameter`**
- **`Key`**
- **`Field`**
- **`EnumMember`**

## Module evidence

**Evidence:** 18 outcomes · 18 by rows · CC 19

**Mutation:** 20 variants · 20 by rows

## Trust

No trust entries.

