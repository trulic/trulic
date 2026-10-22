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
- **`Projection`**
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
- **`Event`**
- **`Field`**
- **`EnumMember`**

## Functions

### `pure CompletionRendering(kind: CompletionKind): LspCompletionKind`

How a completion suggestion renders in the LSP vocabulary. Types map
to Class — the closest protocol kind for shapes/entities/unions alike.

**Obligations:** Happy paths 2/2

**Verified behaviors:**

- **Completion kind rendering** _[verified]_
  - `CompletionKind.Keyword` == LspCompletionKind.Keyword
  - `CompletionKind.Type` == LspCompletionKind.Class
  - `CompletionKind.Function` == LspCompletionKind.Function
  - `CompletionKind.Field` == LspCompletionKind.Field
  - `CompletionKind.Variable` == LspCompletionKind.Variable
  - `CompletionKind.EnumMember` == LspCompletionKind.EnumMember

### `pure SymbolRendering(decl: OutlineDecl): LspSymbolKind`

How each outline construct renders as an LSP symbol kind: unions and
error sets are enums (closed variant sets), traits are interfaces,
aliases borrow TypeParameter, tags borrow Key, projections borrow
Event — the protocol has no closer kinds for those three.

**Obligations:** Happy paths 4/4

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
  - `OutlineDecl.Projection` == LspSymbolKind.Event
  - `OutlineDecl.Field` == LspSymbolKind.Field
  - `OutlineDecl.Variant` == LspSymbolKind.EnumMember
  - `OutlineDecl.Member` == LspSymbolKind.EnumMember

## Trust

No trust entries.

