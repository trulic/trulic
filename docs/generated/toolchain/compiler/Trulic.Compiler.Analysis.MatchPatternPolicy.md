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
Opaque is the built-in scalar family with no literal spelling at all
(Date, Time, DateTime, Uuid, Bytes): open domains a match must still
close, and domains no literal pattern can ever hit. Unclassified is the
decline: outside the closed vocabulary this table reasons over — a
union, a shape, an entity, a generic instantiation (Option, Result,
List, Map), or any user-declared name.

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

## Functions

### `pure ClassOfType(name: String): ScalarClass`

The scalar class a Trulic type name denotes. The name is the terminal
of the subject's alias chain, so a refined alias over Integer arrives
here as "Integer". An ALLOW-LIST, never a residual: every name outside
the built-in scalar vocabulary is Unclassified, so a shape, an entity,
a union, a trait and a generic instantiation all decline by falling
through rather than by being enumerated.

**Verified behaviors:**

- **Scalar classes of type names** _[verified]_
  - `"Boolean"` == ScalarClass.Bool
  - `"Integer"` == ScalarClass.Integral
  - `"Int64"` == ScalarClass.Integral
  - `"Int32"` == ScalarClass.Integral
  - `"Decimal"` == ScalarClass.Fractional
  - `"String"` == ScalarClass.Text
  - `"Date"` == ScalarClass.Opaque
  - `"Time"` == ScalarClass.Opaque
  - `"DateTime"` == ScalarClass.Opaque
  - `"Uuid"` == ScalarClass.Opaque
  - `"Bytes"` == ScalarClass.Opaque
  - `"Void"` == ScalarClass.Unclassified
  - `"Option"` == ScalarClass.Unclassified
  - `"List"` == ScalarClass.Unclassified
  - `"Invoice"` == ScalarClass.Unclassified

### `pure ClassOfLiteral(kind: String): ScalarClass`

The scalar class a lexed literal kind denotes. None and HexByte have
no scalar class here: neither reaches an arm as a value pattern this
table can rule on, so both decline.

**Verified behaviors:**

- **Scalar classes of literal kinds** _[verified]_
  - `"Boolean"` == ScalarClass.Bool
  - `"Integer"` == ScalarClass.Integral
  - `"Decimal"` == ScalarClass.Fractional
  - `"String"` == ScalarClass.Text
  - `"None"` == ScalarClass.Unclassified
  - `"HexByte"` == ScalarClass.Unclassified

### `pure ClassifyLiteralPattern(literal: ScalarClass, subject: ScalarClass): LiteralPatternFit`

The verdict for a literal pattern of class `literal` against a subject
of class `subject`. Undetermined whenever either side is Unclassified —
the decline is total on both axes, so widening the vocabulary can only
turn declines into answers, never flip an answer. An Integral literal
over a Fractional subject is Compatible: `match d { 1 => … }` over a
Decimal is a legal constant pattern. An Opaque subject admits no literal
at all: Date, Time, DateTime, Uuid and Bytes have no constant-pattern
spelling, so every classified literal over one can never match.

**Verified behaviors:**

- **Literal pattern fit** _[verified]_
  - `(ScalarClass.Bool, ScalarClass.Bool)` == LiteralPatternFit.Compatible
  - `(ScalarClass.Integral, ScalarClass.Integral)` == LiteralPatternFit.Compatible
  - `(ScalarClass.Integral, ScalarClass.Fractional)` == LiteralPatternFit.Compatible
  - `(ScalarClass.Fractional, ScalarClass.Fractional)` == LiteralPatternFit.Compatible
  - `(ScalarClass.Text, ScalarClass.Text)` == LiteralPatternFit.Compatible
  - `(ScalarClass.Bool, ScalarClass.Integral)` == LiteralPatternFit.Incompatible
  - `(ScalarClass.Integral, ScalarClass.Bool)` == LiteralPatternFit.Incompatible
  - `(ScalarClass.Text, ScalarClass.Integral)` == LiteralPatternFit.Incompatible
  - `(ScalarClass.Integral, ScalarClass.Text)` == LiteralPatternFit.Incompatible
  - `(ScalarClass.Fractional, ScalarClass.Integral)` == LiteralPatternFit.Incompatible
  - `(ScalarClass.Fractional, ScalarClass.Text)` == LiteralPatternFit.Incompatible
  - `(ScalarClass.Text, ScalarClass.Fractional)` == LiteralPatternFit.Incompatible
  - `(ScalarClass.Text, ScalarClass.Bool)` == LiteralPatternFit.Incompatible
  - `(ScalarClass.Bool, ScalarClass.Fractional)` == LiteralPatternFit.Incompatible
  - `(ScalarClass.Bool, ScalarClass.Text)` == LiteralPatternFit.Incompatible
  - `(ScalarClass.Fractional, ScalarClass.Bool)` == LiteralPatternFit.Incompatible
  - `(ScalarClass.Integral, ScalarClass.Opaque)` == LiteralPatternFit.Incompatible
  - `(ScalarClass.Text, ScalarClass.Opaque)` == LiteralPatternFit.Incompatible
  - `(ScalarClass.Bool, ScalarClass.Opaque)` == LiteralPatternFit.Incompatible
  - `(ScalarClass.Fractional, ScalarClass.Opaque)` == LiteralPatternFit.Incompatible
  - `(ScalarClass.Opaque, ScalarClass.Opaque)` == LiteralPatternFit.Incompatible
  - `(ScalarClass.Integral, ScalarClass.Unclassified)` == LiteralPatternFit.Undetermined
  - `(ScalarClass.Unclassified, ScalarClass.Integral)` == LiteralPatternFit.Undetermined
  - `(ScalarClass.Unclassified, ScalarClass.Opaque)` == LiteralPatternFit.Undetermined
  - `(ScalarClass.Opaque, ScalarClass.Unclassified)` == LiteralPatternFit.Undetermined
  - `(ScalarClass.Unclassified, ScalarClass.Unclassified)` == LiteralPatternFit.Undetermined

### `pure ClosableByWildcard(subject: ScalarClass): Boolean`

Whether a subject of this class has a domain the value-match
exhaustiveness rule (TRULIC2102) can reason about: a closed or open
SCALAR domain, where an uncovered value is a real run-time throw and an
unguarded wildcard is the fix. Unclassified declines — a union is
TRULIC2077's, and a generic instantiation (`Option<T>`) is closed by
arms this rule cannot read. This is the SOLE gate on that rule's
domain; the analyzer keeps no second guard of its own, so mutating a
row here is observable.

The Opaque row is true and UNREACHABLE from the analyzer today: Date,
Time, DateTime, Uuid and Bytes have no literal spelling, so a match
over one carries only a wildcard (which closes it) or comparison
patterns (which TRULIC2030 owns). The row states the intent for when a
literal spelling arrives; the verify row below is its only pin.

**Verified behaviors:**

- **Which domains the value-match rule owns** _[verified]_
  - `ScalarClass.Bool` == true
  - `ScalarClass.Integral` == true
  - `ScalarClass.Fractional` == true
  - `ScalarClass.Text` == true
  - `ScalarClass.Opaque` == true
  - `ScalarClass.Unclassified` == false

