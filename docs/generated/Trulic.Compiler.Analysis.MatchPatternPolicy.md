# Module: Trulic.Compiler.Analysis.MatchPatternPolicy

[Source file](../../src/Trulic.Compiler/Analysis/MatchPatternPolicy.trulic)

_Project: `src/Trulic.Compiler`_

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

## Scenarios

- Scalar classes of type names · `ClassOfType` · verified
- The declined built-ins, so a decline is a decision · `ClassOfType` · verified
- Scalar classes of literal kinds · `ClassOfLiteral` · verified
- Literal pattern fit, all 36 pairs · `ClassifyLiteralPattern` · verified
- Which domains the value-match rule owns · `ClosableByWildcard` · verified
- Which remedies compile, per subject class · `RemediesFor` · verified
- A binder spells a case when only the case of a letter differs · `SpellsCase` · verified
- A near case is one edit away, or one edit for each three letters · `IsNearCase` · verified
- One noun for each owner · `CaseNoun` · verified

**Evidence in this build** · source `3812ced1e10c`

- **Build:** passed
- **Examples:** 93 passed ([ClassOfType](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/declarations/function/436c6173734f6654797065) 22, [ClassOfLiteral](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/declarations/function/436c6173734f664c69746572616c) 6, [ClassifyLiteralPattern](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/declarations/function/436c6173736966794c69746572616c5061747465726e) 36, [ClosableByWildcard](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/declarations/function/436c6f7361626c65427957696c6463617264) 6, [RemediesFor](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/declarations/function/52656d6564696573466f72) 6, [SpellsCase](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/declarations/function/5370656c6c7343617365) 5, [IsNearCase](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/declarations/function/49734e65617243617365) 8, [CaseNoun](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/declarations/function/436173654e6f756e) 4)
- **Claims about all inputs:** none
- **Outcomes:** 45 of 45 with passing evidence (45 by examples: [ClassOfType](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/declarations/function/436c6173734f6654797065) 15, [ClassOfLiteral](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/declarations/function/436c6173734f664c69746572616c) 6, [ClassifyLiteralPattern](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/declarations/function/436c6173736966794c69746572616c5061747465726e) 8, [ClosableByWildcard](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/declarations/function/436c6f7361626c65427957696c6463617264) 6, [RemediesFor](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/declarations/function/52656d6564696573466f72) 6, [CaseNoun](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/declarations/function/436173654e6f756e) 4)
- **Would we notice a change?** [49 changes](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/evidence) · 49 detected
- **Assumptions and limits:** none listed in the trust report

## Functions

<a id="/declarations/function/436c6173734f6654797065"></a>

### `pure ClassOfType`(name: `String`): [ScalarClass](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/declarations/union/5363616c6172436c617373)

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
Time, and CalendarDuration and Zone join them for the same reason.

**Rule:** cases of `name`

| case | result | shown by |
|---|---|---|
| `"Boolean"` | `ScalarClass.Bool` | ["Scalar classes of type names", row 1](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/ClassOfType/verify/1/row/1) |
| `"Integer"` | `ScalarClass.Integral` | ["Scalar classes of type names", row 2](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/ClassOfType/verify/1/row/2) |
| `"Decimal"` | `ScalarClass.Fractional` | ["Scalar classes of type names", row 3](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/ClassOfType/verify/1/row/3) |
| `"Rational"` | `ScalarClass.Fractional` | ["Scalar classes of type names", row 4](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/ClassOfType/verify/1/row/4) |
| `"String"` | `ScalarClass.Text` | ["Scalar classes of type names", row 5](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/ClassOfType/verify/1/row/5) |
| `"Date"` | `ScalarClass.Opaque` | ["Scalar classes of type names", row 6](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/ClassOfType/verify/1/row/6) |
| `"Time"` | `ScalarClass.Opaque` | ["Scalar classes of type names", row 7](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/ClassOfType/verify/1/row/7) |
| `"Instant"` | `ScalarClass.Opaque` | ["Scalar classes of type names", row 8](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/ClassOfType/verify/1/row/8) |
| `"LocalDateTime"` | `ScalarClass.Opaque` | ["Scalar classes of type names", row 9](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/ClassOfType/verify/1/row/9) |
| `"Uuid"` | `ScalarClass.Opaque` | ["Scalar classes of type names", row 10](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/ClassOfType/verify/1/row/10) |
| `"Bytes"` | `ScalarClass.Opaque` | ["Scalar classes of type names", row 11](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/ClassOfType/verify/1/row/11) |
| `"Duration"` | `ScalarClass.Opaque` | ["Scalar classes of type names", row 12](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/ClassOfType/verify/1/row/12) |
| `"CalendarDuration"` | `ScalarClass.Opaque` | ["Scalar classes of type names", row 13](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/ClassOfType/verify/1/row/13) |
| `"Zone"` | `ScalarClass.Opaque` | ["Scalar classes of type names", row 14](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/ClassOfType/verify/1/row/14) |
| `_` | `ScalarClass.Unclassified` | ["Scalar classes of type names", row 15](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/ClassOfType/verify/1/row/15), ["Scalar classes of type names", row 16](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/ClassOfType/verify/1/row/16), ["Scalar classes of type names", row 17](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/ClassOfType/verify/1/row/17), ["Scalar classes of type names", row 18](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/ClassOfType/verify/1/row/18), ["The declined built-ins, so a decline is a decision", row 1](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/ClassOfType/verify/2/row/1), ["The declined built-ins, so a decline is a decision", row 2](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/ClassOfType/verify/2/row/2), ["The declined built-ins, so a decline is a decision", row 3](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/ClassOfType/verify/2/row/3), ["The declined built-ins, so a decline is a decision", row 4](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/ClassOfType/verify/2/row/4) |

**Verified behaviors:**

- **Scalar classes of type names** _[verified]_ — listed examples checked
  - <a id="/functions/ClassOfType/verify/1/row/1"></a>`"Boolean"` == ScalarClass.Bool _[verified]_ — returned a value
  - <a id="/functions/ClassOfType/verify/1/row/2"></a>`"Integer"` == ScalarClass.Integral _[verified]_ — returned a value
  - <a id="/functions/ClassOfType/verify/1/row/3"></a>`"Decimal"` == ScalarClass.Fractional _[verified]_ — returned a value
  - <a id="/functions/ClassOfType/verify/1/row/4"></a>`"Rational"` == ScalarClass.Fractional _[verified]_ — returned a value
  - <a id="/functions/ClassOfType/verify/1/row/5"></a>`"String"` == ScalarClass.Text _[verified]_ — returned a value
  - <a id="/functions/ClassOfType/verify/1/row/6"></a>`"Date"` == ScalarClass.Opaque _[verified]_ — returned a value
  - <a id="/functions/ClassOfType/verify/1/row/7"></a>`"Time"` == ScalarClass.Opaque _[verified]_ — returned a value
  - <a id="/functions/ClassOfType/verify/1/row/8"></a>`"Instant"` == ScalarClass.Opaque _[verified]_ — returned a value
  - <a id="/functions/ClassOfType/verify/1/row/9"></a>`"LocalDateTime"` == ScalarClass.Opaque _[verified]_ — returned a value
  - <a id="/functions/ClassOfType/verify/1/row/10"></a>`"Uuid"` == ScalarClass.Opaque _[verified]_ — returned a value
  - <a id="/functions/ClassOfType/verify/1/row/11"></a>`"Bytes"` == ScalarClass.Opaque _[verified]_ — returned a value
  - <a id="/functions/ClassOfType/verify/1/row/12"></a>`"Duration"` == ScalarClass.Opaque _[verified]_ — returned a value
  - <a id="/functions/ClassOfType/verify/1/row/13"></a>`"CalendarDuration"` == ScalarClass.Opaque _[verified]_ — returned a value
  - <a id="/functions/ClassOfType/verify/1/row/14"></a>`"Zone"` == ScalarClass.Opaque _[verified]_ — returned a value
  - <a id="/functions/ClassOfType/verify/1/row/15"></a>`"Void"` == ScalarClass.Unclassified _[verified]_ — returned a value
  - <a id="/functions/ClassOfType/verify/1/row/16"></a>`"Option"` == ScalarClass.Unclassified _[verified]_ — returned a value
  - <a id="/functions/ClassOfType/verify/1/row/17"></a>`"List"` == ScalarClass.Unclassified _[verified]_ — returned a value
  - <a id="/functions/ClassOfType/verify/1/row/18"></a>`"Invoice"` == ScalarClass.Unclassified _[verified]_ — returned a value
