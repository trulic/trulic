# Module: Trulic.Compiler.Analysis.MatchPatternPolicy

## Rationale

> Whether a match arm's literal pattern can ever match its subject. Both
> sides reduce to a scalar class first — the literal by its lexed kind,
> the subject by the type name its alias chain terminates at — and the
> cross of the two classes decides. Anything outside the closed scalar
> vocabulary reduces to Unclassified, which yields Undetermined so the
> analyzer declines instead of guessing: a subject whose terminal is a
> union, a shape, or a type this table does not name is not refused, and
> neither is a literal kind that has no scalar class. Compiled into
> Trulic.Compiler through the checked-in bootstrap snapshot (ADR-0018).

## Unions

### `ScalarClass`

The scalar class a literal pattern or a subject type belongs to.
Opaque is the built-in scalar family with a known lowering and no
CONSTANT-PATTERN spelling: Date, Time, Instant, LocalDateTime, Duration,
CalendarDuration, Uuid
and Bytes. They are open domains a match must still close, and domains no
literal pattern can ever hit. Unclassified is the decline: outside the closed
vocabulary this table reasons over — a union, a shape, an entity, a
generic instantiation (Option, Result, List, Map), an error type, or any
user-declared name.

- **`Bool`**
- **`Integral`**
- **`Fractional`**
- **`Text`**
- **`Opaque`**
- **`Unclassified`**

### `LiteralPatternFit`

Whether a literal pattern of one class can match a subject of another.

- **`Compatible`**
- **`Incompatible`**
- **`Undetermined`**

### `LiteralRemedy`

Which remedies a TRULIC2101 message may name for a subject of a given
class. A guard and a wildcard compile for EVERY class and are not
enumerated here; this is only what a class adds to them.

The remedy is a property of the class, so it lives beside the
classification rather than as a branch in the analyzer.
LiteralPatternRemedyGateTests.EveryScalarClass_IsCoveredOrExplicitlyDeclined
derives the complete class axis and requires each class to be covered or
explicitly declined.

- **`LiteralOrComparison`**
- **`LiteralOnly`**
- **`NoLiteral`**

## Functions

### `pure ClassOfType(name: String): ScalarClass`

The scalar class a Trulic type name denotes. The name is the terminal
of the subject's alias chain, so a refined alias over Integer arrives
here as "Integer". An ALLOW-LIST: every name outside the built-in
scalar vocabulary falls through to Unclassified rather than being
enumerated as a decline.

Each row is READ from what the name lowers to, and specifically from
CsType, the only table this policy consults because it is the one that
decides what the emitter writes. Integer is Integral because CsType
emits `long` and a numeric constant pattern against it compiles; Date is
Opaque because CsType emits DateOnly, which has no constant-pattern
spelling, and so is Bytes (TrulicBytes).

ExternFault is an error record, not a scalar, and
CalendarShiftFault is a closed error union of rejection kinds.
Duration left this block when it gained its row. It emits TimeSpan,
which has no constant-pattern spelling, so it is Opaque with Date and
Time, and CalendarDuration joins them for the same reason.

BuiltInScalarClassTests derives its axis from
SymbolTable.AllBuiltInTypeNames, so a built-in added later cannot fall
through unnoticed.

**Evidence:** 13 outcomes · 13 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 13

**Mutation:** 13 variants · 13 by rows · 0 by defect · 0 by analysis · 0 by proof · 0 equivalent (Z3) · 0 equivalent (Sampled)

**Verified behaviors:**

- **Scalar classes of type names** _[verified]_
  - `"Boolean"` == ScalarClass.Bool
  - `"Integer"` == ScalarClass.Integral
  - `"Decimal"` == ScalarClass.Fractional
  - `"String"` == ScalarClass.Text
  - `"Date"` == ScalarClass.Opaque
  - `"Time"` == ScalarClass.Opaque
  - `"Instant"` == ScalarClass.Opaque
  - `"LocalDateTime"` == ScalarClass.Opaque
  - `"Uuid"` == ScalarClass.Opaque
  - `"Bytes"` == ScalarClass.Opaque
  - `"Duration"` == ScalarClass.Opaque
  - `"CalendarDuration"` == ScalarClass.Opaque
  - `"Void"` == ScalarClass.Unclassified
  - `"Option"` == ScalarClass.Unclassified
  - `"List"` == ScalarClass.Unclassified
  - `"Invoice"` == ScalarClass.Unclassified
- **The declined built-ins, so a decline is a decision** _[verified]_
  - `"ExternFault"` == ScalarClass.Unclassified
  - `"DaylightSavingFault"` == ScalarClass.Unclassified
  - `"CalendarShiftFault"` == ScalarClass.Unclassified
  - `"Collation"` == ScalarClass.Unclassified

### `pure ClassOfLiteral(kind: String): ScalarClass`

The scalar class a lexed literal kind denotes. HexByte is Integral:
`0xFF` lowers to the C# literal `0xFF`, so it fits exactly where an
Integer literal does. None declines because the parser never builds one:
`none` parses to NoneExpr, so LiteralKind.None reaches no arm.

