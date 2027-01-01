# Module: Trulic.Lsp.ResultPolicy

[Source file](../../src/Trulic.Lsp/ResultPolicy.trulic)

_Project: `src/Trulic.Lsp`_

## Scenarios

- editor severity · `DiagnosticLevel` · verified
- a refusal can accompany another result · `Summary` · verified

**Evidence in this build** · source `9d0c53cd7780`

- **Build:** passed
- **Examples:** 11 passed ([DiagnosticLevel](Trulic.Lsp.ResultPolicy.md#/declarations/function/446961676e6f737469634c6576656c) 4, [Summary](Trulic.Lsp.ResultPolicy.md#/declarations/function/53756d6d617279) 7)
- **Claims about all inputs:** none
- **Outcomes:** 16 of 16 with passing evidence (16 by examples: [DiagnosticLevel](Trulic.Lsp.ResultPolicy.md#/declarations/function/446961676e6f737469634c6576656c) 4, [Summary](Trulic.Lsp.ResultPolicy.md#/declarations/function/53756d6d617279) 12)
- **Would we notice a change?** [18 changes](Trulic.Lsp.ResultPolicy.md#/evidence) · 17 detected · 1 equivalent
- **Assumptions and limits:** none listed in the trust report

## Private

Only this module uses these declarations: another module cannot import them, and the host cannot call or name them.

<a id="/declarations/enum/436f6d70696c65724c6576656c"></a>

### `private enum CompilerLevel`

| Member | Value | Wire string |
|---|---|---|
| `Error` | 0 | `Error` |
| `Warning` | 1 | `Warning` |
| `Info` | 2 | `Info` |
| `Unknown` | 3 | `Unknown` |

<a id="/declarations/enum/50726f746f636f6c4c6576656c"></a>

### `private enum ProtocolLevel`

DiagnosticSeverity numbers in the Language Server Protocol.

| Member | Value | Wire string |
|---|---|---|
| `Error` | 1 | `Error` |
| `Warning` | 2 | `Warning` |
| `Information` | 3 | `Information` |

<a id="/declarations/enum/4c656e735469746c65"></a>

### `private enum LensTitle`

| Member | Value | Wire string |
|---|---|---|
| `Running` | 0 | `Running` |
| `Problems` | 1 | `Problems` |
| `Verified` | 2 | `Verified` |
| `Refused` | 3 | `Refused` |

<a id="/declarations/function/446961676e6f737469634c6576656c"></a>

### `private pure DiagnosticLevel`(level: [CompilerLevel](Trulic.Lsp.ResultPolicy.md#/declarations/enum/436f6d70696c65724c6576656c)): [ProtocolLevel](Trulic.Lsp.ResultPolicy.md#/declarations/enum/50726f746f636f6c4c6576656c)

**Rule:** cases of `level`

| case | result | shown by |
|---|---|---|
| `Error` | `ProtocolLevel.Error` | ["editor severity", row 1](Trulic.Lsp.ResultPolicy.md#/functions/DiagnosticLevel/verify/1/row/1) |
| `Warning` | `ProtocolLevel.Warning` | ["editor severity", row 2](Trulic.Lsp.ResultPolicy.md#/functions/DiagnosticLevel/verify/1/row/2) |
| `Info` | `ProtocolLevel.Information` | ["editor severity", row 3](Trulic.Lsp.ResultPolicy.md#/functions/DiagnosticLevel/verify/1/row/3) |
| `Unknown` | `ProtocolLevel.Information` | ["editor severity", row 4](Trulic.Lsp.ResultPolicy.md#/functions/DiagnosticLevel/verify/1/row/4) |

**Verified behaviors:**

- **editor severity** _[verified]_ — listed examples checked
  - <a id="/functions/DiagnosticLevel/verify/1/row/1"></a>`CompilerLevel.Error` == ProtocolLevel.Error _[verified]_ — returned a value
  - <a id="/functions/DiagnosticLevel/verify/1/row/2"></a>`CompilerLevel.Warning` == ProtocolLevel.Warning _[verified]_ — returned a value
  - <a id="/functions/DiagnosticLevel/verify/1/row/3"></a>`CompilerLevel.Info` == ProtocolLevel.Information _[verified]_ — returned a value
  - <a id="/functions/DiagnosticLevel/verify/1/row/4"></a>`CompilerLevel.Unknown` == ProtocolLevel.Information _[verified]_ — returned a value

**Evidence:** 4 outcomes · 4 by rows · CC 4

**Mutation:** 4 changes · 4 caught by examples

- `ProtocolLevel.Error -> ProtocolLevel.Warning` (occurrence 1) caught by `Trulic.Lsp.ResultPolicy.DiagnosticLevel` ["editor severity", row 1](Trulic.Lsp.ResultPolicy.md#/functions/DiagnosticLevel/verify/1/row/1)
- `ProtocolLevel.Warning -> ProtocolLevel.Information` (occurrence 1) caught by `Trulic.Lsp.ResultPolicy.DiagnosticLevel` ["editor severity", row 2](Trulic.Lsp.ResultPolicy.md#/functions/DiagnosticLevel/verify/1/row/2)
- `ProtocolLevel.Information -> ProtocolLevel.Error` (occurrence 1) caught by `Trulic.Lsp.ResultPolicy.DiagnosticLevel` ["editor severity", row 3](Trulic.Lsp.ResultPolicy.md#/functions/DiagnosticLevel/verify/1/row/3)
- `ProtocolLevel.Information -> ProtocolLevel.Error` (occurrence 2) caught by `Trulic.Lsp.ResultPolicy.DiagnosticLevel` ["editor severity", row 4](Trulic.Lsp.ResultPolicy.md#/functions/DiagnosticLevel/verify/1/row/4)

<a id="/declarations/function/53756d6d617279"></a>

### `private pure Summary`(pending: `Boolean`, failed: `Boolean`, unverified: `Boolean`, verified: `Boolean`, refused: `Boolean`): [LensTitle](Trulic.Lsp.ResultPolicy.md#/declarations/enum/4c656e735469746c65)

Wait for every result. A refusal alone supplies no evidence of success.

**Rule:**

<details><summary>Source</summary>

```trulic
{
    if (pending) {
        return LensTitle.Running
    }
    if (failed || unverified) {
        return LensTitle.Problems
    }
    if (verified) {
        return LensTitle.Verified
    }
    return refused ? LensTitle.Refused : LensTitle.Running
}
```

</details>

**Verified behaviors:**

- **a refusal can accompany another result** _[verified]_ — listed examples checked
  - <a id="/functions/Summary/verify/1/row/1"></a>`(pending: true, failed: true, unverified: true, verified: true, refused: true)` == LensTitle.Running _[verified]_ — returned a value
  - <a id="/functions/Summary/verify/1/row/2"></a>`(pending: false, failed: true, unverified: false, verified: true, refused: true)` == LensTitle.Problems _[verified]_ — returned a value
  - <a id="/functions/Summary/verify/1/row/3"></a>`(pending: false, failed: false, unverified: true, verified: true, refused: true)` == LensTitle.Problems _[verified]_ — returned a value
  - <a id="/functions/Summary/verify/1/row/4"></a>`(pending: false, failed: false, unverified: false, verified: true, refused: true)` == LensTitle.Verified _[verified]_ — returned a value
  - <a id="/functions/Summary/verify/1/row/5"></a>`(pending: false, failed: false, unverified: false, verified: true, refused: false)` == LensTitle.Verified _[verified]_ — returned a value
  - <a id="/functions/Summary/verify/1/row/6"></a>`(pending: false, failed: false, unverified: false, verified: false, refused: true)` == LensTitle.Refused _[verified]_ — returned a value
  - <a id="/functions/Summary/verify/1/row/7"></a>`(pending: false, failed: false, unverified: false, verified: false, refused: false)` == LensTitle.Running _[verified]_ — returned a value

**Evidence:** 12 outcomes · 12 by rows · CC 6

**Mutation:** 14 changes · 13 caught by examples · 1 proved equivalent

- `(pending: Boolean, failed: Boolean) -> (failed: Boolean, pending: Boolean)` (occurrence 1) caught by `Trulic.Lsp.ResultPolicy.Summary` ["a refusal can accompany another result", row 2](Trulic.Lsp.ResultPolicy.md#/functions/Summary/verify/1/row/2)
- `(unverified: Boolean, verified: Boolean) -> (verified: Boolean, unverified: Boolean)` (occurrence 1) caught by `Trulic.Lsp.ResultPolicy.Summary` ["a refusal can accompany another result", row 4](Trulic.Lsp.ResultPolicy.md#/functions/Summary/verify/1/row/4), `Trulic.Lsp.ResultPolicy.Summary` ["a refusal can accompany another result", row 5](Trulic.Lsp.ResultPolicy.md#/functions/Summary/verify/1/row/5)
- `(verified: Boolean, refused: Boolean) -> (refused: Boolean, verified: Boolean)` (occurrence 1) caught by `Trulic.Lsp.ResultPolicy.Summary` ["a refusal can accompany another result", row 5](Trulic.Lsp.ResultPolicy.md#/functions/Summary/verify/1/row/5), `Trulic.Lsp.ResultPolicy.Summary` ["a refusal can accompany another result", row 6](Trulic.Lsp.ResultPolicy.md#/functions/Summary/verify/1/row/6)
- `if (pending) { … } -> (removed)` (occurrence 1) caught by `Trulic.Lsp.ResultPolicy.Summary` ["a refusal can accompany another result", row 1](Trulic.Lsp.ResultPolicy.md#/functions/Summary/verify/1/row/1)
- `LensTitle.Running -> LensTitle.Problems` (occurrence 1) caught by `Trulic.Lsp.ResultPolicy.Summary` ["a refusal can accompany another result", row 1](Trulic.Lsp.ResultPolicy.md#/functions/Summary/verify/1/row/1)
- `if (failed || unverified) { … } -> (removed)` (occurrence 1) caught by `Trulic.Lsp.ResultPolicy.Summary` ["a refusal can accompany another result", row 2](Trulic.Lsp.ResultPolicy.md#/functions/Summary/verify/1/row/2), `Trulic.Lsp.ResultPolicy.Summary` ["a refusal can accompany another result", row 3](Trulic.Lsp.ResultPolicy.md#/functions/Summary/verify/1/row/3)
- `|| -> &&` (occurrence 1) caught by `Trulic.Lsp.ResultPolicy.Summary` ["a refusal can accompany another result", row 2](Trulic.Lsp.ResultPolicy.md#/functions/Summary/verify/1/row/2), `Trulic.Lsp.ResultPolicy.Summary` ["a refusal can accompany another result", row 3](Trulic.Lsp.ResultPolicy.md#/functions/Summary/verify/1/row/3)
- `LensTitle.Problems -> LensTitle.Verified` (occurrence 1) caught by `Trulic.Lsp.ResultPolicy.Summary` ["a refusal can accompany another result", row 2](Trulic.Lsp.ResultPolicy.md#/functions/Summary/verify/1/row/2), `Trulic.Lsp.ResultPolicy.Summary` ["a refusal can accompany another result", row 3](Trulic.Lsp.ResultPolicy.md#/functions/Summary/verify/1/row/3)
- `if (verified) { … } -> (removed)` (occurrence 1) caught by `Trulic.Lsp.ResultPolicy.Summary` ["a refusal can accompany another result", row 4](Trulic.Lsp.ResultPolicy.md#/functions/Summary/verify/1/row/4), `Trulic.Lsp.ResultPolicy.Summary` ["a refusal can accompany another result", row 5](Trulic.Lsp.ResultPolicy.md#/functions/Summary/verify/1/row/5)
- `LensTitle.Verified -> LensTitle.Refused` (occurrence 1) caught by `Trulic.Lsp.ResultPolicy.Summary` ["a refusal can accompany another result", row 4](Trulic.Lsp.ResultPolicy.md#/functions/Summary/verify/1/row/4), `Trulic.Lsp.ResultPolicy.Summary` ["a refusal can accompany another result", row 5](Trulic.Lsp.ResultPolicy.md#/functions/Summary/verify/1/row/5)
- `refused ? … -> !refused ? …` (occurrence 1) caught by `Trulic.Lsp.ResultPolicy.Summary` ["a refusal can accompany another result", row 6](Trulic.Lsp.ResultPolicy.md#/functions/Summary/verify/1/row/6), `Trulic.Lsp.ResultPolicy.Summary` ["a refusal can accompany another result", row 7](Trulic.Lsp.ResultPolicy.md#/functions/Summary/verify/1/row/7)
- `LensTitle.Refused -> LensTitle.Running` (occurrence 1) caught by `Trulic.Lsp.ResultPolicy.Summary` ["a refusal can accompany another result", row 6](Trulic.Lsp.ResultPolicy.md#/functions/Summary/verify/1/row/6)
- `LensTitle.Running -> LensTitle.Problems` (occurrence 2) caught by `Trulic.Lsp.ResultPolicy.Summary` ["a refusal can accompany another result", row 7](Trulic.Lsp.ResultPolicy.md#/functions/Summary/verify/1/row/7)

## Verification work

- `Trulic.Lsp.ResultPolicy.DiagnosticLevel` arguments · routine check · checked the full admitted domain. Population 4 before admission. Distinct inputs 4 of 4, checked 4, excluded 0, lost 0. Evaluator calls 4. Evaluator only. Sources Example 4, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Lsp.ResultPolicy.Summary` arguments · routine check · checked the full admitted domain. Population 32 before admission. Distinct inputs 32 of 32, checked 32, excluded 0, lost 0. Evaluator calls 32. Evaluator only. Sources Example 7, Enumeration 31, Draw 3. Independent draws 3. Generator 5, seed 42.
- Exploration · questions 2, failures 0, unresolved 0.
- Inputs from the budget 36. Evaluator calls 36, emitted calls 0, reused observations 0.
- Engine agreements 0, shared defects 0, disagreements 0. Lost inputs 0.

Exploration does not prove a claim. Counts exclude fresh confirmation, reduction and draft comparisons. One input can have several sources.

<a id="/evidence"></a>

## Module evidence

**Evidence:** 16 outcomes · 16 by rows · CC 10

**Mutation:** 18 changes · 17 caught by examples · 1 proved equivalent

## Trust

No trust entries.