- **The declined built-ins, so a decline is a decision** _[verified]_ — listed examples checked
  - <a id="/functions/ClassOfType/verify/2/row/1"></a>`"ExternFault"` == ScalarClass.Unclassified _[verified]_ — returned a value
  - <a id="/functions/ClassOfType/verify/2/row/2"></a>`"DaylightSavingFault"` == ScalarClass.Unclassified _[verified]_ — returned a value
  - <a id="/functions/ClassOfType/verify/2/row/3"></a>`"CalendarShiftFault"` == ScalarClass.Unclassified _[verified]_ — returned a value
  - <a id="/functions/ClassOfType/verify/2/row/4"></a>`"Collation"` == ScalarClass.Unclassified _[verified]_ — returned a value

**Evidence:** 15 outcomes · 15 by rows · CC 15

**Mutation:** 15 changes · 15 caught by examples

- `ScalarClass.Bool -> ScalarClass.Integral` (occurrence 1) caught by `Trulic.Compiler.Analysis.MatchPatternPolicy.ClassOfType` ["Scalar classes of type names", row 1](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/ClassOfType/verify/1/row/1)
- `ScalarClass.Integral -> ScalarClass.Fractional` (occurrence 1) caught by `Trulic.Compiler.Analysis.MatchPatternPolicy.ClassOfType` ["Scalar classes of type names", row 2](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/ClassOfType/verify/1/row/2)
- `ScalarClass.Fractional -> ScalarClass.Text` (occurrence 1) caught by `Trulic.Compiler.Analysis.MatchPatternPolicy.ClassOfType` ["Scalar classes of type names", row 3](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/ClassOfType/verify/1/row/3)
- `ScalarClass.Fractional -> ScalarClass.Text` (occurrence 2) caught by `Trulic.Compiler.Analysis.MatchPatternPolicy.ClassOfType` ["Scalar classes of type names", row 4](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/ClassOfType/verify/1/row/4)
- `ScalarClass.Text -> ScalarClass.Opaque` (occurrence 1) caught by `Trulic.Compiler.Analysis.MatchPatternPolicy.ClassOfType` ["Scalar classes of type names", row 5](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/ClassOfType/verify/1/row/5)
- `ScalarClass.Opaque -> ScalarClass.Unclassified` (occurrence 1) caught by `Trulic.Compiler.Analysis.MatchPatternPolicy.ClassOfType` ["Scalar classes of type names", row 6](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/ClassOfType/verify/1/row/6)
- `ScalarClass.Opaque -> ScalarClass.Unclassified` (occurrence 2) caught by `Trulic.Compiler.Analysis.MatchPatternPolicy.ClassOfType` ["Scalar classes of type names", row 7](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/ClassOfType/verify/1/row/7)
- `ScalarClass.Opaque -> ScalarClass.Unclassified` (occurrence 3) caught by `Trulic.Compiler.Analysis.MatchPatternPolicy.ClassOfType` ["Scalar classes of type names", row 8](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/ClassOfType/verify/1/row/8)
- `ScalarClass.Opaque -> ScalarClass.Unclassified` (occurrence 4) caught by `Trulic.Compiler.Analysis.MatchPatternPolicy.ClassOfType` ["Scalar classes of type names", row 9](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/ClassOfType/verify/1/row/9)
- `ScalarClass.Opaque -> ScalarClass.Unclassified` (occurrence 5) caught by `Trulic.Compiler.Analysis.MatchPatternPolicy.ClassOfType` ["Scalar classes of type names", row 10](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/ClassOfType/verify/1/row/10)
- `ScalarClass.Opaque -> ScalarClass.Unclassified` (occurrence 6) caught by `Trulic.Compiler.Analysis.MatchPatternPolicy.ClassOfType` ["Scalar classes of type names", row 11](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/ClassOfType/verify/1/row/11)
- `ScalarClass.Opaque -> ScalarClass.Unclassified` (occurrence 7) caught by `Trulic.Compiler.Analysis.MatchPatternPolicy.ClassOfType` ["Scalar classes of type names", row 12](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/ClassOfType/verify/1/row/12)
- `ScalarClass.Opaque -> ScalarClass.Unclassified` (occurrence 8) caught by `Trulic.Compiler.Analysis.MatchPatternPolicy.ClassOfType` ["Scalar classes of type names", row 13](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/ClassOfType/verify/1/row/13)
- `ScalarClass.Opaque -> ScalarClass.Unclassified` (occurrence 9) caught by `Trulic.Compiler.Analysis.MatchPatternPolicy.ClassOfType` ["Scalar classes of type names", row 14](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/ClassOfType/verify/1/row/14)
- `ScalarClass.Unclassified -> ScalarClass.Bool` (occurrence 1) caught by `Trulic.Compiler.Analysis.MatchPatternPolicy.ClassOfType` ["Scalar classes of type names", row 15](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/ClassOfType/verify/1/row/15), `Trulic.Compiler.Analysis.MatchPatternPolicy.ClassOfType` ["Scalar classes of type names", row 16](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/ClassOfType/verify/1/row/16), `Trulic.Compiler.Analysis.MatchPatternPolicy.ClassOfType` ["Scalar classes of type names", row 17](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/ClassOfType/verify/1/row/17), `Trulic.Compiler.Analysis.MatchPatternPolicy.ClassOfType` ["Scalar classes of type names", row 18](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/ClassOfType/verify/1/row/18), `Trulic.Compiler.Analysis.MatchPatternPolicy.ClassOfType` ["The declined built-ins, so a decline is a decision", row 1](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/ClassOfType/verify/2/row/1), `Trulic.Compiler.Analysis.MatchPatternPolicy.ClassOfType` ["The declined built-ins, so a decline is a decision", row 2](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/ClassOfType/verify/2/row/2), `Trulic.Compiler.Analysis.MatchPatternPolicy.ClassOfType` ["The declined built-ins, so a decline is a decision", row 3](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/ClassOfType/verify/2/row/3), `Trulic.Compiler.Analysis.MatchPatternPolicy.ClassOfType` ["The declined built-ins, so a decline is a decision", row 4](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/ClassOfType/verify/2/row/4)

<a id="/declarations/function/436c6173734f664c69746572616c"></a>

### `pure ClassOfLiteral`(kind: `String`): [ScalarClass](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/declarations/union/5363616c6172436c617373)

The scalar class a lexed literal kind denotes. HexByte is Integral:
`0xFF` lowers to the C# literal `0xFF`, so it fits exactly where an
Integer literal does. None declines because the parser never builds one:
`none` parses to NoneExpr, so LiteralKind.None reaches no arm.

**Rule:** cases of `kind`

| case | result | shown by |
|---|---|---|
| `"Boolean"` | `ScalarClass.Bool` | ["Scalar classes of literal kinds", row 1](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/ClassOfLiteral/verify/1/row/1) |
| `"Integer"` | `ScalarClass.Integral` | ["Scalar classes of literal kinds", row 2](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/ClassOfLiteral/verify/1/row/2) |
| `"HexByte"` | `ScalarClass.Integral` | ["Scalar classes of literal kinds", row 3](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/ClassOfLiteral/verify/1/row/3) |
| `"Decimal"` | `ScalarClass.Fractional` | ["Scalar classes of literal kinds", row 4](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/ClassOfLiteral/verify/1/row/4) |
| `"String"` | `ScalarClass.Text` | ["Scalar classes of literal kinds", row 5](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/ClassOfLiteral/verify/1/row/5) |
| `_` | `ScalarClass.Unclassified` | ["Scalar classes of literal kinds", row 6](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/ClassOfLiteral/verify/1/row/6) |

**Verified behaviors:**

