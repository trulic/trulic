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
literal spelling at all (Date, Time, DateTime, Duration, Uuid, Bytes):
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
name: Byte is Integral because CsType emits `Byte` and a numeric
constant pattern against it compiles; Money is Fractional because
SmtEncodingPolicy.SortFamily discharges it as Real and the binder's
arithmetic widening treats it as a Real base; Duration is Opaque
because its documented lowering (TimeSpan) has no literal spelling.

The built-ins DELIBERATELY DECLINED, each for a stated reason —
Quantity, Sku, Email, Weight, Length and Volume have no row in
CsType, so they emit as an undeclared C# name (measured: CS0246) and
nothing determines whether a literal could ever match one; ExternFault
is an error record with fields, not a scalar. Declining costs a
diagnostic on a program that cannot compile anyway, where guessing a
class would spend a non-overridable error on invented semantics.
Note Bytes (byte[]) is classified while Byte (the 8-bit scalar) is a
different name with a different class — the two are one letter apart.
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
  - `"Money"` == ScalarClass.Fractional
  - `"String"` == ScalarClass.Text
  - `"Date"` == ScalarClass.Opaque
  - `"Time"` == ScalarClass.Opaque
  - `"DateTime"` == ScalarClass.Opaque
  - `"Duration"` == ScalarClass.Opaque
  - `"Uuid"` == ScalarClass.Opaque
  - `"Bytes"` == ScalarClass.Opaque
  - `"Void"` == ScalarClass.Unclassified
  - `"Option"` == ScalarClass.Unclassified
  - `"List"` == ScalarClass.Unclassified
  - `"Invoice"` == ScalarClass.Unclassified
- **The declined built-ins, so a decline is a decision** _[verified]_
  - `"Quantity"` == ScalarClass.Unclassified
  - `"Sku"` == ScalarClass.Unclassified
  - `"Email"` == ScalarClass.Unclassified
  - `"Weight"` == ScalarClass.Unclassified
  - `"Length"` == ScalarClass.Unclassified
  - `"Volume"` == ScalarClass.Unclassified
  - `"ExternFault"` == ScalarClass.Unclassified

### `pure ClassOfLiteral(kind: String): ScalarClass`

The scalar class a lexed literal kind denotes. HexByte is Integral:
`0xFF` parses in pattern position and the emitter lowers it to the C#
literal `0xFF`, which is a numeric constant pattern — measured against
Roslyn, it compiles over Integer / Int32 / Int64 / Byte / Decimal and
is CS0029 over Boolean, String, Bytes and Date, which is exactly the
Integral row of ClassifyLiteralPattern. None declines because the
parser never builds one: `none` lexes to its own token and parses to
NoneExpr, so LiteralKind.None reaches no arm.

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
at all: Date, Time, DateTime, Duration, Uuid and Bytes have no
constant-pattern spelling, so every classified literal over one can
never match.

The verify block below is the WHOLE 6x6 cross, not a sample. An earlier
revision listed 26 of the 36 pairs — enough to look thorough and not
enough to notice a catch-all row moving a bucket, which is the same
incomplete-enumeration defect the subject vocabulary had one level down
(Codex, PR #673). Exact per-outcome counts (5 Compatible, 20
Incompatible, 11 Undetermined) are pinned in C# by
ScalarClassCrossProductTests, which DERIVES the axis from the union's
own variants, so a case added to ScalarClass fails rather than landing
silently in the `(_, _)` row.

Compatible does not mean the arm will match — only that the CLASSES
agree. An integral literal outside the subject's width is refused
separately (TransitionAnalyzer.IntegralBounds); width is a second
question and gets a second answer, rather than splitting Integral into
per-width cases and squaring this table.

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

The Opaque row is true and REACHED. An earlier revision claimed it was
unreachable because such a subject admits no literal arm; that is
false twice over — a literal arm is spellable (TRULIC2101 refuses it,
which is what keeps it away from THIS rule) and a bare-identifier arm
is spellable and reaches here. Measured: `match d { x => 1 }` over a
`Date` reports TRULIC2102, and the emitted switch really does carry
the throwing fallback the message names. Pinned by
ValueMatchExhaustivenessTests.OpaqueSubject_UnclosedMatch_IsOwnedByTheRule.

**Verified behaviors:**

- **Which domains the value-match rule owns** _[verified]_
  - `ScalarClass.Bool` == true
  - `ScalarClass.Integral` == true
  - `ScalarClass.Fractional` == true
  - `ScalarClass.Text` == true
  - `ScalarClass.Opaque` == true
  - `ScalarClass.Unclassified` == false