**Evidence:** 6 outcomes · 6 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 6

**Mutation:** 6 variants · 6 by rows · 0 by defect · 0 by analysis · 0 by proof · 0 equivalent (Z3) · 0 equivalent (Sampled)

**Verified behaviors:**

- **Scalar classes of literal kinds** _[verified]_
  - `"Boolean"` == ScalarClass.Bool
  - `"Integer"` == ScalarClass.Integral
  - `"HexByte"` == ScalarClass.Integral
  - `"Decimal"` == ScalarClass.Fractional
  - `"String"` == ScalarClass.Text
  - `"None"` == ScalarClass.Unclassified

### `pure ClassifyLiteralPattern(literal: ScalarClass, subject: ScalarClass): LiteralPatternFit`

The verdict for a literal pattern of class `literal` against a subject
of class `subject`. Undetermined whenever either side is Unclassified —
the decline is total on both axes, so widening the vocabulary can only
turn declines into answers, never flip an answer. An Integral literal
over a Fractional subject is Compatible: `match d { 1 => … }` over a
Decimal is a legal constant pattern. An Opaque subject admits no literal
at all: Date, Time, Instant, LocalDateTime, Duration, Uuid and Bytes have no
constant-pattern spelling, so every classified literal over one can
never match.

The verify block below is the WHOLE 6x6 cross, not a sample: a partial
listing cannot notice a catch-all row moving a bucket.
ScalarClassCrossProductTests derives the axis from the union's own
variants and pins the per-outcome counts.

Compatible means the CLASSES agree, not that the arm will match. A
literal outside the subject's host range is a second question with a
second answer, rather than per-width classes squaring this table.

**Evidence:** 8 outcomes · 8 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 8

**Mutation:** 9 variants · 9 by rows · 0 by defect · 0 by analysis · 0 by proof · 0 equivalent (Z3) · 0 equivalent (Sampled)

**Verified behaviors:**

- **Literal pattern fit, all 36 pairs** _[verified]_
  - `(literal: ScalarClass.Bool, subject: ScalarClass.Bool)` == LiteralPatternFit.Compatible
  - `(literal: ScalarClass.Bool, subject: ScalarClass.Integral)` == LiteralPatternFit.Incompatible
  - `(literal: ScalarClass.Bool, subject: ScalarClass.Fractional)` == LiteralPatternFit.Incompatible
  - `(literal: ScalarClass.Bool, subject: ScalarClass.Text)` == LiteralPatternFit.Incompatible
  - `(literal: ScalarClass.Bool, subject: ScalarClass.Opaque)` == LiteralPatternFit.Incompatible
  - `(literal: ScalarClass.Bool, subject: ScalarClass.Unclassified)` == LiteralPatternFit.Undetermined
  - `(literal: ScalarClass.Integral, subject: ScalarClass.Bool)` == LiteralPatternFit.Incompatible
  - `(literal: ScalarClass.Integral, subject: ScalarClass.Integral)` == LiteralPatternFit.Compatible
  - `(literal: ScalarClass.Integral, subject: ScalarClass.Fractional)` == LiteralPatternFit.Compatible
  - `(literal: ScalarClass.Integral, subject: ScalarClass.Text)` == LiteralPatternFit.Incompatible
  - `(literal: ScalarClass.Integral, subject: ScalarClass.Opaque)` == LiteralPatternFit.Incompatible
  - `(literal: ScalarClass.Integral, subject: ScalarClass.Unclassified)` == LiteralPatternFit.Undetermined
  - `(literal: ScalarClass.Fractional, subject: ScalarClass.Bool)` == LiteralPatternFit.Incompatible
  - `(literal: ScalarClass.Fractional, subject: ScalarClass.Integral)` == LiteralPatternFit.Incompatible
  - `(literal: ScalarClass.Fractional, subject: ScalarClass.Fractional)` == LiteralPatternFit.Compatible
  - `(literal: ScalarClass.Fractional, subject: ScalarClass.Text)` == LiteralPatternFit.Incompatible
  - `(literal: ScalarClass.Fractional, subject: ScalarClass.Opaque)` == LiteralPatternFit.Incompatible
  - `(literal: ScalarClass.Fractional, subject: ScalarClass.Unclassified)` == LiteralPatternFit.Undetermined
  - `(literal: ScalarClass.Text, subject: ScalarClass.Bool)` == LiteralPatternFit.Incompatible
  - `(literal: ScalarClass.Text, subject: ScalarClass.Integral)` == LiteralPatternFit.Incompatible
  - `(literal: ScalarClass.Text, subject: ScalarClass.Fractional)` == LiteralPatternFit.Incompatible
  - `(literal: ScalarClass.Text, subject: ScalarClass.Text)` == LiteralPatternFit.Compatible
  - `(literal: ScalarClass.Text, subject: ScalarClass.Opaque)` == LiteralPatternFit.Incompatible
  - `(literal: ScalarClass.Text, subject: ScalarClass.Unclassified)` == LiteralPatternFit.Undetermined
  - `(literal: ScalarClass.Opaque, subject: ScalarClass.Bool)` == LiteralPatternFit.Incompatible
  - `(literal: ScalarClass.Opaque, subject: ScalarClass.Integral)` == LiteralPatternFit.Incompatible
  - `(literal: ScalarClass.Opaque, subject: ScalarClass.Fractional)` == LiteralPatternFit.Incompatible
  - `(literal: ScalarClass.Opaque, subject: ScalarClass.Text)` == LiteralPatternFit.Incompatible
  - `(literal: ScalarClass.Opaque, subject: ScalarClass.Opaque)` == LiteralPatternFit.Incompatible
  - `(literal: ScalarClass.Opaque, subject: ScalarClass.Unclassified)` == LiteralPatternFit.Undetermined
  - `(literal: ScalarClass.Unclassified, subject: ScalarClass.Bool)` == LiteralPatternFit.Undetermined
  - `(literal: ScalarClass.Unclassified, subject: ScalarClass.Integral)` == LiteralPatternFit.Undetermined
  - `(literal: ScalarClass.Unclassified, subject: ScalarClass.Fractional)` == LiteralPatternFit.Undetermined
  - `(literal: ScalarClass.Unclassified, subject: ScalarClass.Text)` == LiteralPatternFit.Undetermined
  - `(literal: ScalarClass.Unclassified, subject: ScalarClass.Opaque)` == LiteralPatternFit.Undetermined
  - `(literal: ScalarClass.Unclassified, subject: ScalarClass.Unclassified)` == LiteralPatternFit.Undetermined

