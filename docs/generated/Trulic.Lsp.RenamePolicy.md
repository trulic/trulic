# Module: Trulic.Lsp.RenamePolicy

[Source file](../../src/Trulic.Lsp/RenamePolicy.trulic)

_Project: `src/Trulic.Lsp`_

## Scenarios

- the first obstacle · `CheckRenameable` · verified
- names by role · `CheckName` · verified

**Evidence in this build** · source `de2b5908e2fc`

- **Build:** passed
- **Examples:** 23 passed ([CheckRenameable](Trulic.Lsp.RenamePolicy.md#/declarations/function/436865636b52656e616d6561626c65) 10, [CheckName](Trulic.Lsp.RenamePolicy.md#/declarations/function/436865636b4e616d65) 13)
- **Claims about all inputs:** none
- **Outcomes:** 28 of 28 with passing evidence (28 by examples: [CheckRenameable](Trulic.Lsp.RenamePolicy.md#/declarations/function/436865636b52656e616d6561626c65) 18, [CheckName](Trulic.Lsp.RenamePolicy.md#/declarations/function/436865636b4e616d65) 10)
- **Would we notice a change?** [120 changes](Trulic.Lsp.RenamePolicy.md#/evidence) · 120 detected
- **Assumptions and limits:** none listed in the trust report

## Private

Only this module uses these declarations: another module cannot import them, and the host cannot call or name them.

<a id="/declarations/enum/446566696e6974696f6e"></a>

### `private enum Definition`

| Member | Value | Wire string |
|---|---|---|
| `Missing` | 0 | `Missing` |
| `Outside` | 1 | `Outside` |
| `Editable` | 2 | `Editable` |

<a id="/declarations/enum/4e616d654b696e64"></a>

### `private enum NameKind`

| Member | Value | Wire string |
|---|---|---|
| `Decision` | 0 | `Decision` |
| `Module` | 1 | `Module` |
| `Local` | 2 | `Local` |
| `Declaration` | 3 | `Declaration` |

<a id="/declarations/enum/5370656c6c696e67"></a>

### `private enum Spelling`

| Member | Value | Wire string |
|---|---|---|
| `Empty` | 0 | `Empty` |
| `Invalid` | 1 | `Invalid` |
| `Upper` | 2 | `Upper` |
| `Lower` | 3 | `Lower` |
| `Number` | 4 | `Number` |

<a id="/declarations/error/52656e616d654572726f72"></a>

### `private error RenameError`

- **`HiddenUses`**
- **`ExternalId`**
- **`BuiltIn`**
- **`ImplicitLocal`**
- **`MissingDefinition`**
- **`OutsideRoot`**
- **`BrokenProject`**
- **`Ambiguous`**
- **`SharedParameter`**

<a id="/declarations/error/4e616d654572726f72"></a>

### `private error NameError`

- **`Empty`**
- **`InvalidDecision`**
- **`NumberScope`**
- **`ModulePath`**
- **`Identifier`**

<a id="/declarations/function/436865636b52656e616d6561626c65"></a>

### `private pure CheckRenameable`(hidden: `Boolean`, externalId: `Boolean`, builtin: `Boolean`, local: `Boolean`, definition: [Definition](Trulic.Lsp.RenamePolicy.md#/declarations/enum/446566696e6974696f6e), brokenModule: `Boolean`, ambiguous: `Boolean`, shared: `Boolean`): `Boolean`

Report the first obstacle. A hidden reference takes precedence over
any information that a more specific refusal could disclose.

**Rejects:** [RenameError](Trulic.Lsp.RenamePolicy.md#/declarations/error/52656e616d654572726f72)

**Preconditions:**

- `!hidden` rejects `RenameError.HiddenUses`
- `!externalId` rejects `RenameError.ExternalId`
- `!builtin` rejects `RenameError.BuiltIn`

**Rule:**

<details><summary>Source</summary>

```trulic
{
    if (definition == Definition.Missing) {
        if (local) {
            reject RenameError.ImplicitLocal
        }
        reject RenameError.MissingDefinition
    }
    if (definition == Definition.Outside) {
        reject RenameError.OutsideRoot
    }
    if (brokenModule) {
        reject RenameError.BrokenProject
    }
    if (ambiguous) {
        reject RenameError.Ambiguous
    }
    if (shared) {
        reject RenameError.SharedParameter
    }
    return true
}
```

</details>

**Verified behaviors:**

- **the first obstacle** _[verified]_ — listed examples checked
  - <a id="/functions/CheckRenameable/verify/1/row/1"></a>`(hidden: true, externalId: true, builtin: true, local: false, definition: Definition.Missing, brokenModule: false, ambiguous: false, shared: false)` rejects RenameError.HiddenUses _[verified]_ — rejected
  - <a id="/functions/CheckRenameable/verify/1/row/2"></a>`(hidden: false, externalId: true, builtin: true, local: false, definition: Definition.Missing, brokenModule: false, ambiguous: false, shared: false)` rejects RenameError.ExternalId _[verified]_ — rejected
  - <a id="/functions/CheckRenameable/verify/1/row/3"></a>`(hidden: false, externalId: false, builtin: true, local: false, definition: Definition.Missing, brokenModule: false, ambiguous: false, shared: false)` rejects RenameError.BuiltIn _[verified]_ — rejected
  - <a id="/functions/CheckRenameable/verify/1/row/4"></a>`(hidden: false, externalId: false, builtin: false, local: true, definition: Definition.Missing, brokenModule: false, ambiguous: false, shared: false)` rejects RenameError.ImplicitLocal _[verified]_ — rejected
  - <a id="/functions/CheckRenameable/verify/1/row/5"></a>`(hidden: false, externalId: false, builtin: false, local: false, definition: Definition.Missing, brokenModule: false, ambiguous: false, shared: false)` rejects RenameError.MissingDefinition _[verified]_ — rejected
  - <a id="/functions/CheckRenameable/verify/1/row/6"></a>`(hidden: false, externalId: false, builtin: false, local: false, definition: Definition.Outside, brokenModule: true, ambiguous: true, shared: false)` rejects RenameError.OutsideRoot _[verified]_ — rejected
  - <a id="/functions/CheckRenameable/verify/1/row/7"></a>`(hidden: false, externalId: false, builtin: false, local: false, definition: Definition.Editable, brokenModule: true, ambiguous: true, shared: false)` rejects RenameError.BrokenProject _[verified]_ — rejected
  - <a id="/functions/CheckRenameable/verify/1/row/8"></a>`(hidden: false, externalId: false, builtin: false, local: true, definition: Definition.Editable, brokenModule: false, ambiguous: true, shared: true)` rejects RenameError.Ambiguous _[verified]_ — rejected
  - <a id="/functions/CheckRenameable/verify/1/row/9"></a>`(hidden: false, externalId: false, builtin: false, local: true, definition: Definition.Editable, brokenModule: false, ambiguous: false, shared: true)` rejects RenameError.SharedParameter _[verified]_ — rejected
  - <a id="/functions/CheckRenameable/verify/1/row/10"></a>`(hidden: false, externalId: false, builtin: false, local: true, definition: Definition.Editable, brokenModule: false, ambiguous: false, shared: false)` == true _[verified]_ — returned a value

**Evidence:** 18 outcomes · 18 by rows · CC 10

**Mutation:** 94 changes · 16 caught by examples · 78 rejected by the compiler

- `(builtin: Boolean, local: Boolean) -> (local: Boolean, builtin: Boolean)` (occurrence 1) caught by `Trulic.Lsp.RenamePolicy.CheckRenameable` ["the first obstacle", row 4](Trulic.Lsp.RenamePolicy.md#/functions/CheckRenameable/verify/1/row/4)
- `(brokenModule: Boolean, ambiguous: Boolean) -> (ambiguous: Boolean, brokenModule: Boolean)` (occurrence 1) caught by `Trulic.Lsp.RenamePolicy.CheckRenameable` ["the first obstacle", row 8](Trulic.Lsp.RenamePolicy.md#/functions/CheckRenameable/verify/1/row/8)
- `(ambiguous: Boolean, shared: Boolean) -> (shared: Boolean, ambiguous: Boolean)` (occurrence 1) caught by `Trulic.Lsp.RenamePolicy.CheckRenameable` ["the first obstacle", row 9](Trulic.Lsp.RenamePolicy.md#/functions/CheckRenameable/verify/1/row/9)
- `check !hidden; check !externalId -> check !externalId; check !hidden` (occurrence 1) caught by `Trulic.Lsp.RenamePolicy.CheckRenameable` ["the first obstacle", row 1](Trulic.Lsp.RenamePolicy.md#/functions/CheckRenameable/verify/1/row/1)
- `!hidden -> true` (occurrence 1) caught by `Trulic.Lsp.RenamePolicy.CheckRenameable` ["the first obstacle", row 1](Trulic.Lsp.RenamePolicy.md#/functions/CheckRenameable/verify/1/row/1)
- `!hidden -> hidden` (occurrence 1) caught by `Trulic.Lsp.RenamePolicy.CheckRenameable` ["the first obstacle", row 1](Trulic.Lsp.RenamePolicy.md#/functions/CheckRenameable/verify/1/row/1), `Trulic.Lsp.RenamePolicy.CheckRenameable` ["the first obstacle", row 10](Trulic.Lsp.RenamePolicy.md#/functions/CheckRenameable/verify/1/row/10), `Trulic.Lsp.RenamePolicy.CheckRenameable` ["the first obstacle", row 2](Trulic.Lsp.RenamePolicy.md#/functions/CheckRenameable/verify/1/row/2), `Trulic.Lsp.RenamePolicy.CheckRenameable` ["the first obstacle", row 3](Trulic.Lsp.RenamePolicy.md#/functions/CheckRenameable/verify/1/row/3), `Trulic.Lsp.RenamePolicy.CheckRenameable` ["the first obstacle", row 4](Trulic.Lsp.RenamePolicy.md#/functions/CheckRenameable/verify/1/row/4), `Trulic.Lsp.RenamePolicy.CheckRenameable` ["the first obstacle", row 5](Trulic.Lsp.RenamePolicy.md#/functions/CheckRenameable/verify/1/row/5), `Trulic.Lsp.RenamePolicy.CheckRenameable` ["the first obstacle", row 6](Trulic.Lsp.RenamePolicy.md#/functions/CheckRenameable/verify/1/row/6), `Trulic.Lsp.RenamePolicy.CheckRenameable` ["the first obstacle", row 7](Trulic.Lsp.RenamePolicy.md#/functions/CheckRenameable/verify/1/row/7), `Trulic.Lsp.RenamePolicy.CheckRenameable` ["the first obstacle", row 8](Trulic.Lsp.RenamePolicy.md#/functions/CheckRenameable/verify/1/row/8), `Trulic.Lsp.RenamePolicy.CheckRenameable` ["the first obstacle", row 9](Trulic.Lsp.RenamePolicy.md#/functions/CheckRenameable/verify/1/row/9)
- `check !externalId; check !builtin -> check !builtin; check !externalId` (occurrence 1) caught by `Trulic.Lsp.RenamePolicy.CheckRenameable` ["the first obstacle", row 2](Trulic.Lsp.RenamePolicy.md#/functions/CheckRenameable/verify/1/row/2)
- `!externalId -> true` (occurrence 1) caught by `Trulic.Lsp.RenamePolicy.CheckRenameable` ["the first obstacle", row 2](Trulic.Lsp.RenamePolicy.md#/functions/CheckRenameable/verify/1/row/2)
- `!externalId -> externalId` (occurrence 1) caught by `Trulic.Lsp.RenamePolicy.CheckRenameable` ["the first obstacle", row 10](Trulic.Lsp.RenamePolicy.md#/functions/CheckRenameable/verify/1/row/10), `Trulic.Lsp.RenamePolicy.CheckRenameable` ["the first obstacle", row 2](Trulic.Lsp.RenamePolicy.md#/functions/CheckRenameable/verify/1/row/2), `Trulic.Lsp.RenamePolicy.CheckRenameable` ["the first obstacle", row 3](Trulic.Lsp.RenamePolicy.md#/functions/CheckRenameable/verify/1/row/3), `Trulic.Lsp.RenamePolicy.CheckRenameable` ["the first obstacle", row 4](Trulic.Lsp.RenamePolicy.md#/functions/CheckRenameable/verify/1/row/4), `Trulic.Lsp.RenamePolicy.CheckRenameable` ["the first obstacle", row 5](Trulic.Lsp.RenamePolicy.md#/functions/CheckRenameable/verify/1/row/5), `Trulic.Lsp.RenamePolicy.CheckRenameable` ["the first obstacle", row 6](Trulic.Lsp.RenamePolicy.md#/functions/CheckRenameable/verify/1/row/6), `Trulic.Lsp.RenamePolicy.CheckRenameable` ["the first obstacle", row 7](Trulic.Lsp.RenamePolicy.md#/functions/CheckRenameable/verify/1/row/7), `Trulic.Lsp.RenamePolicy.CheckRenameable` ["the first obstacle", row 8](Trulic.Lsp.RenamePolicy.md#/functions/CheckRenameable/verify/1/row/8), `Trulic.Lsp.RenamePolicy.CheckRenameable` ["the first obstacle", row 9](Trulic.Lsp.RenamePolicy.md#/functions/CheckRenameable/verify/1/row/9)
- `!builtin -> true` (occurrence 1) caught by `Trulic.Lsp.RenamePolicy.CheckRenameable` ["the first obstacle", row 3](Trulic.Lsp.RenamePolicy.md#/functions/CheckRenameable/verify/1/row/3)
- `!builtin -> builtin` (occurrence 1) caught by `Trulic.Lsp.RenamePolicy.CheckRenameable` ["the first obstacle", row 10](Trulic.Lsp.RenamePolicy.md#/functions/CheckRenameable/verify/1/row/10), `Trulic.Lsp.RenamePolicy.CheckRenameable` ["the first obstacle", row 3](Trulic.Lsp.RenamePolicy.md#/functions/CheckRenameable/verify/1/row/3), `Trulic.Lsp.RenamePolicy.CheckRenameable` ["the first obstacle", row 4](Trulic.Lsp.RenamePolicy.md#/functions/CheckRenameable/verify/1/row/4), `Trulic.Lsp.RenamePolicy.CheckRenameable` ["the first obstacle", row 5](Trulic.Lsp.RenamePolicy.md#/functions/CheckRenameable/verify/1/row/5), `Trulic.Lsp.RenamePolicy.CheckRenameable` ["the first obstacle", row 6](Trulic.Lsp.RenamePolicy.md#/functions/CheckRenameable/verify/1/row/6), `Trulic.Lsp.RenamePolicy.CheckRenameable` ["the first obstacle", row 7](Trulic.Lsp.RenamePolicy.md#/functions/CheckRenameable/verify/1/row/7), `Trulic.Lsp.RenamePolicy.CheckRenameable` ["the first obstacle", row 8](Trulic.Lsp.RenamePolicy.md#/functions/CheckRenameable/verify/1/row/8), `Trulic.Lsp.RenamePolicy.CheckRenameable` ["the first obstacle", row 9](Trulic.Lsp.RenamePolicy.md#/functions/CheckRenameable/verify/1/row/9)
- `== -> !=` (occurrence 1) caught by `Trulic.Lsp.RenamePolicy.CheckRenameable` ["the first obstacle", row 10](Trulic.Lsp.RenamePolicy.md#/functions/CheckRenameable/verify/1/row/10), `Trulic.Lsp.RenamePolicy.CheckRenameable` ["the first obstacle", row 4](Trulic.Lsp.RenamePolicy.md#/functions/CheckRenameable/verify/1/row/4), `Trulic.Lsp.RenamePolicy.CheckRenameable` ["the first obstacle", row 5](Trulic.Lsp.RenamePolicy.md#/functions/CheckRenameable/verify/1/row/5), `Trulic.Lsp.RenamePolicy.CheckRenameable` ["the first obstacle", row 6](Trulic.Lsp.RenamePolicy.md#/functions/CheckRenameable/verify/1/row/6), `Trulic.Lsp.RenamePolicy.CheckRenameable` ["the first obstacle", row 7](Trulic.Lsp.RenamePolicy.md#/functions/CheckRenameable/verify/1/row/7), `Trulic.Lsp.RenamePolicy.CheckRenameable` ["the first obstacle", row 8](Trulic.Lsp.RenamePolicy.md#/functions/CheckRenameable/verify/1/row/8), `Trulic.Lsp.RenamePolicy.CheckRenameable` ["the first obstacle", row 9](Trulic.Lsp.RenamePolicy.md#/functions/CheckRenameable/verify/1/row/9)
- `Definition.Missing -> Definition.Outside` (occurrence 1) caught by `Trulic.Lsp.RenamePolicy.CheckRenameable` ["the first obstacle", row 4](Trulic.Lsp.RenamePolicy.md#/functions/CheckRenameable/verify/1/row/4), `Trulic.Lsp.RenamePolicy.CheckRenameable` ["the first obstacle", row 5](Trulic.Lsp.RenamePolicy.md#/functions/CheckRenameable/verify/1/row/5), `Trulic.Lsp.RenamePolicy.CheckRenameable` ["the first obstacle", row 6](Trulic.Lsp.RenamePolicy.md#/functions/CheckRenameable/verify/1/row/6)
- `== -> !=` (occurrence 2) caught by `Trulic.Lsp.RenamePolicy.CheckRenameable` ["the first obstacle", row 10](Trulic.Lsp.RenamePolicy.md#/functions/CheckRenameable/verify/1/row/10), `Trulic.Lsp.RenamePolicy.CheckRenameable` ["the first obstacle", row 6](Trulic.Lsp.RenamePolicy.md#/functions/CheckRenameable/verify/1/row/6), `Trulic.Lsp.RenamePolicy.CheckRenameable` ["the first obstacle", row 7](Trulic.Lsp.RenamePolicy.md#/functions/CheckRenameable/verify/1/row/7), `Trulic.Lsp.RenamePolicy.CheckRenameable` ["the first obstacle", row 8](Trulic.Lsp.RenamePolicy.md#/functions/CheckRenameable/verify/1/row/8), `Trulic.Lsp.RenamePolicy.CheckRenameable` ["the first obstacle", row 9](Trulic.Lsp.RenamePolicy.md#/functions/CheckRenameable/verify/1/row/9)
- `Definition.Outside -> Definition.Editable` (occurrence 1) caught by `Trulic.Lsp.RenamePolicy.CheckRenameable` ["the first obstacle", row 10](Trulic.Lsp.RenamePolicy.md#/functions/CheckRenameable/verify/1/row/10), `Trulic.Lsp.RenamePolicy.CheckRenameable` ["the first obstacle", row 6](Trulic.Lsp.RenamePolicy.md#/functions/CheckRenameable/verify/1/row/6), `Trulic.Lsp.RenamePolicy.CheckRenameable` ["the first obstacle", row 7](Trulic.Lsp.RenamePolicy.md#/functions/CheckRenameable/verify/1/row/7), `Trulic.Lsp.RenamePolicy.CheckRenameable` ["the first obstacle", row 8](Trulic.Lsp.RenamePolicy.md#/functions/CheckRenameable/verify/1/row/8), `Trulic.Lsp.RenamePolicy.CheckRenameable` ["the first obstacle", row 9](Trulic.Lsp.RenamePolicy.md#/functions/CheckRenameable/verify/1/row/9)
- `true -> false` (occurrence 1) caught by `Trulic.Lsp.RenamePolicy.CheckRenameable` ["the first obstacle", row 10](Trulic.Lsp.RenamePolicy.md#/functions/CheckRenameable/verify/1/row/10)

<a id="/declarations/function/436865636b4e616d65"></a>

### `private pure CheckName`(kind: [NameKind](Trulic.Lsp.RenamePolicy.md#/declarations/enum/4e616d654b696e64), spelling: [Spelling](Trulic.Lsp.RenamePolicy.md#/declarations/enum/5370656c6c696e67), qualified: `Boolean`, targets: `Integer`): `Boolean`

Only a decision with one target and no qualified references can take a number.

**Rejects:** [NameError](Trulic.Lsp.RenamePolicy.md#/declarations/error/4e616d654572726f72)

**Rule:** decision table

| `kind` | `spelling` | `qualified` | `targets` | result | shown by |
|---|---|---|---|---|---|
| `_` | `Empty` | `_` | `_` | `reject NameError.Empty` | ["names by role", row 1](Trulic.Lsp.RenamePolicy.md#/functions/CheckName/verify/1/row/1) |
| `Decision` | `Number` | `false` | `1` | `true` | ["names by role", row 4](Trulic.Lsp.RenamePolicy.md#/functions/CheckName/verify/1/row/4) |
| `Decision` | `Number` | `_` | `_` | `reject NameError.NumberScope` | ["names by role", row 5](Trulic.Lsp.RenamePolicy.md#/functions/CheckName/verify/1/row/5), ["names by role", row 6](Trulic.Lsp.RenamePolicy.md#/functions/CheckName/verify/1/row/6), ["names by role", row 7](Trulic.Lsp.RenamePolicy.md#/functions/CheckName/verify/1/row/7) |
| `Decision` | `Upper` | `_` | `_` | `true` | ["names by role", row 3](Trulic.Lsp.RenamePolicy.md#/functions/CheckName/verify/1/row/3) |
| `Decision` | `_` | `_` | `_` | `reject NameError.InvalidDecision` | ["names by role", row 2](Trulic.Lsp.RenamePolicy.md#/functions/CheckName/verify/1/row/2) |
| `Module` | `Upper` | `_` | `_` | `true` | ["names by role", row 8](Trulic.Lsp.RenamePolicy.md#/functions/CheckName/verify/1/row/8) |
| `Module` | `_` | `_` | `_` | `reject NameError.ModulePath` | ["names by role", row 9](Trulic.Lsp.RenamePolicy.md#/functions/CheckName/verify/1/row/9) |
| `Local` | `Lower` | `_` | `_` | `true` | ["names by role", row 12](Trulic.Lsp.RenamePolicy.md#/functions/CheckName/verify/1/row/12) |
| `Declaration` | `Upper` | `_` | `_` | `true` | ["names by role", row 11](Trulic.Lsp.RenamePolicy.md#/functions/CheckName/verify/1/row/11) |
| `_` | `_` | `_` | `_` | `reject NameError.Identifier` | ["names by role", row 10](Trulic.Lsp.RenamePolicy.md#/functions/CheckName/verify/1/row/10), ["names by role", row 13](Trulic.Lsp.RenamePolicy.md#/functions/CheckName/verify/1/row/13) |

**Verified behaviors:**

- **names by role** _[verified]_ — listed examples checked
  - <a id="/functions/CheckName/verify/1/row/1"></a>`(NameKind.Decision, Spelling.Empty, false, 1)` rejects NameError.Empty _[verified]_ — rejected
  - <a id="/functions/CheckName/verify/1/row/2"></a>`(NameKind.Decision, Spelling.Invalid, false, 1)` rejects NameError.InvalidDecision _[verified]_ — rejected
  - <a id="/functions/CheckName/verify/1/row/3"></a>`(NameKind.Decision, Spelling.Upper, true, 2)` == true _[verified]_ — returned `true`
  - <a id="/functions/CheckName/verify/1/row/4"></a>`(NameKind.Decision, Spelling.Number, false, 1)` == true _[verified]_ — returned `true`
  - <a id="/functions/CheckName/verify/1/row/5"></a>`(NameKind.Decision, Spelling.Number, true, 1)` rejects NameError.NumberScope _[verified]_ — rejected
  - <a id="/functions/CheckName/verify/1/row/6"></a>`(NameKind.Decision, Spelling.Number, false, 0)` rejects NameError.NumberScope _[verified]_ — rejected
  - <a id="/functions/CheckName/verify/1/row/7"></a>`(NameKind.Decision, Spelling.Number, false, 2)` rejects NameError.NumberScope _[verified]_ — rejected
  - <a id="/functions/CheckName/verify/1/row/8"></a>`(NameKind.Module, Spelling.Upper, false, 0)` == true _[verified]_ — returned `true`
  - <a id="/functions/CheckName/verify/1/row/9"></a>`(NameKind.Module, Spelling.Invalid, false, 0)` rejects NameError.ModulePath _[verified]_ — rejected
  - <a id="/functions/CheckName/verify/1/row/10"></a>`(NameKind.Declaration, Spelling.Lower, false, 0)` rejects NameError.Identifier _[verified]_ — rejected
  - <a id="/functions/CheckName/verify/1/row/11"></a>`(NameKind.Declaration, Spelling.Upper, false, 0)` == true _[verified]_ — returned `true`
  - <a id="/functions/CheckName/verify/1/row/12"></a>`(NameKind.Local, Spelling.Lower, false, 0)` == true _[verified]_ — returned `true`
  - <a id="/functions/CheckName/verify/1/row/13"></a>`(NameKind.Local, Spelling.Upper, false, 0)` rejects NameError.Identifier _[verified]_ — rejected

**Evidence:** 10 outcomes · 10 by rows · CC 10

**Mutation:** 26 changes · 6 caught by examples · 20 rejected by the compiler

- `(_, Empty, _, _); (Decision, _, _, _) -> (Decision, _, _, _); (_, Empty, _, _)` (occurrence 1) caught by `Trulic.Lsp.RenamePolicy.CheckName` ["names by role", row 1](Trulic.Lsp.RenamePolicy.md#/functions/CheckName/verify/1/row/1)
- `true -> false` (occurrence 1) caught by `Trulic.Lsp.RenamePolicy.CheckName` ["names by role", row 4](Trulic.Lsp.RenamePolicy.md#/functions/CheckName/verify/1/row/4)
- `true -> false` (occurrence 2) caught by `Trulic.Lsp.RenamePolicy.CheckName` ["names by role", row 3](Trulic.Lsp.RenamePolicy.md#/functions/CheckName/verify/1/row/3)
- `true -> false` (occurrence 3) caught by `Trulic.Lsp.RenamePolicy.CheckName` ["names by role", row 8](Trulic.Lsp.RenamePolicy.md#/functions/CheckName/verify/1/row/8)
- `true -> false` (occurrence 4) caught by `Trulic.Lsp.RenamePolicy.CheckName` ["names by role", row 12](Trulic.Lsp.RenamePolicy.md#/functions/CheckName/verify/1/row/12)
- `true -> false` (occurrence 5) caught by `Trulic.Lsp.RenamePolicy.CheckName` ["names by role", row 11](Trulic.Lsp.RenamePolicy.md#/functions/CheckName/verify/1/row/11)

## Verification work

- `Trulic.Lsp.RenamePolicy.CheckRenameable` arguments · routine check · reached the input budget. Population 384 before admission. Distinct inputs 137 of 137, checked 137, excluded 0, lost 0. Evaluator calls 137. Evaluator only. Sources Example 10, Boundary 10, Draw 122. Independent draws 13. Generator 5, seed 42.
- `Trulic.Lsp.RenamePolicy.CheckName` arguments · routine check · reached the input budget. Distinct inputs 137 of 137, checked 137, excluded 0, lost 0. Evaluator calls 137. Evaluator only. Sources Example 13, Boundary 17, Draw 109. Independent draws 13. Generator 5, seed 42.
- Exploration · questions 2, failures 0, unresolved 2.
- Inputs from the budget 274. Evaluator calls 274, emitted calls 0, reused observations 0.
- Engine agreements 0, shared defects 0, disagreements 0. Lost inputs 0.

Exploration does not prove a claim. Counts exclude fresh confirmation, reduction and draft comparisons. One input can have several sources.

<a id="/evidence"></a>

## Module evidence

**Evidence:** 28 outcomes · 28 by rows · CC 20

**Mutation:** 120 changes · 22 caught by examples · 98 rejected by the compiler

## Trust

No trust entries.

