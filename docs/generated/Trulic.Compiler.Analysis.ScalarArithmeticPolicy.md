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

How much a numeric slot holds. Int64 and Integer share Wide because they
share a host type, so a widening between them loses nothing. NotNumeric
is every other name, and such a name fits a slot only by identity.

- **`Narrow`**
- **`Wide`**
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

**Obligations:** Happy paths 2/2

**Verified behaviors:**

- **numeric widths** _[verified]_
  - `"Int32"` == NumericWidth.Narrow
  - `"Int64"` == NumericWidth.Wide
  - `"Integer"` == NumericWidth.Wide
  - `"Decimal"` == NumericWidth.Real
  - `"Byte"` == NumericWidth.NotNumeric
  - `"String"` == NumericWidth.NotNumeric
  - `"Duration"` == NumericWidth.NotNumeric

### `pure IsNumeric(name: String): Boolean`

Whether the name is one of the numeric scalars.

**Obligations:** Happy paths 1/1

**Verified behaviors:**

- **numeric names** _[verified]_
  - `"Int32"` == true
  - `"Int64"` == true
  - `"Integer"` == true
  - `"Decimal"` == true
  - `"Byte"` == false
  - `"Boolean"` == false

### `pure Widens(value: NumericWidth, slot: NumericWidth): Boolean`

Whether a value of one width fits a slot of another: at or above its own
width. A name that is not a number widens to nothing.

**Obligations:** Happy paths 2/2

**Verified behaviors:**

- **width order** _[verified]_
  - `(NumericWidth.Narrow, NumericWidth.Narrow)` == true
  - `(NumericWidth.Narrow, NumericWidth.Wide)` == true
  - `(NumericWidth.Narrow, NumericWidth.Real)` == true
  - `(NumericWidth.Narrow, NumericWidth.NotNumeric)` == false
  - `(NumericWidth.Wide, NumericWidth.Narrow)` == false
  - `(NumericWidth.Wide, NumericWidth.Wide)` == true
  - `(NumericWidth.Wide, NumericWidth.Real)` == true
  - `(NumericWidth.Wide, NumericWidth.NotNumeric)` == false
  - `(NumericWidth.Real, NumericWidth.Narrow)` == false
  - `(NumericWidth.Real, NumericWidth.Wide)` == false
  - `(NumericWidth.Real, NumericWidth.Real)` == true
  - `(NumericWidth.Real, NumericWidth.NotNumeric)` == false
  - `(NumericWidth.NotNumeric, NumericWidth.Narrow)` == false
  - `(NumericWidth.NotNumeric, NumericWidth.Wide)` == false
  - `(NumericWidth.NotNumeric, NumericWidth.Real)` == false
  - `(NumericWidth.NotNumeric, NumericWidth.NotNumeric)` == false

### `pure Accepts(valueBase: String, slotBase: String): Boolean`

Whether a value of one governed scalar fills a slot declared as another
(#835, TRULIC2115). Identical names fit, and a number fits a slot at or
above its width. The caller asks whether the pair is governed first, so
false here for an ungoverned pair is not a refusal.

**Obligations:** Happy paths 1/1

**Verified behaviors:**

- **slot fit** _[verified]_
  - `("Int32", "Int32")` == true
  - `("Int32", "Int64")` == true
  - `("Int32", "Decimal")` == true
  - `("Int64", "Integer")` == true
  - `("Integer", "Int64")` == true
  - `("Integer", "Int32")` == false
  - `("Decimal", "Integer")` == false
  - `("Instant", "Instant")` == true
  - `("DateTime", "Instant")` == false
  - `("Byte", "Int32")` == false
  - `("Int32", "Byte")` == false

### `pure PayloadAccepts(valueBase: String, slotBase: String): Boolean`

Whether an Option payload of one governed scalar fills an Option payload
slot of another (#1147). A pair Accepts admits fills it unchanged. A
whole-number narrowing fills it too, because the payload converts at run
time and a value out of the slot's range fails as an overflow does
(section 3.11). A Decimal payload never narrows, because the conversion
would drop its fraction.

**Obligations:** Happy paths 1/1

**Verified behaviors:**

- **payload fit** _[verified]_
  - `("Int32", "Int64")` == true
  - `("Integer", "Int32")` == true
  - `("Int64", "Int32")` == true
  - `("Decimal", "Int32")` == false
  - `("Decimal", "Integer")` == false
  - `("Decimal", "Decimal")` == true
  - `("Integer", "Decimal")` == true
  - `("Integer", "Byte")` == false
  - `("Byte", "Integer")` == false
  - `("String", "String")` == true
  - `("String", "Uuid")` == false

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

What an operator over two numeric scalars denotes (#882). Every width
pairing carries +, -, *, / and ordering, because the host widens the
narrower operand and section 3.1 says the same. / is real division and
denotes a Decimal whatever the operands (section 4.8). A sum, difference
or product over a Decimal is a Decimal, and otherwise takes the left
operand's name.

**Obligations:** Happy paths 2/2

**Verified behaviors:**

- **numeric arithmetic** _[verified]_
  - `("/", "Int32", "Int32")` == ArithmeticResult.Denotes("Decimal")
  - `("+", "Int32", "Int64")` == ArithmeticResult.Denotes("Int32")
  - `("-", "Integer", "Int32")` == ArithmeticResult.Denotes("Integer")
  - `("*", "Int64", "Int64")` == ArithmeticResult.Denotes("Int64")
  - `("+", "Decimal", "Integer")` == ArithmeticResult.Denotes("Decimal")
  - `("-", "Integer", "Decimal")` == ArithmeticResult.Denotes("Decimal")
  - `("*", "Int32", "Decimal")` == ArithmeticResult.Denotes("Decimal")
  - `("<", "Int32", "Decimal")` == ArithmeticResult.Denotes("Boolean")
  - `(">=", "Integer", "Integer")` == ArithmeticResult.Denotes("Boolean")
  - `("%", "Integer", "Integer")` == ArithmeticResult.Refused

### `pure SumResult(left: String, right: String): ArithmeticResult`

The type a sum, difference or product over two numbers denotes.

**Obligations:** Happy paths 1/1

**Verified behaviors:**

- **sum result** _[verified]_
  - `("Decimal", "Int32")` == ArithmeticResult.Denotes("Decimal")
  - `("Int32", "Decimal")` == ArithmeticResult.Denotes("Decimal")
  - `("Int32", "Integer")` == ArithmeticResult.Denotes("Int32")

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
  - `"DateTime"` == true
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
  - `("*", "Duration", "Int32")` == ArithmeticResult.Denotes("Duration")
  - `("*", "Duration", "Int64")` == ArithmeticResult.Denotes("Duration")
  - `("*", "Integer", "Duration")` == ArithmeticResult.Denotes("Duration")
  - `("*", "Int32", "Duration")` == ArithmeticResult.Denotes("Duration")
  - `("*", "Int64", "Duration")` == ArithmeticResult.Denotes("Duration")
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
  - `"Int32"` == ArithmeticResult.Denotes("Duration")
  - `"Int64"` == ArithmeticResult.Denotes("Duration")
  - `"Decimal"` == ArithmeticResult.Refused
  - `"Duration"` == ArithmeticResult.Refused

## Trust

No trust entries.