- **Scalar classes of literal kinds** _[verified]_ — listed examples checked
  - <a id="/functions/ClassOfLiteral/verify/1/row/1"></a>`"Boolean"` == ScalarClass.Bool _[verified]_ — returned a value
  - <a id="/functions/ClassOfLiteral/verify/1/row/2"></a>`"Integer"` == ScalarClass.Integral _[verified]_ — returned a value
  - <a id="/functions/ClassOfLiteral/verify/1/row/3"></a>`"HexByte"` == ScalarClass.Integral _[verified]_ — returned a value
  - <a id="/functions/ClassOfLiteral/verify/1/row/4"></a>`"Decimal"` == ScalarClass.Fractional _[verified]_ — returned a value
  - <a id="/functions/ClassOfLiteral/verify/1/row/5"></a>`"String"` == ScalarClass.Text _[verified]_ — returned a value
  - <a id="/functions/ClassOfLiteral/verify/1/row/6"></a>`"None"` == ScalarClass.Unclassified _[verified]_ — returned a value

**Evidence:** 6 outcomes · 6 by rows · CC 6

**Mutation:** 6 changes · 6 caught by examples

- `ScalarClass.Bool -> ScalarClass.Integral` (occurrence 1) caught by `Trulic.Compiler.Analysis.MatchPatternPolicy.ClassOfLiteral` ["Scalar classes of literal kinds", row 1](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/ClassOfLiteral/verify/1/row/1)
- `ScalarClass.Integral -> ScalarClass.Fractional` (occurrence 1) caught by `Trulic.Compiler.Analysis.MatchPatternPolicy.ClassOfLiteral` ["Scalar classes of literal kinds", row 2](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/ClassOfLiteral/verify/1/row/2)
- `ScalarClass.Integral -> ScalarClass.Fractional` (occurrence 2) caught by `Trulic.Compiler.Analysis.MatchPatternPolicy.ClassOfLiteral` ["Scalar classes of literal kinds", row 3](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/ClassOfLiteral/verify/1/row/3)
- `ScalarClass.Fractional -> ScalarClass.Text` (occurrence 1) caught by `Trulic.Compiler.Analysis.MatchPatternPolicy.ClassOfLiteral` ["Scalar classes of literal kinds", row 4](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/ClassOfLiteral/verify/1/row/4)
- `ScalarClass.Text -> ScalarClass.Opaque` (occurrence 1) caught by `Trulic.Compiler.Analysis.MatchPatternPolicy.ClassOfLiteral` ["Scalar classes of literal kinds", row 5](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/ClassOfLiteral/verify/1/row/5)
- `ScalarClass.Unclassified -> ScalarClass.Bool` (occurrence 1) caught by `Trulic.Compiler.Analysis.MatchPatternPolicy.ClassOfLiteral` ["Scalar classes of literal kinds", row 6](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/ClassOfLiteral/verify/1/row/6)

<a id="/declarations/function/436c6173736966794c69746572616c5061747465726e"></a>

### `pure ClassifyLiteralPattern`(literal: [ScalarClass](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/declarations/union/5363616c6172436c617373), subject: [ScalarClass](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/declarations/union/5363616c6172436c617373)): [LiteralPatternFit](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/declarations/union/4c69746572616c5061747465726e466974)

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

Compatible means the CLASSES agree, not that the arm will match. A
literal outside the subject's host range is a second question with a
second answer, rather than per-width classes squaring this table.

**Rule:** decision table

| `literal` | `subject` | result | shown by |
|---|---|---|---|
| `Unclassified` | `_` | `LiteralPatternFit.Undetermined` | ["Literal pattern fit, all 36 pairs", row 31](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/ClassifyLiteralPattern/verify/1/row/31), ["Literal pattern fit, all 36 pairs", row 32](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/ClassifyLiteralPattern/verify/1/row/32), ["Literal pattern fit, all 36 pairs", row 33](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/ClassifyLiteralPattern/verify/1/row/33), ["Literal pattern fit, all 36 pairs", row 34](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/ClassifyLiteralPattern/verify/1/row/34), ["Literal pattern fit, all 36 pairs", row 35](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/ClassifyLiteralPattern/verify/1/row/35), ["Literal pattern fit, all 36 pairs", row 36](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/ClassifyLiteralPattern/verify/1/row/36) |
| `_` | `Unclassified` | `LiteralPatternFit.Undetermined` | ["Literal pattern fit, all 36 pairs", row 12](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/ClassifyLiteralPattern/verify/1/row/12), ["Literal pattern fit, all 36 pairs", row 18](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/ClassifyLiteralPattern/verify/1/row/18), ["Literal pattern fit, all 36 pairs", row 24](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/ClassifyLiteralPattern/verify/1/row/24), ["Literal pattern fit, all 36 pairs", row 30](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/ClassifyLiteralPattern/verify/1/row/30), ["Literal pattern fit, all 36 pairs", row 6](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/ClassifyLiteralPattern/verify/1/row/6) |
| `Bool` | `Bool` | `LiteralPatternFit.Compatible` | ["Literal pattern fit, all 36 pairs", row 1](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/ClassifyLiteralPattern/verify/1/row/1) |
| `Integral` | `Integral` | `LiteralPatternFit.Compatible` | ["Literal pattern fit, all 36 pairs", row 8](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/ClassifyLiteralPattern/verify/1/row/8) |
| `Integral` | `Fractional` | `LiteralPatternFit.Compatible` | ["Literal pattern fit, all 36 pairs", row 9](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/ClassifyLiteralPattern/verify/1/row/9) |
| `Fractional` | `Fractional` | `LiteralPatternFit.Compatible` | ["Literal pattern fit, all 36 pairs", row 15](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/ClassifyLiteralPattern/verify/1/row/15) |
| `Text` | `Text` | `LiteralPatternFit.Compatible` | ["Literal pattern fit, all 36 pairs", row 22](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/ClassifyLiteralPattern/verify/1/row/22) |
| `_` | `_` | `LiteralPatternFit.Incompatible` | ["Literal pattern fit, all 36 pairs", row 10](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/ClassifyLiteralPattern/verify/1/row/10), ["Literal pattern fit, all 36 pairs", row 11](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/ClassifyLiteralPattern/verify/1/row/11), ["Literal pattern fit, all 36 pairs", row 13](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/ClassifyLiteralPattern/verify/1/row/13), ["Literal pattern fit, all 36 pairs", row 14](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/ClassifyLiteralPattern/verify/1/row/14), ["Literal pattern fit, all 36 pairs", row 16](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/ClassifyLiteralPattern/verify/1/row/16), ["Literal pattern fit, all 36 pairs", row 17](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/ClassifyLiteralPattern/verify/1/row/17), ["Literal pattern fit, all 36 pairs", row 19](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/ClassifyLiteralPattern/verify/1/row/19), ["Literal pattern fit, all 36 pairs", row 2](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/ClassifyLiteralPattern/verify/1/row/2), ["Literal pattern fit, all 36 pairs", row 20](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/ClassifyLiteralPattern/verify/1/row/20), ["Literal pattern fit, all 36 pairs", row 21](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/ClassifyLiteralPattern/verify/1/row/21), ["Literal pattern fit, all 36 pairs", row 23](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/ClassifyLiteralPattern/verify/1/row/23), ["Literal pattern fit, all 36 pairs", row 25](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/ClassifyLiteralPattern/verify/1/row/25), ["Literal pattern fit, all 36 pairs", row 26](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/ClassifyLiteralPattern/verify/1/row/26), ["Literal pattern fit, all 36 pairs", row 27](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/ClassifyLiteralPattern/verify/1/row/27), ["Literal pattern fit, all 36 pairs", row 28](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/ClassifyLiteralPattern/verify/1/row/28), ["Literal pattern fit, all 36 pairs", row 29](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/ClassifyLiteralPattern/verify/1/row/29), ["Literal pattern fit, all 36 pairs", row 3](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/ClassifyLiteralPattern/verify/1/row/3), ["Literal pattern fit, all 36 pairs", row 4](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/ClassifyLiteralPattern/verify/1/row/4), ["Literal pattern fit, all 36 pairs", row 5](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/ClassifyLiteralPattern/verify/1/row/5), ["Literal pattern fit, all 36 pairs", row 7](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/ClassifyLiteralPattern/verify/1/row/7) |

**Verified behaviors:**

