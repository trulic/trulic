# Module: Trulic.Compiler.CodeGen.TypeMappingPolicy

## Rationale

> The ABI contract for scalar types: which C# type each Trulic scalar
> emits as. DayOfWeek and Zone state their namespace: System carries a
> type named DayOfWeek, and every emitted file uses both namespaces.
> Integer is the 64-bit default with Int64 its explicit-width
> spelling and Int32 the narrow option; Instant carries an offset by
> design (DateTimeOffset), and DateTime carries none (System.DateTime
> with Kind.Unspecified); Duration is a fixed number of ticks
> (TimeSpan), so it names a window and never a calendar span, and
> CalendarDuration is the other half of that pair; an
> unmapped name passes through unchanged —
> it names a user-declared shape, entity, union, or alias. Generic
> composition (Option, Result, List, Map) and trait-interface renaming
> stay in the emitter; this table decides only the scalar vocabulary.
> Compiled into Trulic.Compiler through the checked-in bootstrap
> snapshot (ADR-0018).

## Functions

### `pure CsType(name: String): String`

The C# type a Trulic scalar type name emits as.

**Obligations:** Happy paths 5/5

**Verified behaviors:**

- **Scalar ABI mapping** _[verified]_
  - `"Integer"` == "long"
  - `"Int64"` == "long"
  - `"Int32"` == "int"
  - `"Decimal"` == "decimal"
  - `"String"` == "string"
  - `"Boolean"` == "bool"
  - `"Uuid"` == "Guid"
  - `"Instant"` == "DateTimeOffset"
  - `"DateTime"` == "System.DateTime"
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

**Obligations:** Happy paths 4/4

**Verified behaviors:**

- **orderable runtime scalars** _[verified]_
  - `"Integer"` == true
  - `"Int64"` == true
  - `"Int32"` == true
  - `"Decimal"` == true
  - `"String"` == true
  - `"Boolean"` == true
  - `"Byte"` == true
  - `"Uuid"` == true
  - `"Instant"` == true
  - `"DateTime"` == true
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

## Trust

No trust entries.

