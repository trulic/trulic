# Module: Trulic.Compiler.Analysis.ScalarArithmeticPolicy

[Source file](../../src/Trulic.Compiler/Analysis/ScalarArithmeticPolicy.trulic)

_Project: `src/Trulic.Compiler`_

## Rationale

> What an operator over two built-in scalars denotes, and which names are
> numbers. Which scalar fills which slot is the conversion lattice's
> (ConversionLatticePolicy), which the typing pass reads. The typing pass
> keeps the questions it shares with the rest of the compiler (which names
> are temporal, which are aggregates) and asks this policy for the answer
> once a pair is known to be its business. The prose of every refusal stays
> in C#; this module decides only which type an operator denotes. Compiled
> into Trulic.Compiler through the checked-in bootstrap snapshot (ADR-0018).

**Claims:** verified

## Functions

<a id="/declarations/function/57696474684f66"></a>

### `pure WidthOf`(name: `String`): [NumericWidth](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/declarations/union/4e756d657269635769647468)

The width of a numeric scalar name, and the single owner of which names
are numbers.

**Rule:** cases of `name`

| case | result | shown by |
|---|---|---|
| `"Integer"` | `NumericWidth.Whole` | ["numeric names", row 1](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/IsNumeric/verify/1/row/1), ["duration factor", row 1](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/ScaledDuration/verify/1/row/1), ["temporal arithmetic", row 6](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/TemporalResult/verify/1/row/6), ["temporal arithmetic", row 7](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/TemporalResult/verify/1/row/7), ["numeric widths", row 1](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/WidthOf/verify/1/row/1) |
| `"Decimal"` | `NumericWidth.Real` | ["numeric names", row 2](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/IsNumeric/verify/1/row/2), ["duration factor", row 2](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/ScaledDuration/verify/1/row/2), ["temporal arithmetic", row 15](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/TemporalResult/verify/1/row/15), ["temporal arithmetic", row 17](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/TemporalResult/verify/1/row/17), ["numeric widths", row 2](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/WidthOf/verify/1/row/2) |
| `"Rational"` | `NumericWidth.Real` | ["numeric widths", row 3](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/WidthOf/verify/1/row/3) |
| `_` | `NumericWidth.NotNumeric` | ["numeric names", row 3](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/IsNumeric/verify/1/row/3), ["duration factor", row 3](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/ScaledDuration/verify/1/row/3), ["temporal arithmetic", row 16](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/TemporalResult/verify/1/row/16), ["numeric widths", row 4](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/WidthOf/verify/1/row/4), ["numeric widths", row 5](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/WidthOf/verify/1/row/5) |

**Called by Trulic functions:** [Trulic.Compiler.Analysis.ScalarArithmeticPolicy.IsNumeric](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/declarations/function/49734e756d65726963), [Trulic.Compiler.Analysis.ScalarArithmeticPolicy.ScaledDuration](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/declarations/function/5363616c65644475726174696f6e)

**Verified behaviors:**

- **numeric widths** _[verified]_ — listed examples checked
  - <a id="/functions/WidthOf/verify/1/row/1"></a>`"Integer"` == NumericWidth.Whole _[verified]_ — returned a value
  - <a id="/functions/WidthOf/verify/1/row/2"></a>`"Decimal"` == NumericWidth.Real _[verified]_ — returned a value
  - <a id="/functions/WidthOf/verify/1/row/3"></a>`"Rational"` == NumericWidth.Real _[verified]_ — returned a value
  - <a id="/functions/WidthOf/verify/1/row/4"></a>`"String"` == NumericWidth.NotNumeric _[verified]_ — returned a value
  - <a id="/functions/WidthOf/verify/1/row/5"></a>`"Duration"` == NumericWidth.NotNumeric _[verified]_ — returned a value

**Evidence:** 4 outcomes · 4 by rows · CC 4

**Mutation:** 4 variants · 4 by rows

- `NumericWidth.Whole -> NumericWidth.Real` (occurrence 1) caught by `Trulic.Compiler.Analysis.ScalarArithmeticPolicy.ScaledDuration` ["duration factor", row 1](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/ScaledDuration/verify/1/row/1), `Trulic.Compiler.Analysis.ScalarArithmeticPolicy.TemporalResult` ["temporal arithmetic", row 6](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/TemporalResult/verify/1/row/6), `Trulic.Compiler.Analysis.ScalarArithmeticPolicy.TemporalResult` ["temporal arithmetic", row 7](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/TemporalResult/verify/1/row/7), `Trulic.Compiler.Analysis.ScalarArithmeticPolicy.WidthOf` ["numeric widths", row 1](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/WidthOf/verify/1/row/1)
- `NumericWidth.Real -> NumericWidth.NotNumeric` (occurrence 1) caught by `Trulic.Compiler.Analysis.ScalarArithmeticPolicy.IsNumeric` ["numeric names", row 2](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/IsNumeric/verify/1/row/2), `Trulic.Compiler.Analysis.ScalarArithmeticPolicy.WidthOf` ["numeric widths", row 2](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/WidthOf/verify/1/row/2)
- `NumericWidth.Real -> NumericWidth.NotNumeric` (occurrence 2) caught by `Trulic.Compiler.Analysis.ScalarArithmeticPolicy.WidthOf` ["numeric widths", row 3](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/WidthOf/verify/1/row/3)
- `NumericWidth.NotNumeric -> NumericWidth.Whole` (occurrence 1) caught by `Trulic.Compiler.Analysis.ScalarArithmeticPolicy.IsNumeric` ["numeric names", row 3](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/IsNumeric/verify/1/row/3), `Trulic.Compiler.Analysis.ScalarArithmeticPolicy.ScaledDuration` ["duration factor", row 3](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/ScaledDuration/verify/1/row/3), `Trulic.Compiler.Analysis.ScalarArithmeticPolicy.TemporalResult` ["temporal arithmetic", row 16](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/TemporalResult/verify/1/row/16), `Trulic.Compiler.Analysis.ScalarArithmeticPolicy.WidthOf` ["numeric widths", row 4](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/WidthOf/verify/1/row/4), `Trulic.Compiler.Analysis.ScalarArithmeticPolicy.WidthOf` ["numeric widths", row 5](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/WidthOf/verify/1/row/5)

<a id="/declarations/function/49734e756d65726963"></a>

### `pure IsNumeric`(name: `String`): `Boolean`

Whether the name is one of the numeric scalars.

**Rule:** cases of `WidthOf(name)`

| case | result | shown by |
|---|---|---|
| `NotNumeric` | `false` | ["numeric names", row 3](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/IsNumeric/verify/1/row/3) |
| `_` | `true` | ["numeric names", row 1](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/IsNumeric/verify/1/row/1), ["numeric names", row 2](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/IsNumeric/verify/1/row/2) |

**Calls:** [Trulic.Compiler.Analysis.ScalarArithmeticPolicy.WidthOf](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/declarations/function/57696474684f66)

**Verified behaviors:**

- **numeric names** _[verified]_ — listed examples checked
  - <a id="/functions/IsNumeric/verify/1/row/1"></a>`"Integer"` == true _[verified]_ — returned `true`
  - <a id="/functions/IsNumeric/verify/1/row/2"></a>`"Decimal"` == true _[verified]_ — returned `true`
  - <a id="/functions/IsNumeric/verify/1/row/3"></a>`"Boolean"` == false _[verified]_ — returned `false`

**Evidence:** 2 outcomes · 2 by rows · CC 2

**Mutation:** 2 variants · 2 by rows

- `false -> true` (occurrence 1) caught by `Trulic.Compiler.Analysis.ScalarArithmeticPolicy.IsNumeric` ["numeric names", row 3](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/IsNumeric/verify/1/row/3)
- `true -> false` (occurrence 1) caught by `Trulic.Compiler.Analysis.ScalarArithmeticPolicy.IsNumeric` ["numeric names", row 1](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/IsNumeric/verify/1/row/1), `Trulic.Compiler.Analysis.ScalarArithmeticPolicy.IsNumeric` ["numeric names", row 2](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/IsNumeric/verify/1/row/2)

<a id="/declarations/function/49734f72646572696e674f70657261746f72"></a>

### `pure IsOrderingOperator`(op: `String`): `Boolean`

