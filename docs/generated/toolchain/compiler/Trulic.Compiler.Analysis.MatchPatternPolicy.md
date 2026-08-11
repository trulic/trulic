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
literal spelling at all (Date, Time, DateTime, Uuid, Bytes):
open domains a match must still close, and domains no literal pattern
can ever hit. Unclassified is the decline: outside the closed
vocabulary this table reasons over — a union, a shape, an entity, a
generic instantiation (Option, Result, List, Map), an error type, a
built-in name with no lowering to read, or any user-declared name.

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

Each row is READ from what the name lowers to, never taken from the
name, AND from the table that governs EMISSION. Byte is Integral
because CsType emits `Byte` and a numeric constant pattern against it
compiles; Date is Opaque because CsType emits DateOnly, which has no
constant-pattern spelling. Note Bytes (byte[]) and Byte (the 8-bit
scalar) are one letter apart and a different class.

CsType is the only table this policy consults, because it is the one
that decides what the emitter writes.

The DECLINES are decisions, each for a stated reason. Money, Duration,
Quantity, Sku, Email, Weight, Length and Volume have no CsType row, so
they emit as an undeclared C# name (#675) and nothing determines
whether a literal could match one; ExternFault is an error record with
fields, not a scalar.

The test for all eight is the WILDCARD-ONLY match: `match m { _ => 0 }`
over a Money or a Duration is CS0246 before any literal is involved, so
refusing a literal arm there gives a false reason for a program broken
elsewhere, and reporting an unclosed match promises a runtime the code
never reaches. Guessing a class for one of the eight would spend a
non-overridable error on invented semantics, for a program that cannot
compile anyway. Decimal and Date are the controls — their wildcard-only
programs compile clean and only their literal arms fail, which is why
this function classifies both.
BuiltInScalarClassTests derives its axis from
SymbolTable.AllBuiltInTypeNames, so a built-in added later cannot fall
through unnoticed.

**Verified behaviors:**

- **Scalar classes of type names** _[verified]_
  - `"Boolean"` == ScalarClass.Bool
  - `"Integer"` == ScalarClass.Integral
  - `"Int64"` == ScalarClass.Integral
  - `"Int32"` == ScalarClass.Integral
  - `"Byte"` == ScalarClass.Integral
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
- **The declined built-ins, so a decline is a decision** _[verified]_
  - `"Money"` == ScalarClass.Unclassified
  - `"Duration"` == ScalarClass.Unclassified
  - `"Quantity"` == ScalarClass.Unclassified
  - `"Sku"` == ScalarClass.Unclassified
  - `"Email"` == ScalarClass.Unclassified
  - `"Weight"` == ScalarClass.Unclassified
  - `"Length"` == ScalarClass.Unclassified
  - `"Volume"` == ScalarClass.Unclassified
  - `"ExternFault"` == ScalarClass.Unclassified

### `pure ClassOfLiteral(kind: String): ScalarClass`

The scalar class a lexed literal kind denotes. HexByte is Integral:
`0xFF` parses in pattern position and lowers to the C# literal `0xFF`,
a numeric constant pattern, so it fits exactly where an Integer literal
does. None declines because the parser never builds one — `none` lexes
to its own token and parses to NoneExpr, so LiteralKind.None reaches no
arm.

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
at all: Date, Time, DateTime, Uuid and Bytes have no
constant-pattern spelling, so every classified literal over one can
never match.

The verify block below is the WHOLE 6x6 cross, not a sample: a partial
listing cannot notice a catch-all row moving a bucket. Exact per-outcome
counts (5 Compatible, 20 Incompatible, 11 Undetermined) are pinned by
ScalarClassCrossProductTests, which DERIVES the axis from the union's
own variants, so a case added to ScalarClass fails rather than landing
silently in the `(_, _)` row.

Compatible does not mean the arm will match — only that the CLASSES
agree. A literal outside the subject's host range is refused separately
(TransitionAnalyzer.LiteralOutsideHostRange); representability is a
second question and gets a second answer, rather than per-width scalar
classes squaring this table.

**Verified behaviors:**

