# Module: Trulic.BuildTools.MutationReportPolicy

## Functions

### `pure Detected(status: String): Boolean`

Whether a status contributes to the detected count.

**Evidence:** 0 outcomes · 0 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 1

**Mutation:** 3 variants · 3 by rows · 0 by defect · 0 by analysis · 0 by proof · 0 equivalent (Z3) · 0 equivalent (Sampled)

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

**Evidence:** 0 outcomes · 0 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 1

**Mutation:** 4 variants · 4 by rows · 0 by defect · 0 by analysis · 0 by proof · 0 equivalent (Z3) · 0 equivalent (Sampled)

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

**Evidence:** 0 outcomes · 0 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 1

**Mutation:** 1 variants · 1 by rows · 0 by defect · 0 by analysis · 0 by proof · 0 equivalent (Z3) · 0 equivalent (Sampled)

**Verified behaviors:**

- **Matrix vocabulary** _[verified]_
  - `"success"` == true
  - `"failure"` == false
  - `"cancelled"` == false
  - `"skipped"` == false
  - `""` == false

### `pure FloorFault(faults: Integer, score: Decimal, floor: Decimal): Boolean`

The floor applies only after all completeness faults have been collected.

**Evidence:** 0 outcomes · 0 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 1

**Mutation:** 4 variants · 4 by rows · 0 by defect · 0 by analysis · 0 by proof · 0 equivalent (Z3) · 0 equivalent (Sampled)

**Verified behaviors:**

- **Floor precedence** _[verified]_
  - `(0, 64.0, 65.0)` == true
  - `(0, 65.0, 65.0)` == false
  - `(0, 66.0, 65.0)` == false
  - `(1, 64.0, 65.0)` == false

### `pure MayWrite(faults: Integer): Boolean`

Only an aggregate without faults may rewrite the publication surface.

**Evidence:** 0 outcomes · 0 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 1

**Mutation:** 1 variants · 1 by rows · 0 by defect · 0 by analysis · 0 by proof · 0 equivalent (Z3) · 0 equivalent (Sampled)

**Verified behaviors:**

- **Publication permission** _[verified]_
  - `0` == true
  - `1` == false
  - `4` == false

### `pure Complete(status: String): Boolean`

**Evidence:** 0 outcomes · 0 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 1

**Mutation:** 4 variants · 4 by rows · 0 by defect · 0 by analysis · 0 by proof · 0 equivalent (Z3) · 0 equivalent (Sampled)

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

**Evidence:** 6 outcomes · 6 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 4

**Mutation:** 4 variants · 4 by rows · 0 by defect · 0 by analysis · 0 by proof · 0 equivalent (Z3) · 0 equivalent (Sampled)

**Verified behaviors:**

- **Report precedence** _[verified]_
  - `(true, 0, 0)` == "empty"
  - `(false, 1, 0)` == "incomplete"
  - `(false, 2, 1)` == "incomplete"
  - `(true, 1, 0)` == "unscored"
  - `(true, 1, 1)` == ""

### `pure ReportComplete(known: Boolean, scored: Integer): Boolean`

**Evidence:** 0 outcomes · 0 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 1

**Mutation:** 1 variants · 1 by rows · 0 by defect · 0 by analysis · 0 by proof · 0 equivalent (Z3) · 0 equivalent (Sampled)

**Verified behaviors:**

- **Shared completeness** _[verified]_
  - `(true, 1)` == true
  - `(false, 1)` == false
  - `(true, 0)` == false

### `pure MarkerValid(matched: Boolean, starts: Integer, ends: Integer): Boolean`

**Evidence:** 0 outcomes · 0 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 1

**Mutation:** 5 variants · 4 by rows · 0 by defect · 0 by analysis · 0 by proof · 1 equivalent (Z3) · 0 equivalent (Sampled)

**Verified behaviors:**

- **Marker halves** _[verified]_
  - `(true, 1, 1)` == true
  - `(false, 1, 1)` == false
  - `(true, 2, 1)` == false
  - `(true, 1, 2)` == false

### `pure ShardsComplete(actual: Integer, expected: Integer, reports: Integer, namesMatch: Boolean): Boolean`

**Evidence:** 0 outcomes · 0 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 1

**Mutation:** 6 variants · 4 by rows · 0 by defect · 0 by analysis · 0 by proof · 2 equivalent (Z3) · 0 equivalent (Sampled)

**Verified behaviors:**

- **Shard population** _[verified]_
  - `(20, 20, 20, true)` == true
  - `(20, 20, 20, false)` == false
  - `(19, 20, 20, true)` == false
  - `(21, 20, 21, true)` == false
  - `(20, 20, 21, true)` == false
  - `(20, 20, 19, true)` == false

### `pure HasScore(scored: Integer): Boolean`

**Evidence:** 0 outcomes · 0 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 1

**Mutation:** 1 variants · 1 by rows · 0 by defect · 0 by analysis · 0 by proof · 0 equivalent (Z3) · 0 equivalent (Sampled)

**Verified behaviors:**

- **Score population** _[verified]_
  - `0` == false
  - `1` == true

### `pure MarkersComplete(absent: Integer): Boolean`

**Evidence:** 0 outcomes · 0 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 1

**Mutation:** 1 variants · 1 by rows · 0 by defect · 0 by analysis · 0 by proof · 0 equivalent (Z3) · 0 equivalent (Sampled)

**Verified behaviors:**

- **Marker population** _[verified]_
  - `0` == true
  - `1` == false

### `pure Badge(score: Decimal): String`

**Evidence:** 8 outcomes · 8 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 5

**Mutation:** 4 variants · 4 by rows · 0 by defect · 0 by analysis · 0 by proof · 0 equivalent (Z3) · 0 equivalent (Sampled)

**Verified behaviors:**

- **Badge boundaries** _[verified]_
  - `49.0` == "red"
  - `50.0` == "orange"
  - `60.0` == "yellow"
  - `70.0` == "yellowgreen"
  - `80.0` == "brightgreen"

### `pure Overlaps(start: Integer, end: Integer, otherStart: Integer, otherEnd: Integer): Boolean`

**Evidence:** 0 outcomes · 0 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 1

**Mutation:** 6 variants · 6 by rows · 0 by defect · 0 by analysis · 0 by proof · 0 equivalent (Z3) · 0 equivalent (Sampled)

**Verified behaviors:**

- **Marker overlap** _[verified]_
  - `(0, 1, 0, 0)` == false
  - `(0, 4, 3, 7)` == true
  - `(0, 4, 4, 7)` == false
  - `(4, 7, 0, 3)` == false
  - `(0, 7, 2, 4)` == true

### `pure TargetMet(score: Decimal, target: Decimal): Boolean`

**Evidence:** 0 outcomes · 0 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 1

**Mutation:** 2 variants · 2 by rows · 0 by defect · 0 by analysis · 0 by proof · 0 equivalent (Z3) · 0 equivalent (Sampled)

**Verified behaviors:**

- **Shard target** _[verified]_
  - `(89.0, 90.0)` == false
  - `(90.0, 90.0)` == true
  - `(91.0, 90.0)` == true

## Module evidence

**Evidence:** 14 outcomes · 14 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 22

**Mutation:** 47 variants · 44 by rows · 0 by defect · 0 by analysis · 0 by proof · 3 equivalent (Z3) · 0 equivalent (Sampled)

## Trust

**Totals:** 14 outcomes · 14 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 22; mutation: 47 variants · 44 by rows · 0 by defect · 0 by analysis · 0 by proof · 3 equivalent (Z3) · 0 equivalent (Sampled)

No trust entries.