- **Literal pattern fit, all 36 pairs** _[verified]_ — listed examples checked
  - <a id="/functions/ClassifyLiteralPattern/verify/1/row/1"></a>`(literal: ScalarClass.Bool, subject: ScalarClass.Bool)` == LiteralPatternFit.Compatible _[verified]_ — returned a value
  - <a id="/functions/ClassifyLiteralPattern/verify/1/row/2"></a>`(literal: ScalarClass.Bool, subject: ScalarClass.Integral)` == LiteralPatternFit.Incompatible _[verified]_ — returned a value
  - <a id="/functions/ClassifyLiteralPattern/verify/1/row/3"></a>`(literal: ScalarClass.Bool, subject: ScalarClass.Fractional)` == LiteralPatternFit.Incompatible _[verified]_ — returned a value
  - <a id="/functions/ClassifyLiteralPattern/verify/1/row/4"></a>`(literal: ScalarClass.Bool, subject: ScalarClass.Text)` == LiteralPatternFit.Incompatible _[verified]_ — returned a value
  - <a id="/functions/ClassifyLiteralPattern/verify/1/row/5"></a>`(literal: ScalarClass.Bool, subject: ScalarClass.Opaque)` == LiteralPatternFit.Incompatible _[verified]_ — returned a value
  - <a id="/functions/ClassifyLiteralPattern/verify/1/row/6"></a>`(literal: ScalarClass.Bool, subject: ScalarClass.Unclassified)` == LiteralPatternFit.Undetermined _[verified]_ — returned a value
  - <a id="/functions/ClassifyLiteralPattern/verify/1/row/7"></a>`(literal: ScalarClass.Integral, subject: ScalarClass.Bool)` == LiteralPatternFit.Incompatible _[verified]_ — returned a value
  - <a id="/functions/ClassifyLiteralPattern/verify/1/row/8"></a>`(literal: ScalarClass.Integral, subject: ScalarClass.Integral)` == LiteralPatternFit.Compatible _[verified]_ — returned a value
  - <a id="/functions/ClassifyLiteralPattern/verify/1/row/9"></a>`(literal: ScalarClass.Integral, subject: ScalarClass.Fractional)` == LiteralPatternFit.Compatible _[verified]_ — returned a value
  - <a id="/functions/ClassifyLiteralPattern/verify/1/row/10"></a>`(literal: ScalarClass.Integral, subject: ScalarClass.Text)` == LiteralPatternFit.Incompatible _[verified]_ — returned a value
  - <a id="/functions/ClassifyLiteralPattern/verify/1/row/11"></a>`(literal: ScalarClass.Integral, subject: ScalarClass.Opaque)` == LiteralPatternFit.Incompatible _[verified]_ — returned a value
  - <a id="/functions/ClassifyLiteralPattern/verify/1/row/12"></a>`(literal: ScalarClass.Integral, subject: ScalarClass.Unclassified)` == LiteralPatternFit.Undetermined _[verified]_ — returned a value
  - <a id="/functions/ClassifyLiteralPattern/verify/1/row/13"></a>`(literal: ScalarClass.Fractional, subject: ScalarClass.Bool)` == LiteralPatternFit.Incompatible _[verified]_ — returned a value
  - <a id="/functions/ClassifyLiteralPattern/verify/1/row/14"></a>`(literal: ScalarClass.Fractional, subject: ScalarClass.Integral)` == LiteralPatternFit.Incompatible _[verified]_ — returned a value
  - <a id="/functions/ClassifyLiteralPattern/verify/1/row/15"></a>`(literal: ScalarClass.Fractional, subject: ScalarClass.Fractional)` == LiteralPatternFit.Compatible _[verified]_ — returned a value
  - <a id="/functions/ClassifyLiteralPattern/verify/1/row/16"></a>`(literal: ScalarClass.Fractional, subject: ScalarClass.Text)` == LiteralPatternFit.Incompatible _[verified]_ — returned a value
  - <a id="/functions/ClassifyLiteralPattern/verify/1/row/17"></a>`(literal: ScalarClass.Fractional, subject: ScalarClass.Opaque)` == LiteralPatternFit.Incompatible _[verified]_ — returned a value
  - <a id="/functions/ClassifyLiteralPattern/verify/1/row/18"></a>`(literal: ScalarClass.Fractional, subject: ScalarClass.Unclassified)` == LiteralPatternFit.Undetermined _[verified]_ — returned a value
  - <a id="/functions/ClassifyLiteralPattern/verify/1/row/19"></a>`(literal: ScalarClass.Text, subject: ScalarClass.Bool)` == LiteralPatternFit.Incompatible _[verified]_ — returned a value
  - <a id="/functions/ClassifyLiteralPattern/verify/1/row/20"></a>`(literal: ScalarClass.Text, subject: ScalarClass.Integral)` == LiteralPatternFit.Incompatible _[verified]_ — returned a value
  - <a id="/functions/ClassifyLiteralPattern/verify/1/row/21"></a>`(literal: ScalarClass.Text, subject: ScalarClass.Fractional)` == LiteralPatternFit.Incompatible _[verified]_ — returned a value
  - <a id="/functions/ClassifyLiteralPattern/verify/1/row/22"></a>`(literal: ScalarClass.Text, subject: ScalarClass.Text)` == LiteralPatternFit.Compatible _[verified]_ — returned a value
  - <a id="/functions/ClassifyLiteralPattern/verify/1/row/23"></a>`(literal: ScalarClass.Text, subject: ScalarClass.Opaque)` == LiteralPatternFit.Incompatible _[verified]_ — returned a value
  - <a id="/functions/ClassifyLiteralPattern/verify/1/row/24"></a>`(literal: ScalarClass.Text, subject: ScalarClass.Unclassified)` == LiteralPatternFit.Undetermined _[verified]_ — returned a value
  - <a id="/functions/ClassifyLiteralPattern/verify/1/row/25"></a>`(literal: ScalarClass.Opaque, subject: ScalarClass.Bool)` == LiteralPatternFit.Incompatible _[verified]_ — returned a value
  - <a id="/functions/ClassifyLiteralPattern/verify/1/row/26"></a>`(literal: ScalarClass.Opaque, subject: ScalarClass.Integral)` == LiteralPatternFit.Incompatible _[verified]_ — returned a value
  - <a id="/functions/ClassifyLiteralPattern/verify/1/row/27"></a>`(literal: ScalarClass.Opaque, subject: ScalarClass.Fractional)` == LiteralPatternFit.Incompatible _[verified]_ — returned a value
  - <a id="/functions/ClassifyLiteralPattern/verify/1/row/28"></a>`(literal: ScalarClass.Opaque, subject: ScalarClass.Text)` == LiteralPatternFit.Incompatible _[verified]_ — returned a value
  - <a id="/functions/ClassifyLiteralPattern/verify/1/row/29"></a>`(literal: ScalarClass.Opaque, subject: ScalarClass.Opaque)` == LiteralPatternFit.Incompatible _[verified]_ — returned a value
  - <a id="/functions/ClassifyLiteralPattern/verify/1/row/30"></a>`(literal: ScalarClass.Opaque, subject: ScalarClass.Unclassified)` == LiteralPatternFit.Undetermined _[verified]_ — returned a value
  - <a id="/functions/ClassifyLiteralPattern/verify/1/row/31"></a>`(literal: ScalarClass.Unclassified, subject: ScalarClass.Bool)` == LiteralPatternFit.Undetermined _[verified]_ — returned a value
  - <a id="/functions/ClassifyLiteralPattern/verify/1/row/32"></a>`(literal: ScalarClass.Unclassified, subject: ScalarClass.Integral)` == LiteralPatternFit.Undetermined _[verified]_ — returned a value
  - <a id="/functions/ClassifyLiteralPattern/verify/1/row/33"></a>`(literal: ScalarClass.Unclassified, subject: ScalarClass.Fractional)` == LiteralPatternFit.Undetermined _[verified]_ — returned a value
  - <a id="/functions/ClassifyLiteralPattern/verify/1/row/34"></a>`(literal: ScalarClass.Unclassified, subject: ScalarClass.Text)` == LiteralPatternFit.Undetermined _[verified]_ — returned a value
  - <a id="/functions/ClassifyLiteralPattern/verify/1/row/35"></a>`(literal: ScalarClass.Unclassified, subject: ScalarClass.Opaque)` == LiteralPatternFit.Undetermined _[verified]_ — returned a value
  - <a id="/functions/ClassifyLiteralPattern/verify/1/row/36"></a>`(literal: ScalarClass.Unclassified, subject: ScalarClass.Unclassified)` == LiteralPatternFit.Undetermined _[verified]_ — returned a value

**Evidence:** 8 outcomes · 8 by rows · CC 8

