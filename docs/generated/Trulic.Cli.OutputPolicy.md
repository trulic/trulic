# Module: Trulic.Cli.OutputPolicy

[Source file](../../src/Trulic.Cli/OutputPolicy.trulic)

_Project: `src/Trulic.Cli`_

## Rationale

> The pure decisions behind how `trulic compile` reports while it works:
> which progress style the mutation step shows, when a log gets a progress
> line, and which GitHub Actions command annotates a diagnostic. The build
> calls the functions generated from this module.

## Scenarios

- every console · `ProgressStyleOf` · verified
- tenths, the 30-second limit and the quiet start · `HeartbeatDue` · verified
- every severity · `AnnotationCommandOf` · verified

**Evidence in this build** · source `de2b5908e2fc`

- **Build:** passed
- **Examples:** 13 passed ([ProgressStyleOf](Trulic.Cli.OutputPolicy.md#/declarations/function/50726f67726573735374796c654f66) 4, [HeartbeatDue](Trulic.Cli.OutputPolicy.md#/declarations/function/486561727462656174447565) 6, [AnnotationCommandOf](Trulic.Cli.OutputPolicy.md#/declarations/function/416e6e6f746174696f6e436f6d6d616e644f66) 3)
- **Claims about all inputs:** none
- **Outcomes:** 9 of 9 with passing evidence (9 by examples: [ProgressStyleOf](Trulic.Cli.OutputPolicy.md#/declarations/function/50726f67726573735374796c654f66) 6, [AnnotationCommandOf](Trulic.Cli.OutputPolicy.md#/declarations/function/416e6e6f746174696f6e436f6d6d616e644f66) 3)
- **Would we notice a change?** [13 changes](Trulic.Cli.OutputPolicy.md#/evidence) · 13 detected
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

## Verification work

- `Trulic.Cli.OutputPolicy.HeartbeatDue` arguments · routine check · reached the input budget. Distinct inputs 106 of 106, checked 106, excluded 0, lost 0. Evaluator calls 106. Evaluator only. Sources Example 6, Boundary 73, Draw 28. Independent draws 10. Generator 5, seed 42.
- `Trulic.Cli.OutputPolicy.ProgressStyleOf` arguments · routine check · checked the full admitted domain. Population 4 before admission. Distinct inputs 4 of 4, checked 4, excluded 0, lost 0. Evaluator calls 4. Evaluator only. Sources Example 4, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Cli.OutputPolicy.AnnotationCommandOf` arguments · routine check · checked the full admitted domain. Population 3 before admission. Distinct inputs 3 of 3, checked 3, excluded 0, lost 0. Evaluator calls 3. Evaluator only. Sources Example 3, Draw 1. Independent draws 1. Generator 5, seed 42.
- Exploration · questions 3, failures 0, unresolved 1.
- Inputs from the budget 113. Evaluator calls 113, emitted calls 0, reused observations 0.
- Engine agreements 0, shared defects 0, disagreements 0. Lost inputs 0.

Exploration does not prove a claim. Counts exclude fresh confirmation, reduction and draft comparisons. One input can have several sources.

<a id="/evidence"></a>

## Module evidence

**Evidence:** 9 outcomes · 9 by rows · CC 7

**Mutation:** 13 changes · 13 caught by examples

## Trust

No trust entries.

