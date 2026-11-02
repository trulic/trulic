# Module: Trulic.Compiler.Analysis.ScalarArithmeticPolicy

## Rationale

> What an operator over two built-in scalars denotes, and which names are
> numbers. Which scalar fills which slot is the conversion lattice's
> (ConversionLatticePolicy), which the typing pass reads. ExpressionTypes
> keeps the questions it shares with the rest of the compiler (which names
> are temporal, which are aggregates) and asks this policy for the answer
> once a pair is known to be its business. The prose of every refusal stays
> in C#; this module decides only which type an operator denotes. Compiled
> into Trulic.Compiler through the checked-in bootstrap snapshot (ADR-0018).

## Unions

### `NumericWidth`

How much a numeric slot holds. Integer is the only whole number
(ADR-0038) and Decimal holds every Integer. NotNumeric is every other
name, and such a name fits a slot only by identity.

- **`Whole`**
- **`Real`**
- **`NotNumeric`**

### `ArithmeticResult`

What an operator over two scalars denotes. Refused is a positive
statement that no value of any type is denoted, not "unknown".

- **`Denotes`(TypeName: String)**
- **`Refused`**

## Functions

### `pure WidthOf(name: String): NumericWidth`

The width of a numeric scalar name, and the single owner of which names
are numbers.

**Obligations:** Happy paths 1/1

**Verified behaviors:**

- **numeric widths** _[verified]_
  - `"Integer"` == NumericWidth.Whole
  - `"Decimal"` == NumericWidth.Real
  - `"String"` == NumericWidth.NotNumeric
  - `"Duration"` == NumericWidth.NotNumeric

### `pure IsNumeric(name: String): Boolean`

Whether the name is one of the numeric scalars.

**Obligations:** Happy paths 1/1

**Verified behaviors:**

- **numeric names** _[verified]_
  - `"Integer"` == true
  - `"Decimal"` == true
  - `"Boolean"` == false

### `pure IsOrderingOperator(op: String): Boolean`