**Mutation:** 9 changes · 9 caught by examples

- `(literal: ScalarClass, subject: ScalarClass) -> (subject: ScalarClass, literal: ScalarClass)` (occurrence 1) caught by `Trulic.Compiler.Analysis.MatchPatternPolicy.ClassifyLiteralPattern` ["Literal pattern fit, all 36 pairs", row 14](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/ClassifyLiteralPattern/verify/1/row/14), `Trulic.Compiler.Analysis.MatchPatternPolicy.ClassifyLiteralPattern` ["Literal pattern fit, all 36 pairs", row 9](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/ClassifyLiteralPattern/verify/1/row/9)
- `LiteralPatternFit.Undetermined -> LiteralPatternFit.Compatible` (occurrence 1) caught by `Trulic.Compiler.Analysis.MatchPatternPolicy.ClassifyLiteralPattern` ["Literal pattern fit, all 36 pairs", row 31](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/ClassifyLiteralPattern/verify/1/row/31), `Trulic.Compiler.Analysis.MatchPatternPolicy.ClassifyLiteralPattern` ["Literal pattern fit, all 36 pairs", row 32](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/ClassifyLiteralPattern/verify/1/row/32), `Trulic.Compiler.Analysis.MatchPatternPolicy.ClassifyLiteralPattern` ["Literal pattern fit, all 36 pairs", row 33](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/ClassifyLiteralPattern/verify/1/row/33), `Trulic.Compiler.Analysis.MatchPatternPolicy.ClassifyLiteralPattern` ["Literal pattern fit, all 36 pairs", row 34](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/ClassifyLiteralPattern/verify/1/row/34), `Trulic.Compiler.Analysis.MatchPatternPolicy.ClassifyLiteralPattern` ["Literal pattern fit, all 36 pairs", row 35](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/ClassifyLiteralPattern/verify/1/row/35), `Trulic.Compiler.Analysis.MatchPatternPolicy.ClassifyLiteralPattern` ["Literal pattern fit, all 36 pairs", row 36](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/ClassifyLiteralPattern/verify/1/row/36)
- `LiteralPatternFit.Undetermined -> LiteralPatternFit.Compatible` (occurrence 2) caught by `Trulic.Compiler.Analysis.MatchPatternPolicy.ClassifyLiteralPattern` ["Literal pattern fit, all 36 pairs", row 12](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/ClassifyLiteralPattern/verify/1/row/12), `Trulic.Compiler.Analysis.MatchPatternPolicy.ClassifyLiteralPattern` ["Literal pattern fit, all 36 pairs", row 18](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/ClassifyLiteralPattern/verify/1/row/18), `Trulic.Compiler.Analysis.MatchPatternPolicy.ClassifyLiteralPattern` ["Literal pattern fit, all 36 pairs", row 24](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/ClassifyLiteralPattern/verify/1/row/24), `Trulic.Compiler.Analysis.MatchPatternPolicy.ClassifyLiteralPattern` ["Literal pattern fit, all 36 pairs", row 30](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/ClassifyLiteralPattern/verify/1/row/30), `Trulic.Compiler.Analysis.MatchPatternPolicy.ClassifyLiteralPattern` ["Literal pattern fit, all 36 pairs", row 6](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/ClassifyLiteralPattern/verify/1/row/6)
- `LiteralPatternFit.Compatible -> LiteralPatternFit.Incompatible` (occurrence 1) caught by `Trulic.Compiler.Analysis.MatchPatternPolicy.ClassifyLiteralPattern` ["Literal pattern fit, all 36 pairs", row 1](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/ClassifyLiteralPattern/verify/1/row/1)
- `LiteralPatternFit.Compatible -> LiteralPatternFit.Incompatible` (occurrence 2) caught by `Trulic.Compiler.Analysis.MatchPatternPolicy.ClassifyLiteralPattern` ["Literal pattern fit, all 36 pairs", row 8](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/ClassifyLiteralPattern/verify/1/row/8)
- `LiteralPatternFit.Compatible -> LiteralPatternFit.Incompatible` (occurrence 3) caught by `Trulic.Compiler.Analysis.MatchPatternPolicy.ClassifyLiteralPattern` ["Literal pattern fit, all 36 pairs", row 9](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/ClassifyLiteralPattern/verify/1/row/9)
- `LiteralPatternFit.Compatible -> LiteralPatternFit.Incompatible` (occurrence 4) caught by `Trulic.Compiler.Analysis.MatchPatternPolicy.ClassifyLiteralPattern` ["Literal pattern fit, all 36 pairs", row 15](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/ClassifyLiteralPattern/verify/1/row/15)
- `LiteralPatternFit.Compatible -> LiteralPatternFit.Incompatible` (occurrence 5) caught by `Trulic.Compiler.Analysis.MatchPatternPolicy.ClassifyLiteralPattern` ["Literal pattern fit, all 36 pairs", row 22](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/ClassifyLiteralPattern/verify/1/row/22)
- `LiteralPatternFit.Incompatible -> LiteralPatternFit.Undetermined` (occurrence 1) caught by `Trulic.Compiler.Analysis.MatchPatternPolicy.ClassifyLiteralPattern` ["Literal pattern fit, all 36 pairs", row 10](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/ClassifyLiteralPattern/verify/1/row/10), `Trulic.Compiler.Analysis.MatchPatternPolicy.ClassifyLiteralPattern` ["Literal pattern fit, all 36 pairs", row 11](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/ClassifyLiteralPattern/verify/1/row/11), `Trulic.Compiler.Analysis.MatchPatternPolicy.ClassifyLiteralPattern` ["Literal pattern fit, all 36 pairs", row 13](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/ClassifyLiteralPattern/verify/1/row/13), `Trulic.Compiler.Analysis.MatchPatternPolicy.ClassifyLiteralPattern` ["Literal pattern fit, all 36 pairs", row 14](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/ClassifyLiteralPattern/verify/1/row/14), `Trulic.Compiler.Analysis.MatchPatternPolicy.ClassifyLiteralPattern` ["Literal pattern fit, all 36 pairs", row 16](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/ClassifyLiteralPattern/verify/1/row/16), `Trulic.Compiler.Analysis.MatchPatternPolicy.ClassifyLiteralPattern` ["Literal pattern fit, all 36 pairs", row 17](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/ClassifyLiteralPattern/verify/1/row/17), `Trulic.Compiler.Analysis.MatchPatternPolicy.ClassifyLiteralPattern` ["Literal pattern fit, all 36 pairs", row 19](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/ClassifyLiteralPattern/verify/1/row/19), `Trulic.Compiler.Analysis.MatchPatternPolicy.ClassifyLiteralPattern` ["Literal pattern fit, all 36 pairs", row 2](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/ClassifyLiteralPattern/verify/1/row/2), `Trulic.Compiler.Analysis.MatchPatternPolicy.ClassifyLiteralPattern` ["Literal pattern fit, all 36 pairs", row 20](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/ClassifyLiteralPattern/verify/1/row/20), `Trulic.Compiler.Analysis.MatchPatternPolicy.ClassifyLiteralPattern` ["Literal pattern fit, all 36 pairs", row 21](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/ClassifyLiteralPattern/verify/1/row/21), `Trulic.Compiler.Analysis.MatchPatternPolicy.ClassifyLiteralPattern` ["Literal pattern fit, all 36 pairs", row 23](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/ClassifyLiteralPattern/verify/1/row/23), `Trulic.Compiler.Analysis.MatchPatternPolicy.ClassifyLiteralPattern` ["Literal pattern fit, all 36 pairs", row 25](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/ClassifyLiteralPattern/verify/1/row/25), `Trulic.Compiler.Analysis.MatchPatternPolicy.ClassifyLiteralPattern` ["Literal pattern fit, all 36 pairs", row 26](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/ClassifyLiteralPattern/verify/1/row/26), `Trulic.Compiler.Analysis.MatchPatternPolicy.ClassifyLiteralPattern` ["Literal pattern fit, all 36 pairs", row 27](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/ClassifyLiteralPattern/verify/1/row/27), `Trulic.Compiler.Analysis.MatchPatternPolicy.ClassifyLiteralPattern` ["Literal pattern fit, all 36 pairs", row 28](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/ClassifyLiteralPattern/verify/1/row/28), `Trulic.Compiler.Analysis.MatchPatternPolicy.ClassifyLiteralPattern` ["Literal pattern fit, all 36 pairs", row 29](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/ClassifyLiteralPattern/verify/1/row/29), `Trulic.Compiler.Analysis.MatchPatternPolicy.ClassifyLiteralPattern` ["Literal pattern fit, all 36 pairs", row 3](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/ClassifyLiteralPattern/verify/1/row/3), `Trulic.Compiler.Analysis.MatchPatternPolicy.ClassifyLiteralPattern` ["Literal pattern fit, all 36 pairs", row 4](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/ClassifyLiteralPattern/verify/1/row/4), `Trulic.Compiler.Analysis.MatchPatternPolicy.ClassifyLiteralPattern` ["Literal pattern fit, all 36 pairs", row 5](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/ClassifyLiteralPattern/verify/1/row/5), `Trulic.Compiler.Analysis.MatchPatternPolicy.ClassifyLiteralPattern` ["Literal pattern fit, all 36 pairs", row 7](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/ClassifyLiteralPattern/verify/1/row/7)

