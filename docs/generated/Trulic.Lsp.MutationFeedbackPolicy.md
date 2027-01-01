# Module: Trulic.Lsp.MutationFeedbackPolicy

[Source file](../../src/Trulic.Lsp/MutationFeedbackPolicy.trulic)

_Project: `src/Trulic.Lsp`_

## Rationale

> Pure decision rules for live editor mutation evidence: admission into live
> checks, scheduling priority (edited file first, host C# scopes last), hover
> display precedence between build and live evidence, and publication freshness.

## Scenarios

- build and live precedence · `ResolveFeedback` · verified
- all four lanes · `SchedulingLane` · verified
- every freshness axis matters · `IsFreshPublish` · verified
- admission and live work · `SupersedesBuild` · verified
- counts for the selected declaration · `DisplayState` · verified
- every measurement state · `Evidence` · verified
- late results · `OnResult` · verified
- only an admitted check can publish · `Measurement` · verified
- one retry even after cancellation · `Measurement` · verified
- failed prerequisites take precedence over counts · `Measurement` · verified
- admission blockers · `Measurement` · verified

**Evidence in this build** · source `71198ecc769f`

- **Build:** passed
- **Examples:** 97 passed ([ResolveFeedback](Trulic.Lsp.MutationFeedbackPolicy.md#/declarations/function/5265736f6c7665466565646261636b) 19, [SchedulingLane](Trulic.Lsp.MutationFeedbackPolicy.md#/declarations/function/5363686564756c696e674c616e65) 4, [IsFreshPublish](Trulic.Lsp.MutationFeedbackPolicy.md#/declarations/function/497346726573685075626c697368) 5, [SupersedesBuild](Trulic.Lsp.MutationFeedbackPolicy.md#/declarations/function/537570657273656465734275696c64) 10, [DisplayState](Trulic.Lsp.MutationFeedbackPolicy.md#/declarations/function/446973706c61795374617465) 9, [Evidence](Trulic.Lsp.MutationFeedbackPolicy.md#/declarations/function/45766964656e6365) 11, [OnResult](Trulic.Lsp.MutationFeedbackPolicy.md#/declarations/function/4f6e526573756c74) 5, [Measurement](Trulic.Lsp.MutationFeedbackPolicy.md#/declarations/union/4d6561737572656d656e74) 34)
- **Claims about all inputs:** none
- **Outcomes:** 78 of 78 with passing evidence (78 by examples: [ResolveFeedback](Trulic.Lsp.MutationFeedbackPolicy.md#/declarations/function/5265736f6c7665466565646261636b) 16, [SchedulingLane](Trulic.Lsp.MutationFeedbackPolicy.md#/declarations/function/5363686564756c696e674c616e65) 6, [SupersedesBuild](Trulic.Lsp.MutationFeedbackPolicy.md#/declarations/function/537570657273656465734275696c64) 5, [DisplayState](Trulic.Lsp.MutationFeedbackPolicy.md#/declarations/function/446973706c61795374617465) 4, [Evidence](Trulic.Lsp.MutationFeedbackPolicy.md#/declarations/function/45766964656e6365) 11, [OnResult](Trulic.Lsp.MutationFeedbackPolicy.md#/declarations/function/4f6e526573756c74) 6, [Measurement](Trulic.Lsp.MutationFeedbackPolicy.md#/declarations/union/4d6561737572656d656e74) 30)
- **Would we notice a change?** [94 changes](Trulic.Lsp.MutationFeedbackPolicy.md#/evidence) · 91 detected · 3 equivalent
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

### `pure DisplayState`(state: [LiveEvidenceState](Trulic.Lsp.MutationFeedbackPolicy.md#/declarations/union/4c69766545766964656e63655374617465), shared: `Boolean`, hasCounts: `Boolean`): [LiveEvidenceState](Trulic.Lsp.MutationFeedbackPolicy.md#/declarations/union/4c69766545766964656e63655374617465)

A function and a type can share a name. Each needs its own counts,
even if the other declaration failed its rows.

**Rule:** decision table

| `state` | `shared` | `hasCounts` | result | shown by |
|---|---|---|---|---|
| `Current` | `true` | `false` | `LiveEvidenceState.UnavailableOwnRowsFailed` | ["counts for the selected declaration", row 1](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/DisplayState/verify/1/row/1) |
| `UnavailableOwnRowsFailed` | `true` | `true` | `LiveEvidenceState.Current` | ["counts for the selected declaration", row 2](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/DisplayState/verify/1/row/2) |
| `Current` | `false` | `false` | `LiveEvidenceState.UnavailableCheckFailed` | ["counts for the selected declaration", row 5](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/DisplayState/verify/1/row/5) |
| `_` | `_` | `_` | `state` | ["counts for the selected declaration", row 3](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/DisplayState/verify/1/row/3), ["counts for the selected declaration", row 4](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/DisplayState/verify/1/row/4), ["counts for the selected declaration", row 6](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/DisplayState/verify/1/row/6), ["counts for the selected declaration", row 7](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/DisplayState/verify/1/row/7), ["counts for the selected declaration", row 8](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/DisplayState/verify/1/row/8), ["counts for the selected declaration", row 9](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/DisplayState/verify/1/row/9) |

**Verified behaviors:**

- **counts for the selected declaration** _[verified]_ — listed examples checked
  - <a id="/functions/DisplayState/verify/1/row/1"></a>`(state: LiveEvidenceState.Current, shared: true, hasCounts: false)` == LiveEvidenceState.UnavailableOwnRowsFailed _[verified]_ — returned a value
  - <a id="/functions/DisplayState/verify/1/row/2"></a>`(state: LiveEvidenceState.UnavailableOwnRowsFailed, shared: true, hasCounts: true)` == LiveEvidenceState.Current _[verified]_ — returned a value
  - <a id="/functions/DisplayState/verify/1/row/3"></a>`(state: LiveEvidenceState.UnavailableOwnRowsFailed, shared: false, hasCounts: true)` == LiveEvidenceState.UnavailableOwnRowsFailed _[verified]_ — returned a value
  - <a id="/functions/DisplayState/verify/1/row/4"></a>`(state: LiveEvidenceState.UnavailableOwnRowsFailed, shared: true, hasCounts: false)` == LiveEvidenceState.UnavailableOwnRowsFailed _[verified]_ — returned a value
  - <a id="/functions/DisplayState/verify/1/row/5"></a>`(state: LiveEvidenceState.Current, shared: false, hasCounts: false)` == LiveEvidenceState.UnavailableCheckFailed _[verified]_ — returned a value
  - <a id="/functions/DisplayState/verify/1/row/6"></a>`(state: LiveEvidenceState.Current, shared: false, hasCounts: true)` == LiveEvidenceState.Current _[verified]_ — returned a value
  - <a id="/functions/DisplayState/verify/1/row/7"></a>`(state: LiveEvidenceState.Current, shared: true, hasCounts: true)` == LiveEvidenceState.Current _[verified]_ — returned a value
  - <a id="/functions/DisplayState/verify/1/row/8"></a>`(state: LiveEvidenceState.Pending, shared: false, hasCounts: false)` == LiveEvidenceState.Pending _[verified]_ — returned a value
  - <a id="/functions/DisplayState/verify/1/row/9"></a>`(state: LiveEvidenceState.Checking, shared: true, hasCounts: true)` == LiveEvidenceState.Checking _[verified]_ — returned a value

**Evidence:** 4 outcomes · 4 by rows · CC 4

**Mutation:** 4 changes · 4 caught by examples

- `(shared: Boolean, hasCounts: Boolean) -> (hasCounts: Boolean, shared: Boolean)` (occurrence 1) caught by `Trulic.Lsp.MutationFeedbackPolicy.DisplayState` ["counts for the selected declaration", row 1](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/DisplayState/verify/1/row/1), `Trulic.Lsp.MutationFeedbackPolicy.DisplayState` ["counts for the selected declaration", row 6](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/DisplayState/verify/1/row/6)
- `LiveEvidenceState.UnavailableOwnRowsFailed -> LiveEvidenceState.UnavailableCheckFailed` (occurrence 1) caught by `Trulic.Lsp.MutationFeedbackPolicy.DisplayState` ["counts for the selected declaration", row 1](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/DisplayState/verify/1/row/1)
- `LiveEvidenceState.Current -> LiveEvidenceState.UnavailableNoRoot` (occurrence 1) caught by `Trulic.Lsp.MutationFeedbackPolicy.DisplayState` ["counts for the selected declaration", row 2](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/DisplayState/verify/1/row/2)
- `LiveEvidenceState.UnavailableCheckFailed -> LiveEvidenceState.Unmeasured` (occurrence 1) caught by `Trulic.Lsp.MutationFeedbackPolicy.DisplayState` ["counts for the selected declaration", row 5](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/DisplayState/verify/1/row/5)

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

<a id="/declarations/union/5363686564756c655072696f72697479"></a>

### `SchedulePriority`

Scheduling priority lane for admitted live mutation declarations.

- **`EditedPure`**
- **`AffectedPure`**
- **`EditedHost`**
- **`AffectedHost`**

## Private

Only this module uses these declarations: another module cannot import them, and the host cannot call or name them.

<a id="/declarations/union/4d6561737572656d656e74"></a>

### `private union Measurement`

Each change starts a new measurement. Cancellation preserves the retry budget.
Only a worker that started a check can supply a result.

- **`New`**
- **`Pending`**
- **`Checking`**
- **`RetryPending`**
- **`Retrying`**
- **`Current`**
- **`NoRoot`**
- **`FolderNames`**
- **`ClosureErrors`**
- **`RowsFailed`**
- **`CheckFailed`**

**Creation and restoration:**

- **Creation mode:** `init-state` (`init New`)
- **Create:** `Measurement.New` (declared `init` state)
- **Create:** `Measurement.Parse(...)`, `Input<Measurement>`, and ordinary JSON accept `New` only and reject non-initial cases with `InvalidInitialState`
- **Restore:** `DomainRestorer.Restore<Measurement>(...)` and `JsonSerializer` with `restorer.CreateJsonOptions()`
- **Restore:** Requires a complete saved state; accepts any declared case passing current checks (including unreachable cases and unions without `init`)
- **Host choice:** Host chooses creation (`Parse`, `Input<T>`, ordinary `JsonSerializer`) for new external input, or explicit persistence restoration (`DomainRestorer.Restore<T>` / `restorer.CreateJsonOptions()`) for saved state.
- **Reachable from creation:** `New`, `Pending`, `Checking`, `RetryPending`, `Retrying`, `Current`, `NoRoot`, `FolderNames`, `ClosureErrors`, `RowsFailed`, `CheckFailed`
- **Restorable only (not reachable from creation):** _none_

**State commands:**

- <a id="/unions/Measurement/command/Admit"></a>`Admit(hasRoot: Boolean, folderNames: Boolean, closureErrors: Boolean, ownRowsFailed: Boolean)`
- <a id="/unions/Measurement/command/Start"></a>`Start`
- <a id="/unions/Measurement/command/Requeue"></a>`Requeue`
- <a id="/unions/Measurement/command/Fault"></a>`Fault`
- <a id="/unions/Measurement/command/Publish"></a>`Publish(baselineUnavailable: Boolean, skipped: Boolean, measured: Boolean)`

**Commands by state:**

| State | `Admit` | `Start` | `Requeue` | `Fault` | `Publish` |
| --- | --- | --- | --- | --- | --- |
| `New` | → `NoRoot` when `!hasRoot` \[["admission blockers", row 1](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/4/row/1), ["admission blockers", row 2](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/4/row/2)\]; → `FolderNames` when `folderNames` \[["admission blockers", row 3](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/4/row/3), ["admission blockers", row 4](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/4/row/4)\]; → `ClosureErrors` when `closureErrors` \[["admission blockers", row 5](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/4/row/5), ["admission blockers", row 6](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/4/row/6)\]; → `RowsFailed` when `ownRowsFailed` \[["admission blockers", row 7](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/4/row/7)\]; → `Pending` (plain arrow; no row owed) \[["one retry even after cancellation", row 1](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/2/row/1), ["only an admitted check can publish", row 1](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/1/row/1)\] | not allowed | not allowed | not allowed | not allowed |
| `Pending` | not allowed | → `Checking` (plain arrow; no row owed) \[["one retry even after cancellation", row 2](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/2/row/2), ["only an admitted check can publish", row 4](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/1/row/4), ["only an admitted check can publish", row 6](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/1/row/6), ["only an admitted check can publish", row 8](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/1/row/8)\] | → `Pending` (plain arrow; no row owed) \[["only an admitted check can publish", row 3](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/1/row/3)\] | not allowed | not allowed |
| `Checking` | not allowed | not allowed | → `Pending` (plain arrow; no row owed) \[["only an admitted check can publish", row 5](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/1/row/5)\] | → `RetryPending` (plain arrow; no row owed) \[["one retry even after cancellation", row 3](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/2/row/3)\] | → `ClosureErrors` when `baselineUnavailable` \[["failed prerequisites take precedence over counts", row 1](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/3/row/1)\]; → `RowsFailed` when `skipped` \[["failed prerequisites take precedence over counts", row 2](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/3/row/2)\]; → `Current` when `measured` \[["only an admitted check can publish", row 9](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/1/row/9)\]; → `Pending` (plain arrow; no row owed) \[["only an admitted check can publish", row 7](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/1/row/7)\] |
| `RetryPending` | not allowed | → `Retrying` (plain arrow; no row owed) \[["one retry even after cancellation", row 5](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/2/row/5), ["one retry even after cancellation", row 7](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/2/row/7), ["one retry even after cancellation", row 9](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/2/row/9)\] | → `RetryPending` (plain arrow; no row owed) \[["one retry even after cancellation", row 4](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/2/row/4)\] | not allowed | not allowed |
| `Retrying` | not allowed | not allowed | → `RetryPending` (plain arrow; no row owed) \[["one retry even after cancellation", row 6](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/2/row/6)\] | → `CheckFailed` (plain arrow; no row owed) \[["one retry even after cancellation", row 10](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/2/row/10)\] | → `ClosureErrors` when `baselineUnavailable` \[["failed prerequisites take precedence over counts", row 3](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/3/row/3)\]; → `RowsFailed` when `skipped` \[["failed prerequisites take precedence over counts", row 4](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/3/row/4)\]; → `Current` when `measured` \[["failed prerequisites take precedence over counts", row 5](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/3/row/5)\]; → `RetryPending` (plain arrow; no row owed) \[["one retry even after cancellation", row 8](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/2/row/8)\] |
| `Current` | not allowed | not allowed | not allowed | not allowed | not allowed |
| `NoRoot` | not allowed | not allowed | not allowed | not allowed | not allowed |
| `FolderNames` | not allowed | not allowed | not allowed | not allowed | not allowed |
| `ClosureErrors` | not allowed | not allowed | not allowed | not allowed | not allowed |
| `RowsFailed` | not allowed | not allowed | not allowed | not allowed | not allowed |
| `CheckFailed` | not allowed | not allowed | not allowed | not allowed | not allowed |

**State transitions:**

```mermaid
flowchart LR
    New
    Pending
    Checking
    RetryPending
    Retrying
    Current
    NoRoot
    FolderNames
    ClosureErrors
    RowsFailed
    CheckFailed
    __start((" "))
    __start --> New
    New -->|"Admit when !hasRoot"| NoRoot
    New -->|"Admit when folderNames"| FolderNames
    New -->|"Admit when closureErrors"| ClosureErrors
    New -->|"Admit when ownRowsFailed"| RowsFailed
    New -->|"Admit"| Pending
    Pending -->|"Start"| Checking
    RetryPending -->|"Start"| Retrying
    Pending -->|"Requeue"| Pending
    Checking -->|"Requeue"| Pending
    RetryPending -->|"Requeue"| RetryPending
    Retrying -->|"Requeue"| RetryPending
    Checking -->|"Fault"| RetryPending
    Retrying -->|"Fault"| CheckFailed
    Checking -->|"Publish when baselineUnavailable"| ClosureErrors
    Retrying -->|"Publish when baselineUnavailable"| ClosureErrors
    Checking -->|"Publish when skipped"| RowsFailed
    Retrying -->|"Publish when skipped"| RowsFailed
    Checking -->|"Publish when measured"| Current
    Retrying -->|"Publish when measured"| Current
    Checking -->|"Publish"| Pending
    Retrying -->|"Publish"| RetryPending
    Pending -.->|"never: An edit needs a check before the editor can show a result"| Current
    CheckFailed -.->|"never, by any route: A second fault ends this measurement"| Current
    linkStyle 22,23 stroke:red,stroke-dasharray:5 5
```

- `Admit · New → NoRoot` · ✓ Verified transition · ◇ Explored transition
- `Admit · New → FolderNames` · ✓ Verified transition · ◇ Explored transition
- `Admit · New → ClosureErrors` · ✓ Verified transition · ◇ Explored transition
- `Admit · New → RowsFailed` · ✓ Verified transition · ◇ Explored transition
- `Admit · New → Pending` · ✓ Verified transition · ◇ Explored transition
- `Start · Pending → Checking` · ✓ Verified transition · ◇ Explored transition
- `Start · RetryPending → Retrying` · ✓ Verified transition · ◇ Explored transition
- `Requeue · Pending → Pending` · ✓ Verified transition · ◇ Explored transition
- `Requeue · Checking → Pending` · ✓ Verified transition · ◇ Explored transition
- `Requeue · RetryPending → RetryPending` · ✓ Verified transition · ◇ Explored transition
- `Requeue · Retrying → RetryPending` · ✓ Verified transition · ◇ Explored transition
- `Fault · Checking → RetryPending` · ✓ Verified transition · ◇ Explored transition
- `Fault · Retrying → CheckFailed` · ✓ Verified transition · ◇ Explored transition
- `Publish · Checking → ClosureErrors` · ✓ Verified transition · ◇ Explored transition
- `Publish · Retrying → ClosureErrors` · ✓ Verified transition · ◇ Explored transition
- `Publish · Checking → RowsFailed` · ✓ Verified transition · ◇ Explored transition
- `Publish · Retrying → RowsFailed` · ✓ Verified transition · ◇ Explored transition
- `Publish · Checking → Current` · ✓ Verified transition · ◇ Explored transition
- `Publish · Retrying → Current` · ✓ Verified transition · ◇ Explored transition
- `Publish · Checking → Pending` · ✓ Verified transition · ◇ Explored transition
- `Publish · Retrying → RetryPending` · ✓ Verified transition · ◇ Explored transition

**States that can occur:**

Trulic took every command and fact from every start until no new state appeared. It visited 11 distinct states in 297 steps.

| State | Shortest history |
| --- | --- |
| <a id="/unions/Measurement/state/New"></a>`New` | At the start |
| <a id="/unions/Measurement/state/Pending"></a>`Pending` | After 1 step: `Admit(true, false, false, false)` |
| <a id="/unions/Measurement/state/Checking"></a>`Checking` | After 2 steps: `Admit(true, false, false, false)` → `Start` |
| <a id="/unions/Measurement/state/RetryPending"></a>`RetryPending` | After 3 steps: `Admit(true, false, false, false)` → `Start` → `Fault` |
| <a id="/unions/Measurement/state/Retrying"></a>`Retrying` | After 4 steps: `Admit(true, false, false, false)` → `Start` → `Fault` → `Start` |
| <a id="/unions/Measurement/state/Current"></a>`Current` | After 3 steps: `Admit(true, false, false, false)` → `Start` → `Publish(false, false, true)` |
| <a id="/unions/Measurement/state/NoRoot"></a>`NoRoot` | After 1 step: `Admit(false, false, false, false)` |
| <a id="/unions/Measurement/state/FolderNames"></a>`FolderNames` | After 1 step: `Admit(true, true, false, false)` |
| <a id="/unions/Measurement/state/ClosureErrors"></a>`ClosureErrors` | After 1 step: `Admit(true, false, true, false)` |
| <a id="/unions/Measurement/state/RowsFailed"></a>`RowsFailed` | After 1 step: `Admit(true, false, false, true)` |
| <a id="/unions/Measurement/state/CheckFailed"></a>`CheckFailed` | After 5 steps: `Admit(true, false, false, false)` → `Start` → `Fault` → `Start` → `Fault` |

**Starts as:** `New`

**Final states:** `Current`, `NoRoot`, `FolderNames`, `ClosureErrors`, `RowsFailed`, `CheckFailed`

**Never:**

- `Pending` never reaches `Current` by one arrow — An edit needs a check before the editor can show a result
- `CheckFailed` never reaches `Current`, by any route — A second fault ends this measurement

**Verified transitions:**

- **only an admitted check can publish** _[verified]_ — listed examples checked
  - <a id="/unions/Measurement/verify/1/row/1"></a>Step 1 · `Admit(New, true, false, false, false)` == Pending — inferred: `Admit(New, true, false, false, false): Measurement`, `Pending: Measurement` _(starts in `init`)_ _[verified]_ — returned a value
    - `Before New · After Pending`
  - <a id="/unions/Measurement/verify/1/row/2"></a>Step 2 · `then Publish(false, false, true)` rejects NotAllowed — inferred: `Publish(false, false, true): Measurement`, `NotAllowed: ValidationError` _[verified]_ — rejected
    - `Before Pending · After Pending · NotAllowed(Pending, Publish)`
  - <a id="/unions/Measurement/verify/1/row/3"></a>Step 3 · `then Requeue()` == Pending — inferred: `Requeue(): Measurement`, `Pending: Measurement` _[verified]_ — returned a value
    - `Before Pending · After Pending`
  - <a id="/unions/Measurement/verify/1/row/4"></a>Step 4 · `then Start()` == Checking — inferred: `Start(): Measurement`, `Checking: Measurement` _[verified]_ — returned a value
    - `Before Pending · After Checking`
  - <a id="/unions/Measurement/verify/1/row/5"></a>Step 5 · `then Requeue()` == Pending — inferred: `Requeue(): Measurement`, `Pending: Measurement` _[verified]_ — returned a value
    - `Before Checking · After Pending`
  - <a id="/unions/Measurement/verify/1/row/6"></a>Step 6 · `then Start()` == Checking — inferred: `Start(): Measurement`, `Checking: Measurement` _[verified]_ — returned a value
    - `Before Pending · After Checking`
  - <a id="/unions/Measurement/verify/1/row/7"></a>Step 7 · `then Publish(false, false, false)` == Pending — inferred: `Publish(false, false, false): Measurement`, `Pending: Measurement` _[verified]_ — returned a value
    - `Before Checking · After Pending`
  - <a id="/unions/Measurement/verify/1/row/8"></a>Step 8 · `then Start()` == Checking — inferred: `Start(): Measurement`, `Checking: Measurement` _[verified]_ — returned a value
    - `Before Pending · After Checking`
  - <a id="/unions/Measurement/verify/1/row/9"></a>Step 9 · `then Publish(false, false, true)` == Current — inferred: `Publish(false, false, true): Measurement`, `Current: Measurement` _[verified]_ — returned a value
    - `Before Checking · After Current`
  - <a id="/unions/Measurement/verify/1/row/10"></a>Step 10 · `then Requeue()` rejects NotAllowed — inferred: `Requeue(): Measurement`, `NotAllowed: ValidationError` _[verified]_ — rejected
    - `Before Current · After Current · NotAllowed(Current, Requeue)`
  - Step 11 · `then Fault()` rejects NotAllowed — inferred: `Fault(): Measurement`, `NotAllowed: ValidationError` _[verified]_ — rejected
    - `Before Current · After Current · NotAllowed(Current, Fault)`
- **one retry even after cancellation** _[verified]_ — listed examples checked
  - <a id="/unions/Measurement/verify/2/row/1"></a>Step 1 · `Admit(New, true, false, false, false)` == Pending — inferred: `Admit(New, true, false, false, false): Measurement`, `Pending: Measurement` _(starts in `init`)_ _[verified]_ — returned a value
    - `Before New · After Pending`
  - <a id="/unions/Measurement/verify/2/row/2"></a>Step 2 · `then Start()` == Checking — inferred: `Start(): Measurement`, `Checking: Measurement` _[verified]_ — returned a value
    - `Before Pending · After Checking`
  - <a id="/unions/Measurement/verify/2/row/3"></a>Step 3 · `then Fault()` == RetryPending — inferred: `Fault(): Measurement`, `RetryPending: Measurement` _[verified]_ — returned a value
    - `Before Checking · After RetryPending`
  - <a id="/unions/Measurement/verify/2/row/4"></a>Step 4 · `then Requeue()` == RetryPending — inferred: `Requeue(): Measurement`, `RetryPending: Measurement` _[verified]_ — returned a value
    - `Before RetryPending · After RetryPending`
  - <a id="/unions/Measurement/verify/2/row/5"></a>Step 5 · `then Start()` == Retrying — inferred: `Start(): Measurement`, `Retrying: Measurement` _[verified]_ — returned a value
    - `Before RetryPending · After Retrying`
  - <a id="/unions/Measurement/verify/2/row/6"></a>Step 6 · `then Requeue()` == RetryPending — inferred: `Requeue(): Measurement`, `RetryPending: Measurement` _[verified]_ — returned a value
    - `Before Retrying · After RetryPending`
  - <a id="/unions/Measurement/verify/2/row/7"></a>Step 7 · `then Start()` == Retrying — inferred: `Start(): Measurement`, `Retrying: Measurement` _[verified]_ — returned a value
    - `Before RetryPending · After Retrying`
  - <a id="/unions/Measurement/verify/2/row/8"></a>Step 8 · `then Publish(false, false, false)` == RetryPending — inferred: `Publish(false, false, false): Measurement`, `RetryPending: Measurement` _[verified]_ — returned a value
    - `Before Retrying · After RetryPending`
  - <a id="/unions/Measurement/verify/2/row/9"></a>Step 9 · `then Start()` == Retrying — inferred: `Start(): Measurement`, `Retrying: Measurement` _[verified]_ — returned a value
    - `Before RetryPending · After Retrying`
  - <a id="/unions/Measurement/verify/2/row/10"></a>Step 10 · `then Fault()` == CheckFailed — inferred: `Fault(): Measurement`, `CheckFailed: Measurement` _[verified]_ — returned a value
    - `Before Retrying · After CheckFailed`
  - Step 11 · `then Start()` rejects NotAllowed — inferred: `Start(): Measurement`, `NotAllowed: ValidationError` _[verified]_ — rejected
    - `Before CheckFailed · After CheckFailed · NotAllowed(CheckFailed, Start)`
- **failed prerequisites take precedence over counts** _[verified]_ — listed examples checked
  - <a id="/unions/Measurement/verify/3/row/1"></a>`Publish(Checking, true, true, true)` == ClosureErrors — inferred: `Publish(Checking, true, true, true): Measurement`, `ClosureErrors: Measurement` _(assumed start)_ _[verified]_ — returned a value
  - <a id="/unions/Measurement/verify/3/row/2"></a>`Publish(Checking, false, true, true)` == RowsFailed — inferred: `Publish(Checking, false, true, true): Measurement`, `RowsFailed: Measurement` _(assumed start)_ _[verified]_ — returned a value
  - <a id="/unions/Measurement/verify/3/row/3"></a>`Publish(Retrying, true, false, false)` == ClosureErrors — inferred: `Publish(Retrying, true, false, false): Measurement`, `ClosureErrors: Measurement` _(assumed start)_ _[verified]_ — returned a value
  - <a id="/unions/Measurement/verify/3/row/4"></a>`Publish(Retrying, false, true, false)` == RowsFailed — inferred: `Publish(Retrying, false, true, false): Measurement`, `RowsFailed: Measurement` _(assumed start)_ _[verified]_ — returned a value
  - <a id="/unions/Measurement/verify/3/row/5"></a>`Publish(Retrying, false, false, true)` == Current — inferred: `Publish(Retrying, false, false, true): Measurement`, `Current: Measurement` _(assumed start)_ _[verified]_ — returned a value
- **admission blockers** _[verified]_ — listed examples checked
  - <a id="/unions/Measurement/verify/4/row/1"></a>`Admit(New, false, true, true, true)` == NoRoot — inferred: `Admit(New, false, true, true, true): Measurement`, `NoRoot: Measurement` _(starts in `init`)_ _[verified]_ — returned a value
  - <a id="/unions/Measurement/verify/4/row/2"></a>`Admit(New, false, false, false, false)` == NoRoot — inferred: `Admit(New, false, false, false, false): Measurement`, `NoRoot: Measurement` _(starts in `init`)_ _[verified]_ — returned a value
  - <a id="/unions/Measurement/verify/4/row/3"></a>`Admit(New, true, true, true, true)` == FolderNames — inferred: `Admit(New, true, true, true, true): Measurement`, `FolderNames: Measurement` _(starts in `init`)_ _[verified]_ — returned a value
  - <a id="/unions/Measurement/verify/4/row/4"></a>`Admit(New, true, true, false, false)` == FolderNames — inferred: `Admit(New, true, true, false, false): Measurement`, `FolderNames: Measurement` _(starts in `init`)_ _[verified]_ — returned a value
  - <a id="/unions/Measurement/verify/4/row/5"></a>`Admit(New, true, false, true, true)` == ClosureErrors — inferred: `Admit(New, true, false, true, true): Measurement`, `ClosureErrors: Measurement` _(starts in `init`)_ _[verified]_ — returned a value
  - <a id="/unions/Measurement/verify/4/row/6"></a>`Admit(New, true, false, true, false)` == ClosureErrors — inferred: `Admit(New, true, false, true, false): Measurement`, `ClosureErrors: Measurement` _(starts in `init`)_ _[verified]_ — returned a value
  - <a id="/unions/Measurement/verify/4/row/7"></a>`Admit(New, true, false, false, true)` == RowsFailed — inferred: `Admit(New, true, false, false, true): Measurement`, `RowsFailed: Measurement` _(starts in `init`)_ _[verified]_ — returned a value

**Evidence:**

- `Admit`: 13 outcomes · 13 by rows · CC 9; mutation: 18 changes · 18 caught by examples
- `Start`: 2 outcomes · 2 by rows · CC 1; mutation: No changes tested
- `Requeue`: 2 outcomes · 2 by rows · CC 1; mutation: No changes tested
- `Fault`: 2 outcomes · 2 by rows · CC 1; mutation: No changes tested
- `Publish`: 11 outcomes · 11 by rows · CC 10; mutation: 14 changes · 14 caught by examples

- `New => NoRoot when !hasRoot; New => FolderNames when folderNames -> New => FolderNames when folderNames; New => NoRoot when !hasRoot` (occurrence 1) caught by `Trulic.Lsp.MutationFeedbackPolicy.Measurement` ["admission blockers", row 1](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/4/row/1)
- `New => NoRoot when !hasRoot -> New => FolderNames when !hasRoot` (occurrence 1) caught by `Trulic.Lsp.MutationFeedbackPolicy.Measurement` ["admission blockers", row 1](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/4/row/1), `Trulic.Lsp.MutationFeedbackPolicy.Measurement` ["admission blockers", row 2](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/4/row/2)
- `!hasRoot -> hasRoot` (occurrence 1) caught by `Trulic.Lsp.MutationFeedbackPolicy.Measurement` ["admission blockers", row 1](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/4/row/1), `Trulic.Lsp.MutationFeedbackPolicy.Measurement` ["admission blockers", row 2](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/4/row/2), `Trulic.Lsp.MutationFeedbackPolicy.Measurement` ["admission blockers", row 3](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/4/row/3), `Trulic.Lsp.MutationFeedbackPolicy.Measurement` ["admission blockers", row 4](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/4/row/4), `Trulic.Lsp.MutationFeedbackPolicy.Measurement` ["admission blockers", row 5](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/4/row/5), `Trulic.Lsp.MutationFeedbackPolicy.Measurement` ["admission blockers", row 6](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/4/row/6), `Trulic.Lsp.MutationFeedbackPolicy.Measurement` ["admission blockers", row 7](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/4/row/7), `Trulic.Lsp.MutationFeedbackPolicy.Measurement` ["one retry even after cancellation", row 1](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/2/row/1), `Trulic.Lsp.MutationFeedbackPolicy.Measurement` ["one retry even after cancellation", row 2](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/2/row/2), `Trulic.Lsp.MutationFeedbackPolicy.Measurement` ["only an admitted check can publish", row 1](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/1/row/1), `Trulic.Lsp.MutationFeedbackPolicy.Measurement` ["only an admitted check can publish", row 3](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/1/row/3)
- `New => NoRoot when !hasRoot -> New => NoRoot` (occurrence 1) caught by `Trulic.Lsp.MutationFeedbackPolicy.Measurement` ["admission blockers", row 3](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/4/row/3), `Trulic.Lsp.MutationFeedbackPolicy.Measurement` ["admission blockers", row 4](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/4/row/4), `Trulic.Lsp.MutationFeedbackPolicy.Measurement` ["admission blockers", row 5](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/4/row/5), `Trulic.Lsp.MutationFeedbackPolicy.Measurement` ["admission blockers", row 6](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/4/row/6), `Trulic.Lsp.MutationFeedbackPolicy.Measurement` ["admission blockers", row 7](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/4/row/7), `Trulic.Lsp.MutationFeedbackPolicy.Measurement` ["one retry even after cancellation", row 1](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/2/row/1), `Trulic.Lsp.MutationFeedbackPolicy.Measurement` ["one retry even after cancellation", row 2](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/2/row/2), `Trulic.Lsp.MutationFeedbackPolicy.Measurement` ["only an admitted check can publish", row 1](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/1/row/1), `Trulic.Lsp.MutationFeedbackPolicy.Measurement` ["only an admitted check can publish", row 3](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/1/row/3)
- `when !hasRoot -> when !(!hasRoot)` (occurrence 1) caught by `Trulic.Lsp.MutationFeedbackPolicy.Measurement` ["admission blockers", row 1](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/4/row/1), `Trulic.Lsp.MutationFeedbackPolicy.Measurement` ["admission blockers", row 2](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/4/row/2), `Trulic.Lsp.MutationFeedbackPolicy.Measurement` ["admission blockers", row 3](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/4/row/3), `Trulic.Lsp.MutationFeedbackPolicy.Measurement` ["admission blockers", row 4](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/4/row/4), `Trulic.Lsp.MutationFeedbackPolicy.Measurement` ["admission blockers", row 5](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/4/row/5), `Trulic.Lsp.MutationFeedbackPolicy.Measurement` ["admission blockers", row 6](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/4/row/6), `Trulic.Lsp.MutationFeedbackPolicy.Measurement` ["admission blockers", row 7](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/4/row/7), `Trulic.Lsp.MutationFeedbackPolicy.Measurement` ["one retry even after cancellation", row 1](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/2/row/1), `Trulic.Lsp.MutationFeedbackPolicy.Measurement` ["one retry even after cancellation", row 2](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/2/row/2), `Trulic.Lsp.MutationFeedbackPolicy.Measurement` ["only an admitted check can publish", row 1](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/1/row/1), `Trulic.Lsp.MutationFeedbackPolicy.Measurement` ["only an admitted check can publish", row 3](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/1/row/3)
- `New => FolderNames when folderNames; New => ClosureErrors when closureErrors -> New => ClosureErrors when closureErrors; New => FolderNames when folderNames` (occurrence 1) caught by `Trulic.Lsp.MutationFeedbackPolicy.Measurement` ["admission blockers", row 3](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/4/row/3)
- `New => FolderNames when folderNames -> New => ClosureErrors when folderNames` (occurrence 1) caught by `Trulic.Lsp.MutationFeedbackPolicy.Measurement` ["admission blockers", row 3](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/4/row/3), `Trulic.Lsp.MutationFeedbackPolicy.Measurement` ["admission blockers", row 4](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/4/row/4)
- `New => FolderNames when folderNames -> New => FolderNames` (occurrence 1) caught by `Trulic.Lsp.MutationFeedbackPolicy.Measurement` ["admission blockers", row 5](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/4/row/5), `Trulic.Lsp.MutationFeedbackPolicy.Measurement` ["admission blockers", row 6](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/4/row/6), `Trulic.Lsp.MutationFeedbackPolicy.Measurement` ["admission blockers", row 7](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/4/row/7), `Trulic.Lsp.MutationFeedbackPolicy.Measurement` ["one retry even after cancellation", row 1](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/2/row/1), `Trulic.Lsp.MutationFeedbackPolicy.Measurement` ["one retry even after cancellation", row 2](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/2/row/2), `Trulic.Lsp.MutationFeedbackPolicy.Measurement` ["only an admitted check can publish", row 1](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/1/row/1), `Trulic.Lsp.MutationFeedbackPolicy.Measurement` ["only an admitted check can publish", row 3](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/1/row/3)
- `when folderNames -> when !folderNames` (occurrence 1) caught by `Trulic.Lsp.MutationFeedbackPolicy.Measurement` ["admission blockers", row 3](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/4/row/3), `Trulic.Lsp.MutationFeedbackPolicy.Measurement` ["admission blockers", row 4](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/4/row/4), `Trulic.Lsp.MutationFeedbackPolicy.Measurement` ["admission blockers", row 5](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/4/row/5), `Trulic.Lsp.MutationFeedbackPolicy.Measurement` ["admission blockers", row 6](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/4/row/6), `Trulic.Lsp.MutationFeedbackPolicy.Measurement` ["admission blockers", row 7](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/4/row/7), `Trulic.Lsp.MutationFeedbackPolicy.Measurement` ["one retry even after cancellation", row 1](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/2/row/1), `Trulic.Lsp.MutationFeedbackPolicy.Measurement` ["one retry even after cancellation", row 2](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/2/row/2), `Trulic.Lsp.MutationFeedbackPolicy.Measurement` ["only an admitted check can publish", row 1](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/1/row/1), `Trulic.Lsp.MutationFeedbackPolicy.Measurement` ["only an admitted check can publish", row 3](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/1/row/3)
- `New => ClosureErrors when closureErrors; New => RowsFailed when ownRowsFailed -> New => RowsFailed when ownRowsFailed; New => ClosureErrors when closureErrors` (occurrence 1) caught by `Trulic.Lsp.MutationFeedbackPolicy.Measurement` ["admission blockers", row 5](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/4/row/5)
- `New => ClosureErrors when closureErrors -> New => RowsFailed when closureErrors` (occurrence 1) caught by `Trulic.Lsp.MutationFeedbackPolicy.Measurement` ["admission blockers", row 5](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/4/row/5), `Trulic.Lsp.MutationFeedbackPolicy.Measurement` ["admission blockers", row 6](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/4/row/6)
- `New => ClosureErrors when closureErrors -> New => ClosureErrors` (occurrence 1) caught by `Trulic.Lsp.MutationFeedbackPolicy.Measurement` ["admission blockers", row 7](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/4/row/7), `Trulic.Lsp.MutationFeedbackPolicy.Measurement` ["one retry even after cancellation", row 1](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/2/row/1), `Trulic.Lsp.MutationFeedbackPolicy.Measurement` ["one retry even after cancellation", row 2](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/2/row/2), `Trulic.Lsp.MutationFeedbackPolicy.Measurement` ["only an admitted check can publish", row 1](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/1/row/1), `Trulic.Lsp.MutationFeedbackPolicy.Measurement` ["only an admitted check can publish", row 3](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/1/row/3)
- `when closureErrors -> when !closureErrors` (occurrence 1) caught by `Trulic.Lsp.MutationFeedbackPolicy.Measurement` ["admission blockers", row 5](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/4/row/5), `Trulic.Lsp.MutationFeedbackPolicy.Measurement` ["admission blockers", row 6](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/4/row/6), `Trulic.Lsp.MutationFeedbackPolicy.Measurement` ["admission blockers", row 7](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/4/row/7), `Trulic.Lsp.MutationFeedbackPolicy.Measurement` ["one retry even after cancellation", row 1](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/2/row/1), `Trulic.Lsp.MutationFeedbackPolicy.Measurement` ["one retry even after cancellation", row 2](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/2/row/2), `Trulic.Lsp.MutationFeedbackPolicy.Measurement` ["only an admitted check can publish", row 1](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/1/row/1), `Trulic.Lsp.MutationFeedbackPolicy.Measurement` ["only an admitted check can publish", row 3](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/1/row/3)
- `New => RowsFailed when ownRowsFailed; New => Pending -> New => Pending; New => RowsFailed when ownRowsFailed` (occurrence 1) caught by `Trulic.Lsp.MutationFeedbackPolicy.Measurement` ["admission blockers", row 7](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/4/row/7)
- `New => RowsFailed when ownRowsFailed -> New => CheckFailed when ownRowsFailed` (occurrence 1) caught by `Trulic.Lsp.MutationFeedbackPolicy.Measurement` ["admission blockers", row 7](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/4/row/7)
- `New => RowsFailed when ownRowsFailed -> New => RowsFailed` (occurrence 1) caught by `Trulic.Lsp.MutationFeedbackPolicy.Measurement` ["one retry even after cancellation", row 1](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/2/row/1), `Trulic.Lsp.MutationFeedbackPolicy.Measurement` ["one retry even after cancellation", row 2](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/2/row/2), `Trulic.Lsp.MutationFeedbackPolicy.Measurement` ["only an admitted check can publish", row 1](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/1/row/1), `Trulic.Lsp.MutationFeedbackPolicy.Measurement` ["only an admitted check can publish", row 3](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/1/row/3)
- `when ownRowsFailed -> when !ownRowsFailed` (occurrence 1) caught by `Trulic.Lsp.MutationFeedbackPolicy.Measurement` ["admission blockers", row 7](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/4/row/7), `Trulic.Lsp.MutationFeedbackPolicy.Measurement` ["one retry even after cancellation", row 1](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/2/row/1), `Trulic.Lsp.MutationFeedbackPolicy.Measurement` ["one retry even after cancellation", row 2](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/2/row/2), `Trulic.Lsp.MutationFeedbackPolicy.Measurement` ["only an admitted check can publish", row 1](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/1/row/1), `Trulic.Lsp.MutationFeedbackPolicy.Measurement` ["only an admitted check can publish", row 3](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/1/row/3)
- `New => Pending -> New => Checking` (occurrence 1) caught by `Trulic.Lsp.MutationFeedbackPolicy.Measurement` ["one retry even after cancellation", row 1](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/2/row/1), `Trulic.Lsp.MutationFeedbackPolicy.Measurement` ["one retry even after cancellation", row 2](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/2/row/2), `Trulic.Lsp.MutationFeedbackPolicy.Measurement` ["only an admitted check can publish", row 1](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/1/row/1), `Trulic.Lsp.MutationFeedbackPolicy.Measurement` ["only an admitted check can publish", row 2](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/1/row/2)
- `Checking, Retrying => ClosureErrors when baselineUnavailable; Checking, Retrying => RowsFailed when skipped -> Checking, Retrying => RowsFailed when skipped; Checking, Retrying => ClosureErrors when baselineUnavailable` (occurrence 1) caught by `Trulic.Lsp.MutationFeedbackPolicy.Measurement` ["failed prerequisites take precedence over counts", row 1](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/3/row/1)
- `Checking, Retrying => ClosureErrors when baselineUnavailable -> Checking, Retrying => RowsFailed when baselineUnavailable` (occurrence 1) caught by `Trulic.Lsp.MutationFeedbackPolicy.Measurement` ["failed prerequisites take precedence over counts", row 1](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/3/row/1), `Trulic.Lsp.MutationFeedbackPolicy.Measurement` ["failed prerequisites take precedence over counts", row 3](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/3/row/3)
- `Checking, Retrying => ClosureErrors when baselineUnavailable -> Checking, Retrying => ClosureErrors` (occurrence 1) caught by `Trulic.Lsp.MutationFeedbackPolicy.Measurement` ["failed prerequisites take precedence over counts", row 2](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/3/row/2), `Trulic.Lsp.MutationFeedbackPolicy.Measurement` ["failed prerequisites take precedence over counts", row 4](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/3/row/4), `Trulic.Lsp.MutationFeedbackPolicy.Measurement` ["failed prerequisites take precedence over counts", row 5](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/3/row/5), `Trulic.Lsp.MutationFeedbackPolicy.Measurement` ["one retry even after cancellation", row 8](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/2/row/8), `Trulic.Lsp.MutationFeedbackPolicy.Measurement` ["one retry even after cancellation", row 9](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/2/row/9), `Trulic.Lsp.MutationFeedbackPolicy.Measurement` ["only an admitted check can publish", row 7](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/1/row/7), `Trulic.Lsp.MutationFeedbackPolicy.Measurement` ["only an admitted check can publish", row 8](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/1/row/8)
- `when baselineUnavailable -> when !baselineUnavailable` (occurrence 1) caught by `Trulic.Lsp.MutationFeedbackPolicy.Measurement` ["failed prerequisites take precedence over counts", row 1](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/3/row/1), `Trulic.Lsp.MutationFeedbackPolicy.Measurement` ["failed prerequisites take precedence over counts", row 2](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/3/row/2), `Trulic.Lsp.MutationFeedbackPolicy.Measurement` ["failed prerequisites take precedence over counts", row 3](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/3/row/3), `Trulic.Lsp.MutationFeedbackPolicy.Measurement` ["failed prerequisites take precedence over counts", row 4](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/3/row/4), `Trulic.Lsp.MutationFeedbackPolicy.Measurement` ["failed prerequisites take precedence over counts", row 5](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/3/row/5), `Trulic.Lsp.MutationFeedbackPolicy.Measurement` ["one retry even after cancellation", row 8](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/2/row/8), `Trulic.Lsp.MutationFeedbackPolicy.Measurement` ["one retry even after cancellation", row 9](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/2/row/9), `Trulic.Lsp.MutationFeedbackPolicy.Measurement` ["only an admitted check can publish", row 7](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/1/row/7), `Trulic.Lsp.MutationFeedbackPolicy.Measurement` ["only an admitted check can publish", row 8](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/1/row/8)
- `Checking, Retrying => RowsFailed when skipped; Checking, Retrying => Current when measured -> Checking, Retrying => Current when measured; Checking, Retrying => RowsFailed when skipped` (occurrence 1) caught by `Trulic.Lsp.MutationFeedbackPolicy.Measurement` ["failed prerequisites take precedence over counts", row 2](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/3/row/2)
- `Checking, Retrying => RowsFailed when skipped -> Checking, Retrying => CheckFailed when skipped` (occurrence 1) caught by `Trulic.Lsp.MutationFeedbackPolicy.Measurement` ["failed prerequisites take precedence over counts", row 2](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/3/row/2), `Trulic.Lsp.MutationFeedbackPolicy.Measurement` ["failed prerequisites take precedence over counts", row 4](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/3/row/4)
- `Checking, Retrying => RowsFailed when skipped -> Checking, Retrying => RowsFailed` (occurrence 1) caught by `Trulic.Lsp.MutationFeedbackPolicy.Measurement` ["failed prerequisites take precedence over counts", row 5](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/3/row/5), `Trulic.Lsp.MutationFeedbackPolicy.Measurement` ["one retry even after cancellation", row 8](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/2/row/8), `Trulic.Lsp.MutationFeedbackPolicy.Measurement` ["one retry even after cancellation", row 9](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/2/row/9), `Trulic.Lsp.MutationFeedbackPolicy.Measurement` ["only an admitted check can publish", row 7](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/1/row/7), `Trulic.Lsp.MutationFeedbackPolicy.Measurement` ["only an admitted check can publish", row 8](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/1/row/8)
- `when skipped -> when !skipped` (occurrence 1) caught by `Trulic.Lsp.MutationFeedbackPolicy.Measurement` ["failed prerequisites take precedence over counts", row 2](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/3/row/2), `Trulic.Lsp.MutationFeedbackPolicy.Measurement` ["failed prerequisites take precedence over counts", row 4](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/3/row/4), `Trulic.Lsp.MutationFeedbackPolicy.Measurement` ["failed prerequisites take precedence over counts", row 5](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/3/row/5), `Trulic.Lsp.MutationFeedbackPolicy.Measurement` ["one retry even after cancellation", row 8](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/2/row/8), `Trulic.Lsp.MutationFeedbackPolicy.Measurement` ["one retry even after cancellation", row 9](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/2/row/9), `Trulic.Lsp.MutationFeedbackPolicy.Measurement` ["only an admitted check can publish", row 7](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/1/row/7), `Trulic.Lsp.MutationFeedbackPolicy.Measurement` ["only an admitted check can publish", row 8](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/1/row/8)
- `Checking, Retrying => Current when measured; Checking => Pending -> Checking => Pending; Checking, Retrying => Current when measured` (occurrence 1) caught by `Trulic.Lsp.MutationFeedbackPolicy.Measurement` ["only an admitted check can publish", row 10](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/1/row/10), `Trulic.Lsp.MutationFeedbackPolicy.Measurement` ["only an admitted check can publish", row 9](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/1/row/9)
- `Checking, Retrying => Current when measured -> Checking, Retrying => NoRoot when measured` (occurrence 1) caught by `Trulic.Lsp.MutationFeedbackPolicy.Measurement` ["failed prerequisites take precedence over counts", row 5](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/3/row/5), `Trulic.Lsp.MutationFeedbackPolicy.Measurement` ["only an admitted check can publish", row 9](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/1/row/9)
- `Checking, Retrying => Current when measured -> Checking, Retrying => Current` (occurrence 1) caught by `Trulic.Lsp.MutationFeedbackPolicy.Measurement` ["one retry even after cancellation", row 8](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/2/row/8), `Trulic.Lsp.MutationFeedbackPolicy.Measurement` ["one retry even after cancellation", row 9](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/2/row/9), `Trulic.Lsp.MutationFeedbackPolicy.Measurement` ["only an admitted check can publish", row 7](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/1/row/7), `Trulic.Lsp.MutationFeedbackPolicy.Measurement` ["only an admitted check can publish", row 8](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/1/row/8)
- `when measured -> when !measured` (occurrence 1) caught by `Trulic.Lsp.MutationFeedbackPolicy.Measurement` ["failed prerequisites take precedence over counts", row 5](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/3/row/5), `Trulic.Lsp.MutationFeedbackPolicy.Measurement` ["one retry even after cancellation", row 8](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/2/row/8), `Trulic.Lsp.MutationFeedbackPolicy.Measurement` ["one retry even after cancellation", row 9](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/2/row/9), `Trulic.Lsp.MutationFeedbackPolicy.Measurement` ["only an admitted check can publish", row 7](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/1/row/7), `Trulic.Lsp.MutationFeedbackPolicy.Measurement` ["only an admitted check can publish", row 8](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/1/row/8)
- `Checking => Pending -> Checking => Checking` (occurrence 1) caught by `Trulic.Lsp.MutationFeedbackPolicy.Measurement` ["only an admitted check can publish", row 7](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/1/row/7), `Trulic.Lsp.MutationFeedbackPolicy.Measurement` ["only an admitted check can publish", row 8](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/1/row/8)
- `Retrying => RetryPending -> Retrying => Retrying` (occurrence 1) caught by `Trulic.Lsp.MutationFeedbackPolicy.Measurement` ["one retry even after cancellation", row 8](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/2/row/8), `Trulic.Lsp.MutationFeedbackPolicy.Measurement` ["one retry even after cancellation", row 9](Trulic.Lsp.MutationFeedbackPolicy.md#/unions/Measurement/verify/2/row/9)

<a id="/declarations/enum/5075626c69636174696f6e"></a>

### `private enum Publication`

| Member | Value | Wire string |
|---|---|---|
| `Publish` | 0 | `Publish` |
| `Ignore` | 1 | `Ignore` |
| `Wait` | 2 | `Wait` |
| `RetryHost` | 3 | `RetryHost` |

<a id="/declarations/function/45766964656e6365"></a>

### `private pure Evidence`(measurement: [Measurement](Trulic.Lsp.MutationFeedbackPolicy.md#/declarations/union/4d6561737572656d656e74)): [LiveEvidenceState](Trulic.Lsp.MutationFeedbackPolicy.md#/declarations/union/4c69766545766964656e63655374617465)

The editor shows the same progress for a retry as for a first attempt.

**Rule:** cases of `measurement`

| case | result | shown by |
|---|---|---|
| `New` | `LiveEvidenceState.Unmeasured` | ["every measurement state", row 1](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/Evidence/verify/1/row/1) |
| `Pending` | `LiveEvidenceState.Pending` | ["every measurement state", row 2](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/Evidence/verify/1/row/2) |
| `RetryPending` | `LiveEvidenceState.Pending` | ["every measurement state", row 3](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/Evidence/verify/1/row/3) |
| `Checking` | `LiveEvidenceState.Checking` | ["every measurement state", row 4](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/Evidence/verify/1/row/4) |
| `Retrying` | `LiveEvidenceState.Checking` | ["every measurement state", row 5](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/Evidence/verify/1/row/5) |
| `Current` | `LiveEvidenceState.Current` | ["every measurement state", row 6](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/Evidence/verify/1/row/6) |
| `NoRoot` | `LiveEvidenceState.UnavailableNoRoot` | ["every measurement state", row 7](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/Evidence/verify/1/row/7) |
| `FolderNames` | `LiveEvidenceState.UnavailableFolderModuleNames` | ["every measurement state", row 8](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/Evidence/verify/1/row/8) |
| `ClosureErrors` | `LiveEvidenceState.UnavailableClosureErrors` | ["every measurement state", row 9](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/Evidence/verify/1/row/9) |
| `RowsFailed` | `LiveEvidenceState.UnavailableOwnRowsFailed` | ["every measurement state", row 10](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/Evidence/verify/1/row/10) |
| `CheckFailed` | `LiveEvidenceState.UnavailableCheckFailed` | ["every measurement state", row 11](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/Evidence/verify/1/row/11) |

**Verified behaviors:**

- **every measurement state** _[verified]_ — listed examples checked
  - <a id="/functions/Evidence/verify/1/row/1"></a>`Measurement.New` == LiveEvidenceState.Unmeasured _[verified]_ — returned a value
  - <a id="/functions/Evidence/verify/1/row/2"></a>`Measurement.Pending` == LiveEvidenceState.Pending _[verified]_ — returned a value
  - <a id="/functions/Evidence/verify/1/row/3"></a>`Measurement.RetryPending` == LiveEvidenceState.Pending _[verified]_ — returned a value
  - <a id="/functions/Evidence/verify/1/row/4"></a>`Measurement.Checking` == LiveEvidenceState.Checking _[verified]_ — returned a value
  - <a id="/functions/Evidence/verify/1/row/5"></a>`Measurement.Retrying` == LiveEvidenceState.Checking _[verified]_ — returned a value
  - <a id="/functions/Evidence/verify/1/row/6"></a>`Measurement.Current` == LiveEvidenceState.Current _[verified]_ — returned a value
  - <a id="/functions/Evidence/verify/1/row/7"></a>`Measurement.NoRoot` == LiveEvidenceState.UnavailableNoRoot _[verified]_ — returned a value
  - <a id="/functions/Evidence/verify/1/row/8"></a>`Measurement.FolderNames` == LiveEvidenceState.UnavailableFolderModuleNames _[verified]_ — returned a value
  - <a id="/functions/Evidence/verify/1/row/9"></a>`Measurement.ClosureErrors` == LiveEvidenceState.UnavailableClosureErrors _[verified]_ — returned a value
  - <a id="/functions/Evidence/verify/1/row/10"></a>`Measurement.RowsFailed` == LiveEvidenceState.UnavailableOwnRowsFailed _[verified]_ — returned a value
  - <a id="/functions/Evidence/verify/1/row/11"></a>`Measurement.CheckFailed` == LiveEvidenceState.UnavailableCheckFailed _[verified]_ — returned a value

**Evidence:** 11 outcomes · 11 by rows · CC 11

**Mutation:** 11 changes · 11 caught by examples

- `LiveEvidenceState.Unmeasured -> LiveEvidenceState.InputsChanged` (occurrence 1) caught by `Trulic.Lsp.MutationFeedbackPolicy.Evidence` ["every measurement state", row 1](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/Evidence/verify/1/row/1)
- `LiveEvidenceState.Pending -> LiveEvidenceState.Checking` (occurrence 1) caught by `Trulic.Lsp.MutationFeedbackPolicy.Evidence` ["every measurement state", row 2](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/Evidence/verify/1/row/2)
- `LiveEvidenceState.Pending -> LiveEvidenceState.Checking` (occurrence 2) caught by `Trulic.Lsp.MutationFeedbackPolicy.Evidence` ["every measurement state", row 3](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/Evidence/verify/1/row/3)
- `LiveEvidenceState.Checking -> LiveEvidenceState.Current` (occurrence 1) caught by `Trulic.Lsp.MutationFeedbackPolicy.Evidence` ["every measurement state", row 4](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/Evidence/verify/1/row/4)
- `LiveEvidenceState.Checking -> LiveEvidenceState.Current` (occurrence 2) caught by `Trulic.Lsp.MutationFeedbackPolicy.Evidence` ["every measurement state", row 5](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/Evidence/verify/1/row/5)
- `LiveEvidenceState.Current -> LiveEvidenceState.UnavailableNoRoot` (occurrence 1) caught by `Trulic.Lsp.MutationFeedbackPolicy.Evidence` ["every measurement state", row 6](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/Evidence/verify/1/row/6)
- `LiveEvidenceState.UnavailableNoRoot -> LiveEvidenceState.UnavailableFolderModuleNames` (occurrence 1) caught by `Trulic.Lsp.MutationFeedbackPolicy.Evidence` ["every measurement state", row 7](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/Evidence/verify/1/row/7)
- `LiveEvidenceState.UnavailableFolderModuleNames -> LiveEvidenceState.UnavailableClosureErrors` (occurrence 1) caught by `Trulic.Lsp.MutationFeedbackPolicy.Evidence` ["every measurement state", row 8](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/Evidence/verify/1/row/8)
- `LiveEvidenceState.UnavailableClosureErrors -> LiveEvidenceState.UnavailableOwnRowsFailed` (occurrence 1) caught by `Trulic.Lsp.MutationFeedbackPolicy.Evidence` ["every measurement state", row 9](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/Evidence/verify/1/row/9)
- `LiveEvidenceState.UnavailableOwnRowsFailed -> LiveEvidenceState.UnavailableCheckFailed` (occurrence 1) caught by `Trulic.Lsp.MutationFeedbackPolicy.Evidence` ["every measurement state", row 10](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/Evidence/verify/1/row/10)
- `LiveEvidenceState.UnavailableCheckFailed -> LiveEvidenceState.Unmeasured` (occurrence 1) caught by `Trulic.Lsp.MutationFeedbackPolicy.Evidence` ["every measurement state", row 11](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/Evidence/verify/1/row/11)

<a id="/declarations/function/4f6e526573756c74"></a>

### `private pure OnResult`(fresh: `Boolean`, sameSnapshot: `Boolean`, hostMatches: `Boolean`): [Publication](Trulic.Lsp.MutationFeedbackPolicy.md#/declarations/enum/5075626c69636174696f6e)

A host edit can reach the worker before the file watcher reports it.
Schedule that check again, but leave a newer snapshot alone.

**Rule:**

<details><summary>Source</summary>

```trulic
{
    if (fresh) {
        return Publication.Publish
    }
    if (!sameSnapshot) {
        return Publication.Ignore
    }
    return hostMatches ? Publication.Wait : Publication.RetryHost
}
```

</details>

**Verified behaviors:**

- **late results** _[verified]_ — listed examples checked
  - <a id="/functions/OnResult/verify/1/row/1"></a>`(fresh: true, sameSnapshot: true, hostMatches: true)` == Publication.Publish _[verified]_ — returned a value
  - <a id="/functions/OnResult/verify/1/row/2"></a>`(fresh: false, sameSnapshot: false, hostMatches: true)` == Publication.Ignore _[verified]_ — returned a value
  - <a id="/functions/OnResult/verify/1/row/3"></a>`(fresh: false, sameSnapshot: false, hostMatches: false)` == Publication.Ignore _[verified]_ — returned a value
  - <a id="/functions/OnResult/verify/1/row/4"></a>`(fresh: false, sameSnapshot: true, hostMatches: true)` == Publication.Wait _[verified]_ — returned a value
  - <a id="/functions/OnResult/verify/1/row/5"></a>`(fresh: false, sameSnapshot: true, hostMatches: false)` == Publication.RetryHost _[verified]_ — returned a value

**Evidence:** 6 outcomes · 6 by rows · CC 4

**Mutation:** 10 changes · 10 caught by examples

- `(fresh: Boolean, sameSnapshot: Boolean) -> (sameSnapshot: Boolean, fresh: Boolean)` (occurrence 1) caught by `Trulic.Lsp.MutationFeedbackPolicy.OnResult` ["late results", row 4](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/OnResult/verify/1/row/4), `Trulic.Lsp.MutationFeedbackPolicy.OnResult` ["late results", row 5](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/OnResult/verify/1/row/5)
- `(sameSnapshot: Boolean, hostMatches: Boolean) -> (hostMatches: Boolean, sameSnapshot: Boolean)` (occurrence 1) caught by `Trulic.Lsp.MutationFeedbackPolicy.OnResult` ["late results", row 2](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/OnResult/verify/1/row/2), `Trulic.Lsp.MutationFeedbackPolicy.OnResult` ["late results", row 5](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/OnResult/verify/1/row/5)
- `if (fresh) { … } -> (removed)` (occurrence 1) caught by `Trulic.Lsp.MutationFeedbackPolicy.OnResult` ["late results", row 1](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/OnResult/verify/1/row/1)
- `Publication.Publish -> Publication.Ignore` (occurrence 1) caught by `Trulic.Lsp.MutationFeedbackPolicy.OnResult` ["late results", row 1](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/OnResult/verify/1/row/1)
- `if (!sameSnapshot) { … } -> (removed)` (occurrence 1) caught by `Trulic.Lsp.MutationFeedbackPolicy.OnResult` ["late results", row 2](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/OnResult/verify/1/row/2), `Trulic.Lsp.MutationFeedbackPolicy.OnResult` ["late results", row 3](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/OnResult/verify/1/row/3)
- `!sameSnapshot -> sameSnapshot` (occurrence 1) caught by `Trulic.Lsp.MutationFeedbackPolicy.OnResult` ["late results", row 2](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/OnResult/verify/1/row/2), `Trulic.Lsp.MutationFeedbackPolicy.OnResult` ["late results", row 3](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/OnResult/verify/1/row/3), `Trulic.Lsp.MutationFeedbackPolicy.OnResult` ["late results", row 4](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/OnResult/verify/1/row/4), `Trulic.Lsp.MutationFeedbackPolicy.OnResult` ["late results", row 5](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/OnResult/verify/1/row/5)
- `Publication.Ignore -> Publication.Wait` (occurrence 1) caught by `Trulic.Lsp.MutationFeedbackPolicy.OnResult` ["late results", row 2](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/OnResult/verify/1/row/2), `Trulic.Lsp.MutationFeedbackPolicy.OnResult` ["late results", row 3](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/OnResult/verify/1/row/3)
- `hostMatches ? … -> !hostMatches ? …` (occurrence 1) caught by `Trulic.Lsp.MutationFeedbackPolicy.OnResult` ["late results", row 4](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/OnResult/verify/1/row/4), `Trulic.Lsp.MutationFeedbackPolicy.OnResult` ["late results", row 5](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/OnResult/verify/1/row/5)
- `Publication.Wait -> Publication.RetryHost` (occurrence 1) caught by `Trulic.Lsp.MutationFeedbackPolicy.OnResult` ["late results", row 4](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/OnResult/verify/1/row/4)
- `Publication.RetryHost -> Publication.Publish` (occurrence 1) caught by `Trulic.Lsp.MutationFeedbackPolicy.OnResult` ["late results", row 5](Trulic.Lsp.MutationFeedbackPolicy.md#/functions/OnResult/verify/1/row/5)

## Verification work

- `Trulic.Lsp.MutationFeedbackPolicy.Measurement` arguments · multi-step history · checked the full admitted domain. Reason · every history, 11 states, 297 steps, 0 missed outcomes not reached. Distinct inputs 17 of 36, checked 17, excluded 0, lost 0. Evaluator calls 490. Evaluator only. Sources Boundary 17. Independent draws 0. Generator 5, seed 42.
- `Trulic.Lsp.MutationFeedbackPolicy.ResolveFeedback` arguments · routine check · checked the full admitted domain. Population 80 before admission. Distinct inputs 80 of 80, checked 80, excluded 0, lost 0. Evaluator calls 80. Evaluator only. Sources Example 19, Enumeration 79, Draw 8. Independent draws 8. Generator 5, seed 42.
- `Trulic.Lsp.MutationFeedbackPolicy.SchedulingLane` arguments · routine check · checked the full admitted domain. Population 4 before admission. Distinct inputs 4 of 4, checked 4, excluded 0, lost 0. Evaluator calls 4. Evaluator only. Sources Example 4, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Lsp.MutationFeedbackPolicy.IsFreshPublish` arguments · routine check · checked the full admitted domain. Population 16 before admission. Distinct inputs 16 of 16, checked 16, excluded 0, lost 0. Evaluator calls 16. Evaluator only. Sources Example 5, Enumeration 13, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Lsp.MutationFeedbackPolicy.SupersedesBuild` arguments · routine check · checked the full admitted domain. Population 10 before admission. Distinct inputs 10 of 10, checked 10, excluded 0, lost 0. Evaluator calls 10. Evaluator only. Sources Example 10, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Lsp.MutationFeedbackPolicy.DisplayState` arguments · routine check · checked the full admitted domain. Population 40 before admission. Distinct inputs 40 of 40, checked 40, excluded 0, lost 0. Evaluator calls 40. Evaluator only. Sources Example 9, Enumeration 40, Draw 4. Independent draws 4. Generator 5, seed 42.
- `Trulic.Lsp.MutationFeedbackPolicy.Evidence` arguments · multi-step history · checked the full admitted domain. Population 11 before admission. Distinct inputs 11 of 11, checked 11, excluded 0, lost 0. Evaluator calls 11. Evaluator only. Sources Example 11, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Lsp.MutationFeedbackPolicy.OnResult` arguments · routine check · checked the full admitted domain. Population 8 before admission. Distinct inputs 8 of 8, checked 8, excluded 0, lost 0. Evaluator calls 8. Evaluator only. Sources Example 5, Enumeration 6, Draw 1. Independent draws 1. Generator 5, seed 42.
- Exploration · questions 8, failures 0, unresolved 0.
- Inputs from the budget 186. Evaluator calls 659, emitted calls 0, reused observations 0.
- Engine agreements 0, shared defects 0, disagreements 0. Lost inputs 0.

Exploration does not prove a claim. Counts exclude fresh confirmation, reduction and draft comparisons. One input can have several sources.

<a id="/evidence"></a>

## Module evidence

**Evidence:** 78 outcomes · 78 by rows · CC 64

**Mutation:** 94 changes · 91 caught by examples · 3 proved equivalent

## Trust

No trust entries.

