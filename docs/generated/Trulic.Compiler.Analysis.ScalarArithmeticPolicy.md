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

### `NumericKind`

The closed operand domain of numeric arithmetic.

- **`Integer`**
- **`Decimal`**

### `ArithmeticResult`

What an operator over two scalars denotes. Refused is a positive
statement that no value of any type is denoted, not "unknown".

- **`Denotes`(TypeName: String)**
- **`Refused`**

## Functions

### `pure WidthOf(name: String): NumericWidth`

The width of a numeric scalar name, and the single owner of which names
are numbers.

**Evidence:** 3 outcomes · 3 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 3

**Mutation:** 3 variants · 3 by rows · 0 by defect · 0 by analysis · 0 by proof · 0 equivalent (Z3) · 0 equivalent (Sampled)

**Verified behaviors:**

- **numeric widths** _[verified]_
  - `"Integer"` == NumericWidth.Whole
  - `"Decimal"` == NumericWidth.Real
  - `"String"` == NumericWidth.NotNumeric
  - `"Duration"` == NumericWidth.NotNumeric

### `pure IsNumeric(name: String): Boolean`

Whether the name is one of the numeric scalars.

**Evidence:** 2 outcomes · 2 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 2

**Mutation:** no variants

**Verified behaviors:**

- **numeric names** _[verified]_
  - `"Integer"` == true
  - `"Decimal"` == true
  - `"Boolean"` == false

### `pure IsOrderingOperator(op: String): Boolean`

