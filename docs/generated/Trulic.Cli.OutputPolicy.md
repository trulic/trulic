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

**Evidence in this build** · source `4536ee6582d7`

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

- <a id="/declarations/function/486561727462656174447565/questions/BF66BE72AFC7A5026E0709D2B67F44FE575170A8460DE0DD44FF469E34509F34"></a>**What should HeartbeatDue do when secondsSinceStart is 5?**
  `HeartbeatDue(5, 5, 0, 4)` returned `true`. Based on ["tenths, the 30-second limit and the quiet start", row 1](Trulic.Cli.OutputPolicy.md#/functions/HeartbeatDue/verify/1/row/1).
- <a id="/declarations/function/486561727462656174447565/questions/14D95A6C238BF9BD919F957E37B14BEF0ABDDE4562D8CAC7BC2164A9567C47E1"></a>**Should HeartbeatDue return a value when secondsSinceStart is -1?**
  `HeartbeatDue(-1, 5, 0, 4)` returned `false`. Based on ["tenths, the 30-second limit and the quiet start", row 1](Trulic.Cli.OutputPolicy.md#/functions/HeartbeatDue/verify/1/row/1).
- <a id="/declarations/function/486561727462656174447565/questions/0B22AA3C3C538BE6C12AD96DCB88F3ED4191C5EEE77ACE8619DBA9FDB06FB873"></a>**What should HeartbeatDue do when secondsSinceStart is 0?**
  `HeartbeatDue(0, 5, 0, 4)` returned `false`. Based on ["tenths, the 30-second limit and the quiet start", row 1](Trulic.Cli.OutputPolicy.md#/functions/HeartbeatDue/verify/1/row/1).
- <a id="/declarations/function/486561727462656174447565/questions/C2B58D7FC7378570FE73B41F4FACCEAD4453B2C7AC619617F7807D4FF92C7996"></a>**What should HeartbeatDue do when secondsSinceStart is 1?**
  `HeartbeatDue(1, 5, 0, 4)` returned `false`. Based on ["tenths, the 30-second limit and the quiet start", row 1](Trulic.Cli.OutputPolicy.md#/functions/HeartbeatDue/verify/1/row/1).
- <a id="/declarations/function/486561727462656174447565/questions/583DA57C4BC2594CBBBEEE225595C9FA921E86823CEABE301E41892F8CD17E5B"></a>**What should HeartbeatDue do when secondsSinceStart is 6?**
  `HeartbeatDue(6, 5, 0, 4)` returned `true`. Based on ["tenths, the 30-second limit and the quiet start", row 1](Trulic.Cli.OutputPolicy.md#/functions/HeartbeatDue/verify/1/row/1).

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

- `Trulic.Cli.OutputPolicy.HeartbeatDue` arguments · routine check · reached the input budget. Distinct inputs 70 of 70, checked 70, excluded 0, lost 0. Evaluator calls 70. Evaluator only. Sources Example 6, Boundary 58, Draw 7. Independent draws 7. Generator 4, seed 42.
- `Trulic.Cli.OutputPolicy.ProgressStyleOf` arguments · routine check · checked the full admitted domain. Population 4 before admission. Distinct inputs 4 of 4, checked 4, excluded 0, lost 0. Evaluator calls 4. Evaluator only. Sources Example 4, Draw 1. Independent draws 1. Generator 4, seed 42.
- `Trulic.Cli.OutputPolicy.AnnotationCommandOf` arguments · routine check · checked the full admitted domain. Population 3 before admission. Distinct inputs 3 of 3, checked 3, excluded 0, lost 0. Evaluator calls 3. Evaluator only. Sources Example 3, Draw 1. Independent draws 1. Generator 4, seed 42.
- Exploration · questions 3, failures 0, unresolved 1.
- Inputs from the budget 77. Evaluator calls 77, emitted calls 0, reused observations 0.
- Engine agreements 0, shared defects 0, disagreements 0. Lost inputs 0.

Exploration does not prove a claim. Counts exclude fresh confirmation, reduction and draft comparisons. One input can have several sources.

<a id="/evidence"></a>

## Module evidence

**Evidence:** 9 outcomes · 9 by rows · CC 7

**Mutation:** 13 changes · 13 caught by examples

## Trust

No trust entries.

