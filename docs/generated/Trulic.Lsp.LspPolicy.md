# Module: Trulic.Lsp.LspPolicy

## Rationale

> Single source of truth for how Trulic's symbol vocabulary renders in
> the Language Server Protocol: which LSP completion-item kind each
> completion suggestion carries, and which LSP symbol kind each
> declaration gets in the document outline. The handlers call the
> functions generated from this module instead of keeping their own
> switch — the toolchain is its own first adopter.

## Unions

### `CompletionKind`

Completion suggestion kinds the Trulic completion engine produces.

- **`Keyword`**
- **`Type`**
- **`Function`**
- **`Field`**
- **`Variable`**
- **`EnumMember`**

### `LspCompletionKind`

The LSP protocol completion-item kinds Trulic renders to.

- **`Keyword`**
- **`Class`**
- **`Function`**
- **`Field`**
- **`Variable`**
- **`EnumMember`**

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

## Functions

### `pure CompletionRendering(kind: CompletionKind): LspCompletionKind`

How a completion suggestion renders in the LSP vocabulary. Types map
to Class — the closest protocol kind for shapes/entities/unions alike.

**Verified behaviors:**

- **Completion kind rendering** _[verified]_
  - `CompletionKind.Keyword` == LspCompletionKind.Keyword
  - `CompletionKind.Type` == LspCompletionKind.Class
  - `CompletionKind.Function` == LspCompletionKind.Function
  - `CompletionKind.Field` == LspCompletionKind.Field
  - `CompletionKind.Variable` == LspCompletionKind.Variable
  - `CompletionKind.EnumMember` == LspCompletionKind.EnumMember

**Evidence:** 6 outcomes · 6 by rows · CC 6

**Mutation:** 6 variants · 6 by rows

### `pure SymbolRendering(decl: OutlineDecl): LspSymbolKind`

How each outline construct renders as an LSP symbol kind: unions and
error sets are enums (closed variant sets), traits are interfaces,
aliases borrow TypeParameter and tags borrow Key — the protocol has no
closer kinds for those two.

**Verified behaviors:**

- **Outline symbol rendering** _[verified]_
  - `OutlineDecl.Module` == LspSymbolKind.Module
  - `OutlineDecl.Shape` == LspSymbolKind.Class
  - `OutlineDecl.Union` == LspSymbolKind.Enum
  - `OutlineDecl.Enum` == LspSymbolKind.Enum
  - `OutlineDecl.Error` == LspSymbolKind.Enum
  - `OutlineDecl.Trait` == LspSymbolKind.Interface
  - `OutlineDecl.Function` == LspSymbolKind.Function
  - `OutlineDecl.TypeAlias` == LspSymbolKind.TypeParameter
  - `OutlineDecl.Tag` == LspSymbolKind.Key
  - `OutlineDecl.Field` == LspSymbolKind.Field
  - `OutlineDecl.Variant` == LspSymbolKind.EnumMember
  - `OutlineDecl.Member` == LspSymbolKind.EnumMember

**Evidence:** 12 outcomes · 12 by rows · CC 12

**Mutation:** 12 variants · 12 by rows

## Module evidence

**Evidence:** 18 outcomes · 18 by rows · CC 18

**Mutation:** 18 variants · 18 by rows

## Trust

No trust entries.

