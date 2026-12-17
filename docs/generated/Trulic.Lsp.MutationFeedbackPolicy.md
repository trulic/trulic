# Module: Trulic.Lsp.MutationFeedbackPolicy

_Project: `src/Trulic.Lsp`_

## Rationale

> Pure decision rules for live editor mutation evidence: admission into live
> checks, scheduling priority (edited file first, host C# scopes last), hover
> display precedence between build and live evidence, and publication freshness.

**Claims:** verified

## Functions

<a id="/declarations/function/5265736f6c7665466565646261636b"></a>

### `pure ResolveFeedback`(hasBuildCurrent: `Boolean`, buildMeasuringNow: `Boolean`, hasBuildStale: `Boolean`, liveState: [LiveEvidenceState](Trulic.Lsp.MutationFeedbackPolicy.md#/declarations/union/4c69766545766964656e63655374617465)): [FeedbackDisplay](Trulic.Lsp.MutationFeedbackPolicy.md#/declarations/union/466565646261636b446973706c6179)

Precedence between build evidence and live editor evidence on hover.
Current build evidence outranks live evidence because the build runs every
tier. A running build measuring the declaration outranks every live state
(current, checking, pending, and unavailable).

**Rule:**

<details><summary>Source</summary>

```trulic
{
    if (hasBuildCurrent) {
        return FeedbackDisplay.BuildCurrent
    }
    if (buildMeasuringNow) {
        return FeedbackDisplay.BuildMeasuring
    }
    return match liveState {
        Current => FeedbackDisplay.LiveCurrent
        Checking => FeedbackDisplay.Checking
        Pending => FeedbackDisplay.Pending
        UnavailableNoRoot => FeedbackDisplay.UnavailableNoRoot
        UnavailableFolderModuleNames => FeedbackDisplay.UnavailableFolderModuleNames
        UnavailableClosureErrors => FeedbackDisplay.UnavailableClosureErrors
        UnavailableOwnRowsFailed => FeedbackDisplay.UnavailableOwnRowsFailed
        UnavailableCheckFailed => FeedbackDisplay.UnavailableCheckFailed
        Unmeasured => hasBuildStale ? FeedbackDisplay.Pending : FeedbackDisplay.Absent
    }
}
```

</details>

**Verified behaviors:**

- **build and live precedence** _[verified]_ — listed examples checked
  - `(hasBuildCurrent: true, buildMeasuringNow: false, hasBuildStale: false, liveState: LiveEvidenceState.Unmeasured)` == FeedbackDisplay.BuildCurrent _[verified]_ — returned a value
  - `(hasBuildCurrent: true, buildMeasuringNow: true, hasBuildStale: false, liveState: LiveEvidenceState.Current)` == FeedbackDisplay.BuildCurrent _[verified]_ — returned a value
  - `(hasBuildCurrent: false, buildMeasuringNow: true, hasBuildStale: true, liveState: LiveEvidenceState.Pending)` == FeedbackDisplay.BuildMeasuring _[verified]_ — returned a value
  - `(hasBuildCurrent: false, buildMeasuringNow: true, hasBuildStale: false, liveState: LiveEvidenceState.Current)` == FeedbackDisplay.BuildMeasuring _[verified]_ — returned a value
  - `(hasBuildCurrent: false, buildMeasuringNow: false, hasBuildStale: false, liveState: LiveEvidenceState.Current)` == FeedbackDisplay.LiveCurrent _[verified]_ — returned a value
  - `(hasBuildCurrent: false, buildMeasuringNow: false, hasBuildStale: true, liveState: LiveEvidenceState.Current)` == FeedbackDisplay.LiveCurrent _[verified]_ — returned a value
  - `(hasBuildCurrent: false, buildMeasuringNow: false, hasBuildStale: false, liveState: LiveEvidenceState.Checking)` == FeedbackDisplay.Checking _[verified]_ — returned a value
  - `(hasBuildCurrent: false, buildMeasuringNow: false, hasBuildStale: false, liveState: LiveEvidenceState.Pending)` == FeedbackDisplay.Pending _[verified]_ — returned a value
  - `(hasBuildCurrent: false, buildMeasuringNow: false, hasBuildStale: false, liveState: LiveEvidenceState.UnavailableNoRoot)` == FeedbackDisplay.UnavailableNoRoot _[verified]_ — returned a value
  - `(hasBuildCurrent: false, buildMeasuringNow: false, hasBuildStale: false, liveState: LiveEvidenceState.UnavailableFolderModuleNames)` == FeedbackDisplay.UnavailableFolderModuleNames _[verified]_ — returned a value
  - `(hasBuildCurrent: false, buildMeasuringNow: false, hasBuildStale: false, liveState: LiveEvidenceState.UnavailableClosureErrors)` == FeedbackDisplay.UnavailableClosureErrors _[verified]_ — returned a value
  - `(hasBuildCurrent: false, buildMeasuringNow: false, hasBuildStale: false, liveState: LiveEvidenceState.UnavailableOwnRowsFailed)` == FeedbackDisplay.UnavailableOwnRowsFailed _[verified]_ — returned a value
  - `(hasBuildCurrent: false, buildMeasuringNow: false, hasBuildStale: false, liveState: LiveEvidenceState.UnavailableCheckFailed)` == FeedbackDisplay.UnavailableCheckFailed _[verified]_ — returned a value
  - `(hasBuildCurrent: false, buildMeasuringNow: false, hasBuildStale: true, liveState: LiveEvidenceState.UnavailableCheckFailed)` == FeedbackDisplay.UnavailableCheckFailed _[verified]_ — returned a value
  - `(hasBuildCurrent: true, buildMeasuringNow: false, hasBuildStale: false, liveState: LiveEvidenceState.UnavailableCheckFailed)` == FeedbackDisplay.BuildCurrent _[verified]_ — returned a value
  - `(hasBuildCurrent: false, buildMeasuringNow: true, hasBuildStale: false, liveState: LiveEvidenceState.UnavailableCheckFailed)` == FeedbackDisplay.BuildMeasuring _[verified]_ — returned a value
  - `(hasBuildCurrent: false, buildMeasuringNow: false, hasBuildStale: true, liveState: LiveEvidenceState.Unmeasured)` == FeedbackDisplay.Pending _[verified]_ — returned a value
  - `(hasBuildCurrent: false, buildMeasuringNow: false, hasBuildStale: false, liveState: LiveEvidenceState.Unmeasured)` == FeedbackDisplay.Absent _[verified]_ — returned a value

**Evidence:** 15 outcomes · 15 by rows · CC 12

**Mutation:** 17 variants · 17 by rows

<a id="/declarations/function/44656369646541646d697373696f6e"></a>

### `pure DecideAdmission`(hasRoot: `Boolean`, folderModuleNames: `Boolean`, hasClosureErrors: `Boolean`, ownRowsFailed: `Boolean`): [AdmissionKind](Trulic.Lsp.MutationFeedbackPolicy.md#/declarations/union/41646d697373696f6e4b696e64)

Admission check for a declaration before scheduling live mutation.
Workspace-level blockers take precedence over closure and row blockers.

**Rule:**

<details><summary>Source</summary>

```trulic
{
    if (!hasRoot) {
        return AdmissionKind.UnavailableNoRoot
    }
    if (folderModuleNames) {
        return AdmissionKind.UnavailableFolderModuleNames
    }
    if (hasClosureErrors) {
        return AdmissionKind.UnavailableClosureErrors
    }
    if (ownRowsFailed) {
        return AdmissionKind.UnavailableOwnRowsFailed
    }
    return AdmissionKind.Admit
}
```

</details>

**Verified behaviors:**

- **admission priority** _[verified]_ — listed examples checked
  - `(hasRoot: false, folderModuleNames: false, hasClosureErrors: false, ownRowsFailed: false)` == AdmissionKind.UnavailableNoRoot _[verified]_ — returned a value
  - `(hasRoot: false, folderModuleNames: true, hasClosureErrors: true, ownRowsFailed: true)` == AdmissionKind.UnavailableNoRoot _[verified]_ — returned a value
  - `(hasRoot: true, folderModuleNames: true, hasClosureErrors: false, ownRowsFailed: false)` == AdmissionKind.UnavailableFolderModuleNames _[verified]_ — returned a value
  - `(hasRoot: true, folderModuleNames: true, hasClosureErrors: true, ownRowsFailed: true)` == AdmissionKind.UnavailableFolderModuleNames _[verified]_ — returned a value
  - `(hasRoot: true, folderModuleNames: false, hasClosureErrors: true, ownRowsFailed: false)` == AdmissionKind.UnavailableClosureErrors _[verified]_ — returned a value
  - `(hasRoot: true, folderModuleNames: false, hasClosureErrors: true, ownRowsFailed: true)` == AdmissionKind.UnavailableClosureErrors _[verified]_ — returned a value
  - `(hasRoot: true, folderModuleNames: false, hasClosureErrors: false, ownRowsFailed: true)` == AdmissionKind.UnavailableOwnRowsFailed _[verified]_ — returned a value
  - `(hasRoot: true, folderModuleNames: false, hasClosureErrors: false, ownRowsFailed: false)` == AdmissionKind.Admit _[verified]_ — returned a value

**Evidence:** 8 outcomes · 8 by rows · CC 5

**Mutation:** 13 variants · 13 by rows

<a id="/declarations/function/5363686564756c696e674c616e65"></a>

### `pure SchedulingLane`(inEditedFile: `Boolean`, hasHostCode: `Boolean`): [SchedulePriority](Trulic.Lsp.MutationFeedbackPolicy.md#/declarations/union/5363686564756c655072696f72697479)

Priority lane for admitted declarations: pure declarations in the edited
file run first, affected pure declarations next, and host C# scopes last
because host scopes compile the whole system uncached.

**Rule:**

<details><summary>Source</summary>

```trulic
{
    if (hasHostCode) {
        if (inEditedFile) {
            return SchedulePriority.EditedHost
        }
        return SchedulePriority.AffectedHost
    }
    if (inEditedFile) {
        return SchedulePriority.EditedPure
    }
    return SchedulePriority.AffectedPure
}
```

</details>

**Verified behaviors:**

- **all four lanes** _[verified]_ — listed examples checked
  - `(inEditedFile: true, hasHostCode: false)` == SchedulePriority.EditedPure _[verified]_ — returned a value
  - `(inEditedFile: false, hasHostCode: false)` == SchedulePriority.AffectedPure _[verified]_ — returned a value
  - `(inEditedFile: true, hasHostCode: true)` == SchedulePriority.EditedHost _[verified]_ — returned a value
  - `(inEditedFile: false, hasHostCode: true)` == SchedulePriority.AffectedHost _[verified]_ — returned a value

**Evidence:** 6 outcomes · 6 by rows · CC 4

**Mutation:** 8 variants · 8 by rows

<a id="/declarations/function/497346726573685075626c697368"></a>

### `pure IsFreshPublish`(sameSnapshot: `Boolean`, sameLogicHash: `Boolean`, sameRowsHash: `Boolean`, sameHostStamp: `Boolean`): `Boolean`

Freshness gate before publishing a live mutation result: snapshot version,
declaration logic hash, judging rows hash, and bound host C# stamps must all
match the workspace as it stands now.

**Rule:** `sameSnapshot && sameLogicHash && sameRowsHash && sameHostStamp`

**Verified behaviors:**

- **every freshness axis matters** _[verified]_ — listed examples checked
  - `(sameSnapshot: true, sameLogicHash: true, sameRowsHash: true, sameHostStamp: true)` == true _[verified]_ — returned a value
  - `(sameSnapshot: false, sameLogicHash: true, sameRowsHash: true, sameHostStamp: true)` == false _[verified]_ — returned a value
  - `(sameSnapshot: true, sameLogicHash: false, sameRowsHash: true, sameHostStamp: true)` == false _[verified]_ — returned a value
  - `(sameSnapshot: true, sameLogicHash: true, sameRowsHash: false, sameHostStamp: true)` == false _[verified]_ — returned a value
  - `(sameSnapshot: true, sameLogicHash: true, sameRowsHash: true, sameHostStamp: false)` == false _[verified]_ — returned a value

**Evidence:** no decision · CC 1

**Mutation:** 6 variants · 3 by rows · 3 equivalent (Z3)

## Unions

<a id="/declarations/union/4c69766545766964656e63655374617465"></a>

### `LiveEvidenceState`

Live in-memory state of a declaration in the language server.

- **`Unmeasured`**
- **`Pending`**
- **`Checking`**
- **`Current`**
- **`UnavailableNoRoot`**
- **`UnavailableFolderModuleNames`**
- **`UnavailableClosureErrors`**
- **`UnavailableOwnRowsFailed`**
- **`UnavailableCheckFailed`**

<a id="/declarations/union/466565646261636b446973706c6179"></a>

### `FeedbackDisplay`

What the editor hover renders for a declaration's mutation status.

- **`Absent`**
- **`BuildCurrent`**
- **`BuildMeasuring`**
- **`LiveCurrent`**
- **`Pending`**
- **`Checking`**
- **`UnavailableNoRoot`**
- **`UnavailableFolderModuleNames`**
- **`UnavailableClosureErrors`**
- **`UnavailableOwnRowsFailed`**
- **`UnavailableCheckFailed`**

<a id="/declarations/union/41646d697373696f6e4b696e64"></a>

### `AdmissionKind`

Whether a declaration is admitted to live mutation or explicitly unavailable.

- **`Admit`**
- **`UnavailableNoRoot`**
- **`UnavailableFolderModuleNames`**
- **`UnavailableClosureErrors`**
- **`UnavailableOwnRowsFailed`**

<a id="/declarations/union/5363686564756c655072696f72697479"></a>

### `SchedulePriority`

Scheduling priority lane for admitted live mutation declarations.

- **`EditedPure`**
- **`AffectedPure`**
- **`EditedHost`**
- **`AffectedHost`**

## Module evidence

**Evidence:** 29 outcomes · 29 by rows · CC 22

**Mutation:** 44 variants · 41 by rows · 3 equivalent (Z3)

## Trust

No trust entries.