<a id="/declarations/function/436c6f7361626c65427957696c6463617264"></a>

### `pure ClosableByWildcard`(subject: [ScalarClass](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/declarations/union/5363616c6172436c617373)): `Boolean`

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

**Rule:** cases of `subject`

| case | result | shown by |
|---|---|---|
| `Bool` | `true` | ["Which domains the value-match rule owns", row 1](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/ClosableByWildcard/verify/1/row/1) |
| `Integral` | `true` | ["Which domains the value-match rule owns", row 2](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/ClosableByWildcard/verify/1/row/2) |
| `Fractional` | `true` | ["Which domains the value-match rule owns", row 3](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/ClosableByWildcard/verify/1/row/3) |
| `Text` | `true` | ["Which domains the value-match rule owns", row 4](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/ClosableByWildcard/verify/1/row/4) |
| `Opaque` | `true` | ["Which domains the value-match rule owns", row 5](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/ClosableByWildcard/verify/1/row/5) |
| `Unclassified` | `false` | ["Which domains the value-match rule owns", row 6](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/ClosableByWildcard/verify/1/row/6) |

**Verified behaviors:**

- **Which domains the value-match rule owns** _[verified]_ — listed examples checked
  - <a id="/functions/ClosableByWildcard/verify/1/row/1"></a>`ScalarClass.Bool` == true _[verified]_ — returned `true`
  - <a id="/functions/ClosableByWildcard/verify/1/row/2"></a>`ScalarClass.Integral` == true _[verified]_ — returned `true`
  - <a id="/functions/ClosableByWildcard/verify/1/row/3"></a>`ScalarClass.Fractional` == true _[verified]_ — returned `true`
  - <a id="/functions/ClosableByWildcard/verify/1/row/4"></a>`ScalarClass.Text` == true _[verified]_ — returned `true`
  - <a id="/functions/ClosableByWildcard/verify/1/row/5"></a>`ScalarClass.Opaque` == true _[verified]_ — returned `true`
  - <a id="/functions/ClosableByWildcard/verify/1/row/6"></a>`ScalarClass.Unclassified` == false _[verified]_ — returned `false`

**Evidence:** 6 outcomes · 6 by rows · CC 6

**Mutation:** 6 changes · 6 caught by examples

- `true -> false` (occurrence 1) caught by `Trulic.Compiler.Analysis.MatchPatternPolicy.ClosableByWildcard` ["Which domains the value-match rule owns", row 1](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/ClosableByWildcard/verify/1/row/1)
- `true -> false` (occurrence 2) caught by `Trulic.Compiler.Analysis.MatchPatternPolicy.ClosableByWildcard` ["Which domains the value-match rule owns", row 2](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/ClosableByWildcard/verify/1/row/2)
- `true -> false` (occurrence 3) caught by `Trulic.Compiler.Analysis.MatchPatternPolicy.ClosableByWildcard` ["Which domains the value-match rule owns", row 3](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/ClosableByWildcard/verify/1/row/3)
- `true -> false` (occurrence 4) caught by `Trulic.Compiler.Analysis.MatchPatternPolicy.ClosableByWildcard` ["Which domains the value-match rule owns", row 4](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/ClosableByWildcard/verify/1/row/4)
- `true -> false` (occurrence 5) caught by `Trulic.Compiler.Analysis.MatchPatternPolicy.ClosableByWildcard` ["Which domains the value-match rule owns", row 5](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/ClosableByWildcard/verify/1/row/5)
- `false -> true` (occurrence 1) caught by `Trulic.Compiler.Analysis.MatchPatternPolicy.ClosableByWildcard` ["Which domains the value-match rule owns", row 6](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/ClosableByWildcard/verify/1/row/6)

<a id="/declarations/function/52656d6564696573466f72"></a>

### `pure RemediesFor`(subject: [ScalarClass](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/declarations/union/5363616c6172436c617373)): [LiteralRemedy](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/declarations/union/4c69746572616c52656d656479)

The remedies a TRULIC2101 message may name, beyond the guard and the
wildcard that compile for every class. An advised form passes analysis and
Roslyn, while an unadvised form stops at TRULIC2101, for every built-in
subject in each covered class.

**Rule:** cases of `subject`

| case | result | shown by |
|---|---|---|
| `Integral` | `LiteralRemedy.LiteralOrComparison` | ["Which remedies compile, per subject class", row 3](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/RemediesFor/verify/1/row/3) |
| `Fractional` | `LiteralRemedy.LiteralOrComparison` | ["Which remedies compile, per subject class", row 4](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/RemediesFor/verify/1/row/4) |
| `Bool` | `LiteralRemedy.LiteralOnly` | ["Which remedies compile, per subject class", row 1](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/RemediesFor/verify/1/row/1) |
| `Text` | `LiteralRemedy.LiteralOnly` | ["Which remedies compile, per subject class", row 2](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/RemediesFor/verify/1/row/2) |
| `Opaque` | `LiteralRemedy.NoLiteral` | ["Which remedies compile, per subject class", row 5](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/RemediesFor/verify/1/row/5) |
| `Unclassified` | `LiteralRemedy.NoLiteral` | ["Which remedies compile, per subject class", row 6](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/RemediesFor/verify/1/row/6) |

**Verified behaviors:**

- **Which remedies compile, per subject class** _[verified]_ — listed examples checked
  - <a id="/functions/RemediesFor/verify/1/row/1"></a>`ScalarClass.Bool` == LiteralRemedy.LiteralOnly _[verified]_ — returned a value
  - <a id="/functions/RemediesFor/verify/1/row/2"></a>`ScalarClass.Text` == LiteralRemedy.LiteralOnly _[verified]_ — returned a value
  - <a id="/functions/RemediesFor/verify/1/row/3"></a>`ScalarClass.Integral` == LiteralRemedy.LiteralOrComparison _[verified]_ — returned a value
  - <a id="/functions/RemediesFor/verify/1/row/4"></a>`ScalarClass.Fractional` == LiteralRemedy.LiteralOrComparison _[verified]_ — returned a value
  - <a id="/functions/RemediesFor/verify/1/row/5"></a>`ScalarClass.Opaque` == LiteralRemedy.NoLiteral _[verified]_ — returned a value
  - <a id="/functions/RemediesFor/verify/1/row/6"></a>`ScalarClass.Unclassified` == LiteralRemedy.NoLiteral _[verified]_ — returned a value

**Evidence:** 6 outcomes · 6 by rows · CC 6

**Mutation:** 6 changes · 6 caught by examples

