# Module: Trulic.Lsp.MutationFeedbackPolicy

[Source file](../../src/Trulic.Lsp/MutationFeedbackPolicy.trulic)

_Project: `src/Trulic.Lsp`_

## Rationale

> Pure decision rules for live editor mutation evidence: admission into live
> checks, scheduling priority (edited file first, host C# scopes last), hover
> display precedence between build and live evidence, and publication freshness.

## Scenarios

- build and live precedence · `ResolveFeedback` · verified
- admission priority · `DecideAdmission` · verified
- all four lanes · `SchedulingLane` · verified
- every freshness axis matters · `IsFreshPublish` · verified
- admission and live work · `SupersedesBuild` · verified
- missing counts · `DisplayState` · verified

**Evidence in this build** · source `1fbf63ef6660`

- **Build:** passed
- **Examples:** 50 passed ([ResolveFeedback](Trulic.Lsp.MutationFeedbackPolicy.md#/declarations/function/5265736f6c7665466565646261636b) 19, [DecideAdmission](Trulic.Lsp.MutationFeedbackPolicy.md#/declarations/function/44656369646541646d697373696f6e) 8, [SchedulingLane](Trulic.Lsp.MutationFeedbackPolicy.md#/declarations/function/5363686564756c696e674c616e65) 4, [IsFreshPublish](Trulic.Lsp.MutationFeedbackPolicy.md#/declarations/function/497346726573685075626c697368) 5, [SupersedesBuild](Trulic.Lsp.MutationFeedbackPolicy.md#/declarations/function/537570657273656465734275696c64) 10, [DisplayState](Trulic.Lsp.MutationFeedbackPolicy.md#/declarations/function/446973706c61795374617465) 4)
- **Claims about all inputs:** none
- **Outcomes:** 37 of 37 with passing evidence (37 by examples: [ResolveFeedback](Trulic.Lsp.MutationFeedbackPolicy.md#/declarations/function/5265736f6c7665466565646261636b) 16, [DecideAdmission](Trulic.Lsp.MutationFeedbackPolicy.md#/declarations/function/44656369646541646d697373696f6e) 8, [SchedulingLane](Trulic.Lsp.MutationFeedbackPolicy.md#/declarations/function/5363686564756c696e674c616e65) 6, [SupersedesBuild](Trulic.Lsp.MutationFeedbackPolicy.md#/declarations/function/537570657273656465734275696c64) 5, [DisplayState](Trulic.Lsp.MutationFeedbackPolicy.md#/declarations/function/446973706c61795374617465) 2)
- **Would we notice a change?** [51 changes](Trulic.Lsp.MutationFeedbackPolicy.md#/evidence) · 48 detected · 3 equivalent
- **Assumptions and limits:** none listed in the trust report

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
        InputsChanged => FeedbackDisplay.InputsChanged
        Unmeasured => hasBuildStale ? FeedbackDisplay.InputsChanged : FeedbackDisplay.Absent
    }
}
```

</details>

**Verified behaviors:**

- **build and live precedence** _[verified]_ — listed examples checked
  - <a id="/functions/ResolveFeedback/verify/1/row/1"></a>`(hasBuildCurrent: true, buildMeasuringNow: false, hasBuildStale: false, liveState: LiveEvidenceState.Unmeasured)` == FeedbackDisplay.BuildCurrent _[verified]_ — returned a value
  - <a id="/functions/ResolveFeedback/verify/1/row/2"></a>`(hasBuildCurrent: true, buildMeasuringNow: true, hasBuildStale: false, liveState: LiveEvidenceState.Current)` == FeedbackDisplay.BuildCurrent _[verified]_ — returned a value
  - <a id="/functions/ResolveFeedback/verify/1/row/3"></a>`(hasBuildCurrent: false, buildMeasuringNow: true, hasBuildStale: true, liveState: LiveEvidenceState.Pending)` == FeedbackDisplay.BuildMeasuring _[verified]_ — returned a value
  - <a id="/functions/ResolveFeedback/verify/1/row/4"></a>`(hasBuildCurrent: false, buildMeasuringNow: true, hasBuildStale: false, liveState: LiveEvidenceState.Current)` == FeedbackDisplay.BuildMeasuring _[verified]_ — returned a value
  - <a id="/functions/ResolveFeedback/verify/1/row/5"></a>`(hasBuildCurrent: false, buildMeasuringNow: false, hasBuildStale: false, liveState: LiveEvidenceState.Current)` == FeedbackDisplay.LiveCurrent _[verified]_ — returned a value
  - <a id="/functions/ResolveFeedback/verify/1/row/6"></a>`(hasBuildCurrent: false, buildMeasuringNow: false, hasBuildStale: true, liveState: LiveEvidenceState.Current)` == FeedbackDisplay.LiveCurrent _[verified]_ — returned a value
  - <a id="/functions/ResolveFeedback/verify/1/row/7"></a>`(hasBuildCurrent: false, buildMeasuringNow: false, hasBuildStale: false, liveState: LiveEvidenceState.Checking)` == FeedbackDisplay.Checking _[verified]_ — returned a value
  - <a id="/functions/ResolveFeedback/verify/1/row/8"></a>`(hasBuildCurrent: false, buildMeasuringNow: false, hasBuildStale: false, liveState: LiveEvidenceState.Pending)` == FeedbackDisplay.Pending _[verified]_ — returned a value
  - <a id="/functions/ResolveFeedback/verify/1/row/9"></a>`(hasBuildCurrent: false, buildMeasuringNow: false, hasBuildStale: false, liveState: LiveEvidenceState.UnavailableNoRoot)` == FeedbackDisplay.UnavailableNoRoot _[verified]_ — returned a value
  - <a id="/functions/ResolveFeedback/verify/1/row/10"></a>`(hasBuildCurrent: false, buildMeasuringNow: false, hasBuildStale: false, liveState: LiveEvidenceState.UnavailableFolderModuleNames)` == FeedbackDisplay.UnavailableFolderModuleNames _[verified]_ — returned a value
  - <a id="/functions/ResolveFeedback/verify/1/row/11"></a>`(hasBuildCurrent: false, buildMeasuringNow: false, hasBuildStale: false, liveState: LiveEvidenceState.UnavailableClosureErrors)` == FeedbackDisplay.UnavailableClosureErrors _[verified]_ — returned a value
  - <a id="/functions/ResolveFeedback/verify/1/row/12"></a>`(hasBuildCurrent: false, buildMeasuringNow: false, hasBuildStale: false, liveState: LiveEvidenceState.UnavailableOwnRowsFailed)` == FeedbackDisplay.UnavailableOwnRowsFailed _[verified]_ — returned a value
  - <a id="/functions/ResolveFeedback/verify/1/row/13"></a>`(hasBuildCurrent: false, buildMeasuringNow: false, hasBuildStale: false, liveState: LiveEvidenceState.UnavailableCheckFailed)` == FeedbackDisplay.UnavailableCheckFailed _[verified]_ — returned a value
  - <a id="/functions/ResolveFeedback/verify/1/row/14"></a>`(hasBuildCurrent: false, buildMeasuringNow: false, hasBuildStale: true, liveState: LiveEvidenceState.UnavailableCheckFailed)` == FeedbackDisplay.UnavailableCheckFailed _[verified]_ — returned a value
  - <a id="/functions/ResolveFeedback/verify/1/row/15"></a>`(hasBuildCurrent: true, buildMeasuringNow: false, hasBuildStale: false, liveState: LiveEvidenceState.UnavailableCheckFailed)` == FeedbackDisplay.BuildCurrent _[verified]_ — returned a value
  - <a id="/functions/ResolveFeedback/verify/1/row/16"></a>`(hasBuildCurrent: false, buildMeasuringNow: true, hasBuildStale: false, liveState: LiveEvidenceState.UnavailableCheckFailed)` == FeedbackDisplay.BuildMeasuring _[verified]_ — returned a value
  - <a id="/functions/ResolveFeedback/verify/1/row/17"></a>`(hasBuildCurrent: false, buildMeasuringNow: false, hasBuildStale: false, liveState: LiveEvidenceState.InputsChanged)` == FeedbackDisplay.InputsChanged _[verified]_ — returned a value
  - <a id="/functions/ResolveFeedback/verify/1/row/18"></a>`(hasBuildCurrent: false, buildMeasuringNow: false, hasBuildStale: true, liveState: LiveEvidenceState.Unmeasured)` == FeedbackDisplay.InputsChanged _[verified]_ — returned a value
  - <a id="/functions/ResolveFeedback/verify/1/row/19"></a>`(hasBuildCurrent: false, buildMeasuringNow: false, hasBuildStale: false, liveState: LiveEvidenceState.Unmeasured)` == FeedbackDisplay.Absent _[verified]_ — returned a value

**Evidence:** 16 outcomes · 16 by rows · CC 13

**Mutation:** 18 changes · 18 caught by examples

- `(hasBuildCurrent: Boolean, buildMeasuringNow: Boolean) -> (buildMeasuringNow: Boolean, hasBuildCurrent: Boolean)` (occurrence 1) caught by `Trulic.Lsp.MutationFeedbackPolicy.ResolveFeedback` ["build and live precedence", row 1](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/ResolveFeedback/verify/1/row/1), `Trulic.Lsp.MutationFeedbackPolicy.ResolveFeedback` ["build and live precedence", row 15](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/ResolveFeedback/verify/1/row/15), `Trulic.Lsp.MutationFeedbackPolicy.ResolveFeedback` ["build and live precedence", row 16](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/ResolveFeedback/verify/1/row/16), `Trulic.Lsp.MutationFeedbackPolicy.ResolveFeedback` ["build and live precedence", row 3](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/ResolveFeedback/verify/1/row/3), `Trulic.Lsp.MutationFeedbackPolicy.ResolveFeedback` ["build and live precedence", row 4](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/ResolveFeedback/verify/1/row/4)
- `(buildMeasuringNow: Boolean, hasBuildStale: Boolean) -> (hasBuildStale: Boolean, buildMeasuringNow: Boolean)` (occurrence 1) caught by `Trulic.Lsp.MutationFeedbackPolicy.ResolveFeedback` ["build and live precedence", row 14](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/ResolveFeedback/verify/1/row/14), `Trulic.Lsp.MutationFeedbackPolicy.ResolveFeedback` ["build and live precedence", row 16](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/ResolveFeedback/verify/1/row/16), `Trulic.Lsp.MutationFeedbackPolicy.ResolveFeedback` ["build and live precedence", row 18](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/ResolveFeedback/verify/1/row/18), `Trulic.Lsp.MutationFeedbackPolicy.ResolveFeedback` ["build and live precedence", row 4](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/ResolveFeedback/verify/1/row/4), `Trulic.Lsp.MutationFeedbackPolicy.ResolveFeedback` ["build and live precedence", row 6](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/ResolveFeedback/verify/1/row/6)
- `if (hasBuildCurrent) { … } -> (removed)` (occurrence 1) caught by `Trulic.Lsp.MutationFeedbackPolicy.ResolveFeedback` ["build and live precedence", row 1](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/ResolveFeedback/verify/1/row/1), `Trulic.Lsp.MutationFeedbackPolicy.ResolveFeedback` ["build and live precedence", row 15](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/ResolveFeedback/verify/1/row/15), `Trulic.Lsp.MutationFeedbackPolicy.ResolveFeedback` ["build and live precedence", row 2](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/ResolveFeedback/verify/1/row/2)
- `FeedbackDisplay.BuildCurrent -> FeedbackDisplay.InputsChanged` (occurrence 1) caught by `Trulic.Lsp.MutationFeedbackPolicy.ResolveFeedback` ["build and live precedence", row 1](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/ResolveFeedback/verify/1/row/1), `Trulic.Lsp.MutationFeedbackPolicy.ResolveFeedback` ["build and live precedence", row 15](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/ResolveFeedback/verify/1/row/15), `Trulic.Lsp.MutationFeedbackPolicy.ResolveFeedback` ["build and live precedence", row 2](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/ResolveFeedback/verify/1/row/2)
- `if (buildMeasuringNow) { … } -> (removed)` (occurrence 1) caught by `Trulic.Lsp.MutationFeedbackPolicy.ResolveFeedback` ["build and live precedence", row 16](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/ResolveFeedback/verify/1/row/16), `Trulic.Lsp.MutationFeedbackPolicy.ResolveFeedback` ["build and live precedence", row 3](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/ResolveFeedback/verify/1/row/3), `Trulic.Lsp.MutationFeedbackPolicy.ResolveFeedback` ["build and live precedence", row 4](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/ResolveFeedback/verify/1/row/4)
- `FeedbackDisplay.BuildMeasuring -> FeedbackDisplay.LiveCurrent` (occurrence 1) caught by `Trulic.Lsp.MutationFeedbackPolicy.ResolveFeedback` ["build and live precedence", row 16](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/ResolveFeedback/verify/1/row/16), `Trulic.Lsp.MutationFeedbackPolicy.ResolveFeedback` ["build and live precedence", row 3](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/ResolveFeedback/verify/1/row/3), `Trulic.Lsp.MutationFeedbackPolicy.ResolveFeedback` ["build and live precedence", row 4](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/ResolveFeedback/verify/1/row/4)
- `FeedbackDisplay.LiveCurrent -> FeedbackDisplay.Pending` (occurrence 1) caught by `Trulic.Lsp.MutationFeedbackPolicy.ResolveFeedback` ["build and live precedence", row 5](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/ResolveFeedback/verify/1/row/5), `Trulic.Lsp.MutationFeedbackPolicy.ResolveFeedback` ["build and live precedence", row 6](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/ResolveFeedback/verify/1/row/6)
- `FeedbackDisplay.Checking -> FeedbackDisplay.UnavailableNoRoot` (occurrence 1) caught by `Trulic.Lsp.MutationFeedbackPolicy.ResolveFeedback` ["build and live precedence", row 7](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/ResolveFeedback/verify/1/row/7)
- `FeedbackDisplay.Pending -> FeedbackDisplay.Checking` (occurrence 1) caught by `Trulic.Lsp.MutationFeedbackPolicy.ResolveFeedback` ["build and live precedence", row 8](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/ResolveFeedback/verify/1/row/8)
- `FeedbackDisplay.UnavailableNoRoot -> FeedbackDisplay.UnavailableFolderModuleNames` (occurrence 1) caught by `Trulic.Lsp.MutationFeedbackPolicy.ResolveFeedback` ["build and live precedence", row 9](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/ResolveFeedback/verify/1/row/9)
- `FeedbackDisplay.UnavailableFolderModuleNames -> FeedbackDisplay.UnavailableClosureErrors` (occurrence 1) caught by `Trulic.Lsp.MutationFeedbackPolicy.ResolveFeedback` ["build and live precedence", row 10](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/ResolveFeedback/verify/1/row/10)
- `FeedbackDisplay.UnavailableClosureErrors -> FeedbackDisplay.UnavailableOwnRowsFailed` (occurrence 1) caught by `Trulic.Lsp.MutationFeedbackPolicy.ResolveFeedback` ["build and live precedence", row 11](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/ResolveFeedback/verify/1/row/11)
- `FeedbackDisplay.UnavailableOwnRowsFailed -> FeedbackDisplay.UnavailableCheckFailed` (occurrence 1) caught by `Trulic.Lsp.MutationFeedbackPolicy.ResolveFeedback` ["build and live precedence", row 12](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/ResolveFeedback/verify/1/row/12)
- `FeedbackDisplay.UnavailableCheckFailed -> FeedbackDisplay.Absent` (occurrence 1) caught by `Trulic.Lsp.MutationFeedbackPolicy.ResolveFeedback` ["build and live precedence", row 13](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/ResolveFeedback/verify/1/row/13), `Trulic.Lsp.MutationFeedbackPolicy.ResolveFeedback` ["build and live precedence", row 14](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/ResolveFeedback/verify/1/row/14)
- `FeedbackDisplay.InputsChanged -> FeedbackDisplay.BuildMeasuring` (occurrence 1) caught by `Trulic.Lsp.MutationFeedbackPolicy.ResolveFeedback` ["build and live precedence", row 17](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/ResolveFeedback/verify/1/row/17)
- `hasBuildStale ? … -> !hasBuildStale ? …` (occurrence 1) caught by `Trulic.Lsp.MutationFeedbackPolicy.ResolveFeedback` ["build and live precedence", row 18](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/ResolveFeedback/verify/1/row/18), `Trulic.Lsp.MutationFeedbackPolicy.ResolveFeedback` ["build and live precedence", row 19](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/ResolveFeedback/verify/1/row/19)
- `FeedbackDisplay.InputsChanged -> FeedbackDisplay.BuildMeasuring` (occurrence 1) caught by `Trulic.Lsp.MutationFeedbackPolicy.ResolveFeedback` ["build and live precedence", row 18](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/ResolveFeedback/verify/1/row/18)
- `FeedbackDisplay.Absent -> FeedbackDisplay.BuildCurrent` (occurrence 1) caught by `Trulic.Lsp.MutationFeedbackPolicy.ResolveFeedback` ["build and live precedence", row 19](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/ResolveFeedback/verify/1/row/19)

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
  - <a id="/functions/DecideAdmission/verify/1/row/1"></a>`(hasRoot: false, folderModuleNames: false, hasClosureErrors: false, ownRowsFailed: false)` == AdmissionKind.UnavailableNoRoot _[verified]_ — returned a value
  - <a id="/functions/DecideAdmission/verify/1/row/2"></a>`(hasRoot: false, folderModuleNames: true, hasClosureErrors: true, ownRowsFailed: true)` == AdmissionKind.UnavailableNoRoot _[verified]_ — returned a value
  - <a id="/functions/DecideAdmission/verify/1/row/3"></a>`(hasRoot: true, folderModuleNames: true, hasClosureErrors: false, ownRowsFailed: false)` == AdmissionKind.UnavailableFolderModuleNames _[verified]_ — returned a value
  - <a id="/functions/DecideAdmission/verify/1/row/4"></a>`(hasRoot: true, folderModuleNames: true, hasClosureErrors: true, ownRowsFailed: true)` == AdmissionKind.UnavailableFolderModuleNames _[verified]_ — returned a value
  - <a id="/functions/DecideAdmission/verify/1/row/5"></a>`(hasRoot: true, folderModuleNames: false, hasClosureErrors: true, ownRowsFailed: false)` == AdmissionKind.UnavailableClosureErrors _[verified]_ — returned a value
  - <a id="/functions/DecideAdmission/verify/1/row/6"></a>`(hasRoot: true, folderModuleNames: false, hasClosureErrors: true, ownRowsFailed: true)` == AdmissionKind.UnavailableClosureErrors _[verified]_ — returned a value
  - <a id="/functions/DecideAdmission/verify/1/row/7"></a>`(hasRoot: true, folderModuleNames: false, hasClosureErrors: false, ownRowsFailed: true)` == AdmissionKind.UnavailableOwnRowsFailed _[verified]_ — returned a value
  - <a id="/functions/DecideAdmission/verify/1/row/8"></a>`(hasRoot: true, folderModuleNames: false, hasClosureErrors: false, ownRowsFailed: false)` == AdmissionKind.Admit _[verified]_ — returned a value

**Evidence:** 8 outcomes · 8 by rows · CC 5

**Mutation:** 13 changes · 13 caught by examples

- `(hasRoot: Boolean, folderModuleNames: Boolean) -> (folderModuleNames: Boolean, hasRoot: Boolean)` (occurrence 1) caught by `Trulic.Lsp.MutationFeedbackPolicy.DecideAdmission` ["admission priority", row 2](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/DecideAdmission/verify/1/row/2), `Trulic.Lsp.MutationFeedbackPolicy.DecideAdmission` ["admission priority", row 5](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/DecideAdmission/verify/1/row/5), `Trulic.Lsp.MutationFeedbackPolicy.DecideAdmission` ["admission priority", row 6](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/DecideAdmission/verify/1/row/6), `Trulic.Lsp.MutationFeedbackPolicy.DecideAdmission` ["admission priority", row 7](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/DecideAdmission/verify/1/row/7), `Trulic.Lsp.MutationFeedbackPolicy.DecideAdmission` ["admission priority", row 8](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/DecideAdmission/verify/1/row/8)
- `(folderModuleNames: Boolean, hasClosureErrors: Boolean) -> (hasClosureErrors: Boolean, folderModuleNames: Boolean)` (occurrence 1) caught by `Trulic.Lsp.MutationFeedbackPolicy.DecideAdmission` ["admission priority", row 3](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/DecideAdmission/verify/1/row/3), `Trulic.Lsp.MutationFeedbackPolicy.DecideAdmission` ["admission priority", row 5](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/DecideAdmission/verify/1/row/5), `Trulic.Lsp.MutationFeedbackPolicy.DecideAdmission` ["admission priority", row 6](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/DecideAdmission/verify/1/row/6)
- `(hasClosureErrors: Boolean, ownRowsFailed: Boolean) -> (ownRowsFailed: Boolean, hasClosureErrors: Boolean)` (occurrence 1) caught by `Trulic.Lsp.MutationFeedbackPolicy.DecideAdmission` ["admission priority", row 5](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/DecideAdmission/verify/1/row/5), `Trulic.Lsp.MutationFeedbackPolicy.DecideAdmission` ["admission priority", row 7](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/DecideAdmission/verify/1/row/7)
- `if (!hasRoot) { … } -> (removed)` (occurrence 1) caught by `Trulic.Lsp.MutationFeedbackPolicy.DecideAdmission` ["admission priority", row 1](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/DecideAdmission/verify/1/row/1), `Trulic.Lsp.MutationFeedbackPolicy.DecideAdmission` ["admission priority", row 2](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/DecideAdmission/verify/1/row/2)
- `!hasRoot -> hasRoot` (occurrence 1) caught by `Trulic.Lsp.MutationFeedbackPolicy.DecideAdmission` ["admission priority", row 1](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/DecideAdmission/verify/1/row/1), `Trulic.Lsp.MutationFeedbackPolicy.DecideAdmission` ["admission priority", row 2](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/DecideAdmission/verify/1/row/2), `Trulic.Lsp.MutationFeedbackPolicy.DecideAdmission` ["admission priority", row 3](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/DecideAdmission/verify/1/row/3), `Trulic.Lsp.MutationFeedbackPolicy.DecideAdmission` ["admission priority", row 4](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/DecideAdmission/verify/1/row/4), `Trulic.Lsp.MutationFeedbackPolicy.DecideAdmission` ["admission priority", row 5](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/DecideAdmission/verify/1/row/5), `Trulic.Lsp.MutationFeedbackPolicy.DecideAdmission` ["admission priority", row 6](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/DecideAdmission/verify/1/row/6), `Trulic.Lsp.MutationFeedbackPolicy.DecideAdmission` ["admission priority", row 7](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/DecideAdmission/verify/1/row/7), `Trulic.Lsp.MutationFeedbackPolicy.DecideAdmission` ["admission priority", row 8](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/DecideAdmission/verify/1/row/8)
- `AdmissionKind.UnavailableNoRoot -> AdmissionKind.UnavailableFolderModuleNames` (occurrence 1) caught by `Trulic.Lsp.MutationFeedbackPolicy.DecideAdmission` ["admission priority", row 1](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/DecideAdmission/verify/1/row/1), `Trulic.Lsp.MutationFeedbackPolicy.DecideAdmission` ["admission priority", row 2](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/DecideAdmission/verify/1/row/2)
- `if (folderModuleNames) { … } -> (removed)` (occurrence 1) caught by `Trulic.Lsp.MutationFeedbackPolicy.DecideAdmission` ["admission priority", row 3](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/DecideAdmission/verify/1/row/3), `Trulic.Lsp.MutationFeedbackPolicy.DecideAdmission` ["admission priority", row 4](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/DecideAdmission/verify/1/row/4)
- `AdmissionKind.UnavailableFolderModuleNames -> AdmissionKind.UnavailableClosureErrors` (occurrence 1) caught by `Trulic.Lsp.MutationFeedbackPolicy.DecideAdmission` ["admission priority", row 3](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/DecideAdmission/verify/1/row/3), `Trulic.Lsp.MutationFeedbackPolicy.DecideAdmission` ["admission priority", row 4](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/DecideAdmission/verify/1/row/4)
- `if (hasClosureErrors) { … } -> (removed)` (occurrence 1) caught by `Trulic.Lsp.MutationFeedbackPolicy.DecideAdmission` ["admission priority", row 5](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/DecideAdmission/verify/1/row/5), `Trulic.Lsp.MutationFeedbackPolicy.DecideAdmission` ["admission priority", row 6](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/DecideAdmission/verify/1/row/6)
- `AdmissionKind.UnavailableClosureErrors -> AdmissionKind.UnavailableOwnRowsFailed` (occurrence 1) caught by `Trulic.Lsp.MutationFeedbackPolicy.DecideAdmission` ["admission priority", row 5](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/DecideAdmission/verify/1/row/5), `Trulic.Lsp.MutationFeedbackPolicy.DecideAdmission` ["admission priority", row 6](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/DecideAdmission/verify/1/row/6)
- `if (ownRowsFailed) { … } -> (removed)` (occurrence 1) caught by `Trulic.Lsp.MutationFeedbackPolicy.DecideAdmission` ["admission priority", row 7](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/DecideAdmission/verify/1/row/7)
- `AdmissionKind.UnavailableOwnRowsFailed -> AdmissionKind.Admit` (occurrence 1) caught by `Trulic.Lsp.MutationFeedbackPolicy.DecideAdmission` ["admission priority", row 7](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/DecideAdmission/verify/1/row/7)
- `AdmissionKind.Admit -> AdmissionKind.UnavailableNoRoot` (occurrence 1) caught by `Trulic.Lsp.MutationFeedbackPolicy.DecideAdmission` ["admission priority", row 8](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/DecideAdmission/verify/1/row/8)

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
  - <a id="/functions/SchedulingLane/verify/1/row/1"></a>`(inEditedFile: true, hasHostCode: false)` == SchedulePriority.EditedPure _[verified]_ — returned a value
  - <a id="/functions/SchedulingLane/verify/1/row/2"></a>`(inEditedFile: false, hasHostCode: false)` == SchedulePriority.AffectedPure _[verified]_ — returned a value
  - <a id="/functions/SchedulingLane/verify/1/row/3"></a>`(inEditedFile: true, hasHostCode: true)` == SchedulePriority.EditedHost _[verified]_ — returned a value
  - <a id="/functions/SchedulingLane/verify/1/row/4"></a>`(inEditedFile: false, hasHostCode: true)` == SchedulePriority.AffectedHost _[verified]_ — returned a value

**Evidence:** 6 outcomes · 6 by rows · CC 4

**Mutation:** 8 changes · 8 caught by examples

- `(inEditedFile: Boolean, hasHostCode: Boolean) -> (hasHostCode: Boolean, inEditedFile: Boolean)` (occurrence 1) caught by `Trulic.Lsp.MutationFeedbackPolicy.SchedulingLane` ["all four lanes", row 1](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/SchedulingLane/verify/1/row/1), `Trulic.Lsp.MutationFeedbackPolicy.SchedulingLane` ["all four lanes", row 4](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/SchedulingLane/verify/1/row/4)
- `if (hasHostCode) { … } -> (removed)` (occurrence 1) caught by `Trulic.Lsp.MutationFeedbackPolicy.SchedulingLane` ["all four lanes", row 3](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/SchedulingLane/verify/1/row/3), `Trulic.Lsp.MutationFeedbackPolicy.SchedulingLane` ["all four lanes", row 4](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/SchedulingLane/verify/1/row/4)
- `if (inEditedFile) { … } -> (removed)` (occurrence 1) caught by `Trulic.Lsp.MutationFeedbackPolicy.SchedulingLane` ["all four lanes", row 3](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/SchedulingLane/verify/1/row/3)
- `SchedulePriority.EditedHost -> SchedulePriority.AffectedHost` (occurrence 1) caught by `Trulic.Lsp.MutationFeedbackPolicy.SchedulingLane` ["all four lanes", row 3](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/SchedulingLane/verify/1/row/3)
- `SchedulePriority.AffectedHost -> SchedulePriority.EditedPure` (occurrence 1) caught by `Trulic.Lsp.MutationFeedbackPolicy.SchedulingLane` ["all four lanes", row 4](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/SchedulingLane/verify/1/row/4)
- `if (inEditedFile) { … } -> (removed)` (occurrence 2) caught by `Trulic.Lsp.MutationFeedbackPolicy.SchedulingLane` ["all four lanes", row 1](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/SchedulingLane/verify/1/row/1)
- `SchedulePriority.EditedPure -> SchedulePriority.AffectedPure` (occurrence 1) caught by `Trulic.Lsp.MutationFeedbackPolicy.SchedulingLane` ["all four lanes", row 1](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/SchedulingLane/verify/1/row/1)
- `SchedulePriority.AffectedPure -> SchedulePriority.EditedHost` (occurrence 1) caught by `Trulic.Lsp.MutationFeedbackPolicy.SchedulingLane` ["all four lanes", row 2](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/SchedulingLane/verify/1/row/2)

<a id="/declarations/function/497346726573685075626c697368"></a>

### `pure IsFreshPublish`(sameSnapshot: `Boolean`, sameLogicHash: `Boolean`, sameRowsHash: `Boolean`, sameHostStamp: `Boolean`): `Boolean`

Freshness gate before publishing a live mutation result: snapshot version,
declaration logic hash, judging rows hash, and bound host C# stamps must all
match the workspace as it stands now.

**Rule:** `sameSnapshot && sameLogicHash && sameRowsHash && sameHostStamp`

**Verified behaviors:**

- **every freshness axis matters** _[verified]_ — listed examples checked
  - `(sameSnapshot: true, sameLogicHash: true, sameRowsHash: true, sameHostStamp: true)` == true _[verified]_ — returned a value
  - <a id="/functions/IsFreshPublish/verify/1/row/2"></a>`(sameSnapshot: false, sameLogicHash: true, sameRowsHash: true, sameHostStamp: true)` == false _[verified]_ — returned a value
  - <a id="/functions/IsFreshPublish/verify/1/row/3"></a>`(sameSnapshot: true, sameLogicHash: false, sameRowsHash: true, sameHostStamp: true)` == false _[verified]_ — returned a value
  - <a id="/functions/IsFreshPublish/verify/1/row/4"></a>`(sameSnapshot: true, sameLogicHash: true, sameRowsHash: false, sameHostStamp: true)` == false _[verified]_ — returned a value
  - <a id="/functions/IsFreshPublish/verify/1/row/5"></a>`(sameSnapshot: true, sameLogicHash: true, sameRowsHash: true, sameHostStamp: false)` == false _[verified]_ — returned a value

**Evidence:** no branch outcomes to cover · CC 1

**Mutation:** 6 changes · 3 caught by examples · 3 proved equivalent

- `&& -> ||` (occurrence 1) caught by `Trulic.Lsp.MutationFeedbackPolicy.IsFreshPublish` ["every freshness axis matters", row 2](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/IsFreshPublish/verify/1/row/2), `Trulic.Lsp.MutationFeedbackPolicy.IsFreshPublish` ["every freshness axis matters", row 3](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/IsFreshPublish/verify/1/row/3), `Trulic.Lsp.MutationFeedbackPolicy.IsFreshPublish` ["every freshness axis matters", row 4](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/IsFreshPublish/verify/1/row/4), `Trulic.Lsp.MutationFeedbackPolicy.IsFreshPublish` ["every freshness axis matters", row 5](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/IsFreshPublish/verify/1/row/5)
- `&& -> ||` (occurrence 2) caught by `Trulic.Lsp.MutationFeedbackPolicy.IsFreshPublish` ["every freshness axis matters", row 2](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/IsFreshPublish/verify/1/row/2), `Trulic.Lsp.MutationFeedbackPolicy.IsFreshPublish` ["every freshness axis matters", row 3](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/IsFreshPublish/verify/1/row/3), `Trulic.Lsp.MutationFeedbackPolicy.IsFreshPublish` ["every freshness axis matters", row 4](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/IsFreshPublish/verify/1/row/4)
- `&& -> ||` (occurrence 3) caught by `Trulic.Lsp.MutationFeedbackPolicy.IsFreshPublish` ["every freshness axis matters", row 2](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/IsFreshPublish/verify/1/row/2), `Trulic.Lsp.MutationFeedbackPolicy.IsFreshPublish` ["every freshness axis matters", row 3](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/IsFreshPublish/verify/1/row/3)

<a id="/declarations/function/537570657273656465734275696c64"></a>

### `pure SupersedesBuild`(state: [LiveEvidenceState](Trulic.Lsp.MutationFeedbackPolicy.md#/declarations/union/4c69766545766964656e63655374617465)): `Boolean`

Live admission failures invalidate even a build whose hashes still match.

**Rule:** cases of `state`

| case | result | shown by |
|---|---|---|
| `UnavailableNoRoot` | `true` | ["admission and live work", row 1](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/SupersedesBuild/verify/1/row/1) |
| `UnavailableFolderModuleNames` | `true` | ["admission and live work", row 2](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/SupersedesBuild/verify/1/row/2) |
| `UnavailableClosureErrors` | `true` | ["admission and live work", row 3](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/SupersedesBuild/verify/1/row/3) |
| `UnavailableOwnRowsFailed` | `true` | ["admission and live work", row 4](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/SupersedesBuild/verify/1/row/4) |
| `_` | `false` | ["admission and live work", row 10](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/SupersedesBuild/verify/1/row/10), ["admission and live work", row 5](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/SupersedesBuild/verify/1/row/5), ["admission and live work", row 6](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/SupersedesBuild/verify/1/row/6), ["admission and live work", row 7](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/SupersedesBuild/verify/1/row/7), ["admission and live work", row 8](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/SupersedesBuild/verify/1/row/8), ["admission and live work", row 9](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/SupersedesBuild/verify/1/row/9) |

**Verified behaviors:**

- **admission and live work** _[verified]_ — listed examples checked
  - <a id="/functions/SupersedesBuild/verify/1/row/1"></a>`LiveEvidenceState.UnavailableNoRoot` == true _[verified]_ — returned `true`
  - <a id="/functions/SupersedesBuild/verify/1/row/2"></a>`LiveEvidenceState.UnavailableFolderModuleNames` == true _[verified]_ — returned `true`
  - <a id="/functions/SupersedesBuild/verify/1/row/3"></a>`LiveEvidenceState.UnavailableClosureErrors` == true _[verified]_ — returned `true`
  - <a id="/functions/SupersedesBuild/verify/1/row/4"></a>`LiveEvidenceState.UnavailableOwnRowsFailed` == true _[verified]_ — returned `true`
  - <a id="/functions/SupersedesBuild/verify/1/row/5"></a>`LiveEvidenceState.UnavailableCheckFailed` == false _[verified]_ — returned `false`
  - <a id="/functions/SupersedesBuild/verify/1/row/6"></a>`LiveEvidenceState.Unmeasured` == false _[verified]_ — returned `false`
  - <a id="/functions/SupersedesBuild/verify/1/row/7"></a>`LiveEvidenceState.InputsChanged` == false _[verified]_ — returned `false`
  - <a id="/functions/SupersedesBuild/verify/1/row/8"></a>`LiveEvidenceState.Pending` == false _[verified]_ — returned `false`
  - <a id="/functions/SupersedesBuild/verify/1/row/9"></a>`LiveEvidenceState.Checking` == false _[verified]_ — returned `false`
  - <a id="/functions/SupersedesBuild/verify/1/row/10"></a>`LiveEvidenceState.Current` == false _[verified]_ — returned `false`

**Evidence:** 5 outcomes · 5 by rows · CC 5

**Mutation:** 5 changes · 5 caught by examples

- `true -> false` (occurrence 1) caught by `Trulic.Lsp.MutationFeedbackPolicy.SupersedesBuild` ["admission and live work", row 1](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/SupersedesBuild/verify/1/row/1)
- `true -> false` (occurrence 2) caught by `Trulic.Lsp.MutationFeedbackPolicy.SupersedesBuild` ["admission and live work", row 2](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/SupersedesBuild/verify/1/row/2)
- `true -> false` (occurrence 3) caught by `Trulic.Lsp.MutationFeedbackPolicy.SupersedesBuild` ["admission and live work", row 3](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/SupersedesBuild/verify/1/row/3)
- `true -> false` (occurrence 4) caught by `Trulic.Lsp.MutationFeedbackPolicy.SupersedesBuild` ["admission and live work", row 4](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/SupersedesBuild/verify/1/row/4)
- `false -> true` (occurrence 1) caught by `Trulic.Lsp.MutationFeedbackPolicy.SupersedesBuild` ["admission and live work", row 10](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/SupersedesBuild/verify/1/row/10), `Trulic.Lsp.MutationFeedbackPolicy.SupersedesBuild` ["admission and live work", row 5](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/SupersedesBuild/verify/1/row/5), `Trulic.Lsp.MutationFeedbackPolicy.SupersedesBuild` ["admission and live work", row 6](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/SupersedesBuild/verify/1/row/6), `Trulic.Lsp.MutationFeedbackPolicy.SupersedesBuild` ["admission and live work", row 7](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/SupersedesBuild/verify/1/row/7), `Trulic.Lsp.MutationFeedbackPolicy.SupersedesBuild` ["admission and live work", row 8](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/SupersedesBuild/verify/1/row/8), `Trulic.Lsp.MutationFeedbackPolicy.SupersedesBuild` ["admission and live work", row 9](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/SupersedesBuild/verify/1/row/9)

<a id="/declarations/function/446973706c61795374617465"></a>

### `pure DisplayState`(state: [LiveEvidenceState](Trulic.Lsp.MutationFeedbackPolicy.md#/declarations/union/4c69766545766964656e63655374617465), hasCounts: `Boolean`): [LiveEvidenceState](Trulic.Lsp.MutationFeedbackPolicy.md#/declarations/union/4c69766545766964656e63655374617465)

A current live result needs the counts that the hover shows.

**Rule:** decision table

| `state` | `hasCounts` | result | shown by |
|---|---|---|---|
| `Current` | `false` | `LiveEvidenceState.UnavailableCheckFailed` | ["missing counts", row 1](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/DisplayState/verify/1/row/1) |
| `_` | `_` | `state` | ["missing counts", row 2](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/DisplayState/verify/1/row/2), ["missing counts", row 3](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/DisplayState/verify/1/row/3), ["missing counts", row 4](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/DisplayState/verify/1/row/4) |

**Verified behaviors:**

- **missing counts** _[verified]_ — listed examples checked
  - <a id="/functions/DisplayState/verify/1/row/1"></a>`(LiveEvidenceState.Current, false)` == LiveEvidenceState.UnavailableCheckFailed _[verified]_ — returned a value
  - <a id="/functions/DisplayState/verify/1/row/2"></a>`(LiveEvidenceState.Current, true)` == LiveEvidenceState.Current _[verified]_ — returned a value
  - <a id="/functions/DisplayState/verify/1/row/3"></a>`(LiveEvidenceState.Pending, false)` == LiveEvidenceState.Pending _[verified]_ — returned a value
  - <a id="/functions/DisplayState/verify/1/row/4"></a>`(LiveEvidenceState.Checking, true)` == LiveEvidenceState.Checking _[verified]_ — returned a value

**Evidence:** 2 outcomes · 2 by rows · CC 2

**Mutation:** 1 change · 1 caught by examples

- `LiveEvidenceState.UnavailableCheckFailed -> LiveEvidenceState.Unmeasured` (occurrence 1) caught by `Trulic.Lsp.MutationFeedbackPolicy.DisplayState` ["missing counts", row 1](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/DisplayState/verify/1/row/1)

## Unions

<a id="/declarations/union/4c69766545766964656e63655374617465"></a>

### `LiveEvidenceState`

Live in-memory state of a declaration in the language server.

- **`Unmeasured`**
- **`InputsChanged`**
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
- **`InputsChanged`**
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

## Verification work

- `Trulic.Lsp.MutationFeedbackPolicy.ResolveFeedback` arguments · routine check · checked the full admitted domain. Population 80 before admission. Distinct inputs 80 of 80, checked 80, excluded 0, lost 0. Evaluator calls 80. Evaluator only. Sources Example 19, Enumeration 79, Draw 8. Independent draws 8. Generator 5, seed 42.
- `Trulic.Lsp.MutationFeedbackPolicy.DecideAdmission` arguments · routine check · checked the full admitted domain. Population 16 before admission. Distinct inputs 16 of 16, checked 16, excluded 0, lost 0. Evaluator calls 16. Evaluator only. Sources Example 8, Enumeration 13, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Lsp.MutationFeedbackPolicy.SchedulingLane` arguments · routine check · checked the full admitted domain. Population 4 before admission. Distinct inputs 4 of 4, checked 4, excluded 0, lost 0. Evaluator calls 4. Evaluator only. Sources Example 4, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Lsp.MutationFeedbackPolicy.IsFreshPublish` arguments · routine check · checked the full admitted domain. Population 16 before admission. Distinct inputs 16 of 16, checked 16, excluded 0, lost 0. Evaluator calls 16. Evaluator only. Sources Example 5, Enumeration 13, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Lsp.MutationFeedbackPolicy.SupersedesBuild` arguments · routine check · checked the full admitted domain. Population 10 before admission. Distinct inputs 10 of 10, checked 10, excluded 0, lost 0. Evaluator calls 10. Evaluator only. Sources Example 10, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Lsp.MutationFeedbackPolicy.DisplayState` arguments · routine check · checked the full admitted domain. Population 20 before admission. Distinct inputs 20 of 20, checked 20, excluded 0, lost 0. Evaluator calls 20. Evaluator only. Sources Example 4, Enumeration 19, Draw 2. Independent draws 2. Generator 5, seed 42.
- Exploration · questions 6, failures 0, unresolved 0.
- Inputs from the budget 146. Evaluator calls 146, emitted calls 0, reused observations 0.
- Engine agreements 0, shared defects 0, disagreements 0. Lost inputs 0.

Exploration does not prove a claim. Counts exclude fresh confirmation, reduction and draft comparisons. One input can have several sources.

<a id="/evidence"></a>

## Module evidence

**Evidence:** 37 outcomes · 37 by rows · CC 30

**Mutation:** 51 changes · 48 caught by examples · 3 proved equivalent

## Trust

No trust entries.