The operators that ask for an ordering, so the arithmetic tables, the
analyzers that read them and the row rule ask one set (#908).

**Obligations:** Happy paths 1/1

**Verified behaviors:**

- **ordering operators** _[verified]_
  - `"<"` == true
  - `"<="` == true
  - `">"` == true
  - `">="` == true
  - `"=="` == false
  - `"+"` == false

### `pure NumericResult(op: String, left: String, right: String): ArithmeticResult`

What an operator over two numeric scalars denotes (#882). Every pairing
carries +, -, *, / and ordering, because the host widens an Integer
beside a Decimal and section 3.1 says the same. / is real division and
denotes a Decimal whatever the operands (section 4.8). A sum, difference
or product over a Decimal is a Decimal, and otherwise an Integer.

**Obligations:** Happy paths 1/1

**Verified behaviors:**

- **numeric arithmetic** _[verified]_
  - `("/", "Integer", "Integer")` == ArithmeticResult.Denotes("Decimal")
  - `("+", "Integer", "Integer")` == ArithmeticResult.Denotes("Integer")
  - `("-", "Integer", "Integer")` == ArithmeticResult.Denotes("Integer")
  - `("*", "Integer", "Integer")` == ArithmeticResult.Denotes("Integer")
  - `("+", "Decimal", "Integer")` == ArithmeticResult.Denotes("Decimal")
  - `("-", "Integer", "Decimal")` == ArithmeticResult.Denotes("Decimal")
  - `("*", "Integer", "Decimal")` == ArithmeticResult.Denotes("Decimal")
  - `("<", "Integer", "Decimal")` == ArithmeticResult.Denotes("Boolean")
  - `(">=", "Integer", "Integer")` == ArithmeticResult.Denotes("Boolean")
  - `("%", "Integer", "Integer")` == ArithmeticResult.Refused

### `pure SumResult(left: String, right: String): ArithmeticResult`

The type a sum, difference or product over two numbers denotes.

**Obligations:** Happy paths 1/1

**Verified behaviors:**

- **sum result** _[verified]_
  - `("Decimal", "Integer")` == ArithmeticResult.Denotes("Decimal")
  - `("Integer", "Decimal")` == ArithmeticResult.Denotes("Decimal")
  - `("Integer", "Integer")` == ArithmeticResult.Denotes("Integer")

### `pure OrderingResult(op: String): ArithmeticResult`

Boolean for an ordering, refused for every other operator.

**Obligations:** Happy paths 1/1

**Verified behaviors:**

- **ordering result** _[verified]_
  - `"<"` == ArithmeticResult.Denotes("Boolean")
  - `"%"` == ArithmeticResult.Refused

### `pure TextResult(op: String): ArithmeticResult`

What an operator over two Strings denotes: + concatenates and ordering is
by code point (section 3.1.2, ADR-0032). There is no String - String.

**Obligations:** Happy paths 1/1

**Verified behaviors:**

- **text arithmetic** _[verified]_
  - `"+"` == ArithmeticResult.Denotes("String")
  - `"<"` == ArithmeticResult.Denotes("Boolean")
  - `">="` == ArithmeticResult.Denotes("Boolean")
  - `"-"` == ArithmeticResult.Refused
  - `"*"` == ArithmeticResult.Refused

### `pure OrdersOnTimeline(name: String): Boolean`

Whether two values of the name order against each other on the timeline.
Instant and Duration do, and so do two values of ONE civil name
(ADR-0029). CalendarDuration does not: one month and thirty days agree on
no date (#798).

**Obligations:** Happy paths 1/1

**Verified behaviors:**

- **timeline order** _[verified]_
  - `"Instant"` == true
  - `"Duration"` == true
  - `"Date"` == true
  - `"Time"` == true
  - `"LocalDateTime"` == true
  - `"CalendarDuration"` == false
  - `"Integer"` == false

### `pure TemporalResult(op: String, left: String, right: String): ArithmeticResult`

What an operator with a temporal operand denotes (#793, #798). An Instant
moves by a Duration, two Durations add and subtract, two Instants
subtract to a Duration, a Duration scales by a whole number on either
side, and two values of one timeline name order. Everything else with a
temporal operand is refused: Duration + Instant has no meaning, and
Duration / Integer would round with no rounding mode named.

**Obligations:** Happy paths 1/1

**Verified behaviors:**

- **temporal arithmetic** _[verified]_
  - `("+", "Instant", "Duration")` == ArithmeticResult.Denotes("Instant")
  - `("-", "Instant", "Duration")` == ArithmeticResult.Denotes("Instant")
  - `("+", "Duration", "Duration")` == ArithmeticResult.Denotes("Duration")
  - `("-", "Duration", "Duration")` == ArithmeticResult.Denotes("Duration")
  - `("-", "Instant", "Instant")` == ArithmeticResult.Denotes("Duration")
  - `("*", "Duration", "Integer")` == ArithmeticResult.Denotes("Duration")
  - `("*", "Integer", "Duration")` == ArithmeticResult.Denotes("Duration")
  - `("<", "Instant", "Instant")` == ArithmeticResult.Denotes("Boolean")
  - `(">=", "Date", "Date")` == ArithmeticResult.Denotes("Boolean")
  - `("<", "Date", "Time")` == ArithmeticResult.Refused
  - `("<", "CalendarDuration", "CalendarDuration")` == ArithmeticResult.Refused
  - `("+", "Duration", "Instant")` == ArithmeticResult.Refused
  - `("+", "Instant", "Instant")` == ArithmeticResult.Refused
  - `("-", "Duration", "Instant")` == ArithmeticResult.Refused
  - `("*", "Duration", "Decimal")` == ArithmeticResult.Refused
  - `("*", "Duration", "Duration")` == ArithmeticResult.Refused
  - `("*", "Decimal", "Duration")` == ArithmeticResult.Refused
  - `("/", "Duration", "Integer")` == ArithmeticResult.Refused
  - `("-", "Time", "Time")` == ArithmeticResult.Refused

### `pure TimelineOrderResult(op: String, left: String, right: String): ArithmeticResult`

Boolean for an ordering of two values of one timeline, refused for every
other operator. No row of TemporalResult's table names an ordering
operator, so the table's last row is the only way here. The table does not
sit under `if (IsOrderingOperator(op))`: a table below a guard the
decision-table encoder cannot read refuses its reachability claims (#751).

**Obligations:** Happy paths 1/1

**Verified behaviors:**

- **timeline order result** _[verified]_
  - `("<", "Instant", "Instant")` == ArithmeticResult.Denotes("Boolean")
  - `("<", "Date", "Time")` == ArithmeticResult.Refused
  - `("<", "CalendarDuration", "CalendarDuration")` == ArithmeticResult.Refused
  - `("%", "Instant", "Instant")` == ArithmeticResult.Refused

### `pure ScaledDuration(factor: String): ArithmeticResult`

A Duration scaled by a whole number is a Duration. A Decimal factor would
round, and the language names no rounding mode there.

**Obligations:** Happy paths 1/1

**Verified behaviors:**

- **duration factor** _[verified]_
  - `"Integer"` == ArithmeticResult.Denotes("Duration")
  - `"Decimal"` == ArithmeticResult.Refused
  - `"Duration"` == ArithmeticResult.Refused

## Trust

| Kind | Declaration | Rests on | Reason |
|------|-------------|----------|--------|
| accepted survivor | `NumericResult` | `ArgumentTransposition SumResult(left, right) -> SumResult(right, left) #1` | SumResult only ever sees Integer and Decimal: with a Decimal on either side the result is Decimal, otherwise both sides are Integer, so the order cannot show. Its Logic Hash moved when a match expression gained its scalar-subject fact (#1249); the text is unchanged. |
| accepted survivor | `NumericResult` | `ArgumentTransposition SumResult(left, right) -> SumResult(right, left) #2` | SumResult only ever sees Integer and Decimal: with a Decimal on either side the result is Decimal, otherwise both sides are Integer, so the order cannot show. Its Logic Hash moved when a match expression gained its scalar-subject fact (#1249); the text is unchanged. |
| accepted survivor | `NumericResult` | `ArgumentTransposition SumResult(left, right) -> SumResult(right, left) #3` | SumResult only ever sees Integer and Decimal: with a Decimal on either side the result is Decimal, otherwise both sides are Integer, so the order cannot show. Its Logic Hash moved when a match expression gained its scalar-subject fact (#1249); the text is unchanged. |
| accepted survivor | `NumericResult` | `ParameterTransposition (left: String, right: String) -> (right: String, left: String) #1` | SumResult only ever sees Integer and Decimal: with a Decimal on either side the result is Decimal, otherwise both sides are Integer, so the order cannot show. Its Logic Hash moved when a match expression gained its scalar-subject fact (#1249); the text is unchanged. |
| accepted survivor | `SumResult` | `ParameterTransposition (left: String, right: String) -> (right: String, left: String) #1` | Callers pass only Integer and Decimal: with a Decimal on either side the result is Decimal, otherwise both sides are Integer, so the order cannot show. |
| accepted survivor | `TemporalResult` | `ArgumentTransposition TimelineOrderResult(op, left, right) -> TimelineOrderResult(op, right, left) #1` | TimelineOrderResult denotes Boolean only when both sides are the same name, so swapping them cannot change its result. Its Logic Hash moved when a match expression gained its scalar-subject fact (#1249); the text is unchanged. |
| accepted survivor | `TimelineOrderResult` | `ParameterTransposition (left: String, right: String) -> (right: String, left: String) #1` | The two sides meet only in left == right, and past that test they are equal, so the swap cannot change the result. Its Logic Hash moved when a match expression gained its scalar-subject fact (#1249); the text is unchanged. |

