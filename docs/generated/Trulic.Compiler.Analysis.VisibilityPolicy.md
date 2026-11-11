# Module: Trulic.Compiler.Analysis.VisibilityPolicy

_Numeric model: `exact-rational-v1` (language reference §4.8)._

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

**Evidence:** 0 outcomes · 0 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 1

**Mutation:** 2 variants · 2 by rows · 0 by defect · 0 by analysis · 0 by proof · 0 equivalent (Z3) · 0 equivalent (Sampled)

**Verified behaviors:**

- **import visibility** _[verified]_
  - `DeclarationVisibility.Public` == true
  - `DeclarationVisibility.Internal` == true
  - `DeclarationVisibility.Private` == false

### `pure EmitsPublic(value: DeclarationVisibility): Boolean`

Whether the host can name the emitted declaration.

**Evidence:** 0 outcomes · 0 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 1

**Mutation:** 2 variants · 2 by rows · 0 by defect · 0 by analysis · 0 by proof · 0 equivalent (Z3) · 0 equivalent (Sampled)

**Verified behaviors:**

- **host visibility** _[verified]_
  - `DeclarationVisibility.Public` == true
  - `DeclarationVisibility.Internal` == false
  - `DeclarationVisibility.Private` == false

### `pure CSharpAccessibility(value: DeclarationVisibility): String`

The accessibility keyword of the emitted declaration.

**Evidence:** 2 outcomes · 2 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 2

**Mutation:** no variants

**Verified behaviors:**

- **emitted accessibility** _[verified]_
  - `DeclarationVisibility.Public` == "public"
  - `DeclarationVisibility.Internal` == "internal"
  - `DeclarationVisibility.Private` == "internal"

### `pure DocName(value: DeclarationVisibility): String`

The visibility recorded in documentation.

**Evidence:** 3 outcomes · 3 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 3

**Mutation:** no variants

**Verified behaviors:**

- **documented visibility** _[verified]_
  - `DeclarationVisibility.Public` == "public"
  - `DeclarationVisibility.Internal` == "internal"
  - `DeclarationVisibility.Private` == "private"

## Module evidence

**Evidence:** 5 outcomes · 5 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 7

**Mutation:** 4 variants · 4 by rows · 0 by defect · 0 by analysis · 0 by proof · 0 equivalent (Z3) · 0 equivalent (Sampled)

## Trust

**Totals:** 5 outcomes · 5 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 7; mutation: 4 variants · 4 by rows · 0 by defect · 0 by analysis · 0 by proof · 0 equivalent (Z3) · 0 equivalent (Sampled)

No trust entries.