- `LiteralRemedy.LiteralOrComparison -> LiteralRemedy.LiteralOnly` (occurrence 1) caught by `Trulic.Compiler.Analysis.MatchPatternPolicy.RemediesFor` ["Which remedies compile, per subject class", row 3](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/RemediesFor/verify/1/row/3)
- `LiteralRemedy.LiteralOrComparison -> LiteralRemedy.LiteralOnly` (occurrence 2) caught by `Trulic.Compiler.Analysis.MatchPatternPolicy.RemediesFor` ["Which remedies compile, per subject class", row 4](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/RemediesFor/verify/1/row/4)
- `LiteralRemedy.LiteralOnly -> LiteralRemedy.NoLiteral` (occurrence 1) caught by `Trulic.Compiler.Analysis.MatchPatternPolicy.RemediesFor` ["Which remedies compile, per subject class", row 1](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/RemediesFor/verify/1/row/1)
- `LiteralRemedy.LiteralOnly -> LiteralRemedy.NoLiteral` (occurrence 2) caught by `Trulic.Compiler.Analysis.MatchPatternPolicy.RemediesFor` ["Which remedies compile, per subject class", row 2](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/RemediesFor/verify/1/row/2)
- `LiteralRemedy.NoLiteral -> LiteralRemedy.LiteralOrComparison` (occurrence 1) caught by `Trulic.Compiler.Analysis.MatchPatternPolicy.RemediesFor` ["Which remedies compile, per subject class", row 5](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/RemediesFor/verify/1/row/5)
- `LiteralRemedy.NoLiteral -> LiteralRemedy.LiteralOrComparison` (occurrence 2) caught by `Trulic.Compiler.Analysis.MatchPatternPolicy.RemediesFor` ["Which remedies compile, per subject class", row 6](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/RemediesFor/verify/1/row/6)

<a id="/declarations/function/5370656c6c7343617365"></a>

### `pure SpellsCase`(binder: `String`, caseName: `String`): `Boolean`

