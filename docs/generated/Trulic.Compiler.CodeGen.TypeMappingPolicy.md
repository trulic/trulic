# Module: Trulic.Compiler.CodeGen.TypeMappingPolicy

## Rationale

> The ABI contract for scalar types: which C# type each Trulic scalar
> emits as. DayOfWeek and Zone state their namespace: System carries a
> type named DayOfWeek, and every emitted file uses both namespaces.
> Integer is the only whole number and emits as long at every slot
> (ADR-0038); Instant carries an offset by design (DateTimeOffset), and
> LocalDateTime carries none (System.DateTime with Kind.Unspecified);
> Duration is a fixed number of ticks (TimeSpan), so it names a window
> and never a calendar span, and CalendarDuration is the other half of
> that pair; an unmapped name passes through unchanged —
> it names a user-declared shape, entity, union, or alias. Generic
> composition (Option, Result, List, Map) and trait-interface renaming
> stay in the emitter; this table decides only the scalar vocabulary.
> Compiled into Trulic.Compiler through the checked-in bootstrap
> snapshot (ADR-0018).

## Functions

### `pure CsType(name: String): String`

The C# type a Trulic scalar type name emits as.

**Evidence:** 17 outcomes · 17 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 17

**Mutation:** no variants

**Verified behaviors:**

- **Scalar ABI mapping** _[verified]_
  - `"Integer"` == "long"
  - `"Decimal"` == "decimal"
  - `"String"` == "string"
  - `"Boolean"` == "bool"
  - `"Uuid"` == "Guid"
  - `"Instant"` == "DateTimeOffset"
  - `"LocalDateTime"` == "System.DateTime"
  - `"Date"` == "DateOnly"
  - `"Time"` == "TimeOnly"
  - `"Duration"` == "TimeSpan"
  - `"CalendarDuration"` == "Trulic.Runtime.CalendarDuration"
  - `"DayOfWeek"` == "Trulic.Runtime.DayOfWeek"
  - `"Zone"` == "Trulic.Runtime.Zone"
  - `"Collation"` == "Trulic.Runtime.Collation"
  - `"Void"` == "void"
  - `"Bytes"` == "TrulicBytes"
  - `"Invoice"` == "Invoice"

### `pure IsOrderable(name: String): Boolean`

Whether the runtime type for a built-in scalar implements IComparable.
Bytes stays orderless although its host wrapper could gain unrelated members.

**Evidence:** 11 outcomes · 11 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 11

**Mutation:** no variants

**Verified behaviors:**

- **orderable runtime scalars** _[verified]_
  - `"Integer"` == true
  - `"Decimal"` == true
  - `"String"` == true
  - `"Boolean"` == true
  - `"Uuid"` == true
  - `"Instant"` == true
  - `"LocalDateTime"` == true
  - `"Date"` == true
  - `"Time"` == true
  - `"Duration"` == true
  - `"Bytes"` == false
  - `"Locale"` == false
  - `"DayOfWeek"` == false
  - `"Zone"` == false
  - `"CalendarDuration"` == false
  - `"Collation"` == false
  - `"ExternFault"` == false

## Module evidence

**Evidence:** 28 outcomes · 28 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 28

**Mutation:** no variants

## Trust

**Totals:** 28 outcomes · 28 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 28; mutation: no variants

No trust entries.