The operators that ask for an ordering, so the arithmetic tables, the
analyzers that read them and the row rule ask one set (#908).

**Rule:** cases of `op`

| case | result | shown by |
|---|---|---|
| `"<"` | `true` | ["ordering operators", row 1](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/IsOrderingOperator/verify/1/row/1), ["numeric arithmetic", row 8](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/NumericResult/verify/1/row/8), ["ordering result", row 1](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/OrderingResult/verify/1/row/1), ["temporal arithmetic", row 10](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/TemporalResult/verify/1/row/10), ["temporal arithmetic", row 11](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/TemporalResult/verify/1/row/11), ["temporal arithmetic", row 8](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/TemporalResult/verify/1/row/8), ["text arithmetic", row 2](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/TextResult/verify/1/row/2), ["timeline order result", row 1](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/TimelineOrderResult/verify/1/row/1), ["timeline order result", row 2](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/TimelineOrderResult/verify/1/row/2), ["timeline order result", row 3](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/TimelineOrderResult/verify/1/row/3) |
| `"<="` | `true` | ["ordering operators", row 2](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/IsOrderingOperator/verify/1/row/2) |
| `">"` | `true` | ["ordering operators", row 3](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/IsOrderingOperator/verify/1/row/3) |
| `">="` | `true` | ["ordering operators", row 4](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/IsOrderingOperator/verify/1/row/4), ["numeric arithmetic", row 9](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/NumericResult/verify/1/row/9), ["temporal arithmetic", row 9](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/TemporalResult/verify/1/row/9), ["text arithmetic", row 3](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/TextResult/verify/1/row/3) |
| `_` | `false` | ["ordering operators", row 5](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/IsOrderingOperator/verify/1/row/5), ["ordering operators", row 6](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/IsOrderingOperator/verify/1/row/6), ["numeric arithmetic", row 10](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/NumericResult/verify/1/row/10), ["ordering result", row 2](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/OrderingResult/verify/1/row/2), ["temporal arithmetic", row 12](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/TemporalResult/verify/1/row/12), ["temporal arithmetic", row 13](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/TemporalResult/verify/1/row/13), ["temporal arithmetic", row 14](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/TemporalResult/verify/1/row/14), ["temporal arithmetic", row 18](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/TemporalResult/verify/1/row/18), ["temporal arithmetic", row 19](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/TemporalResult/verify/1/row/19), ["text arithmetic", row 4](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/TextResult/verify/1/row/4), ["text arithmetic", row 5](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/TextResult/verify/1/row/5), ["timeline order result", row 4](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/TimelineOrderResult/verify/1/row/4) |

**Called by Trulic functions:** [Trulic.Compiler.Analysis.ScalarArithmeticPolicy.OrderingResult](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/declarations/function/4f72646572696e67526573756c74), [Trulic.Compiler.Analysis.ScalarArithmeticPolicy.TimelineOrderResult](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/declarations/function/54696d656c696e654f72646572526573756c74)

**Verified behaviors:**

- **ordering operators** _[verified]_ — listed examples checked
  - <a id="/functions/IsOrderingOperator/verify/1/row/1"></a>`"<"` == true _[verified]_ — returned `true`
  - <a id="/functions/IsOrderingOperator/verify/1/row/2"></a>`"<="` == true _[verified]_ — returned `true`
  - <a id="/functions/IsOrderingOperator/verify/1/row/3"></a>`">"` == true _[verified]_ — returned `true`
  - <a id="/functions/IsOrderingOperator/verify/1/row/4"></a>`">="` == true _[verified]_ — returned `true`
  - <a id="/functions/IsOrderingOperator/verify/1/row/5"></a>`"=="` == false _[verified]_ — returned `false`
  - <a id="/functions/IsOrderingOperator/verify/1/row/6"></a>`"+"` == false _[verified]_ — returned `false`

**Evidence:** 5 outcomes · 5 by rows · CC 5

**Mutation:** 5 variants · 5 by rows

- `true -> false` (occurrence 1) caught by `Trulic.Compiler.Analysis.ScalarArithmeticPolicy.IsOrderingOperator` ["ordering operators", row 1](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/IsOrderingOperator/verify/1/row/1), `Trulic.Compiler.Analysis.ScalarArithmeticPolicy.NumericResult` ["numeric arithmetic", row 8](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/NumericResult/verify/1/row/8), `Trulic.Compiler.Analysis.ScalarArithmeticPolicy.OrderingResult` ["ordering result", row 1](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/OrderingResult/verify/1/row/1), `Trulic.Compiler.Analysis.ScalarArithmeticPolicy.TemporalResult` ["temporal arithmetic", row 8](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/TemporalResult/verify/1/row/8), `Trulic.Compiler.Analysis.ScalarArithmeticPolicy.TextResult` ["text arithmetic", row 2](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/TextResult/verify/1/row/2), `Trulic.Compiler.Analysis.ScalarArithmeticPolicy.TimelineOrderResult` ["timeline order result", row 1](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/TimelineOrderResult/verify/1/row/1)
- `true -> false` (occurrence 2) caught by `Trulic.Compiler.Analysis.ScalarArithmeticPolicy.IsOrderingOperator` ["ordering operators", row 2](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/IsOrderingOperator/verify/1/row/2)
- `true -> false` (occurrence 3) caught by `Trulic.Compiler.Analysis.ScalarArithmeticPolicy.IsOrderingOperator` ["ordering operators", row 3](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/IsOrderingOperator/verify/1/row/3)
- `true -> false` (occurrence 4) caught by `Trulic.Compiler.Analysis.ScalarArithmeticPolicy.IsOrderingOperator` ["ordering operators", row 4](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/IsOrderingOperator/verify/1/row/4), `Trulic.Compiler.Analysis.ScalarArithmeticPolicy.NumericResult` ["numeric arithmetic", row 9](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/NumericResult/verify/1/row/9), `Trulic.Compiler.Analysis.ScalarArithmeticPolicy.TemporalResult` ["temporal arithmetic", row 9](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/TemporalResult/verify/1/row/9), `Trulic.Compiler.Analysis.ScalarArithmeticPolicy.TextResult` ["text arithmetic", row 3](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/TextResult/verify/1/row/3)
- `false -> true` (occurrence 1) caught by `Trulic.Compiler.Analysis.ScalarArithmeticPolicy.IsOrderingOperator` ["ordering operators", row 5](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/IsOrderingOperator/verify/1/row/5), `Trulic.Compiler.Analysis.ScalarArithmeticPolicy.IsOrderingOperator` ["ordering operators", row 6](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/IsOrderingOperator/verify/1/row/6), `Trulic.Compiler.Analysis.ScalarArithmeticPolicy.NumericResult` ["numeric arithmetic", row 10](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/NumericResult/verify/1/row/10), `Trulic.Compiler.Analysis.ScalarArithmeticPolicy.OrderingResult` ["ordering result", row 2](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/OrderingResult/verify/1/row/2), `Trulic.Compiler.Analysis.ScalarArithmeticPolicy.TemporalResult` ["temporal arithmetic", row 13](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/TemporalResult/verify/1/row/13), `Trulic.Compiler.Analysis.ScalarArithmeticPolicy.TemporalResult` ["temporal arithmetic", row 19](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/TemporalResult/verify/1/row/19), `Trulic.Compiler.Analysis.ScalarArithmeticPolicy.TextResult` ["text arithmetic", row 4](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/TextResult/verify/1/row/4), `Trulic.Compiler.Analysis.ScalarArithmeticPolicy.TextResult` ["text arithmetic", row 5](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/TextResult/verify/1/row/5), `Trulic.Compiler.Analysis.ScalarArithmeticPolicy.TimelineOrderResult` ["timeline order result", row 4](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/TimelineOrderResult/verify/1/row/4)

<a id="/declarations/function/4e756d65726963526573756c74"></a>

### `pure NumericResult`(op: `String`, left: [NumericKind](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/declarations/union/4e756d657269634b696e64), right: [NumericKind](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/declarations/union/4e756d657269634b696e64)): [ArithmeticResult](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/declarations/union/41726974686d65746963526573756c74)

What an operator over two numeric scalars denotes (#882). Every pairing
carries +, -, *, / and ordering. Division and arithmetic with any
fractional operand denote Rational; Integer-only +, -, * stay checked.

**Rule:** cases of `op`

| case | result | shown by |
|---|---|---|
| `"/"` | `ArithmeticResult.Denotes("Rational")` | ["numeric arithmetic", row 1](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/NumericResult/verify/1/row/1) |
| `"+"` | `SumResult(left, right)` | ["numeric arithmetic", row 2](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/NumericResult/verify/1/row/2), ["numeric arithmetic", row 5](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/NumericResult/verify/1/row/5) |
| `"-"` | `SumResult(left, right)` | ["numeric arithmetic", row 3](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/NumericResult/verify/1/row/3), ["numeric arithmetic", row 6](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/NumericResult/verify/1/row/6) |
| `"*"` | `SumResult(left, right)` | ["numeric arithmetic", row 4](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/NumericResult/verify/1/row/4), ["numeric arithmetic", row 7](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/NumericResult/verify/1/row/7) |
| `_` | `OrderingResult(op)` | ["numeric arithmetic", row 10](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/NumericResult/verify/1/row/10), ["numeric arithmetic", row 8](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/NumericResult/verify/1/row/8), ["numeric arithmetic", row 9](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/NumericResult/verify/1/row/9) |

**Calls:** [Trulic.Compiler.Analysis.ScalarArithmeticPolicy.OrderingResult](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/declarations/function/4f72646572696e67526573756c74), [Trulic.Compiler.Analysis.ScalarArithmeticPolicy.SumResult](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/declarations/function/53756d526573756c74)

**Verified behaviors:**

- **numeric arithmetic** _[verified]_ — listed examples checked
  - <a id="/functions/NumericResult/verify/1/row/1"></a>`(op: "/", left: NumericKind.Integer, right: NumericKind.Integer)` == ArithmeticResult.Denotes("Rational") _[verified]_ — returned a value
  - <a id="/functions/NumericResult/verify/1/row/2"></a>`(op: "+", left: NumericKind.Integer, right: NumericKind.Integer)` == ArithmeticResult.Denotes("Integer") _[verified]_ — returned a value
  - <a id="/functions/NumericResult/verify/1/row/3"></a>`(op: "-", left: NumericKind.Integer, right: NumericKind.Integer)` == ArithmeticResult.Denotes("Integer") _[verified]_ — returned a value
  - <a id="/functions/NumericResult/verify/1/row/4"></a>`(op: "*", left: NumericKind.Integer, right: NumericKind.Integer)` == ArithmeticResult.Denotes("Integer") _[verified]_ — returned a value
  - <a id="/functions/NumericResult/verify/1/row/5"></a>`(op: "+", left: NumericKind.Decimal, right: NumericKind.Integer)` == ArithmeticResult.Denotes("Rational") _[verified]_ — returned a value
  - <a id="/functions/NumericResult/verify/1/row/6"></a>`(op: "-", left: NumericKind.Integer, right: NumericKind.Decimal)` == ArithmeticResult.Denotes("Rational") _[verified]_ — returned a value
  - <a id="/functions/NumericResult/verify/1/row/7"></a>`(op: "*", left: NumericKind.Integer, right: NumericKind.Decimal)` == ArithmeticResult.Denotes("Rational") _[verified]_ — returned a value
  - <a id="/functions/NumericResult/verify/1/row/8"></a>`(op: "<", left: NumericKind.Integer, right: NumericKind.Decimal)` == ArithmeticResult.Denotes("Boolean") _[verified]_ — returned a value
  - <a id="/functions/NumericResult/verify/1/row/9"></a>`(op: ">=", left: NumericKind.Integer, right: NumericKind.Integer)` == ArithmeticResult.Denotes("Boolean") _[verified]_ — returned a value
  - <a id="/functions/NumericResult/verify/1/row/10"></a>`(op: "%", left: NumericKind.Integer, right: NumericKind.Integer)` == ArithmeticResult.Refused _[verified]_ — returned a value

**Evidence:** 5 outcomes · 5 by rows · CC 5

**Mutation:** 4 variants · 4 equivalent (Sampled)

<a id="/declarations/function/53756d526573756c74"></a>

### `pure SumResult`(left: [NumericKind](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/declarations/union/4e756d657269634b696e64), right: [NumericKind](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/declarations/union/4e756d657269634b696e64)): [ArithmeticResult](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/declarations/union/41726974686d65746963526573756c74)

The type a sum, difference or product over two numbers denotes.

**Rule:** conditional

| when | result | shown by |
|---|---|---|
| `left == NumericKind.Decimal \|\| right == NumericKind.Decimal` | `ArithmeticResult.Denotes("Rational")` | ["numeric arithmetic", row 5](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/NumericResult/verify/1/row/5), ["numeric arithmetic", row 6](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/NumericResult/verify/1/row/6), ["numeric arithmetic", row 7](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/NumericResult/verify/1/row/7), ["sum result", row 1](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/SumResult/verify/1/row/1), ["sum result", row 2](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/SumResult/verify/1/row/2) |
| _otherwise_ | `ArithmeticResult.Denotes("Integer")` | ["numeric arithmetic", row 2](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/NumericResult/verify/1/row/2), ["numeric arithmetic", row 3](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/NumericResult/verify/1/row/3), ["numeric arithmetic", row 4](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/NumericResult/verify/1/row/4), ["sum result", row 3](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/SumResult/verify/1/row/3) |

**Called by Trulic functions:** [Trulic.Compiler.Analysis.ScalarArithmeticPolicy.NumericResult](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/declarations/function/4e756d65726963526573756c74)

**Verified behaviors:**

- **sum result** _[verified]_ — listed examples checked
  - <a id="/functions/SumResult/verify/1/row/1"></a>`(left: NumericKind.Decimal, right: NumericKind.Integer)` == ArithmeticResult.Denotes("Rational") _[verified]_ — returned a value
  - <a id="/functions/SumResult/verify/1/row/2"></a>`(left: NumericKind.Integer, right: NumericKind.Decimal)` == ArithmeticResult.Denotes("Rational") _[verified]_ — returned a value
  - <a id="/functions/SumResult/verify/1/row/3"></a>`(left: NumericKind.Integer, right: NumericKind.Integer)` == ArithmeticResult.Denotes("Integer") _[verified]_ — returned a value

**Evidence:** 6 outcomes · 6 by rows · CC 3

**Mutation:** 7 variants · 6 by rows · 1 equivalent (Sampled)

- `if (left == NumericKind.Decimal || right == NumericKind.Decimal) { … } -> (removed)` (occurrence 1) caught by `Trulic.Compiler.Analysis.ScalarArithmeticPolicy.NumericResult` ["numeric arithmetic", row 5](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/NumericResult/verify/1/row/5), `Trulic.Compiler.Analysis.ScalarArithmeticPolicy.NumericResult` ["numeric arithmetic", row 6](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/NumericResult/verify/1/row/6), `Trulic.Compiler.Analysis.ScalarArithmeticPolicy.NumericResult` ["numeric arithmetic", row 7](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/NumericResult/verify/1/row/7), `Trulic.Compiler.Analysis.ScalarArithmeticPolicy.SumResult` ["sum result", row 1](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/SumResult/verify/1/row/1), `Trulic.Compiler.Analysis.ScalarArithmeticPolicy.SumResult` ["sum result", row 2](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/SumResult/verify/1/row/2)
- `|| -> &&` (occurrence 1) caught by `Trulic.Compiler.Analysis.ScalarArithmeticPolicy.NumericResult` ["numeric arithmetic", row 5](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/NumericResult/verify/1/row/5), `Trulic.Compiler.Analysis.ScalarArithmeticPolicy.NumericResult` ["numeric arithmetic", row 6](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/NumericResult/verify/1/row/6), `Trulic.Compiler.Analysis.ScalarArithmeticPolicy.NumericResult` ["numeric arithmetic", row 7](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/NumericResult/verify/1/row/7), `Trulic.Compiler.Analysis.ScalarArithmeticPolicy.SumResult` ["sum result", row 1](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/SumResult/verify/1/row/1), `Trulic.Compiler.Analysis.ScalarArithmeticPolicy.SumResult` ["sum result", row 2](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/SumResult/verify/1/row/2)
- `== -> !=` (occurrence 1) caught by `Trulic.Compiler.Analysis.ScalarArithmeticPolicy.NumericResult` ["numeric arithmetic", row 2](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/NumericResult/verify/1/row/2), `Trulic.Compiler.Analysis.ScalarArithmeticPolicy.NumericResult` ["numeric arithmetic", row 3](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/NumericResult/verify/1/row/3), `Trulic.Compiler.Analysis.ScalarArithmeticPolicy.NumericResult` ["numeric arithmetic", row 4](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/NumericResult/verify/1/row/4), `Trulic.Compiler.Analysis.ScalarArithmeticPolicy.NumericResult` ["numeric arithmetic", row 5](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/NumericResult/verify/1/row/5), `Trulic.Compiler.Analysis.ScalarArithmeticPolicy.SumResult` ["sum result", row 1](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/SumResult/verify/1/row/1), `Trulic.Compiler.Analysis.ScalarArithmeticPolicy.SumResult` ["sum result", row 3](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/SumResult/verify/1/row/3)
- `NumericKind.Decimal -> NumericKind.Integer` (occurrence 1) caught by `Trulic.Compiler.Analysis.ScalarArithmeticPolicy.NumericResult` ["numeric arithmetic", row 2](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/NumericResult/verify/1/row/2), `Trulic.Compiler.Analysis.ScalarArithmeticPolicy.NumericResult` ["numeric arithmetic", row 3](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/NumericResult/verify/1/row/3), `Trulic.Compiler.Analysis.ScalarArithmeticPolicy.NumericResult` ["numeric arithmetic", row 4](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/NumericResult/verify/1/row/4), `Trulic.Compiler.Analysis.ScalarArithmeticPolicy.NumericResult` ["numeric arithmetic", row 5](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/NumericResult/verify/1/row/5), `Trulic.Compiler.Analysis.ScalarArithmeticPolicy.SumResult` ["sum result", row 1](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/SumResult/verify/1/row/1), `Trulic.Compiler.Analysis.ScalarArithmeticPolicy.SumResult` ["sum result", row 3](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/SumResult/verify/1/row/3)
- `== -> !=` (occurrence 2) caught by `Trulic.Compiler.Analysis.ScalarArithmeticPolicy.NumericResult` ["numeric arithmetic", row 2](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/NumericResult/verify/1/row/2), `Trulic.Compiler.Analysis.ScalarArithmeticPolicy.NumericResult` ["numeric arithmetic", row 3](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/NumericResult/verify/1/row/3), `Trulic.Compiler.Analysis.ScalarArithmeticPolicy.NumericResult` ["numeric arithmetic", row 4](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/NumericResult/verify/1/row/4), `Trulic.Compiler.Analysis.ScalarArithmeticPolicy.NumericResult` ["numeric arithmetic", row 6](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/NumericResult/verify/1/row/6), `Trulic.Compiler.Analysis.ScalarArithmeticPolicy.NumericResult` ["numeric arithmetic", row 7](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/NumericResult/verify/1/row/7), `Trulic.Compiler.Analysis.ScalarArithmeticPolicy.SumResult` ["sum result", row 2](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/SumResult/verify/1/row/2), `Trulic.Compiler.Analysis.ScalarArithmeticPolicy.SumResult` ["sum result", row 3](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/SumResult/verify/1/row/3)
- `NumericKind.Decimal -> NumericKind.Integer` (occurrence 2) caught by `Trulic.Compiler.Analysis.ScalarArithmeticPolicy.NumericResult` ["numeric arithmetic", row 2](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/NumericResult/verify/1/row/2), `Trulic.Compiler.Analysis.ScalarArithmeticPolicy.NumericResult` ["numeric arithmetic", row 3](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/NumericResult/verify/1/row/3), `Trulic.Compiler.Analysis.ScalarArithmeticPolicy.NumericResult` ["numeric arithmetic", row 4](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/NumericResult/verify/1/row/4), `Trulic.Compiler.Analysis.ScalarArithmeticPolicy.NumericResult` ["numeric arithmetic", row 6](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/NumericResult/verify/1/row/6), `Trulic.Compiler.Analysis.ScalarArithmeticPolicy.NumericResult` ["numeric arithmetic", row 7](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/NumericResult/verify/1/row/7), `Trulic.Compiler.Analysis.ScalarArithmeticPolicy.SumResult` ["sum result", row 2](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/SumResult/verify/1/row/2), `Trulic.Compiler.Analysis.ScalarArithmeticPolicy.SumResult` ["sum result", row 3](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/SumResult/verify/1/row/3)

<a id="/declarations/function/4f72646572696e67526573756c74"></a>

### `pure OrderingResult`(op: `String`): [ArithmeticResult](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/declarations/union/41726974686d65746963526573756c74)

Boolean for an ordering, refused for every other operator.

**Rule:** conditional

| when | result | shown by |
|---|---|---|
| `IsOrderingOperator(op)` | `ArithmeticResult.Denotes("Boolean")` | ["numeric arithmetic", row 8](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/NumericResult/verify/1/row/8), ["numeric arithmetic", row 9](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/NumericResult/verify/1/row/9), ["ordering result", row 1](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/OrderingResult/verify/1/row/1), ["text arithmetic", row 2](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/TextResult/verify/1/row/2), ["text arithmetic", row 3](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/TextResult/verify/1/row/3) |
| _otherwise_ | `ArithmeticResult.Refused` | ["numeric arithmetic", row 10](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/NumericResult/verify/1/row/10), ["ordering result", row 2](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/OrderingResult/verify/1/row/2), ["text arithmetic", row 4](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/TextResult/verify/1/row/4), ["text arithmetic", row 5](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/TextResult/verify/1/row/5) |

**Calls:** [Trulic.Compiler.Analysis.ScalarArithmeticPolicy.IsOrderingOperator](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/declarations/function/49734f72646572696e674f70657261746f72)

**Called by Trulic functions:** [Trulic.Compiler.Analysis.ScalarArithmeticPolicy.NumericResult](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/declarations/function/4e756d65726963526573756c74), [Trulic.Compiler.Analysis.ScalarArithmeticPolicy.TextResult](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/declarations/function/54657874526573756c74)

**Verified behaviors:**

- **ordering result** _[verified]_ — listed examples checked
  - <a id="/functions/OrderingResult/verify/1/row/1"></a>`"<"` == ArithmeticResult.Denotes("Boolean") _[verified]_ — returned a value
  - <a id="/functions/OrderingResult/verify/1/row/2"></a>`"%"` == ArithmeticResult.Refused _[verified]_ — returned a value

**Evidence:** 2 outcomes · 2 by rows · CC 2

**Mutation:** 1 variants · 1 by rows

- `if (IsOrderingOperator(op)) { … } -> (removed)` (occurrence 1) caught by `Trulic.Compiler.Analysis.ScalarArithmeticPolicy.NumericResult` ["numeric arithmetic", row 8](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/NumericResult/verify/1/row/8), `Trulic.Compiler.Analysis.ScalarArithmeticPolicy.NumericResult` ["numeric arithmetic", row 9](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/NumericResult/verify/1/row/9), `Trulic.Compiler.Analysis.ScalarArithmeticPolicy.OrderingResult` ["ordering result", row 1](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/OrderingResult/verify/1/row/1), `Trulic.Compiler.Analysis.ScalarArithmeticPolicy.TextResult` ["text arithmetic", row 2](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/TextResult/verify/1/row/2), `Trulic.Compiler.Analysis.ScalarArithmeticPolicy.TextResult` ["text arithmetic", row 3](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/TextResult/verify/1/row/3)

<a id="/declarations/function/54657874526573756c74"></a>

### `pure TextResult`(op: `String`): [ArithmeticResult](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/declarations/union/41726974686d65746963526573756c74)

What an operator over two Strings denotes: + concatenates and ordering is
by code point (section 3.1.2, ADR-0032). There is no String - String.

**Rule:** conditional

| when | result | shown by |
|---|---|---|
| `op == "+"` | `ArithmeticResult.Denotes("String")` | ["text arithmetic", row 1](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/TextResult/verify/1/row/1) |
| _otherwise_ | `OrderingResult(op)` | ["text arithmetic", row 2](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/TextResult/verify/1/row/2), ["text arithmetic", row 3](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/TextResult/verify/1/row/3), ["text arithmetic", row 4](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/TextResult/verify/1/row/4), ["text arithmetic", row 5](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/TextResult/verify/1/row/5) |

**Calls:** [Trulic.Compiler.Analysis.ScalarArithmeticPolicy.OrderingResult](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/declarations/function/4f72646572696e67526573756c74)

**Verified behaviors:**

- **text arithmetic** _[verified]_ — listed examples checked
  - <a id="/functions/TextResult/verify/1/row/1"></a>`"+"` == ArithmeticResult.Denotes("String") _[verified]_ — returned a value
  - <a id="/functions/TextResult/verify/1/row/2"></a>`"<"` == ArithmeticResult.Denotes("Boolean") _[verified]_ — returned a value
  - <a id="/functions/TextResult/verify/1/row/3"></a>`">="` == ArithmeticResult.Denotes("Boolean") _[verified]_ — returned a value
  - <a id="/functions/TextResult/verify/1/row/4"></a>`"-"` == ArithmeticResult.Refused _[verified]_ — returned a value
  - <a id="/functions/TextResult/verify/1/row/5"></a>`"*"` == ArithmeticResult.Refused _[verified]_ — returned a value

**Evidence:** 2 outcomes · 2 by rows · CC 2

**Mutation:** 2 variants · 2 by rows

- `if (op == "+") { … } -> (removed)` (occurrence 1) caught by `Trulic.Compiler.Analysis.ScalarArithmeticPolicy.TextResult` ["text arithmetic", row 1](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/TextResult/verify/1/row/1)
- `== -> !=` (occurrence 1) caught by `Trulic.Compiler.Analysis.ScalarArithmeticPolicy.TextResult` ["text arithmetic", row 1](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/TextResult/verify/1/row/1), `Trulic.Compiler.Analysis.ScalarArithmeticPolicy.TextResult` ["text arithmetic", row 2](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/TextResult/verify/1/row/2), `Trulic.Compiler.Analysis.ScalarArithmeticPolicy.TextResult` ["text arithmetic", row 3](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/TextResult/verify/1/row/3), `Trulic.Compiler.Analysis.ScalarArithmeticPolicy.TextResult` ["text arithmetic", row 4](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/TextResult/verify/1/row/4), `Trulic.Compiler.Analysis.ScalarArithmeticPolicy.TextResult` ["text arithmetic", row 5](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/TextResult/verify/1/row/5)

<a id="/declarations/function/4f72646572734f6e54696d656c696e65"></a>

### `pure OrdersOnTimeline`(name: `String`): `Boolean`

Whether two values of the name order against each other on the timeline.
Instant and Duration do, and so do two values of ONE civil name
(ADR-0029). CalendarDuration does not: one month and thirty days agree on
no date (#798).

**Rule:** cases of `name`

| case | result | shown by |
|---|---|---|
| `"Instant"` | `true` | ["timeline order", row 1](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/OrdersOnTimeline/verify/1/row/1), ["temporal arithmetic", row 8](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/TemporalResult/verify/1/row/8), ["timeline order result", row 1](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/TimelineOrderResult/verify/1/row/1) |
| `"Duration"` | `true` | ["timeline order", row 2](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/OrdersOnTimeline/verify/1/row/2) |
| `"Date"` | `true` | ["timeline order", row 3](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/OrdersOnTimeline/verify/1/row/3), ["temporal arithmetic", row 9](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/TemporalResult/verify/1/row/9) |
| `"Time"` | `true` | ["timeline order", row 4](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/OrdersOnTimeline/verify/1/row/4) |
| `"LocalDateTime"` | `true` | ["timeline order", row 5](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/OrdersOnTimeline/verify/1/row/5) |
| `_` | `false` | ["timeline order", row 6](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/OrdersOnTimeline/verify/1/row/6), ["timeline order", row 7](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/OrdersOnTimeline/verify/1/row/7), ["temporal arithmetic", row 11](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/TemporalResult/verify/1/row/11), ["timeline order result", row 3](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/TimelineOrderResult/verify/1/row/3) |

**Called by Trulic functions:** [Trulic.Compiler.Analysis.ScalarArithmeticPolicy.TimelineOrderResult](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/declarations/function/54696d656c696e654f72646572526573756c74)

**Verified behaviors:**

- **timeline order** _[verified]_ — listed examples checked
  - <a id="/functions/OrdersOnTimeline/verify/1/row/1"></a>`"Instant"` == true _[verified]_ — returned `true`
  - <a id="/functions/OrdersOnTimeline/verify/1/row/2"></a>`"Duration"` == true _[verified]_ — returned `true`
  - <a id="/functions/OrdersOnTimeline/verify/1/row/3"></a>`"Date"` == true _[verified]_ — returned `true`
  - <a id="/functions/OrdersOnTimeline/verify/1/row/4"></a>`"Time"` == true _[verified]_ — returned `true`
  - <a id="/functions/OrdersOnTimeline/verify/1/row/5"></a>`"LocalDateTime"` == true _[verified]_ — returned `true`
  - <a id="/functions/OrdersOnTimeline/verify/1/row/6"></a>`"CalendarDuration"` == false _[verified]_ — returned `false`
  - <a id="/functions/OrdersOnTimeline/verify/1/row/7"></a>`"Integer"` == false _[verified]_ — returned `false`

**Evidence:** 6 outcomes · 6 by rows · CC 6

**Mutation:** 6 variants · 6 by rows

- `true -> false` (occurrence 1) caught by `Trulic.Compiler.Analysis.ScalarArithmeticPolicy.OrdersOnTimeline` ["timeline order", row 1](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/OrdersOnTimeline/verify/1/row/1), `Trulic.Compiler.Analysis.ScalarArithmeticPolicy.TemporalResult` ["temporal arithmetic", row 8](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/TemporalResult/verify/1/row/8), `Trulic.Compiler.Analysis.ScalarArithmeticPolicy.TimelineOrderResult` ["timeline order result", row 1](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/TimelineOrderResult/verify/1/row/1)
- `true -> false` (occurrence 2) caught by `Trulic.Compiler.Analysis.ScalarArithmeticPolicy.OrdersOnTimeline` ["timeline order", row 2](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/OrdersOnTimeline/verify/1/row/2)
- `true -> false` (occurrence 3) caught by `Trulic.Compiler.Analysis.ScalarArithmeticPolicy.OrdersOnTimeline` ["timeline order", row 3](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/OrdersOnTimeline/verify/1/row/3), `Trulic.Compiler.Analysis.ScalarArithmeticPolicy.TemporalResult` ["temporal arithmetic", row 9](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/TemporalResult/verify/1/row/9)
- `true -> false` (occurrence 4) caught by `Trulic.Compiler.Analysis.ScalarArithmeticPolicy.OrdersOnTimeline` ["timeline order", row 4](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/OrdersOnTimeline/verify/1/row/4)
- `true -> false` (occurrence 5) caught by `Trulic.Compiler.Analysis.ScalarArithmeticPolicy.OrdersOnTimeline` ["timeline order", row 5](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/OrdersOnTimeline/verify/1/row/5)
- `false -> true` (occurrence 1) caught by `Trulic.Compiler.Analysis.ScalarArithmeticPolicy.OrdersOnTimeline` ["timeline order", row 6](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/OrdersOnTimeline/verify/1/row/6), `Trulic.Compiler.Analysis.ScalarArithmeticPolicy.OrdersOnTimeline` ["timeline order", row 7](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/OrdersOnTimeline/verify/1/row/7), `Trulic.Compiler.Analysis.ScalarArithmeticPolicy.TemporalResult` ["temporal arithmetic", row 11](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/TemporalResult/verify/1/row/11), `Trulic.Compiler.Analysis.ScalarArithmeticPolicy.TimelineOrderResult` ["timeline order result", row 3](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/TimelineOrderResult/verify/1/row/3)

<a id="/declarations/function/54656d706f72616c526573756c74"></a>

### `pure TemporalResult`(op: `String`, left: `String`, right: `String`): [ArithmeticResult](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/declarations/union/41726974686d65746963526573756c74)

What an operator with a temporal operand denotes (#793, #798). An Instant
moves by a Duration, two Durations add and subtract, two Instants
subtract to a Duration, a Duration scales by a whole number on either
side, and two values of one timeline name order. Everything else with a
temporal operand is refused: Duration + Instant has no meaning, and
Duration / Integer would round with no rounding mode named.

**Rule:** decision table

| `op` | `left` | `right` | result | shown by |
|---|---|---|---|---|
| `"+"` | `"Instant"` | `"Duration"` | `ArithmeticResult.Denotes("Instant")` | ["temporal arithmetic", row 1](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/TemporalResult/verify/1/row/1) |
| `"-"` | `"Instant"` | `"Duration"` | `ArithmeticResult.Denotes("Instant")` | ["temporal arithmetic", row 2](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/TemporalResult/verify/1/row/2) |
| `"+"` | `"Duration"` | `"Duration"` | `ArithmeticResult.Denotes("Duration")` | ["temporal arithmetic", row 3](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/TemporalResult/verify/1/row/3) |
| `"-"` | `"Duration"` | `"Duration"` | `ArithmeticResult.Denotes("Duration")` | ["temporal arithmetic", row 4](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/TemporalResult/verify/1/row/4) |
| `"-"` | `"Instant"` | `"Instant"` | `ArithmeticResult.Denotes("Duration")` | ["temporal arithmetic", row 5](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/TemporalResult/verify/1/row/5) |
| `"*"` | `"Duration"` | `_` | `ScaledDuration(right)` | ["temporal arithmetic", row 15](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/TemporalResult/verify/1/row/15), ["temporal arithmetic", row 16](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/TemporalResult/verify/1/row/16), ["temporal arithmetic", row 6](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/TemporalResult/verify/1/row/6) |
| `"*"` | `_` | `"Duration"` | `ScaledDuration(left)` | ["temporal arithmetic", row 17](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/TemporalResult/verify/1/row/17), ["temporal arithmetic", row 7](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/TemporalResult/verify/1/row/7) |
| `_` | `_` | `_` | `TimelineOrderResult(op, left, right)` | ["temporal arithmetic", row 10](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/TemporalResult/verify/1/row/10), ["temporal arithmetic", row 11](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/TemporalResult/verify/1/row/11), ["temporal arithmetic", row 12](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/TemporalResult/verify/1/row/12), ["temporal arithmetic", row 13](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/TemporalResult/verify/1/row/13), ["temporal arithmetic", row 14](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/TemporalResult/verify/1/row/14), ["temporal arithmetic", row 18](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/TemporalResult/verify/1/row/18), ["temporal arithmetic", row 19](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/TemporalResult/verify/1/row/19), ["temporal arithmetic", row 8](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/TemporalResult/verify/1/row/8), ["temporal arithmetic", row 9](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/TemporalResult/verify/1/row/9) |

**Calls:** [Trulic.Compiler.Analysis.ScalarArithmeticPolicy.ScaledDuration](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/declarations/function/5363616c65644475726174696f6e), [Trulic.Compiler.Analysis.ScalarArithmeticPolicy.TimelineOrderResult](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/declarations/function/54696d656c696e654f72646572526573756c74)

**Verified behaviors:**

- **temporal arithmetic** _[verified]_ — listed examples checked
  - <a id="/functions/TemporalResult/verify/1/row/1"></a>`(op: "+", left: "Instant", right: "Duration")` == ArithmeticResult.Denotes("Instant") _[verified]_ — returned a value
  - <a id="/functions/TemporalResult/verify/1/row/2"></a>`(op: "-", left: "Instant", right: "Duration")` == ArithmeticResult.Denotes("Instant") _[verified]_ — returned a value
  - <a id="/functions/TemporalResult/verify/1/row/3"></a>`(op: "+", left: "Duration", right: "Duration")` == ArithmeticResult.Denotes("Duration") _[verified]_ — returned a value
  - <a id="/functions/TemporalResult/verify/1/row/4"></a>`(op: "-", left: "Duration", right: "Duration")` == ArithmeticResult.Denotes("Duration") _[verified]_ — returned a value
  - <a id="/functions/TemporalResult/verify/1/row/5"></a>`(op: "-", left: "Instant", right: "Instant")` == ArithmeticResult.Denotes("Duration") _[verified]_ — returned a value
  - <a id="/functions/TemporalResult/verify/1/row/6"></a>`(op: "*", left: "Duration", right: "Integer")` == ArithmeticResult.Denotes("Duration") _[verified]_ — returned a value
  - <a id="/functions/TemporalResult/verify/1/row/7"></a>`(op: "*", left: "Integer", right: "Duration")` == ArithmeticResult.Denotes("Duration") _[verified]_ — returned a value
  - <a id="/functions/TemporalResult/verify/1/row/8"></a>`(op: "<", left: "Instant", right: "Instant")` == ArithmeticResult.Denotes("Boolean") _[verified]_ — returned a value
  - <a id="/functions/TemporalResult/verify/1/row/9"></a>`(op: ">=", left: "Date", right: "Date")` == ArithmeticResult.Denotes("Boolean") _[verified]_ — returned a value
  - <a id="/functions/TemporalResult/verify/1/row/10"></a>`(op: "<", left: "Date", right: "Time")` == ArithmeticResult.Refused _[verified]_ — returned a value
  - <a id="/functions/TemporalResult/verify/1/row/11"></a>`(op: "<", left: "CalendarDuration", right: "CalendarDuration")` == ArithmeticResult.Refused _[verified]_ — returned a value
  - <a id="/functions/TemporalResult/verify/1/row/12"></a>`(op: "+", left: "Duration", right: "Instant")` == ArithmeticResult.Refused _[verified]_ — returned a value
  - <a id="/functions/TemporalResult/verify/1/row/13"></a>`(op: "+", left: "Instant", right: "Instant")` == ArithmeticResult.Refused _[verified]_ — returned a value
  - <a id="/functions/TemporalResult/verify/1/row/14"></a>`(op: "-", left: "Duration", right: "Instant")` == ArithmeticResult.Refused _[verified]_ — returned a value
  - <a id="/functions/TemporalResult/verify/1/row/15"></a>`(op: "*", left: "Duration", right: "Decimal")` == ArithmeticResult.Refused _[verified]_ — returned a value
  - <a id="/functions/TemporalResult/verify/1/row/16"></a>`(op: "*", left: "Duration", right: "Duration")` == ArithmeticResult.Refused _[verified]_ — returned a value
  - <a id="/functions/TemporalResult/verify/1/row/17"></a>`(op: "*", left: "Decimal", right: "Duration")` == ArithmeticResult.Refused _[verified]_ — returned a value
  - <a id="/functions/TemporalResult/verify/1/row/18"></a>`(op: "/", left: "Duration", right: "Integer")` == ArithmeticResult.Refused _[verified]_ — returned a value
  - <a id="/functions/TemporalResult/verify/1/row/19"></a>`(op: "-", left: "Time", right: "Time")` == ArithmeticResult.Refused _[verified]_ — returned a value

**Evidence:** 8 outcomes · 8 by rows · CC 8

**Mutation:** 4 variants · 3 by rows · 1 equivalent (Sampled)

- `(op: String, left: String) -> (left: String, op: String)` (occurrence 1) caught by `Trulic.Compiler.Analysis.ScalarArithmeticPolicy.TemporalResult` ["temporal arithmetic", row 1](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/TemporalResult/verify/1/row/1), `Trulic.Compiler.Analysis.ScalarArithmeticPolicy.TemporalResult` ["temporal arithmetic", row 2](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/TemporalResult/verify/1/row/2), `Trulic.Compiler.Analysis.ScalarArithmeticPolicy.TemporalResult` ["temporal arithmetic", row 3](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/TemporalResult/verify/1/row/3), `Trulic.Compiler.Analysis.ScalarArithmeticPolicy.TemporalResult` ["temporal arithmetic", row 4](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/TemporalResult/verify/1/row/4), `Trulic.Compiler.Analysis.ScalarArithmeticPolicy.TemporalResult` ["temporal arithmetic", row 5](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/TemporalResult/verify/1/row/5), `Trulic.Compiler.Analysis.ScalarArithmeticPolicy.TemporalResult` ["temporal arithmetic", row 6](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/TemporalResult/verify/1/row/6), `Trulic.Compiler.Analysis.ScalarArithmeticPolicy.TemporalResult` ["temporal arithmetic", row 7](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/TemporalResult/verify/1/row/7), `Trulic.Compiler.Analysis.ScalarArithmeticPolicy.TemporalResult` ["temporal arithmetic", row 8](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/TemporalResult/verify/1/row/8), `Trulic.Compiler.Analysis.ScalarArithmeticPolicy.TemporalResult` ["temporal arithmetic", row 9](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/TemporalResult/verify/1/row/9)
- `(left: String, right: String) -> (right: String, left: String)` (occurrence 1) caught by `Trulic.Compiler.Analysis.ScalarArithmeticPolicy.TemporalResult` ["temporal arithmetic", row 1](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/TemporalResult/verify/1/row/1), `Trulic.Compiler.Analysis.ScalarArithmeticPolicy.TemporalResult` ["temporal arithmetic", row 12](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/TemporalResult/verify/1/row/12), `Trulic.Compiler.Analysis.ScalarArithmeticPolicy.TemporalResult` ["temporal arithmetic", row 14](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/TemporalResult/verify/1/row/14), `Trulic.Compiler.Analysis.ScalarArithmeticPolicy.TemporalResult` ["temporal arithmetic", row 2](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/TemporalResult/verify/1/row/2)
- `TimelineOrderResult(op, left, right) -> TimelineOrderResult(left, op, right)` (occurrence 1) caught by `Trulic.Compiler.Analysis.ScalarArithmeticPolicy.TemporalResult` ["temporal arithmetic", row 8](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/TemporalResult/verify/1/row/8), `Trulic.Compiler.Analysis.ScalarArithmeticPolicy.TemporalResult` ["temporal arithmetic", row 9](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/TemporalResult/verify/1/row/9)

<a id="/declarations/function/54696d656c696e654f72646572526573756c74"></a>

### `pure TimelineOrderResult`(op: `String`, left: `String`, right: `String`): [ArithmeticResult](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/declarations/union/41726974686d65746963526573756c74)

Boolean for an ordering of two values of one timeline, refused for every
other operator. No row of TemporalResult's table names an ordering
operator, so the table's last row is the only way here. The table does not
sit under `if (IsOrderingOperator(op))`: a table below a guard the
decision-table encoder cannot read refuses its reachability claims (#751).

**Rule:**

<details><summary>Source</summary>

```trulic
{
    if (IsOrderingOperator(op)) {
        if (left == right) {
            if (OrdersOnTimeline(left)) {
                return ArithmeticResult.Denotes("Boolean")
            }
        }
    }
    return ArithmeticResult.Refused
}
```

</details>

**Calls:** [Trulic.Compiler.Analysis.ScalarArithmeticPolicy.IsOrderingOperator](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/declarations/function/49734f72646572696e674f70657261746f72), [Trulic.Compiler.Analysis.ScalarArithmeticPolicy.OrdersOnTimeline](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/declarations/function/4f72646572734f6e54696d656c696e65)

**Called by Trulic functions:** [Trulic.Compiler.Analysis.ScalarArithmeticPolicy.TemporalResult](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/declarations/function/54656d706f72616c526573756c74)

**Verified behaviors:**

- **timeline order result** _[verified]_ — listed examples checked
  - <a id="/functions/TimelineOrderResult/verify/1/row/1"></a>`(op: "<", left: "Instant", right: "Instant")` == ArithmeticResult.Denotes("Boolean") _[verified]_ — returned a value
  - <a id="/functions/TimelineOrderResult/verify/1/row/2"></a>`(op: "<", left: "Date", right: "Time")` == ArithmeticResult.Refused _[verified]_ — returned a value
  - <a id="/functions/TimelineOrderResult/verify/1/row/3"></a>`(op: "<", left: "CalendarDuration", right: "CalendarDuration")` == ArithmeticResult.Refused _[verified]_ — returned a value
  - <a id="/functions/TimelineOrderResult/verify/1/row/4"></a>`(op: "%", left: "Instant", right: "Instant")` == ArithmeticResult.Refused _[verified]_ — returned a value

**Evidence:** 6 outcomes · 6 by rows · CC 4

**Mutation:** 6 variants · 5 by rows · 1 equivalent (Sampled)

- `(op: String, left: String) -> (left: String, op: String)` (occurrence 1) caught by `Trulic.Compiler.Analysis.ScalarArithmeticPolicy.TemporalResult` ["temporal arithmetic", row 8](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/TemporalResult/verify/1/row/8), `Trulic.Compiler.Analysis.ScalarArithmeticPolicy.TemporalResult` ["temporal arithmetic", row 9](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/TemporalResult/verify/1/row/9), `Trulic.Compiler.Analysis.ScalarArithmeticPolicy.TimelineOrderResult` ["timeline order result", row 1](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/TimelineOrderResult/verify/1/row/1)
- `if (IsOrderingOperator(op)) { … } -> (removed)` (occurrence 1) caught by `Trulic.Compiler.Analysis.ScalarArithmeticPolicy.TemporalResult` ["temporal arithmetic", row 8](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/TemporalResult/verify/1/row/8), `Trulic.Compiler.Analysis.ScalarArithmeticPolicy.TemporalResult` ["temporal arithmetic", row 9](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/TemporalResult/verify/1/row/9), `Trulic.Compiler.Analysis.ScalarArithmeticPolicy.TimelineOrderResult` ["timeline order result", row 1](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/TimelineOrderResult/verify/1/row/1)
- `if (left == right) { … } -> (removed)` (occurrence 1) caught by `Trulic.Compiler.Analysis.ScalarArithmeticPolicy.TemporalResult` ["temporal arithmetic", row 8](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/TemporalResult/verify/1/row/8), `Trulic.Compiler.Analysis.ScalarArithmeticPolicy.TemporalResult` ["temporal arithmetic", row 9](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/TemporalResult/verify/1/row/9), `Trulic.Compiler.Analysis.ScalarArithmeticPolicy.TimelineOrderResult` ["timeline order result", row 1](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/TimelineOrderResult/verify/1/row/1)
- `== -> !=` (occurrence 1) caught by `Trulic.Compiler.Analysis.ScalarArithmeticPolicy.TemporalResult` ["temporal arithmetic", row 10](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/TemporalResult/verify/1/row/10), `Trulic.Compiler.Analysis.ScalarArithmeticPolicy.TemporalResult` ["temporal arithmetic", row 8](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/TemporalResult/verify/1/row/8), `Trulic.Compiler.Analysis.ScalarArithmeticPolicy.TemporalResult` ["temporal arithmetic", row 9](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/TemporalResult/verify/1/row/9), `Trulic.Compiler.Analysis.ScalarArithmeticPolicy.TimelineOrderResult` ["timeline order result", row 1](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/TimelineOrderResult/verify/1/row/1), `Trulic.Compiler.Analysis.ScalarArithmeticPolicy.TimelineOrderResult` ["timeline order result", row 2](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/TimelineOrderResult/verify/1/row/2)
- `if (OrdersOnTimeline(left)) { … } -> (removed)` (occurrence 1) caught by `Trulic.Compiler.Analysis.ScalarArithmeticPolicy.TemporalResult` ["temporal arithmetic", row 8](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/TemporalResult/verify/1/row/8), `Trulic.Compiler.Analysis.ScalarArithmeticPolicy.TemporalResult` ["temporal arithmetic", row 9](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/TemporalResult/verify/1/row/9), `Trulic.Compiler.Analysis.ScalarArithmeticPolicy.TimelineOrderResult` ["timeline order result", row 1](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/TimelineOrderResult/verify/1/row/1)

<a id="/declarations/function/5363616c65644475726174696f6e"></a>

### `pure ScaledDuration`(factor: `String`): [ArithmeticResult](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/declarations/union/41726974686d65746963526573756c74)

A Duration scaled by a whole number is a Duration. A Decimal factor would
round, and the language names no rounding mode there.

**Rule:** cases of `WidthOf(factor)`

| case | result | shown by |
|---|---|---|
| `Whole` | `ArithmeticResult.Denotes("Duration")` | ["duration factor", row 1](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/ScaledDuration/verify/1/row/1), ["temporal arithmetic", row 6](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/TemporalResult/verify/1/row/6), ["temporal arithmetic", row 7](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/TemporalResult/verify/1/row/7) |
| `_` | `ArithmeticResult.Refused` | ["duration factor", row 2](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/ScaledDuration/verify/1/row/2), ["duration factor", row 3](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/ScaledDuration/verify/1/row/3), ["temporal arithmetic", row 15](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/TemporalResult/verify/1/row/15), ["temporal arithmetic", row 16](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/TemporalResult/verify/1/row/16), ["temporal arithmetic", row 17](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/TemporalResult/verify/1/row/17) |

**Calls:** [Trulic.Compiler.Analysis.ScalarArithmeticPolicy.WidthOf](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/declarations/function/57696474684f66)

**Called by Trulic functions:** [Trulic.Compiler.Analysis.ScalarArithmeticPolicy.TemporalResult](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/declarations/function/54656d706f72616c526573756c74)

**Verified behaviors:**

- **duration factor** _[verified]_ — listed examples checked
  - <a id="/functions/ScaledDuration/verify/1/row/1"></a>`"Integer"` == ArithmeticResult.Denotes("Duration") _[verified]_ — returned a value
  - <a id="/functions/ScaledDuration/verify/1/row/2"></a>`"Decimal"` == ArithmeticResult.Refused _[verified]_ — returned a value
  - <a id="/functions/ScaledDuration/verify/1/row/3"></a>`"Duration"` == ArithmeticResult.Refused _[verified]_ — returned a value

**Evidence:** 2 outcomes · 2 by rows · CC 2

**Mutation:** no variants

<a id="/declarations/function/496e74656765724d6574686f64"></a>

### `pure IntegerMethod`(op: `String`): `String`

The checked runtime operation for Integer arithmetic.

**Rule:** cases of `op`

| case | result | shown by |
|---|---|---|
| `"+"` | `"AddInteger"` | ["integer operations", row 1](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/IntegerMethod/verify/1/row/1) |
| `"-"` | `"SubtractInteger"` | ["integer operations", row 2](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/IntegerMethod/verify/1/row/2) |
| `"*"` | `"MultiplyInteger"` | ["integer operations", row 3](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/IntegerMethod/verify/1/row/3) |
| `_` | `""` | ["integer operations", row 4](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/IntegerMethod/verify/1/row/4) |

**Verified behaviors:**

- **integer operations** _[verified]_ — listed examples checked
  - <a id="/functions/IntegerMethod/verify/1/row/1"></a>`"+"` == "AddInteger" _[verified]_ — returned `"AddInteger"`
  - <a id="/functions/IntegerMethod/verify/1/row/2"></a>`"-"` == "SubtractInteger" _[verified]_ — returned `"SubtractInteger"`
  - <a id="/functions/IntegerMethod/verify/1/row/3"></a>`"*"` == "MultiplyInteger" _[verified]_ — returned `"MultiplyInteger"`
  - <a id="/functions/IntegerMethod/verify/1/row/4"></a>`"/"` == "" _[verified]_ — returned `""`

**Evidence:** 4 outcomes · 4 by rows · CC 4

**Mutation:** no variants

<a id="/declarations/function/47756172644578636c756465735a65726f"></a>

### `pure GuardExcludesZero`(op: `String`, boundSign: `Integer`): `Boolean`

Whether a comparison against the bound's exact sign excludes zero.

**Rule:** cases of `op`

| case | result | shown by |
|---|---|---|
| `"!="` | `boundSign == 0` | ["comparison signs", row 4](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/GuardExcludesZero/verify/1/row/4), ["comparison signs", row 5](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/GuardExcludesZero/verify/1/row/5), ["comparison signs", row 6](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/GuardExcludesZero/verify/1/row/6) |
| `"=="` | `boundSign != 0` | ["comparison signs", row 1](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/GuardExcludesZero/verify/1/row/1), ["comparison signs", row 2](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/GuardExcludesZero/verify/1/row/2), ["comparison signs", row 3](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/GuardExcludesZero/verify/1/row/3) |
| `">"` | `boundSign >= 0` | ["comparison signs", row 13](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/GuardExcludesZero/verify/1/row/13), ["comparison signs", row 14](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/GuardExcludesZero/verify/1/row/14), ["comparison signs", row 15](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/GuardExcludesZero/verify/1/row/15) |
| `">="` | `boundSign > 0` | ["comparison signs", row 16](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/GuardExcludesZero/verify/1/row/16), ["comparison signs", row 17](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/GuardExcludesZero/verify/1/row/17), ["comparison signs", row 18](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/GuardExcludesZero/verify/1/row/18) |
| `"<"` | `boundSign <= 0` | ["comparison signs", row 7](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/GuardExcludesZero/verify/1/row/7), ["comparison signs", row 8](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/GuardExcludesZero/verify/1/row/8), ["comparison signs", row 9](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/GuardExcludesZero/verify/1/row/9) |
| `"<="` | `boundSign < 0` | ["comparison signs", row 10](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/GuardExcludesZero/verify/1/row/10), ["comparison signs", row 11](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/GuardExcludesZero/verify/1/row/11), ["comparison signs", row 12](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/GuardExcludesZero/verify/1/row/12) |
| `_` | `false` | ["comparison signs", row 19](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/GuardExcludesZero/verify/1/row/19) |

**Verified behaviors:**

- **comparison signs** _[verified]_ — listed examples checked
  - <a id="/functions/GuardExcludesZero/verify/1/row/1"></a>`(op: "==", boundSign: -1)` == true _[verified]_ — returned a value
  - <a id="/functions/GuardExcludesZero/verify/1/row/2"></a>`(op: "==", boundSign: 0)` == false _[verified]_ — returned `false`
  - <a id="/functions/GuardExcludesZero/verify/1/row/3"></a>`(op: "==", boundSign: 1)` == true _[verified]_ — returned a value
  - <a id="/functions/GuardExcludesZero/verify/1/row/4"></a>`(op: "!=", boundSign: -1)` == false _[verified]_ — returned `false`
  - <a id="/functions/GuardExcludesZero/verify/1/row/5"></a>`(op: "!=", boundSign: 0)` == true _[verified]_ — returned a value
  - <a id="/functions/GuardExcludesZero/verify/1/row/6"></a>`(op: "!=", boundSign: 1)` == false _[verified]_ — returned `false`
  - <a id="/functions/GuardExcludesZero/verify/1/row/7"></a>`(op: "<", boundSign: -1)` == true _[verified]_ — returned a value
  - <a id="/functions/GuardExcludesZero/verify/1/row/8"></a>`(op: "<", boundSign: 0)` == true _[verified]_ — returned a value
  - <a id="/functions/GuardExcludesZero/verify/1/row/9"></a>`(op: "<", boundSign: 1)` == false _[verified]_ — returned `false`
  - <a id="/functions/GuardExcludesZero/verify/1/row/10"></a>`(op: "<=", boundSign: -1)` == true _[verified]_ — returned a value
  - <a id="/functions/GuardExcludesZero/verify/1/row/11"></a>`(op: "<=", boundSign: 0)` == false _[verified]_ — returned `false`
  - <a id="/functions/GuardExcludesZero/verify/1/row/12"></a>`(op: "<=", boundSign: 1)` == false _[verified]_ — returned `false`
  - <a id="/functions/GuardExcludesZero/verify/1/row/13"></a>`(op: ">", boundSign: -1)` == false _[verified]_ — returned `false`
  - <a id="/functions/GuardExcludesZero/verify/1/row/14"></a>`(op: ">", boundSign: 0)` == true _[verified]_ — returned a value
  - <a id="/functions/GuardExcludesZero/verify/1/row/15"></a>`(op: ">", boundSign: 1)` == true _[verified]_ — returned a value
  - <a id="/functions/GuardExcludesZero/verify/1/row/16"></a>`(op: ">=", boundSign: -1)` == false _[verified]_ — returned `false`
  - <a id="/functions/GuardExcludesZero/verify/1/row/17"></a>`(op: ">=", boundSign: 0)` == false _[verified]_ — returned `false`
  - <a id="/functions/GuardExcludesZero/verify/1/row/18"></a>`(op: ">=", boundSign: 1)` == true _[verified]_ — returned a value
  - <a id="/functions/GuardExcludesZero/verify/1/row/19"></a>`(op: "unknown", boundSign: 0)` == false _[verified]_ — returned `false`

**Evidence:** 7 outcomes · 7 by rows · CC 7

**Mutation:** 7 variants · 7 by rows

- `== -> !=` (occurrence 1) caught by `Trulic.Compiler.Analysis.ScalarArithmeticPolicy.GuardExcludesZero` ["comparison signs", row 4](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/GuardExcludesZero/verify/1/row/4), `Trulic.Compiler.Analysis.ScalarArithmeticPolicy.GuardExcludesZero` ["comparison signs", row 5](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/GuardExcludesZero/verify/1/row/5), `Trulic.Compiler.Analysis.ScalarArithmeticPolicy.GuardExcludesZero` ["comparison signs", row 6](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/GuardExcludesZero/verify/1/row/6)
- `!= -> ==` (occurrence 1) caught by `Trulic.Compiler.Analysis.ScalarArithmeticPolicy.GuardExcludesZero` ["comparison signs", row 1](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/GuardExcludesZero/verify/1/row/1), `Trulic.Compiler.Analysis.ScalarArithmeticPolicy.GuardExcludesZero` ["comparison signs", row 2](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/GuardExcludesZero/verify/1/row/2), `Trulic.Compiler.Analysis.ScalarArithmeticPolicy.GuardExcludesZero` ["comparison signs", row 3](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/GuardExcludesZero/verify/1/row/3)
- `>= -> >` (occurrence 1) caught by `Trulic.Compiler.Analysis.ScalarArithmeticPolicy.GuardExcludesZero` ["comparison signs", row 14](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/GuardExcludesZero/verify/1/row/14)
- `> -> >=` (occurrence 1) caught by `Trulic.Compiler.Analysis.ScalarArithmeticPolicy.GuardExcludesZero` ["comparison signs", row 17](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/GuardExcludesZero/verify/1/row/17)
- `<= -> <` (occurrence 1) caught by `Trulic.Compiler.Analysis.ScalarArithmeticPolicy.GuardExcludesZero` ["comparison signs", row 8](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/GuardExcludesZero/verify/1/row/8)
- `< -> <=` (occurrence 1) caught by `Trulic.Compiler.Analysis.ScalarArithmeticPolicy.GuardExcludesZero` ["comparison signs", row 11](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/GuardExcludesZero/verify/1/row/11)
- `false -> true` (occurrence 1) caught by `Trulic.Compiler.Analysis.ScalarArithmeticPolicy.GuardExcludesZero` ["comparison signs", row 19](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/GuardExcludesZero/verify/1/row/19)

<a id="/declarations/function/4d6972726f72436f6d70617269736f6e"></a>

### `pure MirrorComparison`(op: `String`): `String`

The comparison with its operands exchanged.

**Rule:** cases of `op`

| case | result | shown by |
|---|---|---|
| `"<"` | `">"` | ["mirrored comparisons", row 1](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/MirrorComparison/verify/1/row/1) |
| `">"` | `"<"` | ["mirrored comparisons", row 2](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/MirrorComparison/verify/1/row/2) |
| `"<="` | `">="` | ["mirrored comparisons", row 3](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/MirrorComparison/verify/1/row/3) |
| `">="` | `"<="` | ["mirrored comparisons", row 4](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/MirrorComparison/verify/1/row/4) |
| `_` | `op` | ["mirrored comparisons", row 5](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/MirrorComparison/verify/1/row/5), ["mirrored comparisons", row 6](Trulic.Compiler.Analysis.ScalarArithmeticPolicy.md#/functions/MirrorComparison/verify/1/row/6) |

**Verified behaviors:**

- **mirrored comparisons** _[verified]_ — listed examples checked
  - <a id="/functions/MirrorComparison/verify/1/row/1"></a>`"<"` == ">" _[verified]_ — returned `">"`
  - <a id="/functions/MirrorComparison/verify/1/row/2"></a>`">"` == "<" _[verified]_ — returned `"<"`
  - <a id="/functions/MirrorComparison/verify/1/row/3"></a>`"<="` == ">=" _[verified]_ — returned `">="`
  - <a id="/functions/MirrorComparison/verify/1/row/4"></a>`">="` == "<=" _[verified]_ — returned `"<="`
  - <a id="/functions/MirrorComparison/verify/1/row/5"></a>`"=="` == "==" _[verified]_ — returned a value
  - <a id="/functions/MirrorComparison/verify/1/row/6"></a>`"!="` == "!=" _[verified]_ — returned a value

**Evidence:** 5 outcomes · 5 by rows · CC 5

**Mutation:** no variants

## Unions

<a id="/declarations/union/4e756d657269635769647468"></a>

### `NumericWidth`

How much a numeric slot holds. Integer is the only whole number
(ADR-0038) and Decimal holds every Integer. NotNumeric is every other
name, and such a name fits a slot only by identity.

- **`Whole`**
- **`Real`**
- **`NotNumeric`**

<a id="/declarations/union/4e756d657269634b696e64"></a>

### `NumericKind`

Arithmetic distinguishes whole operands from fractional operands.
Decimal names the fractional class, which includes Rational.

- **`Integer`**
- **`Decimal`**

<a id="/declarations/union/41726974686d65746963526573756c74"></a>

### `ArithmeticResult`

What an operator over two scalars denotes. Refused is a positive
statement that no value of any type is denoted, not "unknown".

- **`Denotes`(TypeName: `String`)**
- **`Refused`**

## Module evidence

**Evidence:** 64 outcomes · 64 by rows · CC 59

**Mutation:** 48 variants · 41 by rows · 7 equivalent (Sampled)

## Trust

| Kind | Declaration | Rests on | Reason |
|------|-------------|----------|--------|
| sampled equivalence | `NumericResult` | `ArgumentTransposition SumResult(left, right) -> SumResult(right, left) #1` | equivalent on 1000 sampled inputs; seed 1285; seed 1285; 1000 compared of 1000/1000 attempted; 0 excluded; 0 lost; 18 required boundary cases; inputs: op = "", left = Integer, right = Integer; op = "", left = Integer, right = Integer; op = "*", left = Integer, right = Integer; op = "\u002B", left = Integer, right = Integer; op = "-", left = Integer, right = Integer; op = "/", left = Integer, right = Integer; op = "\u003C", left = Integer, right = Integer; op = "\u003C=", left = Integer, right = Integer; op = "\u003E", left = Integer, right = Integer; op = "\u003E=", left = Integer, right = Integer; op = "Boolean", left = Integer, right = Integer; op = "Integer", left = Integer, right = Integer; op = "Rational", left = Integer, right = Integer; op = "__trulic_unseen", left = Integer, right = Integer; op = "", left = Integer, right = Integer; op = "", left = Decimal, right = Integer; op = "", left = Integer, right = Integer; op = "", left = Integer, right = Decimal; input SHA-256 9c9c543738552260673433ad537ec532b0c655cb6e5f160b77eb10cd5ff6c0d6 |
| sampled equivalence | `NumericResult` | `ArgumentTransposition SumResult(left, right) -> SumResult(right, left) #2` | equivalent on 1000 sampled inputs; seed 1285; seed 1285; 1000 compared of 1000/1000 attempted; 0 excluded; 0 lost; 18 required boundary cases; inputs: op = "", left = Integer, right = Integer; op = "", left = Integer, right = Integer; op = "*", left = Integer, right = Integer; op = "\u002B", left = Integer, right = Integer; op = "-", left = Integer, right = Integer; op = "/", left = Integer, right = Integer; op = "\u003C", left = Integer, right = Integer; op = "\u003C=", left = Integer, right = Integer; op = "\u003E", left = Integer, right = Integer; op = "\u003E=", left = Integer, right = Integer; op = "Boolean", left = Integer, right = Integer; op = "Integer", left = Integer, right = Integer; op = "Rational", left = Integer, right = Integer; op = "__trulic_unseen", left = Integer, right = Integer; op = "", left = Integer, right = Integer; op = "", left = Decimal, right = Integer; op = "", left = Integer, right = Integer; op = "", left = Integer, right = Decimal; input SHA-256 9c9c543738552260673433ad537ec532b0c655cb6e5f160b77eb10cd5ff6c0d6 |
| sampled equivalence | `NumericResult` | `ArgumentTransposition SumResult(left, right) -> SumResult(right, left) #3` | equivalent on 1000 sampled inputs; seed 1285; seed 1285; 1000 compared of 1000/1000 attempted; 0 excluded; 0 lost; 18 required boundary cases; inputs: op = "", left = Integer, right = Integer; op = "", left = Integer, right = Integer; op = "*", left = Integer, right = Integer; op = "\u002B", left = Integer, right = Integer; op = "-", left = Integer, right = Integer; op = "/", left = Integer, right = Integer; op = "\u003C", left = Integer, right = Integer; op = "\u003C=", left = Integer, right = Integer; op = "\u003E", left = Integer, right = Integer; op = "\u003E=", left = Integer, right = Integer; op = "Boolean", left = Integer, right = Integer; op = "Integer", left = Integer, right = Integer; op = "Rational", left = Integer, right = Integer; op = "__trulic_unseen", left = Integer, right = Integer; op = "", left = Integer, right = Integer; op = "", left = Decimal, right = Integer; op = "", left = Integer, right = Integer; op = "", left = Integer, right = Decimal; input SHA-256 9c9c543738552260673433ad537ec532b0c655cb6e5f160b77eb10cd5ff6c0d6 |
| sampled equivalence | `NumericResult` | `ParameterTransposition (left: NumericKind, right: NumericKind) -> (right: NumericKind, left: NumericKind) #1` | equivalent on 1000 sampled inputs; seed 1285; seed 1285; 1000 compared of 1000/1000 attempted; 0 excluded; 0 lost; 18 required boundary cases; inputs: op = "", left = Integer, right = Integer; op = "", left = Integer, right = Integer; op = "*", left = Integer, right = Integer; op = "\u002B", left = Integer, right = Integer; op = "-", left = Integer, right = Integer; op = "/", left = Integer, right = Integer; op = "\u003C", left = Integer, right = Integer; op = "\u003C=", left = Integer, right = Integer; op = "\u003E", left = Integer, right = Integer; op = "\u003E=", left = Integer, right = Integer; op = "Boolean", left = Integer, right = Integer; op = "Integer", left = Integer, right = Integer; op = "Rational", left = Integer, right = Integer; op = "__trulic_unseen", left = Integer, right = Integer; op = "", left = Integer, right = Integer; op = "", left = Decimal, right = Integer; op = "", left = Integer, right = Integer; op = "", left = Integer, right = Decimal; input SHA-256 9c9c543738552260673433ad537ec532b0c655cb6e5f160b77eb10cd5ff6c0d6 |
| sampled equivalence | `SumResult` | `ParameterTransposition (left: NumericKind, right: NumericKind) -> (right: NumericKind, left: NumericKind) #1` | equivalent on 1000 sampled inputs; seed 1285; seed 1285; 1000 compared of 1000/1000 attempted; 0 excluded; 0 lost; 5 required boundary cases; inputs: left = Integer, right = Integer; left = Integer, right = Integer; left = Decimal, right = Integer; left = Integer, right = Integer; left = Integer, right = Decimal; input SHA-256 32335f3441b57e0ebb27dbadda3ff95b68268213d472e57c817a1b4bdf1cd089 |
| sampled equivalence | `TemporalResult` | `ArgumentTransposition TimelineOrderResult(op, left, right) -> TimelineOrderResult(op, right, left) #1` | equivalent on 1000 sampled inputs; seed 1285; seed 1285; 1000 compared of 1000/1000 attempted; 0 excluded; 0 lost; 55 required boundary cases; inputs: op = "", left = "", right = ""; op = "", left = "", right = ""; op = "*", left = "", right = ""; op = "\u002B", left = "", right = ""; op = "-", left = "", right = ""; op = "\u003C", left = "", right = ""; op = "\u003C=", left = "", right = ""; op = "\u003E", left = "", right = ""; op = "\u003E=", left = "", right = ""; op = "Boolean", left = "", right = ""; op = "Date", left = "", right = ""; op = "Decimal", left = "", right = ""; op = "Duration", left = "", right = ""; op = "Instant", left = "", right = ""; op = "Integer", left = "", right = ""; op = "LocalDateTime", left = "", right = ""; op = "Rational", left = "", right = ""; op = "Time", left = "", right = ""; op = "__trulic_unseen", left = "", right = ""; op = "", left = "", right = ""; op = "", left = "*", right = ""; op = "", left = "\u002B", right = ""; op = "", left = "-", right = ""; op = "", left = "\u003C", right = ""; op = "", left = "\u003C=", right = ""; op = "", left = "\u003E", right = ""; op = "", left = "\u003E=", right = ""; op = "", left = "Boolean", right = ""; op = "", left = "Date", right = ""; op = "", left = "Decimal", right = ""; op = "", left = "Duration", right = ""; op = "", left = "Instant", right = ""; op = "", left = "Integer", right = ""; op = "", left = "LocalDateTime", right = ""; op = "", left = "Rational", right = ""; op = "", left = "Time", right = ""; op = "", left = "__trulic_unseen", right = ""; op = "", left = "", right = ""; op = "", left = "", right = "*"; op = "", left = "", right = "\u002B"; op = "", left = "", right = "-"; op = "", left = "", right = "\u003C"; op = "", left = "", right = "\u003C="; op = "", left = "", right = "\u003E"; op = "", left = "", right = "\u003E="; op = "", left = "", right = "Boolean"; op = "", left = "", right = "Date"; op = "", left = "", right = "Decimal"; op = "", left = "", right = "Duration"; op = "", left = "", right = "Instant"; op = "", left = "", right = "Integer"; op = "", left = "", right = "LocalDateTime"; op = "", left = "", right = "Rational"; op = "", left = "", right = "Time"; op = "", left = "", right = "__trulic_unseen"; input SHA-256 a2990cd5b3e330d402b5c159578b601af655532675b405d95de0b0ce844c1a62 |
| sampled equivalence | `TimelineOrderResult` | `ParameterTransposition (left: String, right: String) -> (right: String, left: String) #1` | equivalent on 1000 sampled inputs; seed 1285; seed 1285; 1000 compared of 1000/1000 attempted; 0 excluded; 0 lost; 37 required boundary cases; inputs: op = "", left = "", right = ""; op = "", left = "", right = ""; op = "\u003C", left = "", right = ""; op = "\u003C=", left = "", right = ""; op = "\u003E", left = "", right = ""; op = "\u003E=", left = "", right = ""; op = "Boolean", left = "", right = ""; op = "Date", left = "", right = ""; op = "Duration", left = "", right = ""; op = "Instant", left = "", right = ""; op = "LocalDateTime", left = "", right = ""; op = "Time", left = "", right = ""; op = "__trulic_unseen", left = "", right = ""; op = "", left = "", right = ""; op = "", left = "\u003C", right = ""; op = "", left = "\u003C=", right = ""; op = "", left = "\u003E", right = ""; op = "", left = "\u003E=", right = ""; op = "", left = "Boolean", right = ""; op = "", left = "Date", right = ""; op = "", left = "Duration", right = ""; op = "", left = "Instant", right = ""; op = "", left = "LocalDateTime", right = ""; op = "", left = "Time", right = ""; op = "", left = "__trulic_unseen", right = ""; op = "", left = "", right = ""; op = "", left = "", right = "\u003C"; op = "", left = "", right = "\u003C="; op = "", left = "", right = "\u003E"; op = "", left = "", right = "\u003E="; op = "", left = "", right = "Boolean"; op = "", left = "", right = "Date"; op = "", left = "", right = "Duration"; op = "", left = "", right = "Instant"; op = "", left = "", right = "LocalDateTime"; op = "", left = "", right = "Time"; op = "", left = "", right = "__trulic_unseen"; input SHA-256 b5b994b7039c1a7cf3a0be22b988bb22b09e854981ca6dbad1292c44d412d589 |