Whether a lowercase name that binds spells a case of its position
(#1364). A pattern is read by the case of its first letter (ADR-0040),
so `draft` binds every value where `Draft` would match one case. The
two spellings differ only in case.

**Rule:** `binder.equalsIgnoringCase(caseName)`

**Verified behaviors:**

- **A binder spells a case when only the case of a letter differs** _[verified]_ — listed examples checked
  - <a id="/functions/SpellsCase/verify/1/row/1"></a>`(binder: "draft", caseName: "Draft")` == true _[verified]_ — returned a value
  - <a id="/functions/SpellsCase/verify/1/row/2"></a>`(binder: "inReview", caseName: "InReview")` == true _[verified]_ — returned a value
  - <a id="/functions/SpellsCase/verify/1/row/3"></a>`(binder: "inreview", caseName: "InReview")` == true _[verified]_ — returned a value
  - `(binder: "drafts", caseName: "Draft")` == false _[verified]_ — returned a value
  - `(binder: "in_review", caseName: "InReview")` == false _[verified]_ — returned a value

**Evidence:** no branch outcomes to cover · CC 1

**Mutation:** 1 change · 1 caught by examples

- `binder.equalsIgnoringCase(caseName) -> binder == caseName` (occurrence 1) caught by `Trulic.Compiler.Analysis.MatchPatternPolicy.SpellsCase` ["A binder spells a case when only the case of a letter differs", row 1](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/SpellsCase/verify/1/row/1), `Trulic.Compiler.Analysis.MatchPatternPolicy.SpellsCase` ["A binder spells a case when only the case of a letter differs", row 2](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/SpellsCase/verify/1/row/2), `Trulic.Compiler.Analysis.MatchPatternPolicy.SpellsCase` ["A binder spells a case when only the case of a letter differs", row 3](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/SpellsCase/verify/1/row/3)

<a id="/declarations/function/49734e65617243617365"></a>

### `pure IsNearCase`(distance: `Integer`, length: `Integer`): `Boolean`

Whether a binder that nothing reads, `distance` edits from a case name of
`length` letters, reads as a misspelling of that case (#1668). One edit is
always near; more edits are near when each covers three letters of the
name. Zero edits is SpellsCase, which has its own diagnostic.

**Rule:** `distance > 0 && (distance == 1 || distance <= length / 3)`

**Verified behaviors:**

- **A near case is one edit away, or one edit for each three letters** _[verified]_ — listed examples checked
  - <a id="/functions/IsNearCase/verify/1/row/1"></a>`(distance: 0, length: 5)` == false _[verified]_ — returned a value
  - <a id="/functions/IsNearCase/verify/1/row/2"></a>`(distance: 1, length: 2)` == true _[verified]_ — returned a value
  - <a id="/functions/IsNearCase/verify/1/row/3"></a>`(distance: 2, length: 6)` == true _[verified]_ — returned a value
  - <a id="/functions/IsNearCase/verify/1/row/4"></a>`(distance: 2, length: 5)` == false _[verified]_ — returned a value
  - <a id="/functions/IsNearCase/verify/1/row/5"></a>`(distance: 3, length: 9)` == true _[verified]_ — returned a value
  - <a id="/functions/IsNearCase/verify/1/row/6"></a>`(distance: 3, length: 8)` == false _[verified]_ — returned a value
  - <a id="/functions/IsNearCase/verify/1/row/7"></a>`(distance: 3074457345618258602, length: 9223372036854775807)` == true _[verified]_ — returned a value
  - <a id="/functions/IsNearCase/verify/1/row/8"></a>`(distance: 3074457345618258603, length: 9223372036854775807)` == false _[verified]_ — returned a value

**Generated questions**

Ask the policy owner for the expected result. Each replay shows what the current rule does.

- <a id="/declarations/function/49734e65617243617365/questions/69565D13582C8CDC494D146ACC1E29748CB26C43C9C250F2DB9927DBB5525FC7"></a>**What should IsNearCase do when distance is 0?**
  `IsNearCase(0, 2)` returned `false`. Based on ["A near case is one edit away, or one edit for each three letters", row 2](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/IsNearCase/verify/1/row/2).
- <a id="/declarations/function/49734e65617243617365/questions/457C590C6D2D3902FF2A6216DFFCA98BA01C48960146B05E785DA3A3425AC267"></a>**Should IsNearCase return a value when distance is -1?**
  `IsNearCase(-1, 2)` returned `false`. Based on ["A near case is one edit away, or one edit for each three letters", row 2](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/IsNearCase/verify/1/row/2).
- <a id="/declarations/function/49734e65617243617365/questions/376A69E5801020C5A5913570A39F23A41C01CB8E788A55FE9970841F7A3FA3B7"></a>**What should IsNearCase do when distance is 2?**
  `IsNearCase(2, 2)` returned `false`. Based on ["A near case is one edit away, or one edit for each three letters", row 2](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/IsNearCase/verify/1/row/2).
- <a id="/declarations/function/49734e65617243617365/questions/F90176205AAAF5CD60A342A9C68E945A1857A5ED7E292DBCB4B9553D88B4916D"></a>**What should IsNearCase do when distance is 0?**
  `IsNearCase(0, 9)` returned `false`. Based on ["A near case is one edit away, or one edit for each three letters", row 5](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/IsNearCase/verify/1/row/5).
- <a id="/declarations/function/49734e65617243617365/questions/ACE4BD8CA044C8DFC7B133196E2402631A4F5883D30C049EBFD74B8A208D10D9"></a>**Should IsNearCase return a value when distance is -1?**
  `IsNearCase(-1, 9)` returned `false`. Based on ["A near case is one edit away, or one edit for each three letters", row 5](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/IsNearCase/verify/1/row/5).

**Evidence:** no branch outcomes to cover · CC 1

**Mutation:** 6 changes · 6 caught by examples

- `(distance: Integer, length: Integer) -> (length: Integer, distance: Integer)` (occurrence 1) caught by `Trulic.Compiler.Analysis.MatchPatternPolicy.IsNearCase` ["A near case is one edit away, or one edit for each three letters", row 2](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/IsNearCase/verify/1/row/2), `Trulic.Compiler.Analysis.MatchPatternPolicy.IsNearCase` ["A near case is one edit away, or one edit for each three letters", row 3](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/IsNearCase/verify/1/row/3), `Trulic.Compiler.Analysis.MatchPatternPolicy.IsNearCase` ["A near case is one edit away, or one edit for each three letters", row 5](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/IsNearCase/verify/1/row/5), `Trulic.Compiler.Analysis.MatchPatternPolicy.IsNearCase` ["A near case is one edit away, or one edit for each three letters", row 7](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/IsNearCase/verify/1/row/7)
- `&& -> ||` (occurrence 1) caught by `Trulic.Compiler.Analysis.MatchPatternPolicy.IsNearCase` ["A near case is one edit away, or one edit for each three letters", row 1](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/IsNearCase/verify/1/row/1), `Trulic.Compiler.Analysis.MatchPatternPolicy.IsNearCase` ["A near case is one edit away, or one edit for each three letters", row 4](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/IsNearCase/verify/1/row/4), `Trulic.Compiler.Analysis.MatchPatternPolicy.IsNearCase` ["A near case is one edit away, or one edit for each three letters", row 6](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/IsNearCase/verify/1/row/6), `Trulic.Compiler.Analysis.MatchPatternPolicy.IsNearCase` ["A near case is one edit away, or one edit for each three letters", row 8](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/IsNearCase/verify/1/row/8)
- `> -> >=` (occurrence 1) caught by `Trulic.Compiler.Analysis.MatchPatternPolicy.IsNearCase` ["A near case is one edit away, or one edit for each three letters", row 1](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/IsNearCase/verify/1/row/1)
- `|| -> &&` (occurrence 1) caught by `Trulic.Compiler.Analysis.MatchPatternPolicy.IsNearCase` ["A near case is one edit away, or one edit for each three letters", row 2](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/IsNearCase/verify/1/row/2), `Trulic.Compiler.Analysis.MatchPatternPolicy.IsNearCase` ["A near case is one edit away, or one edit for each three letters", row 3](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/IsNearCase/verify/1/row/3), `Trulic.Compiler.Analysis.MatchPatternPolicy.IsNearCase` ["A near case is one edit away, or one edit for each three letters", row 5](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/IsNearCase/verify/1/row/5), `Trulic.Compiler.Analysis.MatchPatternPolicy.IsNearCase` ["A near case is one edit away, or one edit for each three letters", row 7](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/IsNearCase/verify/1/row/7)
- `== -> !=` (occurrence 1) caught by `Trulic.Compiler.Analysis.MatchPatternPolicy.IsNearCase` ["A near case is one edit away, or one edit for each three letters", row 2](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/IsNearCase/verify/1/row/2), `Trulic.Compiler.Analysis.MatchPatternPolicy.IsNearCase` ["A near case is one edit away, or one edit for each three letters", row 4](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/IsNearCase/verify/1/row/4), `Trulic.Compiler.Analysis.MatchPatternPolicy.IsNearCase` ["A near case is one edit away, or one edit for each three letters", row 6](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/IsNearCase/verify/1/row/6), `Trulic.Compiler.Analysis.MatchPatternPolicy.IsNearCase` ["A near case is one edit away, or one edit for each three letters", row 8](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/IsNearCase/verify/1/row/8)
- `<= -> <` (occurrence 1) caught by `Trulic.Compiler.Analysis.MatchPatternPolicy.IsNearCase` ["A near case is one edit away, or one edit for each three letters", row 3](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/IsNearCase/verify/1/row/3), `Trulic.Compiler.Analysis.MatchPatternPolicy.IsNearCase` ["A near case is one edit away, or one edit for each three letters", row 5](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/IsNearCase/verify/1/row/5)

<a id="/declarations/function/436173654e6f756e"></a>

### `pure CaseNoun`(owner: [CaseOwner](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/declarations/union/436173654f776e6572)): `String`

The word a message uses for a case of each owner.

**Rule:** cases of `owner`

| case | result | shown by |
|---|---|---|
| `Variant` | `"variant"` | ["One noun for each owner", row 1](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/CaseNoun/verify/1/row/1) |
| `Member` | `"member"` | ["One noun for each owner", row 2](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/CaseNoun/verify/1/row/2) |
| `TypeCase` | `"case"` | ["One noun for each owner", row 3](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/CaseNoun/verify/1/row/3) |
| `Kind` | `"kind"` | ["One noun for each owner", row 4](Trulic.Compiler.Analysis.MatchPatternPolicy.md#/functions/CaseNoun/verify/1/row/4) |

**Verified behaviors:**

- **One noun for each owner** _[verified]_ — listed examples checked
  - <a id="/functions/CaseNoun/verify/1/row/1"></a>`CaseOwner.Variant` == "variant" _[verified]_ — returned `"variant"`
  - <a id="/functions/CaseNoun/verify/1/row/2"></a>`CaseOwner.Member` == "member" _[verified]_ — returned `"member"`
  - <a id="/functions/CaseNoun/verify/1/row/3"></a>`CaseOwner.TypeCase` == "case" _[verified]_ — returned `"case"`
  - <a id="/functions/CaseNoun/verify/1/row/4"></a>`CaseOwner.Kind` == "kind" _[verified]_ — returned `"kind"`

**Evidence:** 4 outcomes · 4 by rows · CC 4

**Mutation:** No changes tested

## Unions

<a id="/declarations/union/5363616c6172436c617373"></a>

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

<a id="/declarations/union/4c69746572616c5061747465726e466974"></a>

### `LiteralPatternFit`

Whether a literal pattern of one class can match a subject of another.

- **`Compatible`**
- **`Incompatible`**
- **`Undetermined`**

<a id="/declarations/union/4c69746572616c52656d656479"></a>

### `LiteralRemedy`

Which remedies a TRULIC2101 message may name for a subject of a given
class. A guard and a wildcard compile for EVERY class and are not
enumerated here; this is only what a class adds to them.

The remedy is a property of the class, so it lives beside the
classification rather than as a branch in the analyzer.

- **`LiteralOrComparison`**
- **`LiteralOnly`**
- **`NoLiteral`**

<a id="/declarations/union/436173654f776e6572"></a>

### `CaseOwner`

What owns a case that a pattern position can match: a variant of a
union, a member of an enum, a type case of a union, or a kind of an
error.

- **`Variant`**
- **`Member`**
- **`TypeCase`**
- **`Kind`**

## Verification work

- `Trulic.Compiler.Analysis.MatchPatternPolicy.ClassOfType` arguments · routine check · reached the input budget. Distinct inputs 16 of 16, checked 16, excluded 0, lost 0. Evaluator calls 16. Evaluator only. Sources Example 15, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Compiler.Analysis.MatchPatternPolicy.ClassOfLiteral` arguments · routine check · reached the input budget. Distinct inputs 16 of 16, checked 16, excluded 0, lost 0. Evaluator calls 16. Evaluator only. Sources Example 6, Boundary 7, Draw 13. Independent draws 1. Generator 5, seed 42.
- `Trulic.Compiler.Analysis.MatchPatternPolicy.ClassifyLiteralPattern` arguments · routine check · reached the input budget. Population 36 before admission. Distinct inputs 16 of 16, checked 16, excluded 0, lost 0. Evaluator calls 16. Evaluator only. Sources Example 15, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Compiler.Analysis.MatchPatternPolicy.SpellsCase` arguments · routine check · reached the input budget. Distinct inputs 16 of 16, checked 16, excluded 0, lost 0. Evaluator calls 16. Evaluator only. Sources Example 5, Boundary 3, Draw 10. Independent draws 1. Generator 5, seed 42.
- `Trulic.Compiler.Analysis.MatchPatternPolicy.IsNearCase` arguments · routine check · reached the input budget. Distinct inputs 16 of 16, checked 16, excluded 0, lost 0. Evaluator calls 16. Evaluator only. Sources Example 8, Boundary 7, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Compiler.Analysis.MatchPatternPolicy.ClosableByWildcard` arguments · routine check · checked the full admitted domain. Population 6 before admission. Distinct inputs 6 of 6, checked 6, excluded 0, lost 0. Evaluator calls 6. Evaluator only. Sources Example 6, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Compiler.Analysis.MatchPatternPolicy.RemediesFor` arguments · routine check · checked the full admitted domain. Population 6 before admission. Distinct inputs 6 of 6, checked 6, excluded 0, lost 0. Evaluator calls 6. Evaluator only. Sources Example 6, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Compiler.Analysis.MatchPatternPolicy.CaseNoun` arguments · routine check · checked the full admitted domain. Population 4 before admission. Distinct inputs 4 of 4, checked 4, excluded 0, lost 0. Evaluator calls 4. Evaluator only. Sources Example 4, Draw 1. Independent draws 1. Generator 5, seed 42.
- Exploration · questions 8, failures 0, unresolved 5.
- Inputs from the budget 96. Evaluator calls 96, emitted calls 0, reused observations 0.
- Engine agreements 0, shared defects 0, disagreements 0. Lost inputs 0.

Exploration does not prove a claim. Counts exclude fresh confirmation, reduction and draft comparisons. One input can have several sources.

<a id="/evidence"></a>

## Module evidence

**Evidence:** 45 outcomes · 45 by rows · CC 47

**Mutation:** 49 changes · 49 caught by examples

## Trust

No trust entries.

