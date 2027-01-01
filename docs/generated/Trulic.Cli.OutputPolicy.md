# Module: Trulic.Cli.OutputPolicy

[Source file](../../src/Trulic.Cli/OutputPolicy.trulic)

_Project: `src/Trulic.Cli`_

**Imports:** [Trulic.Verification.VerificationPolicy](Trulic.Verification.VerificationPolicy.md) { VerificationState }

## Rationale

> Keep a build log short without hiding a failed check or missing evidence.
> The console and GitHub Actions report the same diagnostic severity.

## Scenarios

- every console · `ProgressStyleOf` · verified
- tenths, the 30-second limit and the quiet start · `HeartbeatDue` · verified
- every severity · `AnnotationCommandOf` · verified
- each diagnostic severity · `DiagnosticMark` · verified
- the four states have distinct labels · `ResultMark` · verified
- show a separate detail once · `CheckLabel` · verified
- a successful result can still lose evidence or exclude inputs · `NeedsAttention` · verified
- an unanswered cross-check warrants a line of its own · `PrintResult` · verified
- a witness or a table check explains an otherwise quiet result · `PrintMessage` · verified
- the terminal must permit color · `UseColor` · verified

**Evidence in this build** · source `8c2276bf320b`

- **Build:** passed
- **Examples:** 46 passed ([ProgressStyleOf](Trulic.Cli.OutputPolicy.md#/declarations/function/50726f67726573735374796c654f66) 4, [HeartbeatDue](Trulic.Cli.OutputPolicy.md#/declarations/function/486561727462656174447565) 6, [AnnotationCommandOf](Trulic.Cli.OutputPolicy.md#/declarations/function/416e6e6f746174696f6e436f6d6d616e644f66) 3, [DiagnosticMark](Trulic.Cli.OutputPolicy.md#/declarations/function/446961676e6f737469634d61726b) 3, [ResultMark](Trulic.Cli.OutputPolicy.md#/declarations/function/526573756c744d61726b) 4, [CheckLabel](Trulic.Cli.OutputPolicy.md#/declarations/function/436865636b4c6162656c) 6, [NeedsAttention](Trulic.Cli.OutputPolicy.md#/declarations/function/4e65656473417474656e74696f6e) 6, [PrintResult](Trulic.Cli.OutputPolicy.md#/declarations/function/5072696e74526573756c74) 6, [PrintMessage](Trulic.Cli.OutputPolicy.md#/declarations/function/5072696e744d657373616765) 4, [UseColor](Trulic.Cli.OutputPolicy.md#/declarations/function/557365436f6c6f72) 4)
- **Claims about all inputs:** none
- **Outcomes:** 23 of 23 with passing evidence (23 by examples: [ProgressStyleOf](Trulic.Cli.OutputPolicy.md#/declarations/function/50726f67726573735374796c654f66) 6, [AnnotationCommandOf](Trulic.Cli.OutputPolicy.md#/declarations/function/416e6e6f746174696f6e436f6d6d616e644f66) 3, [DiagnosticMark](Trulic.Cli.OutputPolicy.md#/declarations/function/446961676e6f737469634d61726b) 3, [ResultMark](Trulic.Cli.OutputPolicy.md#/declarations/function/526573756c744d61726b) 4, [CheckLabel](Trulic.Cli.OutputPolicy.md#/declarations/function/436865636b4c6162656c) 7)
- **Would we notice a change?** [33 changes](Trulic.Cli.OutputPolicy.md#/evidence) · 29 detected · 4 equivalent
- **Assumptions and limits:** none listed in the trust report

## Functions

<a id="/declarations/function/50726f67726573735374796c654f66"></a>

### `pure ProgressStyleOf`(outputRedirected: `Boolean`, consoleInteractive: `Boolean`): [ProgressStyle](Trulic.Cli.OutputPolicy.md#/declarations/union/50726f67726573735374796c65)

Redraw in place only on a terminal: a redirected or CI log keeps every
frame a live display draws.

**Rule:** conditional

| when | result | shown by |
|---|---|---|
| `!outputRedirected && consoleInteractive` | `ProgressStyle.Live` | ["every console", row 1](Trulic.Cli.OutputPolicy.md#/functions/ProgressStyleOf/verify/1/row/1) |
| _otherwise_ | `ProgressStyle.Lines` | ["every console", row 2](Trulic.Cli.OutputPolicy.md#/functions/ProgressStyleOf/verify/1/row/2), ["every console", row 3](Trulic.Cli.OutputPolicy.md#/functions/ProgressStyleOf/verify/1/row/3), ["every console", row 4](Trulic.Cli.OutputPolicy.md#/functions/ProgressStyleOf/verify/1/row/4) |

**Verified behaviors:**

- **every console** _[verified]_ — listed examples checked
  - <a id="/functions/ProgressStyleOf/verify/1/row/1"></a>`(outputRedirected: false, consoleInteractive: true)` == ProgressStyle.Live _[verified]_ — returned a value
  - <a id="/functions/ProgressStyleOf/verify/1/row/2"></a>`(outputRedirected: false, consoleInteractive: false)` == ProgressStyle.Lines _[verified]_ — returned a value
  - <a id="/functions/ProgressStyleOf/verify/1/row/3"></a>`(outputRedirected: true, consoleInteractive: true)` == ProgressStyle.Lines _[verified]_ — returned a value
  - <a id="/functions/ProgressStyleOf/verify/1/row/4"></a>`(outputRedirected: true, consoleInteractive: false)` == ProgressStyle.Lines _[verified]_ — returned a value

**Evidence:** 6 outcomes · 6 by rows · CC 3

**Mutation:** 5 changes · 5 caught by examples

- `(outputRedirected: Boolean, consoleInteractive: Boolean) -> (consoleInteractive: Boolean, outputRedirected: Boolean)` (occurrence 1) caught by `Trulic.Cli.OutputPolicy.ProgressStyleOf` ["every console", row 1](Trulic.Cli.OutputPolicy.md#/functions/ProgressStyleOf/verify/1/row/1), `Trulic.Cli.OutputPolicy.ProgressStyleOf` ["every console", row 4](Trulic.Cli.OutputPolicy.md#/functions/ProgressStyleOf/verify/1/row/4)
- `&& -> ||` (occurrence 1) caught by `Trulic.Cli.OutputPolicy.ProgressStyleOf` ["every console", row 2](Trulic.Cli.OutputPolicy.md#/functions/ProgressStyleOf/verify/1/row/2), `Trulic.Cli.OutputPolicy.ProgressStyleOf` ["every console", row 3](Trulic.Cli.OutputPolicy.md#/functions/ProgressStyleOf/verify/1/row/3)
- `!outputRedirected -> outputRedirected` (occurrence 1) caught by `Trulic.Cli.OutputPolicy.ProgressStyleOf` ["every console", row 1](Trulic.Cli.OutputPolicy.md#/functions/ProgressStyleOf/verify/1/row/1), `Trulic.Cli.OutputPolicy.ProgressStyleOf` ["every console", row 3](Trulic.Cli.OutputPolicy.md#/functions/ProgressStyleOf/verify/1/row/3)
- `ProgressStyle.Live -> ProgressStyle.Lines` (occurrence 1) caught by `Trulic.Cli.OutputPolicy.ProgressStyleOf` ["every console", row 1](Trulic.Cli.OutputPolicy.md#/functions/ProgressStyleOf/verify/1/row/1)
- `ProgressStyle.Lines -> ProgressStyle.Live` (occurrence 1) caught by `Trulic.Cli.OutputPolicy.ProgressStyleOf` ["every console", row 2](Trulic.Cli.OutputPolicy.md#/functions/ProgressStyleOf/verify/1/row/2), `Trulic.Cli.OutputPolicy.ProgressStyleOf` ["every console", row 3](Trulic.Cli.OutputPolicy.md#/functions/ProgressStyleOf/verify/1/row/3), `Trulic.Cli.OutputPolicy.ProgressStyleOf` ["every console", row 4](Trulic.Cli.OutputPolicy.md#/functions/ProgressStyleOf/verify/1/row/4)

<a id="/declarations/function/486561727462656174447565"></a>

### `pure HeartbeatDue`(secondsSinceStart: `Integer`, tenthsDone: `Integer`, tenthsAtLastLine: `Integer`, secondsSinceLastLine: `Integer`): `Boolean`

Whether a log gets a progress line now: when the phase passes into a new tenth, and
after 30 seconds without one, so a slow phase still shows it is alive.
The first 5 seconds get none, so a fast build prints no progress.

**Rule:** `secondsSinceStart >= 5 && (tenthsDone > tenthsAtLastLine || secondsSinceLastLine >= 30)`

**Verified behaviors:**

- **tenths, the 30-second limit and the quiet start** _[verified]_ — listed examples checked
  - <a id="/functions/HeartbeatDue/verify/1/row/1"></a>`(secondsSinceStart: 4, tenthsDone: 5, tenthsAtLastLine: 0, secondsSinceLastLine: 4)` == false _[verified]_ — returned a value
  - <a id="/functions/HeartbeatDue/verify/1/row/2"></a>`(secondsSinceStart: 4, tenthsDone: 0, tenthsAtLastLine: 0, secondsSinceLastLine: 30)` == false _[verified]_ — returned a value
  - <a id="/functions/HeartbeatDue/verify/1/row/3"></a>`(secondsSinceStart: 5, tenthsDone: 1, tenthsAtLastLine: 0, secondsSinceLastLine: 5)` == true _[verified]_ — returned a value
  - <a id="/functions/HeartbeatDue/verify/1/row/4"></a>`(secondsSinceStart: 40, tenthsDone: 3, tenthsAtLastLine: 3, secondsSinceLastLine: 29)` == false _[verified]_ — returned a value
  - <a id="/functions/HeartbeatDue/verify/1/row/5"></a>`(secondsSinceStart: 40, tenthsDone: 3, tenthsAtLastLine: 3, secondsSinceLastLine: 30)` == true _[verified]_ — returned a value
  - <a id="/functions/HeartbeatDue/verify/1/row/6"></a>`(secondsSinceStart: 40, tenthsDone: 4, tenthsAtLastLine: 3, secondsSinceLastLine: 0)` == true _[verified]_ — returned a value

**Generated questions**

Ask the policy owner for the expected result. Each replay shows what the current rule does.

- <a id="/declarations/function/486561727462656174447565/questions/03B400EE9D068FAE86D63136A233E3651580E488C55E7EACA3FEA73671082C85"></a>**What should HeartbeatDue do when secondsSinceStart is 5?**
  `HeartbeatDue(5, 3, 3, 29)` returned `false`. Based on ["tenths, the 30-second limit and the quiet start", row 4](Trulic.Cli.OutputPolicy.md#/functions/HeartbeatDue/verify/1/row/4).
- <a id="/declarations/function/486561727462656174447565/questions/EFCF637E0F50DE5E910D1B506B1EE0C094DD4AC9C98304D33B17B3D94D07623C"></a>**Should HeartbeatDue return a value when secondsSinceStart is -1?**
  `HeartbeatDue(-1, 3, 3, 29)` returned `false`. Based on ["tenths, the 30-second limit and the quiet start", row 4](Trulic.Cli.OutputPolicy.md#/functions/HeartbeatDue/verify/1/row/4).
- <a id="/declarations/function/486561727462656174447565/questions/8338AA97F842F96F7AD3F618222F4905C307D4F2D40E2A814526CDAC98A65A71"></a>**What should HeartbeatDue do when secondsSinceStart is 0?**
  `HeartbeatDue(0, 3, 3, 29)` returned `false`. Based on ["tenths, the 30-second limit and the quiet start", row 4](Trulic.Cli.OutputPolicy.md#/functions/HeartbeatDue/verify/1/row/4).
- <a id="/declarations/function/486561727462656174447565/questions/4D6DA699FED0945CEC5E4E2B005F30F97378F404BC361987617C18D14D6CB181"></a>**What should HeartbeatDue do when secondsSinceStart is 1?**
  `HeartbeatDue(1, 3, 3, 29)` returned `false`. Based on ["tenths, the 30-second limit and the quiet start", row 4](Trulic.Cli.OutputPolicy.md#/functions/HeartbeatDue/verify/1/row/4).
- <a id="/declarations/function/486561727462656174447565/questions/959925084E91593FD6825E5D813253C5E182C76D0CD287092ADBA62665978226"></a>**What should HeartbeatDue do when secondsSinceStart is 6?**
  `HeartbeatDue(6, 3, 3, 29)` returned `false`. Based on ["tenths, the 30-second limit and the quiet start", row 4](Trulic.Cli.OutputPolicy.md#/functions/HeartbeatDue/verify/1/row/4).
- <a id="/declarations/function/486561727462656174447565/questions/7C2322ECAE50EFF1E6BF65AD7C9C21232BEC0C878B0BA4FE49FC56F22F8550EE"></a>**What should HeartbeatDue do when secondsSinceStart is 4?**
  `HeartbeatDue(4, 3, 3, 29)` returned `false`. Based on ["tenths, the 30-second limit and the quiet start", row 4](Trulic.Cli.OutputPolicy.md#/functions/HeartbeatDue/verify/1/row/4).

**Evidence:** no branch outcomes to cover · CC 1

**Mutation:** 8 changes · 8 caught by examples

- `(secondsSinceStart: Integer, tenthsDone: Integer) -> (tenthsDone: Integer, secondsSinceStart: Integer)` (occurrence 1) caught by `Trulic.Cli.OutputPolicy.HeartbeatDue` ["tenths, the 30-second limit and the quiet start", row 1](Trulic.Cli.OutputPolicy.md#/functions/HeartbeatDue/verify/1/row/1), `Trulic.Cli.OutputPolicy.HeartbeatDue` ["tenths, the 30-second limit and the quiet start", row 3](Trulic.Cli.OutputPolicy.md#/functions/HeartbeatDue/verify/1/row/3), `Trulic.Cli.OutputPolicy.HeartbeatDue` ["tenths, the 30-second limit and the quiet start", row 5](Trulic.Cli.OutputPolicy.md#/functions/HeartbeatDue/verify/1/row/5), `Trulic.Cli.OutputPolicy.HeartbeatDue` ["tenths, the 30-second limit and the quiet start", row 6](Trulic.Cli.OutputPolicy.md#/functions/HeartbeatDue/verify/1/row/6)
- `(tenthsDone: Integer, tenthsAtLastLine: Integer) -> (tenthsAtLastLine: Integer, tenthsDone: Integer)` (occurrence 1) caught by `Trulic.Cli.OutputPolicy.HeartbeatDue` ["tenths, the 30-second limit and the quiet start", row 3](Trulic.Cli.OutputPolicy.md#/functions/HeartbeatDue/verify/1/row/3), `Trulic.Cli.OutputPolicy.HeartbeatDue` ["tenths, the 30-second limit and the quiet start", row 6](Trulic.Cli.OutputPolicy.md#/functions/HeartbeatDue/verify/1/row/6)
- `(tenthsAtLastLine: Integer, secondsSinceLastLine: Integer) -> (secondsSinceLastLine: Integer, tenthsAtLastLine: Integer)` (occurrence 1) caught by `Trulic.Cli.OutputPolicy.HeartbeatDue` ["tenths, the 30-second limit and the quiet start", row 3](Trulic.Cli.OutputPolicy.md#/functions/HeartbeatDue/verify/1/row/3), `Trulic.Cli.OutputPolicy.HeartbeatDue` ["tenths, the 30-second limit and the quiet start", row 5](Trulic.Cli.OutputPolicy.md#/functions/HeartbeatDue/verify/1/row/5)
- `&& -> ||` (occurrence 1) caught by `Trulic.Cli.OutputPolicy.HeartbeatDue` ["tenths, the 30-second limit and the quiet start", row 1](Trulic.Cli.OutputPolicy.md#/functions/HeartbeatDue/verify/1/row/1), `Trulic.Cli.OutputPolicy.HeartbeatDue` ["tenths, the 30-second limit and the quiet start", row 2](Trulic.Cli.OutputPolicy.md#/functions/HeartbeatDue/verify/1/row/2), `Trulic.Cli.OutputPolicy.HeartbeatDue` ["tenths, the 30-second limit and the quiet start", row 4](Trulic.Cli.OutputPolicy.md#/functions/HeartbeatDue/verify/1/row/4)
- `>= -> >` (occurrence 1) caught by `Trulic.Cli.OutputPolicy.HeartbeatDue` ["tenths, the 30-second limit and the quiet start", row 3](Trulic.Cli.OutputPolicy.md#/functions/HeartbeatDue/verify/1/row/3)
- `|| -> &&` (occurrence 1) caught by `Trulic.Cli.OutputPolicy.HeartbeatDue` ["tenths, the 30-second limit and the quiet start", row 3](Trulic.Cli.OutputPolicy.md#/functions/HeartbeatDue/verify/1/row/3), `Trulic.Cli.OutputPolicy.HeartbeatDue` ["tenths, the 30-second limit and the quiet start", row 5](Trulic.Cli.OutputPolicy.md#/functions/HeartbeatDue/verify/1/row/5), `Trulic.Cli.OutputPolicy.HeartbeatDue` ["tenths, the 30-second limit and the quiet start", row 6](Trulic.Cli.OutputPolicy.md#/functions/HeartbeatDue/verify/1/row/6)
- `> -> >=` (occurrence 1) caught by `Trulic.Cli.OutputPolicy.HeartbeatDue` ["tenths, the 30-second limit and the quiet start", row 4](Trulic.Cli.OutputPolicy.md#/functions/HeartbeatDue/verify/1/row/4)
- `>= -> >` (occurrence 2) caught by `Trulic.Cli.OutputPolicy.HeartbeatDue` ["tenths, the 30-second limit and the quiet start", row 5](Trulic.Cli.OutputPolicy.md#/functions/HeartbeatDue/verify/1/row/5)

<a id="/declarations/function/416e6e6f746174696f6e436f6d6d616e644f66"></a>

### `pure AnnotationCommandOf`(severity: [BuildSeverity](Trulic.Cli.OutputPolicy.md#/declarations/union/4275696c645365766572697479)): `String`

The GitHub Actions workflow command that annotates a diagnostic at its
source line. GitHub has no info level, so info is a notice.

**Rule:** cases of `severity`

| case | result | shown by |
|---|---|---|
| `Error` | `"error"` | ["every severity", row 1](Trulic.Cli.OutputPolicy.md#/functions/AnnotationCommandOf/verify/1/row/1) |
| `Warning` | `"warning"` | ["every severity", row 2](Trulic.Cli.OutputPolicy.md#/functions/AnnotationCommandOf/verify/1/row/2) |
| `Info` | `"notice"` | ["every severity", row 3](Trulic.Cli.OutputPolicy.md#/functions/AnnotationCommandOf/verify/1/row/3) |

**Verified behaviors:**

- **every severity** _[verified]_ — listed examples checked
  - <a id="/functions/AnnotationCommandOf/verify/1/row/1"></a>`BuildSeverity.Error` == "error" _[verified]_ — returned `"error"`
  - <a id="/functions/AnnotationCommandOf/verify/1/row/2"></a>`BuildSeverity.Warning` == "warning" _[verified]_ — returned `"warning"`
  - <a id="/functions/AnnotationCommandOf/verify/1/row/3"></a>`BuildSeverity.Info` == "notice" _[verified]_ — returned `"notice"`

**Evidence:** 3 outcomes · 3 by rows · CC 3

**Mutation:** No changes tested

## Unions

<a id="/declarations/union/50726f67726573735374796c65"></a>

### `ProgressStyle`

How `trulic compile` shows the progress of its mutation step.

- **`Live`** — A live display that redraws in place.
- **`Lines`** — A line at each phase and at each heartbeat, for a log.

<a id="/declarations/union/4275696c645365766572697479"></a>

### `BuildSeverity`

The severity of a diagnostic the build prints.

- **`Error`**
- **`Warning`**
- **`Info`**

## Private

Only this module uses these declarations: another module cannot import them, and the host cannot call or name them.

<a id="/declarations/enum/43726f7373436865636b"></a>

### `private enum CrossCheck`

| Member | Value | Wire string |
|---|---|---|
| `Absent` | 0 | `Absent` |
| `Confirmed` | 1 | `Confirmed` |
| `Disputed` | 2 | `Disputed` |
| `NotRun` | 3 | `NotRun` |
| `EmptyDomain` | 4 | `EmptyDomain` |

<a id="/declarations/shape/4d61726b"></a>

### `private shape Mark`

| Field | Type |
|-------|------|
| `Color` | `String` |
| `Label` | `String` |

<a id="/declarations/function/446961676e6f737469634d61726b"></a>

### `private pure DiagnosticMark`(severity: [BuildSeverity](Trulic.Cli.OutputPolicy.md#/declarations/union/4275696c645365766572697479)): [Mark](Trulic.Cli.OutputPolicy.md#/declarations/shape/4d61726b)

**Rule:** cases of `severity`

| case | result | shown by |
|---|---|---|
| `Error` | `Mark { Color: "red", Label: "ERR" }` | ["each diagnostic severity", row 1](Trulic.Cli.OutputPolicy.md#/functions/DiagnosticMark/verify/1/row/1) |
| `Warning` | `Mark { Color: "yellow", Label: "WRN" }` | ["each diagnostic severity", row 2](Trulic.Cli.OutputPolicy.md#/functions/DiagnosticMark/verify/1/row/2) |
| `Info` | `Mark { Color: "blue", Label: "INF" }` | ["each diagnostic severity", row 3](Trulic.Cli.OutputPolicy.md#/functions/DiagnosticMark/verify/1/row/3) |

**Verified behaviors:**

- **each diagnostic severity** _[verified]_ — listed examples checked
  - <a id="/functions/DiagnosticMark/verify/1/row/1"></a>`BuildSeverity.Error` is { Color: "red", Label: "ERR" } _[verified]_ — returned a value
    - checks `result.Color`, `result.Label`
  - <a id="/functions/DiagnosticMark/verify/1/row/2"></a>`BuildSeverity.Warning` is { Color: "yellow", Label: "WRN" } _[verified]_ — returned a value
    - checks `result.Color`, `result.Label`
  - <a id="/functions/DiagnosticMark/verify/1/row/3"></a>`BuildSeverity.Info` is { Color: "blue", Label: "INF" } _[verified]_ — returned a value
    - checks `result.Color`, `result.Label`

**Evidence:** 3 outcomes · 3 by rows · CC 3

**Mutation:** No changes tested

<a id="/declarations/function/526573756c744d61726b"></a>

### `private pure ResultMark`(state: [VerificationState](Trulic.Verification.VerificationPolicy.md#/declarations/union/566572696669636174696f6e5374617465)): [Mark](Trulic.Cli.OutputPolicy.md#/declarations/shape/4d61726b)

**Rule:** cases of `state`

| case | result | shown by |
|---|---|---|
| `Verified` | `Mark { Color: "green", Label: "PASS" }` | ["the four states have distinct labels", row 1](Trulic.Cli.OutputPolicy.md#/functions/ResultMark/verify/1/row/1) |
| `Failed` | `Mark { Color: "red", Label: "FAIL" }` | ["the four states have distinct labels", row 2](Trulic.Cli.OutputPolicy.md#/functions/ResultMark/verify/1/row/2) |
| `Unverified` | `Mark { Color: "red", Label: "UNV " }` | ["the four states have distinct labels", row 3](Trulic.Cli.OutputPolicy.md#/functions/ResultMark/verify/1/row/3) |
| `Refused` | `Mark { Color: "yellow", Label: "REF " }` | ["the four states have distinct labels", row 4](Trulic.Cli.OutputPolicy.md#/functions/ResultMark/verify/1/row/4) |

**Verified behaviors:**

- **the four states have distinct labels** _[verified]_ — listed examples checked
  - <a id="/functions/ResultMark/verify/1/row/1"></a>`VerificationState.Verified` is { Color: "green", Label: "PASS" } _[verified]_ — returned a value
    - checks `result.Color`, `result.Label`
  - <a id="/functions/ResultMark/verify/1/row/2"></a>`VerificationState.Failed` is { Color: "red", Label: "FAIL" } _[verified]_ — returned a value
    - checks `result.Color`, `result.Label`
  - <a id="/functions/ResultMark/verify/1/row/3"></a>`VerificationState.Unverified` is { Color: "red", Label: "UNV " } _[verified]_ — returned a value
    - checks `result.Color`, `result.Label`
  - <a id="/functions/ResultMark/verify/1/row/4"></a>`VerificationState.Refused` is { Color: "yellow", Label: "REF " } _[verified]_ — returned a value
    - checks `result.Color`, `result.Label`

**Evidence:** 4 outcomes · 4 by rows · CC 4

**Mutation:** No changes tested

<a id="/declarations/function/436865636b4c6162656c"></a>

### `private pure CheckLabel`(cross: [CrossCheck](Trulic.Cli.OutputPolicy.md#/declarations/enum/43726f7373436865636b), duplicate: `Boolean`): `String`

**Rule:** conditional

duplicate is true (`duplicate`) — shown by ["show a separate detail once", row 2](Trulic.Cli.OutputPolicy.md#/functions/CheckLabel/verify/1/row/2):

`""`

duplicate is false — shown by ["show a separate detail once", row 1](Trulic.Cli.OutputPolicy.md#/functions/CheckLabel/verify/1/row/1), ["show a separate detail once", row 3](Trulic.Cli.OutputPolicy.md#/functions/CheckLabel/verify/1/row/3), ["show a separate detail once", row 4](Trulic.Cli.OutputPolicy.md#/functions/CheckLabel/verify/1/row/4), ["show a separate detail once", row 5](Trulic.Cli.OutputPolicy.md#/functions/CheckLabel/verify/1/row/5), ["show a separate detail once", row 6](Trulic.Cli.OutputPolicy.md#/functions/CheckLabel/verify/1/row/6):

```trulic
match cross {
    Absent => ""
    Confirmed => "cross-checked"
    Disputed => "disputed by the run"
    NotRun => "not cross-checked"
    EmptyDomain => "empty assertion domain"
}
```

**Verified behaviors:**

- **show a separate detail once** _[verified]_ — listed examples checked
  - <a id="/functions/CheckLabel/verify/1/row/1"></a>`(CrossCheck.Absent, false)` == "" _[verified]_ — returned `""`
  - <a id="/functions/CheckLabel/verify/1/row/2"></a>`(CrossCheck.Confirmed, true)` == "" _[verified]_ — returned `""`
  - <a id="/functions/CheckLabel/verify/1/row/3"></a>`(CrossCheck.Confirmed, false)` == "cross-checked" _[verified]_ — returned a value
  - <a id="/functions/CheckLabel/verify/1/row/4"></a>`(CrossCheck.Disputed, false)` == "disputed by the run" _[verified]_ — returned a value
  - <a id="/functions/CheckLabel/verify/1/row/5"></a>`(CrossCheck.NotRun, false)` == "not cross-checked" _[verified]_ — returned a value
  - <a id="/functions/CheckLabel/verify/1/row/6"></a>`(CrossCheck.EmptyDomain, false)` == "empty assertion domain" _[verified]_ — returned a value

**Evidence:** 7 outcomes · 7 by rows · CC 6

**Mutation:** 1 change · 1 caught by examples

- `if (duplicate) { … } -> (removed)` (occurrence 1) caught by `Trulic.Cli.OutputPolicy.CheckLabel` ["show a separate detail once", row 2](Trulic.Cli.OutputPolicy.md#/functions/CheckLabel/verify/1/row/2)

<a id="/declarations/function/4e65656473417474656e74696f6e"></a>

### `private pure NeedsAttention`(state: [VerificationState](Trulic.Verification.VerificationPolicy.md#/declarations/union/566572696669636174696f6e5374617465), domainNote: `Boolean`, resourceLoss: `Boolean`): `Boolean`

**Rule:** `state != VerificationState.Verified || domainNote || resourceLoss`

**Verified behaviors:**

- **a successful result can still lose evidence or exclude inputs** _[verified]_ — listed examples checked
  - <a id="/functions/NeedsAttention/verify/1/row/1"></a>`(VerificationState.Verified, domainNote: false, resourceLoss: false)` == false _[verified]_ — returned a value
  - <a id="/functions/NeedsAttention/verify/1/row/2"></a>`(VerificationState.Verified, domainNote: true, resourceLoss: false)` == true _[verified]_ — returned a value
  - <a id="/functions/NeedsAttention/verify/1/row/3"></a>`(VerificationState.Verified, domainNote: false, resourceLoss: true)` == true _[verified]_ — returned a value
  - <a id="/functions/NeedsAttention/verify/1/row/4"></a>`(VerificationState.Failed, domainNote: false, resourceLoss: false)` == true _[verified]_ — returned a value
  - <a id="/functions/NeedsAttention/verify/1/row/5"></a>`(VerificationState.Unverified, domainNote: false, resourceLoss: false)` == true _[verified]_ — returned a value
  - <a id="/functions/NeedsAttention/verify/1/row/6"></a>`(VerificationState.Refused, domainNote: false, resourceLoss: false)` == true _[verified]_ — returned a value

**Evidence:** no branch outcomes to cover · CC 1

**Mutation:** 5 changes · 4 caught by examples · 1 proved equivalent

- `|| -> &&` (occurrence 1) caught by `Trulic.Cli.OutputPolicy.NeedsAttention` ["a successful result can still lose evidence or exclude inputs", row 2](Trulic.Cli.OutputPolicy.md#/functions/NeedsAttention/verify/1/row/2), `Trulic.Cli.OutputPolicy.NeedsAttention` ["a successful result can still lose evidence or exclude inputs", row 3](Trulic.Cli.OutputPolicy.md#/functions/NeedsAttention/verify/1/row/3), `Trulic.Cli.OutputPolicy.NeedsAttention` ["a successful result can still lose evidence or exclude inputs", row 4](Trulic.Cli.OutputPolicy.md#/functions/NeedsAttention/verify/1/row/4), `Trulic.Cli.OutputPolicy.NeedsAttention` ["a successful result can still lose evidence or exclude inputs", row 5](Trulic.Cli.OutputPolicy.md#/functions/NeedsAttention/verify/1/row/5), `Trulic.Cli.OutputPolicy.NeedsAttention` ["a successful result can still lose evidence or exclude inputs", row 6](Trulic.Cli.OutputPolicy.md#/functions/NeedsAttention/verify/1/row/6)
- `|| -> &&` (occurrence 2) caught by `Trulic.Cli.OutputPolicy.NeedsAttention` ["a successful result can still lose evidence or exclude inputs", row 2](Trulic.Cli.OutputPolicy.md#/functions/NeedsAttention/verify/1/row/2), `Trulic.Cli.OutputPolicy.NeedsAttention` ["a successful result can still lose evidence or exclude inputs", row 4](Trulic.Cli.OutputPolicy.md#/functions/NeedsAttention/verify/1/row/4), `Trulic.Cli.OutputPolicy.NeedsAttention` ["a successful result can still lose evidence or exclude inputs", row 5](Trulic.Cli.OutputPolicy.md#/functions/NeedsAttention/verify/1/row/5), `Trulic.Cli.OutputPolicy.NeedsAttention` ["a successful result can still lose evidence or exclude inputs", row 6](Trulic.Cli.OutputPolicy.md#/functions/NeedsAttention/verify/1/row/6)
- `!= -> ==` (occurrence 1) caught by `Trulic.Cli.OutputPolicy.NeedsAttention` ["a successful result can still lose evidence or exclude inputs", row 1](Trulic.Cli.OutputPolicy.md#/functions/NeedsAttention/verify/1/row/1), `Trulic.Cli.OutputPolicy.NeedsAttention` ["a successful result can still lose evidence or exclude inputs", row 4](Trulic.Cli.OutputPolicy.md#/functions/NeedsAttention/verify/1/row/4), `Trulic.Cli.OutputPolicy.NeedsAttention` ["a successful result can still lose evidence or exclude inputs", row 5](Trulic.Cli.OutputPolicy.md#/functions/NeedsAttention/verify/1/row/5), `Trulic.Cli.OutputPolicy.NeedsAttention` ["a successful result can still lose evidence or exclude inputs", row 6](Trulic.Cli.OutputPolicy.md#/functions/NeedsAttention/verify/1/row/6)
- `VerificationState.Verified -> VerificationState.Failed` (occurrence 1) caught by `Trulic.Cli.OutputPolicy.NeedsAttention` ["a successful result can still lose evidence or exclude inputs", row 1](Trulic.Cli.OutputPolicy.md#/functions/NeedsAttention/verify/1/row/1), `Trulic.Cli.OutputPolicy.NeedsAttention` ["a successful result can still lose evidence or exclude inputs", row 4](Trulic.Cli.OutputPolicy.md#/functions/NeedsAttention/verify/1/row/4)

<a id="/declarations/function/5072696e74526573756c74"></a>

### `private pure PrintResult`(attention: `Boolean`, cross: [CrossCheck](Trulic.Cli.OutputPolicy.md#/declarations/enum/43726f7373436865636b)): `Boolean`

**Rule:** `attention || cross == CrossCheck.NotRun || cross == CrossCheck.EmptyDomain`

**Verified behaviors:**

- **an unanswered cross-check warrants a line of its own** _[verified]_ — listed examples checked
  - <a id="/functions/PrintResult/verify/1/row/1"></a>`(true, CrossCheck.Absent)` == true _[verified]_ — returned a value
  - <a id="/functions/PrintResult/verify/1/row/2"></a>`(false, CrossCheck.Absent)` == false _[verified]_ — returned a value
  - <a id="/functions/PrintResult/verify/1/row/3"></a>`(false, CrossCheck.Confirmed)` == false _[verified]_ — returned a value
  - <a id="/functions/PrintResult/verify/1/row/4"></a>`(false, CrossCheck.Disputed)` == false _[verified]_ — returned a value
  - <a id="/functions/PrintResult/verify/1/row/5"></a>`(false, CrossCheck.NotRun)` == true _[verified]_ — returned a value
  - <a id="/functions/PrintResult/verify/1/row/6"></a>`(false, CrossCheck.EmptyDomain)` == true _[verified]_ — returned a value

**Evidence:** no branch outcomes to cover · CC 1

**Mutation:** 6 changes · 6 caught by examples

- `|| -> &&` (occurrence 1) caught by `Trulic.Cli.OutputPolicy.PrintResult` ["an unanswered cross-check warrants a line of its own", row 1](Trulic.Cli.OutputPolicy.md#/functions/PrintResult/verify/1/row/1), `Trulic.Cli.OutputPolicy.PrintResult` ["an unanswered cross-check warrants a line of its own", row 5](Trulic.Cli.OutputPolicy.md#/functions/PrintResult/verify/1/row/5), `Trulic.Cli.OutputPolicy.PrintResult` ["an unanswered cross-check warrants a line of its own", row 6](Trulic.Cli.OutputPolicy.md#/functions/PrintResult/verify/1/row/6)
- `|| -> &&` (occurrence 2) caught by `Trulic.Cli.OutputPolicy.PrintResult` ["an unanswered cross-check warrants a line of its own", row 1](Trulic.Cli.OutputPolicy.md#/functions/PrintResult/verify/1/row/1), `Trulic.Cli.OutputPolicy.PrintResult` ["an unanswered cross-check warrants a line of its own", row 5](Trulic.Cli.OutputPolicy.md#/functions/PrintResult/verify/1/row/5)
- `== -> !=` (occurrence 1) caught by `Trulic.Cli.OutputPolicy.PrintResult` ["an unanswered cross-check warrants a line of its own", row 2](Trulic.Cli.OutputPolicy.md#/functions/PrintResult/verify/1/row/2), `Trulic.Cli.OutputPolicy.PrintResult` ["an unanswered cross-check warrants a line of its own", row 3](Trulic.Cli.OutputPolicy.md#/functions/PrintResult/verify/1/row/3), `Trulic.Cli.OutputPolicy.PrintResult` ["an unanswered cross-check warrants a line of its own", row 4](Trulic.Cli.OutputPolicy.md#/functions/PrintResult/verify/1/row/4), `Trulic.Cli.OutputPolicy.PrintResult` ["an unanswered cross-check warrants a line of its own", row 5](Trulic.Cli.OutputPolicy.md#/functions/PrintResult/verify/1/row/5)
- `CrossCheck.NotRun -> CrossCheck.EmptyDomain` (occurrence 1) caught by `Trulic.Cli.OutputPolicy.PrintResult` ["an unanswered cross-check warrants a line of its own", row 5](Trulic.Cli.OutputPolicy.md#/functions/PrintResult/verify/1/row/5)
- `== -> !=` (occurrence 2) caught by `Trulic.Cli.OutputPolicy.PrintResult` ["an unanswered cross-check warrants a line of its own", row 2](Trulic.Cli.OutputPolicy.md#/functions/PrintResult/verify/1/row/2), `Trulic.Cli.OutputPolicy.PrintResult` ["an unanswered cross-check warrants a line of its own", row 3](Trulic.Cli.OutputPolicy.md#/functions/PrintResult/verify/1/row/3), `Trulic.Cli.OutputPolicy.PrintResult` ["an unanswered cross-check warrants a line of its own", row 4](Trulic.Cli.OutputPolicy.md#/functions/PrintResult/verify/1/row/4), `Trulic.Cli.OutputPolicy.PrintResult` ["an unanswered cross-check warrants a line of its own", row 6](Trulic.Cli.OutputPolicy.md#/functions/PrintResult/verify/1/row/6)
- `CrossCheck.EmptyDomain -> CrossCheck.Absent` (occurrence 1) caught by `Trulic.Cli.OutputPolicy.PrintResult` ["an unanswered cross-check warrants a line of its own", row 2](Trulic.Cli.OutputPolicy.md#/functions/PrintResult/verify/1/row/2), `Trulic.Cli.OutputPolicy.PrintResult` ["an unanswered cross-check warrants a line of its own", row 6](Trulic.Cli.OutputPolicy.md#/functions/PrintResult/verify/1/row/6)

<a id="/declarations/function/5072696e744d657373616765"></a>

### `private pure PrintMessage`(attention: `Boolean`, witness: `Boolean`, reachability: `Boolean`): `Boolean`

**Rule:** `attention || witness || reachability`

**Verified behaviors:**

- **a witness or a table check explains an otherwise quiet result** _[verified]_ — listed examples checked
  - `(attention: false, witness: false, reachability: false)` == false _[verified]_ — returned a value
  - <a id="/functions/PrintMessage/verify/1/row/2"></a>`(attention: true, witness: false, reachability: false)` == true _[verified]_ — returned a value
  - <a id="/functions/PrintMessage/verify/1/row/3"></a>`(attention: false, witness: true, reachability: false)` == true _[verified]_ — returned a value
  - <a id="/functions/PrintMessage/verify/1/row/4"></a>`(attention: false, witness: false, reachability: true)` == true _[verified]_ — returned a value

**Evidence:** no branch outcomes to cover · CC 1

**Mutation:** 4 changes · 2 caught by examples · 2 proved equivalent

- `|| -> &&` (occurrence 1) caught by `Trulic.Cli.OutputPolicy.PrintMessage` ["a witness or a table check explains an otherwise quiet result", row 2](Trulic.Cli.OutputPolicy.md#/functions/PrintMessage/verify/1/row/2), `Trulic.Cli.OutputPolicy.PrintMessage` ["a witness or a table check explains an otherwise quiet result", row 3](Trulic.Cli.OutputPolicy.md#/functions/PrintMessage/verify/1/row/3), `Trulic.Cli.OutputPolicy.PrintMessage` ["a witness or a table check explains an otherwise quiet result", row 4](Trulic.Cli.OutputPolicy.md#/functions/PrintMessage/verify/1/row/4)
- `|| -> &&` (occurrence 2) caught by `Trulic.Cli.OutputPolicy.PrintMessage` ["a witness or a table check explains an otherwise quiet result", row 2](Trulic.Cli.OutputPolicy.md#/functions/PrintMessage/verify/1/row/2), `Trulic.Cli.OutputPolicy.PrintMessage` ["a witness or a table check explains an otherwise quiet result", row 3](Trulic.Cli.OutputPolicy.md#/functions/PrintMessage/verify/1/row/3)

<a id="/declarations/function/557365436f6c6f72"></a>

### `private pure UseColor`(redirected: `Boolean`, noColor: `Boolean`): `Boolean`

**Rule:** `!redirected && !noColor`

**Verified behaviors:**

- **the terminal must permit color** _[verified]_ — listed examples checked
  - <a id="/functions/UseColor/verify/1/row/1"></a>`(redirected: false, noColor: false)` == true _[verified]_ — returned a value
  - <a id="/functions/UseColor/verify/1/row/2"></a>`(redirected: true, noColor: false)` == false _[verified]_ — returned a value
  - <a id="/functions/UseColor/verify/1/row/3"></a>`(redirected: false, noColor: true)` == false _[verified]_ — returned a value
  - `(redirected: true, noColor: true)` == false _[verified]_ — returned a value

**Evidence:** no branch outcomes to cover · CC 1

**Mutation:** 4 changes · 3 caught by examples · 1 proved equivalent

- `&& -> ||` (occurrence 1) caught by `Trulic.Cli.OutputPolicy.UseColor` ["the terminal must permit color", row 2](Trulic.Cli.OutputPolicy.md#/functions/UseColor/verify/1/row/2), `Trulic.Cli.OutputPolicy.UseColor` ["the terminal must permit color", row 3](Trulic.Cli.OutputPolicy.md#/functions/UseColor/verify/1/row/3)
- `!redirected -> redirected` (occurrence 1) caught by `Trulic.Cli.OutputPolicy.UseColor` ["the terminal must permit color", row 1](Trulic.Cli.OutputPolicy.md#/functions/UseColor/verify/1/row/1), `Trulic.Cli.OutputPolicy.UseColor` ["the terminal must permit color", row 2](Trulic.Cli.OutputPolicy.md#/functions/UseColor/verify/1/row/2)
- `!noColor -> noColor` (occurrence 1) caught by `Trulic.Cli.OutputPolicy.UseColor` ["the terminal must permit color", row 1](Trulic.Cli.OutputPolicy.md#/functions/UseColor/verify/1/row/1), `Trulic.Cli.OutputPolicy.UseColor` ["the terminal must permit color", row 3](Trulic.Cli.OutputPolicy.md#/functions/UseColor/verify/1/row/3)

## Verification work

- `Trulic.Cli.OutputPolicy.HeartbeatDue` arguments · routine check · reached the input budget. Distinct inputs 30 of 30, checked 30, excluded 0, lost 0. Evaluator calls 30. Evaluator only. Sources Example 6, Boundary 22, Draw 3. Independent draws 3. Generator 5, seed 42.
- `Trulic.Cli.OutputPolicy.ProgressStyleOf` arguments · routine check · checked the full admitted domain. Population 4 before admission. Distinct inputs 4 of 4, checked 4, excluded 0, lost 0. Evaluator calls 4. Evaluator only. Sources Example 4, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Cli.OutputPolicy.AnnotationCommandOf` arguments · routine check · checked the full admitted domain. Population 3 before admission. Distinct inputs 3 of 3, checked 3, excluded 0, lost 0. Evaluator calls 3. Evaluator only. Sources Example 3, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Cli.OutputPolicy.DiagnosticMark` arguments · routine check · checked the full admitted domain. Population 3 before admission. Distinct inputs 3 of 3, checked 3, excluded 0, lost 0. Evaluator calls 3. Evaluator only. Sources Example 3, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Cli.OutputPolicy.ResultMark` arguments · routine check · checked the full admitted domain. Population 4 before admission. Distinct inputs 4 of 4, checked 4, excluded 0, lost 0. Evaluator calls 4. Evaluator only. Sources Example 4, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Cli.OutputPolicy.CheckLabel` arguments · routine check · checked the full admitted domain. Population 10 before admission. Distinct inputs 10 of 10, checked 10, excluded 0, lost 0. Evaluator calls 10. Evaluator only. Sources Example 6, Enumeration 10, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Cli.OutputPolicy.NeedsAttention` arguments · routine check · checked the full admitted domain. Population 16 before admission. Distinct inputs 16 of 16, checked 16, excluded 0, lost 0. Evaluator calls 16. Evaluator only. Sources Example 6, Enumeration 16, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Cli.OutputPolicy.PrintResult` arguments · routine check · checked the full admitted domain. Population 10 before admission. Distinct inputs 10 of 10, checked 10, excluded 0, lost 0. Evaluator calls 10. Evaluator only. Sources Example 6, Enumeration 10, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Cli.OutputPolicy.PrintMessage` arguments · routine check · checked the full admitted domain. Population 8 before admission. Distinct inputs 8 of 8, checked 8, excluded 0, lost 0. Evaluator calls 8. Evaluator only. Sources Example 4, Enumeration 8, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Cli.OutputPolicy.UseColor` arguments · routine check · checked the full admitted domain. Population 4 before admission. Distinct inputs 4 of 4, checked 4, excluded 0, lost 0. Evaluator calls 4. Evaluator only. Sources Example 4, Draw 1. Independent draws 1. Generator 5, seed 42.
- Exploration · questions 10, failures 0, unresolved 1.
- Inputs from the budget 92. Evaluator calls 92, emitted calls 0, reused observations 0.
- Engine agreements 0, shared defects 0, disagreements 0. Lost inputs 0.

Exploration does not prove a claim. Counts exclude fresh confirmation, reduction and draft comparisons. One input can have several sources.

<a id="/evidence"></a>

## Module evidence

**Evidence:** 23 outcomes · 23 by rows · CC 24

**Mutation:** 33 changes · 29 caught by examples · 4 proved equivalent

## Trust

No trust entries.