The operators that ask for an ordering, so the arithmetic tables, the
analyzers that read them and the row rule ask one set (#908).

**Evidence:** 5 outcomes · 5 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 5

**Mutation:** no variants

**Verified behaviors:**

- **ordering operators** _[verified]_
  - `"<"` == true
  - `"<="` == true
  - `">"` == true
  - `">="` == true
  - `"=="` == false
  - `"+"` == false

### `pure NumericResult(op: String, left: NumericKind, right: NumericKind): ArithmeticResult`

What an operator over two numeric scalars denotes (#882). Every pairing
carries +, -, *, / and ordering, because the host widens an Integer
beside a Decimal and section 3.1 says the same. / is real division and
denotes a Decimal whatever the operands (section 4.8). A sum, difference
or product over a Decimal is a Decimal, and otherwise an Integer.

**Evidence:** 5 outcomes · 5 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 5

**Mutation:** 4 variants · 0 by rows · 0 by defect · 0 by analysis · 0 by proof · 0 equivalent (Z3) · 4 equivalent (Sampled)

**Verified behaviors:**

- **numeric arithmetic** _[verified]_
  - `(op: "/", left: NumericKind.Integer, right: NumericKind.Integer)` == ArithmeticResult.Denotes("Decimal")
  - `(op: "+", left: NumericKind.Integer, right: NumericKind.Integer)` == ArithmeticResult.Denotes("Integer")
  - `(op: "-", left: NumericKind.Integer, right: NumericKind.Integer)` == ArithmeticResult.Denotes("Integer")
  - `(op: "*", left: NumericKind.Integer, right: NumericKind.Integer)` == ArithmeticResult.Denotes("Integer")
  - `(op: "+", left: NumericKind.Decimal, right: NumericKind.Integer)` == ArithmeticResult.Denotes("Decimal")
  - `(op: "-", left: NumericKind.Integer, right: NumericKind.Decimal)` == ArithmeticResult.Denotes("Decimal")
  - `(op: "*", left: NumericKind.Integer, right: NumericKind.Decimal)` == ArithmeticResult.Denotes("Decimal")
  - `(op: "<", left: NumericKind.Integer, right: NumericKind.Decimal)` == ArithmeticResult.Denotes("Boolean")
  - `(op: ">=", left: NumericKind.Integer, right: NumericKind.Integer)` == ArithmeticResult.Denotes("Boolean")
  - `(op: "%", left: NumericKind.Integer, right: NumericKind.Integer)` == ArithmeticResult.Refused

### `pure SumResult(left: NumericKind, right: NumericKind): ArithmeticResult`

The type a sum, difference or product over two numbers denotes.

**Evidence:** 6 outcomes · 6 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 3

**Mutation:** 7 variants · 6 by rows · 0 by defect · 0 by analysis · 0 by proof · 0 equivalent (Z3) · 1 equivalent (Sampled)

**Verified behaviors:**

- **sum result** _[verified]_
  - `(left: NumericKind.Decimal, right: NumericKind.Integer)` == ArithmeticResult.Denotes("Decimal")
  - `(left: NumericKind.Integer, right: NumericKind.Decimal)` == ArithmeticResult.Denotes("Decimal")
  - `(left: NumericKind.Integer, right: NumericKind.Integer)` == ArithmeticResult.Denotes("Integer")

### `pure OrderingResult(op: String): ArithmeticResult`

Boolean for an ordering, refused for every other operator.

**Evidence:** 2 outcomes · 2 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 2

**Mutation:** 1 variants · 1 by rows · 0 by defect · 0 by analysis · 0 by proof · 0 equivalent (Z3) · 0 equivalent (Sampled)

**Verified behaviors:**

- **ordering result** _[verified]_
  - `"<"` == ArithmeticResult.Denotes("Boolean")
  - `"%"` == ArithmeticResult.Refused

### `pure TextResult(op: String): ArithmeticResult`

What an operator over two Strings denotes: + concatenates and ordering is
by code point (section 3.1.2, ADR-0032). There is no String - String.

**Evidence:** 2 outcomes · 2 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 2

**Mutation:** 2 variants · 2 by rows · 0 by defect · 0 by analysis · 0 by proof · 0 equivalent (Z3) · 0 equivalent (Sampled)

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

**Evidence:** 6 outcomes · 6 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 6

**Mutation:** no variants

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

**Evidence:** 8 outcomes · 8 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 8

**Mutation:** 4 variants · 3 by rows · 0 by defect · 0 by analysis · 0 by proof · 0 equivalent (Z3) · 1 equivalent (Sampled)

**Verified behaviors:**

- **temporal arithmetic** _[verified]_
  - `(op: "+", left: "Instant", right: "Duration")` == ArithmeticResult.Denotes("Instant")
  - `(op: "-", left: "Instant", right: "Duration")` == ArithmeticResult.Denotes("Instant")
  - `(op: "+", left: "Duration", right: "Duration")` == ArithmeticResult.Denotes("Duration")
  - `(op: "-", left: "Duration", right: "Duration")` == ArithmeticResult.Denotes("Duration")
  - `(op: "-", left: "Instant", right: "Instant")` == ArithmeticResult.Denotes("Duration")
  - `(op: "*", left: "Duration", right: "Integer")` == ArithmeticResult.Denotes("Duration")
  - `(op: "*", left: "Integer", right: "Duration")` == ArithmeticResult.Denotes("Duration")
  - `(op: "<", left: "Instant", right: "Instant")` == ArithmeticResult.Denotes("Boolean")
  - `(op: ">=", left: "Date", right: "Date")` == ArithmeticResult.Denotes("Boolean")
  - `(op: "<", left: "Date", right: "Time")` == ArithmeticResult.Refused
  - `(op: "<", left: "CalendarDuration", right: "CalendarDuration")` == ArithmeticResult.Refused
  - `(op: "+", left: "Duration", right: "Instant")` == ArithmeticResult.Refused
  - `(op: "+", left: "Instant", right: "Instant")` == ArithmeticResult.Refused
  - `(op: "-", left: "Duration", right: "Instant")` == ArithmeticResult.Refused
  - `(op: "*", left: "Duration", right: "Decimal")` == ArithmeticResult.Refused
  - `(op: "*", left: "Duration", right: "Duration")` == ArithmeticResult.Refused
  - `(op: "*", left: "Decimal", right: "Duration")` == ArithmeticResult.Refused
  - `(op: "/", left: "Duration", right: "Integer")` == ArithmeticResult.Refused
  - `(op: "-", left: "Time", right: "Time")` == ArithmeticResult.Refused

### `pure TimelineOrderResult(op: String, left: String, right: String): ArithmeticResult`

Boolean for an ordering of two values of one timeline, refused for every
other operator. No row of TemporalResult's table names an ordering
operator, so the table's last row is the only way here. The table does not
sit under `if (IsOrderingOperator(op))`: a table below a guard the
decision-table encoder cannot read refuses its reachability claims (#751).

**Evidence:** 6 outcomes · 6 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 4

**Mutation:** 6 variants · 5 by rows · 0 by defect · 0 by analysis · 0 by proof · 0 equivalent (Z3) · 1 equivalent (Sampled)

**Verified behaviors:**

- **timeline order result** _[verified]_
  - `(op: "<", left: "Instant", right: "Instant")` == ArithmeticResult.Denotes("Boolean")
  - `(op: "<", left: "Date", right: "Time")` == ArithmeticResult.Refused
  - `(op: "<", left: "CalendarDuration", right: "CalendarDuration")` == ArithmeticResult.Refused
  - `(op: "%", left: "Instant", right: "Instant")` == ArithmeticResult.Refused

### `pure ScaledDuration(factor: String): ArithmeticResult`

A Duration scaled by a whole number is a Duration. A Decimal factor would
round, and the language names no rounding mode there.

**Evidence:** 2 outcomes · 2 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 2

**Mutation:** no variants

**Verified behaviors:**

- **duration factor** _[verified]_
  - `"Integer"` == ArithmeticResult.Denotes("Duration")
  - `"Decimal"` == ArithmeticResult.Refused
  - `"Duration"` == ArithmeticResult.Refused

## Module evidence

**Evidence:** 47 outcomes · 47 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 42

**Mutation:** 27 variants · 20 by rows · 0 by defect · 0 by analysis · 0 by proof · 0 equivalent (Z3) · 7 equivalent (Sampled)

## Trust

**Totals:** 47 outcomes · 47 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 42; mutation: 27 variants · 20 by rows · 0 by defect · 0 by analysis · 0 by proof · 0 equivalent (Z3) · 7 equivalent (Sampled)

| Kind | Declaration | Rests on | Reason |
|------|-------------|----------|--------|
| sampled equivalence | `NumericResult` | `ArgumentTransposition SumResult(left, right) -> SumResult(right, left) #1` | equivalent on 1000 sampled inputs; seed 1285; seed 1285; 1000 compared of 1000/1000 attempted; 0 excluded; 0 lost; 18 required boundary cases; inputs: op = "", left = Integer, right = Integer; op = "", left = Integer, right = Integer; op = "*", left = Integer, right = Integer; op = "\u002B", left = Integer, right = Integer; op = "-", left = Integer, right = Integer; op = "/", left = Integer, right = Integer; op = "\u003C", left = Integer, right = Integer; op = "\u003C=", left = Integer, right = Integer; op = "\u003E", left = Integer, right = Integer; op = "\u003E=", left = Integer, right = Integer; op = "Boolean", left = Integer, right = Integer; op = "Decimal", left = Integer, right = Integer; op = "Integer", left = Integer, right = Integer; op = "__trulic_unseen", left = Integer, right = Integer; op = "", left = Integer, right = Integer; op = "", left = Decimal, right = Integer; op = "", left = Integer, right = Integer; op = "", left = Integer, right = Decimal; input SHA-256 6c3debd3b47e1862b3784835139b3ebdaf25f7bf7c734e58994686912c2597f0 |
| sampled equivalence | `NumericResult` | `ArgumentTransposition SumResult(left, right) -> SumResult(right, left) #2` | equivalent on 1000 sampled inputs; seed 1285; seed 1285; 1000 compared of 1000/1000 attempted; 0 excluded; 0 lost; 18 required boundary cases; inputs: op = "", left = Integer, right = Integer; op = "", left = Integer, right = Integer; op = "*", left = Integer, right = Integer; op = "\u002B", left = Integer, right = Integer; op = "-", left = Integer, right = Integer; op = "/", left = Integer, right = Integer; op = "\u003C", left = Integer, right = Integer; op = "\u003C=", left = Integer, right = Integer; op = "\u003E", left = Integer, right = Integer; op = "\u003E=", left = Integer, right = Integer; op = "Boolean", left = Integer, right = Integer; op = "Decimal", left = Integer, right = Integer; op = "Integer", left = Integer, right = Integer; op = "__trulic_unseen", left = Integer, right = Integer; op = "", left = Integer, right = Integer; op = "", left = Decimal, right = Integer; op = "", left = Integer, right = Integer; op = "", left = Integer, right = Decimal; input SHA-256 6c3debd3b47e1862b3784835139b3ebdaf25f7bf7c734e58994686912c2597f0 |
| sampled equivalence | `NumericResult` | `ArgumentTransposition SumResult(left, right) -> SumResult(right, left) #3` | equivalent on 1000 sampled inputs; seed 1285; seed 1285; 1000 compared of 1000/1000 attempted; 0 excluded; 0 lost; 18 required boundary cases; inputs: op = "", left = Integer, right = Integer; op = "", left = Integer, right = Integer; op = "*", left = Integer, right = Integer; op = "\u002B", left = Integer, right = Integer; op = "-", left = Integer, right = Integer; op = "/", left = Integer, right = Integer; op = "\u003C", left = Integer, right = Integer; op = "\u003C=", left = Integer, right = Integer; op = "\u003E", left = Integer, right = Integer; op = "\u003E=", left = Integer, right = Integer; op = "Boolean", left = Integer, right = Integer; op = "Decimal", left = Integer, right = Integer; op = "Integer", left = Integer, right = Integer; op = "__trulic_unseen", left = Integer, right = Integer; op = "", left = Integer, right = Integer; op = "", left = Decimal, right = Integer; op = "", left = Integer, right = Integer; op = "", left = Integer, right = Decimal; input SHA-256 6c3debd3b47e1862b3784835139b3ebdaf25f7bf7c734e58994686912c2597f0 |
| sampled equivalence | `NumericResult` | `ParameterTransposition (left: NumericKind, right: NumericKind) -> (right: NumericKind, left: NumericKind) #1` | equivalent on 1000 sampled inputs; seed 1285; seed 1285; 1000 compared of 1000/1000 attempted; 0 excluded; 0 lost; 18 required boundary cases; inputs: op = "", left = Integer, right = Integer; op = "", left = Integer, right = Integer; op = "*", left = Integer, right = Integer; op = "\u002B", left = Integer, right = Integer; op = "-", left = Integer, right = Integer; op = "/", left = Integer, right = Integer; op = "\u003C", left = Integer, right = Integer; op = "\u003C=", left = Integer, right = Integer; op = "\u003E", left = Integer, right = Integer; op = "\u003E=", left = Integer, right = Integer; op = "Boolean", left = Integer, right = Integer; op = "Decimal", left = Integer, right = Integer; op = "Integer", left = Integer, right = Integer; op = "__trulic_unseen", left = Integer, right = Integer; op = "", left = Integer, right = Integer; op = "", left = Decimal, right = Integer; op = "", left = Integer, right = Integer; op = "", left = Integer, right = Decimal; input SHA-256 6c3debd3b47e1862b3784835139b3ebdaf25f7bf7c734e58994686912c2597f0 |
| sampled equivalence | `SumResult` | `ParameterTransposition (left: NumericKind, right: NumericKind) -> (right: NumericKind, left: NumericKind) #1` | equivalent on 1000 sampled inputs; seed 1285; seed 1285; 1000 compared of 1000/1000 attempted; 0 excluded; 0 lost; 5 required boundary cases; inputs: left = Integer, right = Integer; left = Integer, right = Integer; left = Decimal, right = Integer; left = Integer, right = Integer; left = Integer, right = Decimal; input SHA-256 32335f3441b57e0ebb27dbadda3ff95b68268213d472e57c817a1b4bdf1cd089 |
| sampled equivalence | `TemporalResult` | `ArgumentTransposition TimelineOrderResult(op, left, right) -> TimelineOrderResult(op, right, left) #1` | equivalent on 1000 sampled inputs; seed 1285; seed 1285; 1000 compared of 1000/1000 attempted; 0 excluded; 0 lost; 52 required boundary cases; inputs: op = "", left = "", right = ""; op = "", left = "", right = ""; op = "*", left = "", right = ""; op = "\u002B", left = "", right = ""; op = "-", left = "", right = ""; op = "\u003C", left = "", right = ""; op = "\u003C=", left = "", right = ""; op = "\u003E", left = "", right = ""; op = "\u003E=", left = "", right = ""; op = "Boolean", left = "", right = ""; op = "Date", left = "", right = ""; op = "Decimal", left = "", right = ""; op = "Duration", left = "", right = ""; op = "Instant", left = "", right = ""; op = "Integer", left = "", right = ""; op = "LocalDateTime", left = "", right = ""; op = "Time", left = "", right = ""; op = "__trulic_unseen", left = "", right = ""; op = "", left = "", right = ""; op = "", left = "*", right = ""; op = "", left = "\u002B", right = ""; op = "", left = "-", right = ""; op = "", left = "\u003C", right = ""; op = "", left = "\u003C=", right = ""; op = "", left = "\u003E", right = ""; op = "", left = "\u003E=", right = ""; op = "", left = "Boolean", right = ""; op = "", left = "Date", right = ""; op = "", left = "Decimal", right = ""; op = "", left = "Duration", right = ""; op = "", left = "Instant", right = ""; op = "", left = "Integer", right = ""; op = "", left = "LocalDateTime", right = ""; op = "", left = "Time", right = ""; op = "", left = "__trulic_unseen", right = ""; op = "", left = "", right = ""; op = "", left = "", right = "*"; op = "", left = "", right = "\u002B"; op = "", left = "", right = "-"; op = "", left = "", right = "\u003C"; op = "", left = "", right = "\u003C="; op = "", left = "", right = "\u003E"; op = "", left = "", right = "\u003E="; op = "", left = "", right = "Boolean"; op = "", left = "", right = "Date"; op = "", left = "", right = "Decimal"; op = "", left = "", right = "Duration"; op = "", left = "", right = "Instant"; op = "", left = "", right = "Integer"; op = "", left = "", right = "LocalDateTime"; op = "", left = "", right = "Time"; op = "", left = "", right = "__trulic_unseen"; input SHA-256 636b0a03ce0a27e023b262d275b2af80cda83b2f4fd31b890bd7afacb15e723f |
| sampled equivalence | `TimelineOrderResult` | `ParameterTransposition (left: String, right: String) -> (right: String, left: String) #1` | equivalent on 1000 sampled inputs; seed 1285; seed 1285; 1000 compared of 1000/1000 attempted; 0 excluded; 0 lost; 37 required boundary cases; inputs: op = "", left = "", right = ""; op = "", left = "", right = ""; op = "\u003C", left = "", right = ""; op = "\u003C=", left = "", right = ""; op = "\u003E", left = "", right = ""; op = "\u003E=", left = "", right = ""; op = "Boolean", left = "", right = ""; op = "Date", left = "", right = ""; op = "Duration", left = "", right = ""; op = "Instant", left = "", right = ""; op = "LocalDateTime", left = "", right = ""; op = "Time", left = "", right = ""; op = "__trulic_unseen", left = "", right = ""; op = "", left = "", right = ""; op = "", left = "\u003C", right = ""; op = "", left = "\u003C=", right = ""; op = "", left = "\u003E", right = ""; op = "", left = "\u003E=", right = ""; op = "", left = "Boolean", right = ""; op = "", left = "Date", right = ""; op = "", left = "Duration", right = ""; op = "", left = "Instant", right = ""; op = "", left = "LocalDateTime", right = ""; op = "", left = "Time", right = ""; op = "", left = "__trulic_unseen", right = ""; op = "", left = "", right = ""; op = "", left = "", right = "\u003C"; op = "", left = "", right = "\u003C="; op = "", left = "", right = "\u003E"; op = "", left = "", right = "\u003E="; op = "", left = "", right = "Boolean"; op = "", left = "", right = "Date"; op = "", left = "", right = "Duration"; op = "", left = "", right = "Instant"; op = "", left = "", right = "LocalDateTime"; op = "", left = "", right = "Time"; op = "", left = "", right = "__trulic_unseen"; input SHA-256 b5b994b7039c1a7cf3a0be22b988bb22b09e854981ca6dbad1292c44d412d589 |

