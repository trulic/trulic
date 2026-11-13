# Module: Trulic.Compiler.Analysis.VisibilityPolicy

**Claims:** verified

## Functions

### `pure IsImportable(value: DeclarationVisibility): Boolean`

Whether another Trulic module can import the declaration.

**Rule:** `value != DeclarationVisibility.Private`

**Verified behaviors:**

- **import visibility** _[verified]_
  - `DeclarationVisibility.Public` == true
  - `DeclarationVisibility.Internal` == true
  - `DeclarationVisibility.Private` == false

**Evidence:** no decision · CC 1

**Mutation:** 2 variants · 2 by rows

### `pure EmitsPublic(value: DeclarationVisibility): Boolean`

Whether the host can name the emitted declaration.

**Rule:** `value == DeclarationVisibility.Public`

**Verified behaviors:**

- **host visibility** _[verified]_
  - `DeclarationVisibility.Public` == true
  - `DeclarationVisibility.Internal` == false
  - `DeclarationVisibility.Private` == false

**Evidence:** no decision · CC 1

**Mutation:** 2 variants · 2 by rows

### `pure CSharpAccessibility(value: DeclarationVisibility): String`

The accessibility keyword of the emitted declaration.

**Rule:** `if (EmitsPublic(value)) { "public" } else { "internal" }`

**Verified behaviors:**

- **emitted accessibility** _[verified]_
  - `DeclarationVisibility.Public` == "public"
  - `DeclarationVisibility.Internal` == "internal"
  - `DeclarationVisibility.Private` == "internal"

**Evidence:** 2 outcomes · 2 by rows · CC 2

**Mutation:** 1 variants · 1 by rows

### `pure DocName(value: DeclarationVisibility): String`

The visibility recorded in documentation.

**Rule:** cases of `value`

| case | result | shown by |
|---|---|---|
| `DeclarationVisibility.Public` | `"public"` | ["documented visibility", row 1](Trulic.Compiler.Analysis.VisibilityPolicy.md#/functions/DocName/verify/1/row/1) |
| `DeclarationVisibility.Internal` | `"internal"` | ["documented visibility", row 2](Trulic.Compiler.Analysis.VisibilityPolicy.md#/functions/DocName/verify/1/row/2) |
| `DeclarationVisibility.Private` | `"private"` | ["documented visibility", row 3](Trulic.Compiler.Analysis.VisibilityPolicy.md#/functions/DocName/verify/1/row/3) |

**Verified behaviors:**

- **documented visibility** _[verified]_
  - <a id="/functions/DocName/verify/1/row/1"></a>`DeclarationVisibility.Public` == "public"
  - <a id="/functions/DocName/verify/1/row/2"></a>`DeclarationVisibility.Internal` == "internal"
  - <a id="/functions/DocName/verify/1/row/3"></a>`DeclarationVisibility.Private` == "private"

**Evidence:** 3 outcomes · 3 by rows · CC 3

**Mutation:** no variants

## Enums

### `DeclarationVisibility`

Who can reach a declaration.

| Member | Value | Wire string |
|---|---|---|
| `Public` | 0 | `Public` |
| `Internal` | 1 | `Internal` |
| `Private` | 2 | `Private` |

## Module evidence

**Evidence:** 5 outcomes · 5 by rows · CC 7

**Mutation:** 5 variants · 5 by rows

## Trust

No trust entries.