### `pure ClosableByWildcard(subject: ScalarClass): Boolean`

Whether a subject of this class has a domain the value-match
exhaustiveness rule (TRULIC2102) can reason about: a closed or open
SCALAR domain, where an uncovered value is a real run-time throw and an
unguarded wildcard is the fix. Unclassified declines — a union is
TRULIC2077's, and a generic instantiation (`Option<T>`) is closed by
arms this rule cannot read. This is the SOLE gate on that rule's
domain; the analyzer keeps no second guard of its own, so mutating a
row here is observable.

The Opaque row is true and REACHED by a program that COMPILES, which is
the only kind that can support a claim about a run-time throw: a
destructuring arm over the subject's own members, for every Opaque name.
Emitted, compiled and EXECUTED by
ValueMatchExhaustivenessE2ETests.OpaqueSubject_ReachesTheSynthesisedThrow.

**Evidence:** 2 outcomes · 2 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 2

**Mutation:** no variants

**Verified behaviors:**

- **Which domains the value-match rule owns** _[verified]_
  - `ScalarClass.Bool` == true
  - `ScalarClass.Integral` == true
  - `ScalarClass.Fractional` == true
  - `ScalarClass.Text` == true
  - `ScalarClass.Opaque` == true
  - `ScalarClass.Unclassified` == false

### `pure RemediesFor(subject: ScalarClass): LiteralRemedy`

The remedies a TRULIC2101 message may name, beyond the guard and the
wildcard that compile for every class. MEASURED by emitting each
candidate and asking Roslyn, never inferred from the class's name:

  class        same-type literal   comparison pattern
  Bool         compiles            CS8781
  Text         compiles            CS8781
  Integral     compiles            compiles
  Fractional   compiles            compiles
  Opaque       no spelling exists  CS9135

A relational C# pattern applies only to primitives that order, so `bool`
and `string` reject one outright and an Opaque host type rejects it as
non-primitive. Advising a comparison for those three names a remedy the
emitter cannot lower, on a non-overridable error.

Unclassified reaches NoLiteral but is unreachable in practice:
ClassifyLiteralPattern answers Undetermined for it, so no diagnostic is
produced and no advice is asked for.

LiteralPatternRemedyGateTests.EveryAdvisedAndUnadvisedRemedy_AgreesWithEmission
re-takes this measurement for every built-in subject in each covered class.

**Evidence:** 5 outcomes · 5 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 5

**Mutation:** 5 variants · 5 by rows · 0 by defect · 0 by analysis · 0 by proof · 0 equivalent (Z3) · 0 equivalent (Sampled)

**Verified behaviors:**

- **Which remedies compile, per subject class** _[verified]_
  - `ScalarClass.Bool` == LiteralRemedy.LiteralOnly
  - `ScalarClass.Text` == LiteralRemedy.LiteralOnly
  - `ScalarClass.Integral` == LiteralRemedy.LiteralOrComparison
  - `ScalarClass.Fractional` == LiteralRemedy.LiteralOrComparison
  - `ScalarClass.Opaque` == LiteralRemedy.NoLiteral
  - `ScalarClass.Unclassified` == LiteralRemedy.NoLiteral

## Module evidence

**Evidence:** 34 outcomes · 34 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 34

**Mutation:** 33 variants · 33 by rows · 0 by defect · 0 by analysis · 0 by proof · 0 equivalent (Z3) · 0 equivalent (Sampled)

## Trust

**Totals:** 34 outcomes · 34 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 34; mutation: 33 variants · 33 by rows · 0 by defect · 0 by analysis · 0 by proof · 0 equivalent (Z3) · 0 equivalent (Sampled)

No trust entries.

