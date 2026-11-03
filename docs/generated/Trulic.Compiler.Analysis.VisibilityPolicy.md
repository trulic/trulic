# Module: Trulic.Compiler.Analysis.VisibilityPolicy

## Enums

### `DeclarationVisibility`

Who can reach a declaration.

| Member | Value | Wire string | Description |
|---|---|---|---|
| `Public` | 0 | `Public` | — |
| `Internal` | 1 | `Internal` | — |
| `Private` | 2 | `Private` | — |

## Functions

### `pure IsImportable(value: DeclarationVisibility): Boolean`

Whether another Trulic module can import the declaration.

**Verified behaviors:**

- **import visibility** _[verified]_
  - `DeclarationVisibility.Public` == true
  - `DeclarationVisibility.Internal` == true
  - `DeclarationVisibility.Private` == false

### `pure EmitsPublic(value: DeclarationVisibility): Boolean`

Whether the host can name the emitted declaration.

**Verified behaviors:**

- **host visibility** _[verified]_
  - `DeclarationVisibility.Public` == true
  - `DeclarationVisibility.Internal` == false
  - `DeclarationVisibility.Private` == false

### `pure CSharpAccessibility(value: DeclarationVisibility): String`

The accessibility keyword of the emitted declaration.

**Verified behaviors:**

- **emitted accessibility** _[verified]_
  - `DeclarationVisibility.Public` == "public"
  - `DeclarationVisibility.Internal` == "internal"
  - `DeclarationVisibility.Private` == "internal"

### `pure DocName(value: DeclarationVisibility): String`

The visibility recorded in documentation.

**Verified behaviors:**

- **documented visibility** _[verified]_
  - `DeclarationVisibility.Public` == "public"
  - `DeclarationVisibility.Internal` == "internal"
  - `DeclarationVisibility.Private` == "private"

## Trust

No trust entries.

