# Module: Trulic.Compiler.Analysis.ScalarArithmeticPolicy

## Rationale

> Which built-in scalar fills which slot, and what an operator over two
> built-in scalars denotes. ScalarSlotFit and ExpressionTypes keep the
> questions they share with the rest of the compiler (which names are
> governed, which are temporal, which are aggregates) and ask this policy
> for the answer once a pair is known to be its business. The prose of
> every refusal stays in C#; this module decides only whether a pair fits
> and which type it denotes. Compiled into Trulic.Compiler through the
> checked-in bootstrap snapshot (ADR-0018).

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

### `pure Widens(value: NumericWidth, slot: NumericWidth): Boolean`

Whether a value of one width fits a slot of another: at or above its own
width. A name that is not a number widens to nothing.

**Obligations:** Happy paths 2/2

**Verified behaviors:**

- **width order** _[verified]_
  - `(NumericWidth.Whole, NumericWidth.Whole)` == true
  - `(NumericWidth.Whole, NumericWidth.Real)` == true
  - `(NumericWidth.Whole, NumericWidth.NotNumeric)` == false
  - `(NumericWidth.Real, NumericWidth.Whole)` == false
  - `(NumericWidth.Real, NumericWidth.Real)` == true
  - `(NumericWidth.Real, NumericWidth.NotNumeric)` == false
  - `(NumericWidth.NotNumeric, NumericWidth.Whole)` == false
  - `(NumericWidth.NotNumeric, NumericWidth.Real)` == false
  - `(NumericWidth.NotNumeric, NumericWidth.NotNumeric)` == false

### `pure Accepts(valueBase: String, slotBase: String): Boolean`

Whether a value of one governed scalar fills a slot declared as another
(#835, TRULIC2115). Identical names fit, and an Integer fits a Decimal
slot. The caller asks whether the pair is governed first, so false here
for an ungoverned pair is not a refusal.

**Obligations:** Happy paths 1/1

**Verified behaviors:**

- **slot fit** _[verified]_
  - `("Integer", "Integer")` == true
  - `("Integer", "Decimal")` == true
  - `("Decimal", "Integer")` == false
  - `("Instant", "Instant")` == true
  - `("LocalDateTime", "Instant")` == false
  - `("String", "Integer")` == false

### `pure IsOrderingOperator(op: String): Boolean`

The operators that ask for an ordering, so the arithmetic tables, the
analyzers that read them and the row rule ask one set (#908).

**Obligations:** Happy paths 2/2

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

**Obligations:** Happy paths 2/2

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

**Obligations:** Happy paths 2/2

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

**Obligations:** Happy paths 5/5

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

No trust entries.

