# Module: Trulic.Compiler.Analysis.LiteralPolicy

[Source file](../../src/Trulic.Compiler/Analysis/LiteralPolicy.trulic)

_Project: `src/Trulic.Compiler`_

## Scenarios

- between one and 48 characters · `LabelLength` · verified
- complete bytes · `HexPairs` · verified

**Evidence in this build** · source `6ef77eeca221`

- **Build:** passed
- **Examples:** 10 passed ([LabelLength](Trulic.Compiler.Analysis.LiteralPolicy.md#/declarations/alias/4c6162656c4c656e677468) 5, [HexPairs](Trulic.Compiler.Analysis.LiteralPolicy.md#/declarations/alias/4865785061697273) 5)
- **Claims about all inputs:** none
- **Outcomes:** 6 of 6 with passing evidence (6 by examples: [LabelLength](Trulic.Compiler.Analysis.LiteralPolicy.md#/declarations/alias/4c6162656c4c656e677468) 4, [HexPairs](Trulic.Compiler.Analysis.LiteralPolicy.md#/declarations/alias/4865785061697273) 2)
- **Would we notice a change?** [9 changes](Trulic.Compiler.Analysis.LiteralPolicy.md#/evidence) · 8 detected · 1 equivalent
- **Assumptions and limits:** none listed in the trust report

## Private

Only this module uses these declarations: another module cannot import them, and the host cannot call or name them.

<a id="/declarations/const/4d61784c6162656c4c656e677468"></a>

### `private const MaxLabelLength`

**Type:** `Integer`

**Value:** `48`

<a id="/declarations/const/4c657474657273"></a>

### `private const Letters`

**Type:** `String`

**Value:** `"ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz"`

<a id="/declarations/const/4c6162656c43686172616374657273"></a>

### `private const LabelCharacters`

**Reads constants:** [Trulic.Compiler.Analysis.LiteralPolicy.Letters](Trulic.Compiler.Analysis.LiteralPolicy.md#/declarations/const/4c657474657273) = `"ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz"`

**Type:** `String`

**Value:** `"ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789_-"`

**Defined as:** `Letters + "0123456789_-"`

<a id="/declarations/const/486578446967697473"></a>

### `private const HexDigits`

**Type:** `String`

**Value:** `"0123456789abcdefABCDEF"`

<a id="/declarations/alias/4c6162656c4c656e677468"></a>

### `private type LabelLength`

**Reads constants:** [Trulic.Compiler.Analysis.LiteralPolicy.MaxLabelLength](Trulic.Compiler.Analysis.LiteralPolicy.md#/declarations/const/4d61784c6162656c4c656e677468) = `48`

The scanner checks each character against LabelCharacters.

**Base type:** `String`

**Constraints:**

- `value.Length > 0 && value.Length <= MaxLabelLength` rejects `InvalidLabel`

**Verified construction:**

- **between one and 48 characters** _[verified]_ — listed examples checked
  - <a id="/types/LabelLength/verify/1/row/1"></a>`""` rejects LabelLength.InvalidLabel _[verified]_ — execution unknown
  - `"a"` == "a" _[verified]_ — execution unknown
  - `"Z9"` == "Z9" _[verified]_ — execution unknown
  - `"abcdefghabcdefghabcdefghabcdefghabcdefghabcdefgh"` == "abcdefghabcdefghabcdefghabcdefghabcdefghabcdefgh" _[verified]_ — execution unknown
  - <a id="/types/LabelLength/verify/1/row/5"></a>`"abcdefghabcdefghabcdefghabcdefghabcdefghabcdefghx"` rejects LabelLength.InvalidLabel _[verified]_ — execution unknown

**Evidence:**

- checks: 4 outcomes · 4 by rows · CC 3; mutation: 5 changes · 4 caught by examples · 1 caused runtime errors

- `&& -> ||` (occurrence 1) caught by `check:Trulic.Compiler.Analysis.LiteralPolicy.LabelLength` ["between one and 48 characters", row 1](Trulic.Compiler.Analysis.LiteralPolicy.md#/types/LabelLength/verify/1/row/1), `check:Trulic.Compiler.Analysis.LiteralPolicy.LabelLength` ["between one and 48 characters", row 5](Trulic.Compiler.Analysis.LiteralPolicy.md#/types/LabelLength/verify/1/row/5)
- `value.Length > 0 && value.Length <= MaxLabelLength -> value.Length <= MaxLabelLength` (occurrence 1) caught by `check:Trulic.Compiler.Analysis.LiteralPolicy.LabelLength` ["between one and 48 characters", row 1](Trulic.Compiler.Analysis.LiteralPolicy.md#/types/LabelLength/verify/1/row/1)
- `value.Length > 0 && value.Length <= MaxLabelLength -> value.Length > 0` (occurrence 1) caught by `check:Trulic.Compiler.Analysis.LiteralPolicy.LabelLength` ["between one and 48 characters", row 5](Trulic.Compiler.Analysis.LiteralPolicy.md#/types/LabelLength/verify/1/row/5)
- `> -> >=` (occurrence 1) caught by `check:Trulic.Compiler.Analysis.LiteralPolicy.LabelLength` ["between one and 48 characters", row 1](Trulic.Compiler.Analysis.LiteralPolicy.md#/types/LabelLength/verify/1/row/1)

<a id="/declarations/alias/4865785061697273"></a>

### `private type HexPairs`

The scanner admits only HexDigits. A byte needs two of them.

**Base type:** `String`

**Constraints:**

- `value.Length.mod(2) == 0` rejects `IncompleteByte`

**Verified construction:**

- **complete bytes** _[verified]_ — listed examples checked
  - `""` == "" _[verified]_ — execution unknown
  - <a id="/types/HexPairs/verify/1/row/2"></a>`"F"` rejects HexPairs.IncompleteByte _[verified]_ — execution unknown
  - `"0a"` == "0a" _[verified]_ — execution unknown
  - <a id="/types/HexPairs/verify/1/row/4"></a>`"0AF"` rejects HexPairs.IncompleteByte _[verified]_ — execution unknown
  - `"ff00"` == "ff00" _[verified]_ — execution unknown

**Evidence:**

- checks: 2 outcomes · 2 by rows · CC 2; mutation: 4 changes · 1 caught by examples · 1 caused runtime errors · 1 rejected by the compiler · 1 proved equivalent

- `value.Length.mod(2) == 0 -> true` (occurrence 1) caught by `check:Trulic.Compiler.Analysis.LiteralPolicy.HexPairs` ["complete bytes", row 2](Trulic.Compiler.Analysis.LiteralPolicy.md#/types/HexPairs/verify/1/row/2), `check:Trulic.Compiler.Analysis.LiteralPolicy.HexPairs` ["complete bytes", row 4](Trulic.Compiler.Analysis.LiteralPolicy.md#/types/HexPairs/verify/1/row/4)
- `== -> !=` (occurrence 1) caught by `check:Trulic.Compiler.Analysis.LiteralPolicy.HexPairs` ["complete bytes", row 2](Trulic.Compiler.Analysis.LiteralPolicy.md#/types/HexPairs/verify/1/row/2), `check:Trulic.Compiler.Analysis.LiteralPolicy.HexPairs` ["complete bytes", row 4](Trulic.Compiler.Analysis.LiteralPolicy.md#/types/HexPairs/verify/1/row/4)

<a id="/evidence"></a>

## Module evidence

**Evidence:** 6 outcomes · 6 by rows · CC 5

**Mutation:** 9 changes · 5 caught by examples · 2 caused runtime errors · 1 rejected by the compiler · 1 proved equivalent

## Trust

No trust entries.

