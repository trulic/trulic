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

**Obligations:** Happy paths 5/5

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

**Obligations:** Happy paths 3/3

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

### `pure InlineUnionModifier(closedTypes: Boolean): String`

The modifier of the record a union or error with inline cases only emits
as (#1241, D7). A host whose C# has closed classes (C# 15 and later) gets a
closed record, so a switch over every variant needs no `_`; any other host
gets the abstract record with a private constructor. The two forms differ
by this word only. A union with type cases is `TypeUnionDeclaration`'s.

**Obligations:** Happy paths 1/1

**Verified behaviors:**

- **closed on C# 15, abstract before it** _[verified]_
  - `true` == "closed"
  - `false` == "abstract"

### `pure TypeUnionDeclaration(unionTypes: Boolean, traitCase: Boolean): Boolean`

Whether a union with type cases emits as a C# `union` declaration (#1241,
D7). A host whose C# has union types (C# 15 and later) gets one, so a
switch over every case needs no `_`, unless a case is a trait: a union
declaration holds only the case's value and reads the case off its type,
and a value held in a trait's case may be of a type another case lists,
so such a union keeps the wrapper struct, whose tag says the case. Every
other host gets the wrapper. The members a host reads and the wire form
are the same in both forms.

**Obligations:** Happy paths 1/1

**Verified behaviors:**

- **a union declaration on C# 15, unless a case is a trait** _[verified]_
  - `(true, false)` == true
  - `(true, true)` == false
  - `(false, false)` == false
  - `(false, true)` == false

## Trust

No trust entries.

