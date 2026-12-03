# Module: Trulic.BuildTools.MutationReportPolicy

**Claims:** verified

## Functions

<a id="/declarations/function/4465746563746564"></a>

### `pure Detected`(status: `String`): `Boolean`

Whether a status contributes to the detected count.

**Rule:** `status == "Killed" || status == "Timeout"`

**Called by Trulic functions:** [Trulic.BuildTools.MutationReportPolicy.Scored](Trulic.BuildTools.MutationReportPolicy.md#/declarations/function/53636f726564)

**Verified behaviors:**

- **Detection vocabulary** _[verified]_ — listed examples checked
  - `"Killed"` == true
  - `"Timeout"` == true
  - `"Survived"` == false
  - `"NoCoverage"` == false
  - `"CompileError"` == false
  - `"Ignored"` == false
  - `"Pending"` == false

**Evidence:** no decision · CC 1

**Mutation:** 3 variants · 3 by rows

<a id="/declarations/function/53636f726564"></a>

### `pure Scored`(status: `String`): `Boolean`

Whether a status contributes to the score denominator.

**Rule:** `Detected(status) || status == "Survived" || status == "NoCoverage"`

**Calls:** [Trulic.BuildTools.MutationReportPolicy.Detected](Trulic.BuildTools.MutationReportPolicy.md#/declarations/function/4465746563746564)

**Called by Trulic functions:** [Trulic.BuildTools.MutationReportPolicy.Complete](Trulic.BuildTools.MutationReportPolicy.md#/declarations/function/436f6d706c657465)

**Verified behaviors:**

- **Score vocabulary** _[verified]_ — listed examples checked
  - `"Killed"` == true
  - `"Timeout"` == true
  - `"Survived"` == true
  - `"NoCoverage"` == true
  - `"CompileError"` == false
  - `"Ignored"` == false
  - `"Pending"` == false

**Evidence:** no decision · CC 1

**Mutation:** 4 variants · 4 by rows

<a id="/declarations/function/4d6174726978436f6d706c657465"></a>

### `pure MatrixComplete`(result: `String`): `Boolean`

The matrix result must positively establish success.

**Rule:** `result == "success"`

**Verified behaviors:**

- **Matrix vocabulary** _[verified]_ — listed examples checked
  - `"success"` == true
  - `"failure"` == false
  - `"cancelled"` == false
  - `"skipped"` == false
  - `""` == false

**Evidence:** no decision · CC 1

**Mutation:** 1 variants · 1 by rows

<a id="/declarations/function/466c6f6f724661756c74"></a>

### `pure FloorFault`(faults: `Integer`, score: `Rational`, floor: `Rational`): `Boolean`

The floor applies only after all completeness faults have been collected.

**Rule:** `faults == 0 && score < floor`

**Verified behaviors:**

- **Floor precedence** _[verified]_ — listed examples checked
  - `(0, score: 64.0, floor: 65.0)` == true
  - `(0, score: 65.0, floor: 65.0)` == false
  - `(0, score: 66.0, floor: 65.0)` == false
  - `(1, score: 64.0, floor: 65.0)` == false

**Evidence:** no decision · CC 1

**Mutation:** 4 variants · 4 by rows

<a id="/declarations/function/4d61795772697465"></a>

### `pure MayWrite`(faults: `Integer`): `Boolean`

Only an aggregate without faults may rewrite the publication surface.

**Rule:** `faults == 0`

**Verified behaviors:**

- **Publication permission** _[verified]_ — listed examples checked
  - `0` == true
  - `1` == false
  - `4` == false

**Evidence:** no decision · CC 1

**Mutation:** 1 variants · 1 by rows

<a id="/declarations/function/436f6d706c657465"></a>

### `pure Complete`(status: `String`): `Boolean`

**Rule:** `Scored(status) || status == "CompileError" || status == "Ignored"`

**Calls:** [Trulic.BuildTools.MutationReportPolicy.Scored](Trulic.BuildTools.MutationReportPolicy.md#/declarations/function/53636f726564)

**Verified behaviors:**

- **Completed vocabulary** _[verified]_ — listed examples checked
  - `"Killed"` == true
  - `"Timeout"` == true
  - `"Survived"` == true
  - `"NoCoverage"` == true
  - `"CompileError"` == true
  - `"Ignored"` == true
  - `"Pending"` == false
  - `"Future"` == false

**Evidence:** no decision · CC 1

**Mutation:** 4 variants · 4 by rows

<a id="/declarations/function/5265706f72744661756c74"></a>

### `pure ReportFault`(known: `Boolean`, mutants: `Integer`, scored: `Integer`): `String`

**Rule:** `if (mutants == 0) { "empty" } else { if (!known) { "incomplete" } else { if (!ReportComplete(known, scored)) { "unscored" } else { "" } } }`

**Calls:** [Trulic.BuildTools.MutationReportPolicy.ReportComplete](Trulic.BuildTools.MutationReportPolicy.md#/declarations/function/5265706f7274436f6d706c657465)

**Verified behaviors:**

- **Report precedence** _[verified]_ — listed examples checked
  - `(true, mutants: 0, scored: 0)` == "empty"
  - `(false, mutants: 1, scored: 0)` == "incomplete"
  - `(false, mutants: 2, scored: 1)` == "incomplete"
  - `(true, mutants: 1, scored: 0)` == "unscored"
  - `(true, mutants: 1, scored: 1)` == ""

**Evidence:** 6 outcomes · 6 by rows · CC 4

**Mutation:** 4 variants · 4 by rows

<a id="/declarations/function/5265706f7274436f6d706c657465"></a>

### `pure ReportComplete`(known: `Boolean`, scored: `Integer`): `Boolean`

**Rule:** `known && HasScore(scored)`

**Calls:** [Trulic.BuildTools.MutationReportPolicy.HasScore](Trulic.BuildTools.MutationReportPolicy.md#/declarations/function/48617353636f7265)

**Called by Trulic functions:** [Trulic.BuildTools.MutationReportPolicy.ReportFault](Trulic.BuildTools.MutationReportPolicy.md#/declarations/function/5265706f72744661756c74)

**Verified behaviors:**

- **Shared completeness** _[verified]_ — listed examples checked
  - `(true, 1)` == true
  - `(false, 1)` == false
  - `(true, 0)` == false

**Evidence:** no decision · CC 1

**Mutation:** 1 variants · 1 by rows

<a id="/declarations/function/4d61726b657256616c6964"></a>

### `pure MarkerValid`(matched: `Boolean`, starts: `Integer`, ends: `Integer`): `Boolean`

**Rule:** `matched && starts == 1 && ends == 1`

**Verified behaviors:**

- **Marker halves** _[verified]_ — listed examples checked
  - `(true, starts: 1, ends: 1)` == true
  - `(false, starts: 1, ends: 1)` == false
  - `(true, starts: 2, ends: 1)` == false
  - `(true, starts: 1, ends: 2)` == false

**Evidence:** no decision · CC 1

**Mutation:** 5 variants · 4 by rows · 1 equivalent (Z3)

<a id="/declarations/function/536861726473436f6d706c657465"></a>

### `pure ShardsComplete`(actual: `Integer`, expected: `Integer`, reports: `Integer`, namesMatch: `Boolean`): `Boolean`

**Rule:** `actual == expected && reports == expected && namesMatch`

**Verified behaviors:**

- **Shard population** _[verified]_ — listed examples checked
  - `(actual: 20, expected: 20, reports: 20, namesMatch: true)` == true
  - `(actual: 20, expected: 20, reports: 20, namesMatch: false)` == false
  - `(actual: 19, expected: 20, reports: 20, namesMatch: true)` == false
  - `(actual: 21, expected: 20, reports: 21, namesMatch: true)` == false
  - `(actual: 20, expected: 20, reports: 21, namesMatch: true)` == false
  - `(actual: 20, expected: 20, reports: 19, namesMatch: true)` == false

**Evidence:** no decision · CC 1

**Mutation:** 6 variants · 4 by rows · 2 equivalent (Z3)

<a id="/declarations/function/48617353636f7265"></a>

### `pure HasScore`(scored: `Integer`): `Boolean`

**Rule:** `scored > 0`

**Called by Trulic functions:** [Trulic.BuildTools.MutationReportPolicy.ReportComplete](Trulic.BuildTools.MutationReportPolicy.md#/declarations/function/5265706f7274436f6d706c657465)

**Verified behaviors:**

- **Score population** _[verified]_ — listed examples checked
  - `0` == false
  - `1` == true

**Evidence:** no decision · CC 1

**Mutation:** 1 variants · 1 by rows

<a id="/declarations/function/4d61726b657273436f6d706c657465"></a>

### `pure MarkersComplete`(absent: `Integer`): `Boolean`

**Rule:** `absent == 0`

**Verified behaviors:**

- **Marker population** _[verified]_ — listed examples checked
  - `0` == true
  - `1` == false

**Evidence:** no decision · CC 1

**Mutation:** 1 variants · 1 by rows

<a id="/declarations/function/4261646765"></a>

### `pure Badge`(score: `Rational`): `String`

**Rule:** `if (score < 50.0) { "red" } else { if (score < 60.0) { "orange" } else { if (score < 70.0) { "yellow" } else { if (score < 80.0) { "yellowgreen" } else { "brightgreen" } } } }`

**Verified behaviors:**

- **Badge boundaries** _[verified]_ — listed examples checked
  - `49.0` == "red"
  - `50.0` == "orange"
  - `60.0` == "yellow"
  - `70.0` == "yellowgreen"
  - `80.0` == "brightgreen"

**Evidence:** 8 outcomes · 8 by rows · CC 5

**Mutation:** 4 variants · 4 by rows

<a id="/declarations/function/4f7665726c617073"></a>

### `pure Overlaps`(start: `Integer`, end: `Integer`, otherStart: `Integer`, otherEnd: `Integer`): `Boolean`

**Rule:** `start < otherEnd && otherStart < end`

**Verified behaviors:**

- **Marker overlap** _[verified]_ — listed examples checked
  - `(start: 0, end: 1, otherStart: 0, otherEnd: 0)` == false
  - `(start: 0, end: 4, otherStart: 3, otherEnd: 7)` == true
  - `(start: 0, end: 4, otherStart: 4, otherEnd: 7)` == false
  - `(start: 4, end: 7, otherStart: 0, otherEnd: 3)` == false
  - `(start: 0, end: 7, otherStart: 2, otherEnd: 4)` == true

**Evidence:** no decision · CC 1

**Mutation:** 6 variants · 6 by rows

<a id="/declarations/function/5461726765744d6574"></a>

### `pure TargetMet`(score: `Rational`, target: `Rational`): `Boolean`

**Rule:** `score >= target`

**Verified behaviors:**

- **Shard target** _[verified]_ — listed examples checked
  - `(score: 89.0, target: 90.0)` == false
  - `(score: 90.0, target: 90.0)` == true
  - `(score: 91.0, target: 90.0)` == true

**Evidence:** no decision · CC 1

**Mutation:** 2 variants · 2 by rows

<a id="/declarations/function/53636f7265"></a>

### `pure Score`(detected: `Integer`, scored: `Integer`): `Option<Rational>`

An absent denominator is missing evidence, distinct from a measured zero score.

**Rule:** `if (scored > 0) { Some(detected * 100.0 / scored) } else { None }`

**Verified behaviors:**

- **exact ratios and absence** _[verified]_ — listed examples checked
  - `(detected: 2, scored: 3)` == Some(200.0 / 3.0) — inferred: `Some(200.0 / 3.0): Option<Rational>`
  - `(detected: 0, scored: 3)` == Some(0.0)
  - `(detected: 13, scored: 20)` == Some(65.0)
  - `(detected: 0, scored: 0)` == None — inferred: `None: Option<Rational>`
  - `(detected: 0, scored: -1)` == None — inferred: `None: Option<Rational>`

**Evidence:** 2 outcomes · 2 by rows · CC 2

**Mutation:** 4 variants · 3 by rows · 1 by analysis

<a id="/declarations/function/53756d6d61727950657263656e74616765"></a>

### `pure SummaryPercentage`(score: `Rational`): `Rational`

**Rule:** `score rounded HalfEven to 2`

**Verified behaviors:**

- **two display places** _[verified]_ — listed examples checked
  - `65.445` == 65.44
  - `65.455` == 65.46
  - `100.0` == 100.0

**Evidence:** no decision · CC 1

**Mutation:** 3 variants · 3 by rows

<a id="/declarations/function/426164676550657263656e74616765"></a>

### `pure BadgePercentage`(score: `Rational`): `Rational`

**Rule:** `score rounded HalfEven to 1`

**Verified behaviors:**

- **one display place** _[verified]_ — listed examples checked
  - `65.45` == 65.4
  - `65.55` == 65.6
  - `66.45` == 66.4
  - `66.95` == 67.0
  - `100.0` == 100.0

**Evidence:** no decision · CC 1

**Mutation:** 3 variants · 3 by rows

<a id="/declarations/function/57686f6c6550657263656e74616765"></a>

### `pure WholePercentage`(score: `Rational`): `Rational`

**Rule:** `score rounded HalfEven to 0`

**Verified behaviors:**

- **whole display point** _[verified]_ — listed examples checked
  - `64.5` == 64.0
  - `65.5` == 66.0
  - `100.0` == 100.0

**Evidence:** no decision · CC 1

**Mutation:** 2 variants · 2 by rows

## Module evidence

**Evidence:** 16 outcomes · 16 by rows · CC 27

**Mutation:** 59 variants · 55 by rows · 1 by analysis · 3 equivalent (Z3)

## Trust

No trust entries.

