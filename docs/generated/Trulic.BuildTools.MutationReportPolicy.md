# Module: Trulic.BuildTools.MutationReportPolicy

## Functions

### `pure Detected(status: String): Boolean`

Whether a status contributes to the detected count.

**Verified behaviors:**

- **Detection vocabulary** _[verified]_
  - `"Killed"` == true
  - `"Timeout"` == true
  - `"Survived"` == false
  - `"NoCoverage"` == false
  - `"CompileError"` == false
  - `"Ignored"` == false
  - `"Pending"` == false

### `pure Scored(status: String): Boolean`

Whether a status contributes to the score denominator.

**Verified behaviors:**

- **Score vocabulary** _[verified]_
  - `"Killed"` == true
  - `"Timeout"` == true
  - `"Survived"` == true
  - `"NoCoverage"` == true
  - `"CompileError"` == false
  - `"Ignored"` == false
  - `"Pending"` == false

### `pure MatrixComplete(result: String): Boolean`

The matrix result must positively establish success.

**Verified behaviors:**

- **Matrix vocabulary** _[verified]_
  - `"success"` == true
  - `"failure"` == false
  - `"cancelled"` == false
  - `"skipped"` == false
  - `""` == false

### `pure FloorFault(faults: Integer, score: Decimal, floor: Decimal): Boolean`

The floor applies only after all completeness faults have been collected.

**Verified behaviors:**

- **Floor precedence** _[verified]_
  - `(0, score: 64.0, floor: 65.0)` == true
  - `(0, score: 65.0, floor: 65.0)` == false
  - `(0, score: 66.0, floor: 65.0)` == false
  - `(1, score: 64.0, floor: 65.0)` == false

### `pure MayWrite(faults: Integer): Boolean`

Only an aggregate without faults may rewrite the publication surface.

**Verified behaviors:**

- **Publication permission** _[verified]_
  - `0` == true
  - `1` == false
  - `4` == false

### `pure Complete(status: String): Boolean`

**Verified behaviors:**

- **Completed vocabulary** _[verified]_
  - `"Killed"` == true
  - `"Timeout"` == true
  - `"Survived"` == true
  - `"NoCoverage"` == true
  - `"CompileError"` == true
  - `"Ignored"` == true
  - `"Pending"` == false
  - `"Future"` == false

### `pure ReportFault(known: Boolean, mutants: Integer, scored: Integer): String`

**Verified behaviors:**

- **Report precedence** _[verified]_
  - `(true, mutants: 0, scored: 0)` == "empty"
  - `(false, mutants: 1, scored: 0)` == "incomplete"
  - `(false, mutants: 2, scored: 1)` == "incomplete"
  - `(true, mutants: 1, scored: 0)` == "unscored"
  - `(true, mutants: 1, scored: 1)` == ""

### `pure ReportComplete(known: Boolean, scored: Integer): Boolean`

**Verified behaviors:**

- **Shared completeness** _[verified]_
  - `(true, 1)` == true
  - `(false, 1)` == false
  - `(true, 0)` == false

### `pure MarkerValid(matched: Boolean, starts: Integer, ends: Integer): Boolean`

**Verified behaviors:**

- **Marker halves** _[verified]_
  - `(true, starts: 1, ends: 1)` == true
  - `(false, starts: 1, ends: 1)` == false
  - `(true, starts: 2, ends: 1)` == false
  - `(true, starts: 1, ends: 2)` == false

### `pure ShardsComplete(actual: Integer, expected: Integer, reports: Integer, namesMatch: Boolean): Boolean`

**Verified behaviors:**

- **Shard population** _[verified]_
  - `(actual: 20, expected: 20, reports: 20, namesMatch: true)` == true
  - `(actual: 20, expected: 20, reports: 20, namesMatch: false)` == false
  - `(actual: 19, expected: 20, reports: 20, namesMatch: true)` == false
  - `(actual: 21, expected: 20, reports: 21, namesMatch: true)` == false
  - `(actual: 20, expected: 20, reports: 21, namesMatch: true)` == false
  - `(actual: 20, expected: 20, reports: 19, namesMatch: true)` == false

### `pure HasScore(scored: Integer): Boolean`

**Verified behaviors:**

- **Score population** _[verified]_
  - `0` == false
  - `1` == true

### `pure MarkersComplete(absent: Integer): Boolean`

**Verified behaviors:**

- **Marker population** _[verified]_
  - `0` == true
  - `1` == false

### `pure Badge(score: Decimal): String`

**Verified behaviors:**

- **Badge boundaries** _[verified]_
  - `49.0` == "red"
  - `50.0` == "orange"
  - `60.0` == "yellow"
  - `70.0` == "yellowgreen"
  - `80.0` == "brightgreen"

### `pure Overlaps(start: Integer, end: Integer, otherStart: Integer, otherEnd: Integer): Boolean`

**Verified behaviors:**

- **Marker overlap** _[verified]_
  - `(start: 0, end: 1, otherStart: 0, otherEnd: 0)` == false
  - `(start: 0, end: 4, otherStart: 3, otherEnd: 7)` == true
  - `(start: 0, end: 4, otherStart: 4, otherEnd: 7)` == false
  - `(start: 4, end: 7, otherStart: 0, otherEnd: 3)` == false
  - `(start: 0, end: 7, otherStart: 2, otherEnd: 4)` == true

### `pure TargetMet(score: Decimal, target: Decimal): Boolean`

**Verified behaviors:**

- **Shard target** _[verified]_
  - `(score: 89.0, target: 90.0)` == false
  - `(score: 90.0, target: 90.0)` == true
  - `(score: 91.0, target: 90.0)` == true

## Trust

No trust entries.

