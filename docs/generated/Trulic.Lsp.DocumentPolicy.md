# Module: Trulic.Lsp.DocumentPolicy

[Source file](../../src/Trulic.Lsp/DocumentPolicy.trulic)

_Project: `src/Trulic.Lsp`_

## Scenarios

- open buffers · `IsOpen` · verified
- protect the buffer and restore its saved text · `Document` · verified
- delete while open · `Document` · verified
- only an editor can save or close · `Document` · verified

**Evidence in this build** · source `71198ecc769f`

- **Build:** passed
- **Examples:** 25 passed ([IsOpen](Trulic.Lsp.DocumentPolicy.md#/declarations/function/49734f70656e) 4, [Document](Trulic.Lsp.DocumentPolicy.md#/declarations/union/446f63756d656e74) 21)
- **Claims about all inputs:** none
- **Outcomes:** 12 of 12 with passing evidence (12 by examples: [IsOpen](Trulic.Lsp.DocumentPolicy.md#/declarations/function/49734f70656e) 4, [Document](Trulic.Lsp.DocumentPolicy.md#/declarations/union/446f63756d656e74) 8)
- **Would we notice a change?** [4 changes](Trulic.Lsp.DocumentPolicy.md#/evidence) · 4 detected
- **Assumptions and limits:** none listed in the trust report

## Private

Only this module uses these declarations: another module cannot import them, and the host cannot call or name them.

<a id="/declarations/union/446f63756d656e74"></a>

### `private union Document`

A disk notification cannot replace the text in an open editor.
Closing the editor restores the last saved copy if one exists.

- **`Absent`**
- **`DiskOnly`**
- **`OpenUnsaved`**
- **`OpenWithDisk`**

**Creation and restoration:**

- **Creation mode:** `init-state` (`init Absent`)
- **Create:** `Document.Absent` (declared `init` state)
- **Create:** `Document.Parse(...)`, `Input<Document>`, and ordinary JSON accept `Absent` only and reject non-initial cases with `InvalidInitialState`
- **Restore:** `DomainRestorer.Restore<Document>(...)` and `JsonSerializer` with `restorer.CreateJsonOptions()`
- **Restore:** Requires a complete saved state; accepts any declared case passing current checks (including unreachable cases and unions without `init`)
- **Host choice:** Host chooses creation (`Parse`, `Input<T>`, ordinary `JsonSerializer`) for new external input, or explicit persistence restoration (`DomainRestorer.Restore<T>` / `restorer.CreateJsonOptions()`) for saved state.
- **Reachable from creation:** `Absent`, `DiskOnly`, `OpenUnsaved`, `OpenWithDisk`
- **Restorable only (not reachable from creation):** _none_

**State commands:**

- <a id="/unions/Document/command/Load"></a>`Load`
- <a id="/unions/Document/command/Edit"></a>`Edit`
- <a id="/unions/Document/command/Save"></a>`Save`
- <a id="/unions/Document/command/Delete"></a>`Delete`
- <a id="/unions/Document/command/Close"></a>`Close`

**Commands by state:**

| State | `Load` | `Edit` | `Save` | `Delete` | `Close` |
| --- | --- | --- | --- | --- | --- |
| `Absent` | → `DiskOnly` (plain arrow; no row owed) \[["only an editor can save or close", row 4](Trulic.Lsp.DocumentPolicy.md#/unions/Document/verify/3/row/4), ["protect the buffer and restore its saved text", row 1](Trulic.Lsp.DocumentPolicy.md#/unions/Document/verify/1/row/1)\] | → `OpenUnsaved` (plain arrow; no row owed) \[["delete while open", row 1](Trulic.Lsp.DocumentPolicy.md#/unions/Document/verify/2/row/1)\] | not allowed | not allowed | not allowed |
| `DiskOnly` | → `DiskOnly` (plain arrow; no row owed) \[["protect the buffer and restore its saved text", row 2](Trulic.Lsp.DocumentPolicy.md#/unions/Document/verify/1/row/2)\] | → `OpenWithDisk` (plain arrow; no row owed) \[["protect the buffer and restore its saved text", row 3](Trulic.Lsp.DocumentPolicy.md#/unions/Document/verify/1/row/3)\] | not allowed | → `Absent` (plain arrow; no row owed) \[["protect the buffer and restore its saved text", row 8](Trulic.Lsp.DocumentPolicy.md#/unions/Document/verify/1/row/8)\] | not allowed |
| `OpenUnsaved` | not allowed | → `OpenUnsaved` (plain arrow; no row owed) \[["delete while open", row 3](Trulic.Lsp.DocumentPolicy.md#/unions/Document/verify/2/row/3)\] | → `OpenWithDisk` (plain arrow; no row owed) \[["delete while open", row 4](Trulic.Lsp.DocumentPolicy.md#/unions/Document/verify/2/row/4)\] | → `OpenUnsaved` (plain arrow; no row owed) \[["delete while open", row 6](Trulic.Lsp.DocumentPolicy.md#/unions/Document/verify/2/row/6)\] | → `Absent` (plain arrow; no row owed) \[["delete while open", row 7](Trulic.Lsp.DocumentPolicy.md#/unions/Document/verify/2/row/7)\] |
| `OpenWithDisk` | not allowed | → `OpenWithDisk` (plain arrow; no row owed) \[["protect the buffer and restore its saved text", row 5](Trulic.Lsp.DocumentPolicy.md#/unions/Document/verify/1/row/5)\] | → `OpenWithDisk` (plain arrow; no row owed) \[["protect the buffer and restore its saved text", row 6](Trulic.Lsp.DocumentPolicy.md#/unions/Document/verify/1/row/6)\] | → `OpenUnsaved` (plain arrow; no row owed) \[["delete while open", row 5](Trulic.Lsp.DocumentPolicy.md#/unions/Document/verify/2/row/5)\] | → `DiskOnly` (plain arrow; no row owed) \[["protect the buffer and restore its saved text", row 7](Trulic.Lsp.DocumentPolicy.md#/unions/Document/verify/1/row/7)\] |

**State transitions:**

```mermaid
flowchart LR
    Absent
    DiskOnly
    OpenUnsaved
    OpenWithDisk
    __start((" "))
    __start --> Absent
    Absent -->|"Load"| DiskOnly
    DiskOnly -->|"Load"| DiskOnly
    Absent -->|"Edit"| OpenUnsaved
    OpenUnsaved -->|"Edit"| OpenUnsaved
    DiskOnly -->|"Edit"| OpenWithDisk
    OpenWithDisk -->|"Edit"| OpenWithDisk
    OpenUnsaved -->|"Save"| OpenWithDisk
    OpenWithDisk -->|"Save"| OpenWithDisk
    DiskOnly -->|"Delete"| Absent
    OpenUnsaved -->|"Delete"| OpenUnsaved
    OpenWithDisk -->|"Delete"| OpenUnsaved
    OpenUnsaved -->|"Close"| Absent
    OpenWithDisk -->|"Close"| DiskOnly
    OpenWithDisk -.->|"never: Delete keeps the buffer and close keeps the saved copy"| Absent
    OpenUnsaved -.->|"never: Only a save creates the disk copy of an open buffer"| DiskOnly
    linkStyle 14,15 stroke:red,stroke-dasharray:5 5
```

- `Load · Absent → DiskOnly` · ✓ Verified transition · ◇ Explored transition
- `Load · DiskOnly → DiskOnly` · ✓ Verified transition · ◇ Explored transition
- `Edit · Absent → OpenUnsaved` · ✓ Verified transition · ◇ Explored transition
- `Edit · OpenUnsaved → OpenUnsaved` · ✓ Verified transition · ◇ Explored transition
- `Edit · DiskOnly → OpenWithDisk` · ✓ Verified transition · ◇ Explored transition
- `Edit · OpenWithDisk → OpenWithDisk` · ✓ Verified transition · ◇ Explored transition
- `Save · OpenUnsaved → OpenWithDisk` · ✓ Verified transition · ◇ Explored transition
- `Save · OpenWithDisk → OpenWithDisk` · ✓ Verified transition · ◇ Explored transition
- `Delete · DiskOnly → Absent` · ✓ Verified transition · ◇ Explored transition
- `Delete · OpenUnsaved → OpenUnsaved` · ✓ Verified transition · ◇ Explored transition
- `Delete · OpenWithDisk → OpenUnsaved` · ✓ Verified transition · ◇ Explored transition
- `Close · OpenUnsaved → Absent` · ✓ Verified transition · ◇ Explored transition
- `Close · OpenWithDisk → DiskOnly` · ✓ Verified transition · ◇ Explored transition

**States that can occur:**

Trulic took every command and fact from every start until no new state appeared. It visited 4 distinct states in 20 steps.

| State | Shortest history |
| --- | --- |
| <a id="/unions/Document/state/Absent"></a>`Absent` | At the start |
| <a id="/unions/Document/state/DiskOnly"></a>`DiskOnly` | After 1 step: `Load` |
| <a id="/unions/Document/state/OpenUnsaved"></a>`OpenUnsaved` | After 1 step: `Edit` |
| <a id="/unions/Document/state/OpenWithDisk"></a>`OpenWithDisk` | After 2 steps: `Load` → `Edit` |

**Starts as:** `Absent`

**Never:**

- `OpenWithDisk` never reaches `Absent` by one arrow — Delete keeps the buffer and close keeps the saved copy
- `OpenUnsaved` never reaches `DiskOnly` by one arrow — Only a save creates the disk copy of an open buffer

**Verified transitions:**

- **protect the buffer and restore its saved text** _[verified]_ — listed examples checked
  - <a id="/unions/Document/verify/1/row/1"></a>Step 1 · `Load(Absent)` == DiskOnly — inferred: `Load(Absent): Document`, `DiskOnly: Document` _(starts in `init`)_ _[verified]_ — returned a value
    - `Before Absent · After DiskOnly`
  - <a id="/unions/Document/verify/1/row/2"></a>Step 2 · `then Load()` == DiskOnly — inferred: `Load(): Document`, `DiskOnly: Document` _[verified]_ — returned a value
    - `Before DiskOnly · After DiskOnly`
  - <a id="/unions/Document/verify/1/row/3"></a>Step 3 · `then Edit()` == OpenWithDisk — inferred: `Edit(): Document`, `OpenWithDisk: Document` _[verified]_ — returned a value
    - `Before DiskOnly · After OpenWithDisk`
  - Step 4 · `then Load()` rejects NotAllowed — inferred: `Load(): Document`, `NotAllowed: ValidationError` _[verified]_ — rejected
    - `Before OpenWithDisk · After OpenWithDisk · NotAllowed(OpenWithDisk, Load)`
  - <a id="/unions/Document/verify/1/row/5"></a>Step 5 · `then Edit()` == OpenWithDisk — inferred: `Edit(): Document`, `OpenWithDisk: Document` _[verified]_ — returned a value
    - `Before OpenWithDisk · After OpenWithDisk`
  - <a id="/unions/Document/verify/1/row/6"></a>Step 6 · `then Save()` == OpenWithDisk — inferred: `Save(): Document`, `OpenWithDisk: Document` _[verified]_ — returned a value
    - `Before OpenWithDisk · After OpenWithDisk`
  - <a id="/unions/Document/verify/1/row/7"></a>Step 7 · `then Close()` == DiskOnly — inferred: `Close(): Document`, `DiskOnly: Document` _[verified]_ — returned a value
    - `Before OpenWithDisk · After DiskOnly`
  - <a id="/unions/Document/verify/1/row/8"></a>Step 8 · `then Delete()` == Absent — inferred: `Delete(): Document`, `Absent: Document` _[verified]_ — returned a value
    - `Before DiskOnly · After Absent`
- **delete while open** _[verified]_ — listed examples checked
  - <a id="/unions/Document/verify/2/row/1"></a>Step 1 · `Edit(Absent)` == OpenUnsaved — inferred: `Edit(Absent): Document`, `OpenUnsaved: Document` _(starts in `init`)_ _[verified]_ — returned a value
    - `Before Absent · After OpenUnsaved`
  - Step 2 · `then Load()` rejects NotAllowed — inferred: `Load(): Document`, `NotAllowed: ValidationError` _[verified]_ — rejected
    - `Before OpenUnsaved · After OpenUnsaved · NotAllowed(OpenUnsaved, Load)`
  - <a id="/unions/Document/verify/2/row/3"></a>Step 3 · `then Edit()` == OpenUnsaved — inferred: `Edit(): Document`, `OpenUnsaved: Document` _[verified]_ — returned a value
    - `Before OpenUnsaved · After OpenUnsaved`
  - <a id="/unions/Document/verify/2/row/4"></a>Step 4 · `then Save()` == OpenWithDisk — inferred: `Save(): Document`, `OpenWithDisk: Document` _[verified]_ — returned a value
    - `Before OpenUnsaved · After OpenWithDisk`
  - <a id="/unions/Document/verify/2/row/5"></a>Step 5 · `then Delete()` == OpenUnsaved — inferred: `Delete(): Document`, `OpenUnsaved: Document` _[verified]_ — returned a value
    - `Before OpenWithDisk · After OpenUnsaved`
  - <a id="/unions/Document/verify/2/row/6"></a>Step 6 · `then Delete()` == OpenUnsaved — inferred: `Delete(): Document`, `OpenUnsaved: Document` _[verified]_ — returned a value
    - `Before OpenUnsaved · After OpenUnsaved`
  - <a id="/unions/Document/verify/2/row/7"></a>Step 7 · `then Close()` == Absent — inferred: `Close(): Document`, `Absent: Document` _[verified]_ — returned a value
    - `Before OpenUnsaved · After Absent`
- **only an editor can save or close** _[verified]_ — listed examples checked
  - `Save(Absent)` is not allowed while `Absent` _(starts in `init`)_ _[verified]_ — rejected
  - `Close(Absent)` is not allowed while `Absent` _(starts in `init`)_ _[verified]_ — rejected
  - `Delete(Absent)` is not allowed while `Absent` _(starts in `init`)_ _[verified]_ — rejected
  - <a id="/unions/Document/verify/3/row/4"></a>Step 1 · `Load(Absent)` == DiskOnly — inferred: `Load(Absent): Document`, `DiskOnly: Document` _(starts in `init`)_ _[verified]_ — returned a value
    - `Before Absent · After DiskOnly`
  - Step 2 · `then Save()` rejects NotAllowed — inferred: `Save(): Document`, `NotAllowed: ValidationError` _[verified]_ — rejected
    - `Before DiskOnly · After DiskOnly · NotAllowed(DiskOnly, Save)`
  - Step 3 · `then Close()` rejects NotAllowed — inferred: `Close(): Document`, `NotAllowed: ValidationError` _[verified]_ — rejected
    - `Before DiskOnly · After DiskOnly · NotAllowed(DiskOnly, Close)`

**Evidence:**

- `Load`: 1 outcome · 1 by rows · CC 1; mutation: No changes tested
- `Edit`: 2 outcomes · 2 by rows · CC 1; mutation: No changes tested
- `Save`: 1 outcome · 1 by rows · CC 1; mutation: No changes tested
- `Delete`: 2 outcomes · 2 by rows · CC 1; mutation: No changes tested
- `Close`: 2 outcomes · 2 by rows · CC 1; mutation: No changes tested

<a id="/declarations/function/49734f70656e"></a>

### `private pure IsOpen`(document: [Document](Trulic.Lsp.DocumentPolicy.md#/declarations/union/446f63756d656e74)): `Boolean`

**Rule:** cases of `document`

| case | result | shown by |
|---|---|---|
| `OpenUnsaved` | `true` | ["open buffers", row 3](Trulic.Lsp.DocumentPolicy.md#/functions/IsOpen/verify/1/row/3) |
| `OpenWithDisk` | `true` | ["open buffers", row 4](Trulic.Lsp.DocumentPolicy.md#/functions/IsOpen/verify/1/row/4) |
| `DiskOnly` | `false` | ["open buffers", row 2](Trulic.Lsp.DocumentPolicy.md#/functions/IsOpen/verify/1/row/2) |
| `Absent` | `false` | ["open buffers", row 1](Trulic.Lsp.DocumentPolicy.md#/functions/IsOpen/verify/1/row/1) |

**Verified behaviors:**

- **open buffers** _[verified]_ — listed examples checked
  - <a id="/functions/IsOpen/verify/1/row/1"></a>`Document.Absent` == false _[verified]_ — returned `false`
  - <a id="/functions/IsOpen/verify/1/row/2"></a>`Document.DiskOnly` == false _[verified]_ — returned `false`
  - <a id="/functions/IsOpen/verify/1/row/3"></a>`Document.OpenUnsaved` == true _[verified]_ — returned `true`
  - <a id="/functions/IsOpen/verify/1/row/4"></a>`Document.OpenWithDisk` == true _[verified]_ — returned `true`

**Evidence:** 4 outcomes · 4 by rows · CC 4

**Mutation:** 4 changes · 4 caught by examples

- `true -> false` (occurrence 1) caught by `Trulic.Lsp.DocumentPolicy.IsOpen` ["open buffers", row 3](Trulic.Lsp.DocumentPolicy.md#/functions/IsOpen/verify/1/row/3)
- `true -> false` (occurrence 2) caught by `Trulic.Lsp.DocumentPolicy.IsOpen` ["open buffers", row 4](Trulic.Lsp.DocumentPolicy.md#/functions/IsOpen/verify/1/row/4)
- `false -> true` (occurrence 1) caught by `Trulic.Lsp.DocumentPolicy.IsOpen` ["open buffers", row 2](Trulic.Lsp.DocumentPolicy.md#/functions/IsOpen/verify/1/row/2)
- `false -> true` (occurrence 2) caught by `Trulic.Lsp.DocumentPolicy.IsOpen` ["open buffers", row 1](Trulic.Lsp.DocumentPolicy.md#/functions/IsOpen/verify/1/row/1)

## Verification work

- `Trulic.Lsp.DocumentPolicy.Document` arguments · multi-step history · checked the full admitted domain. Reason · every history, 4 states, 20 steps, 0 missed outcomes not reached. Distinct inputs 10 of 35, checked 10, excluded 0, lost 0. Evaluator calls 60. Evaluator only. Sources Boundary 10. Independent draws 0. Generator 5, seed 42.
- `Trulic.Lsp.DocumentPolicy.IsOpen` arguments · multi-step history · checked the full admitted domain. Population 4 before admission. Distinct inputs 4 of 4, checked 4, excluded 0, lost 0. Evaluator calls 4. Evaluator only. Sources Example 4, Draw 1. Independent draws 1. Generator 5, seed 42.
- Exploration · questions 2, failures 0, unresolved 0.
- Inputs from the budget 14. Evaluator calls 64, emitted calls 0, reused observations 0.
- Engine agreements 0, shared defects 0, disagreements 0. Lost inputs 0.

Exploration does not prove a claim. Counts exclude fresh confirmation, reduction and draft comparisons. One input can have several sources.

<a id="/evidence"></a>

## Module evidence

**Evidence:** 12 outcomes · 12 by rows · CC 9

**Mutation:** 4 changes · 4 caught by examples

## Trust

No trust entries.