- **Literal pattern fit, all 36 pairs** _[verified]_
  - `(ScalarClass.Bool, ScalarClass.Bool)` == LiteralPatternFit.Compatible
  - `(ScalarClass.Bool, ScalarClass.Integral)` == LiteralPatternFit.Incompatible
  - `(ScalarClass.Bool, ScalarClass.Fractional)` == LiteralPatternFit.Incompatible
  - `(ScalarClass.Bool, ScalarClass.Text)` == LiteralPatternFit.Incompatible
  - `(ScalarClass.Bool, ScalarClass.Opaque)` == LiteralPatternFit.Incompatible
  - `(ScalarClass.Bool, ScalarClass.Unclassified)` == LiteralPatternFit.Undetermined
  - `(ScalarClass.Integral, ScalarClass.Bool)` == LiteralPatternFit.Incompatible
  - `(ScalarClass.Integral, ScalarClass.Integral)` == LiteralPatternFit.Compatible
  - `(ScalarClass.Integral, ScalarClass.Fractional)` == LiteralPatternFit.Compatible
  - `(ScalarClass.Integral, ScalarClass.Text)` == LiteralPatternFit.Incompatible
  - `(ScalarClass.Integral, ScalarClass.Opaque)` == LiteralPatternFit.Incompatible
  - `(ScalarClass.Integral, ScalarClass.Unclassified)` == LiteralPatternFit.Undetermined
  - `(ScalarClass.Fractional, ScalarClass.Bool)` == LiteralPatternFit.Incompatible
  - `(ScalarClass.Fractional, ScalarClass.Integral)` == LiteralPatternFit.Incompatible
  - `(ScalarClass.Fractional, ScalarClass.Fractional)` == LiteralPatternFit.Compatible
  - `(ScalarClass.Fractional, ScalarClass.Text)` == LiteralPatternFit.Incompatible
  - `(ScalarClass.Fractional, ScalarClass.Opaque)` == LiteralPatternFit.Incompatible
  - `(ScalarClass.Fractional, ScalarClass.Unclassified)` == LiteralPatternFit.Undetermined
  - `(ScalarClass.Text, ScalarClass.Bool)` == LiteralPatternFit.Incompatible
  - `(ScalarClass.Text, ScalarClass.Integral)` == LiteralPatternFit.Incompatible
  - `(ScalarClass.Text, ScalarClass.Fractional)` == LiteralPatternFit.Incompatible
  - `(ScalarClass.Text, ScalarClass.Text)` == LiteralPatternFit.Compatible
  - `(ScalarClass.Text, ScalarClass.Opaque)` == LiteralPatternFit.Incompatible
  - `(ScalarClass.Text, ScalarClass.Unclassified)` == LiteralPatternFit.Undetermined
  - `(ScalarClass.Opaque, ScalarClass.Bool)` == LiteralPatternFit.Incompatible
  - `(ScalarClass.Opaque, ScalarClass.Integral)` == LiteralPatternFit.Incompatible
  - `(ScalarClass.Opaque, ScalarClass.Fractional)` == LiteralPatternFit.Incompatible
  - `(ScalarClass.Opaque, ScalarClass.Text)` == LiteralPatternFit.Incompatible
  - `(ScalarClass.Opaque, ScalarClass.Opaque)` == LiteralPatternFit.Incompatible
  - `(ScalarClass.Opaque, ScalarClass.Unclassified)` == LiteralPatternFit.Undetermined
  - `(ScalarClass.Unclassified, ScalarClass.Bool)` == LiteralPatternFit.Undetermined
  - `(ScalarClass.Unclassified, ScalarClass.Integral)` == LiteralPatternFit.Undetermined
  - `(ScalarClass.Unclassified, ScalarClass.Fractional)` == LiteralPatternFit.Undetermined
  - `(ScalarClass.Unclassified, ScalarClass.Text)` == LiteralPatternFit.Undetermined
  - `(ScalarClass.Unclassified, ScalarClass.Opaque)` == LiteralPatternFit.Undetermined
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

The Opaque row is true and REACHED by a program that COMPILES, which is
the only kind that can support a claim about a run-time throw. The route
is a destructuring arm over the subject's own members —
`match d { Date { Year: 1 } => 1 }` — which lands on this rule and emits
a valid C# property pattern; a literal arm is spellable but TRULIC2101
refuses it first, a comparison arm is TRULIC2030's, and a guarded
wildcard is TRULIC2097's. Every Opaque name has such a route, measured
per name because the host types share no member. Emitted, compiled and
EXECUTED by
ValueMatchExhaustivenessE2ETests.OpaqueSubject_ReachesTheSynthesisedThrow,
because an analyzer-only assertion cannot settle what the emitted code
does at run time.

**Verified behaviors:**

- **Which domains the value-match rule owns** _[verified]_
  - `ScalarClass.Bool` == true
  - `ScalarClass.Integral` == true
  - `ScalarClass.Fractional` == true
  - `ScalarClass.Text` == true
  - `ScalarClass.Opaque` == true
  - `ScalarClass.Unclassified` == false

