# Module: Trulic.Compiler.Naming.TypeMappingPolicy

[Source file](../../src/Trulic.Compiler/Naming/TypeMappingPolicy.trulic)

_Project: `src/Trulic.Compiler`_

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

## Scenarios

- Scalar ABI mapping · `CsType` · verified
- orderable runtime scalars · `IsOrderable` · verified
- wire forms · `NeedsFieldConverter` · verified
- host fields · `NeedsBoundaryFieldConverter` · verified
- time scalars · `IsTimeScalar` · verified

**Evidence in this build** · source `ae7f33a8fe28`

- **Build:** passed
- **Examples:** 81 passed ([CsType](Trulic.Compiler.Naming.TypeMappingPolicy.md#/declarations/function/437354797065) 18, [IsOrderable](Trulic.Compiler.Naming.TypeMappingPolicy.md#/declarations/function/49734f7264657261626c65) 18, [NeedsFieldConverter](Trulic.Compiler.Naming.TypeMappingPolicy.md#/declarations/function/4e656564734669656c64436f6e766572746572) 19, [NeedsBoundaryFieldConverter](Trulic.Compiler.Naming.TypeMappingPolicy.md#/declarations/function/4e65656473426f756e646172794669656c64436f6e766572746572) 18, [IsTimeScalar](Trulic.Compiler.Naming.TypeMappingPolicy.md#/declarations/function/497354696d655363616c6172) 8)
- **Claims about all inputs:** none
- **Outcomes:** 50 of 50 with passing evidence (50 by examples: [CsType](Trulic.Compiler.Naming.TypeMappingPolicy.md#/declarations/function/437354797065) 18, [IsOrderable](Trulic.Compiler.Naming.TypeMappingPolicy.md#/declarations/function/49734f7264657261626c65) 12, [NeedsFieldConverter](Trulic.Compiler.Naming.TypeMappingPolicy.md#/declarations/function/4e656564734669656c64436f6e766572746572) 5, [NeedsBoundaryFieldConverter](Trulic.Compiler.Naming.TypeMappingPolicy.md#/declarations/function/4e65656473426f756e646172794669656c64436f6e766572746572) 9, [IsTimeScalar](Trulic.Compiler.Naming.TypeMappingPolicy.md#/declarations/function/497354696d655363616c6172) 6)
- **Would we notice a change?** [31 changes](Trulic.Compiler.Naming.TypeMappingPolicy.md#/evidence) · 31 detected
- **Assumptions and limits:** none listed in the trust report

## Private

Only this module uses these declarations: another module cannot import them, and the host cannot call or name them.

<a id="/declarations/function/437354797065"></a>

### `private pure CsType`(name: `String`): `String`

The C# type a Trulic scalar type name emits as.

**Rule:** cases of `name`

| case | result | shown by |
|---|---|---|
| `"Integer"` | `"long"` | ["Scalar ABI mapping", row 1](Trulic.Compiler.Naming.TypeMappingPolicy.md#/functions/CsType/verify/1/row/1) |
| `"Decimal"` | `"decimal"` | ["Scalar ABI mapping", row 2](Trulic.Compiler.Naming.TypeMappingPolicy.md#/functions/CsType/verify/1/row/2) |
| `"Rational"` | `"Trulic.Runtime.Rational"` | ["Scalar ABI mapping", row 3](Trulic.Compiler.Naming.TypeMappingPolicy.md#/functions/CsType/verify/1/row/3) |
| `"String"` | `"string"` | ["Scalar ABI mapping", row 4](Trulic.Compiler.Naming.TypeMappingPolicy.md#/functions/CsType/verify/1/row/4) |
| `"Boolean"` | `"bool"` | ["Scalar ABI mapping", row 5](Trulic.Compiler.Naming.TypeMappingPolicy.md#/functions/CsType/verify/1/row/5) |
| `"Uuid"` | `"Guid"` | ["Scalar ABI mapping", row 6](Trulic.Compiler.Naming.TypeMappingPolicy.md#/functions/CsType/verify/1/row/6) |
| `"Instant"` | `"DateTimeOffset"` | ["Scalar ABI mapping", row 7](Trulic.Compiler.Naming.TypeMappingPolicy.md#/functions/CsType/verify/1/row/7) |
| `"LocalDateTime"` | `"System.DateTime"` | ["Scalar ABI mapping", row 8](Trulic.Compiler.Naming.TypeMappingPolicy.md#/functions/CsType/verify/1/row/8) |
| `"Date"` | `"DateOnly"` | ["Scalar ABI mapping", row 9](Trulic.Compiler.Naming.TypeMappingPolicy.md#/functions/CsType/verify/1/row/9) |
| `"Time"` | `"TimeOnly"` | ["Scalar ABI mapping", row 10](Trulic.Compiler.Naming.TypeMappingPolicy.md#/functions/CsType/verify/1/row/10) |
| `"Duration"` | `"TimeSpan"` | ["Scalar ABI mapping", row 11](Trulic.Compiler.Naming.TypeMappingPolicy.md#/functions/CsType/verify/1/row/11) |
| `"CalendarDuration"` | `"Trulic.Runtime.CalendarDuration"` | ["Scalar ABI mapping", row 12](Trulic.Compiler.Naming.TypeMappingPolicy.md#/functions/CsType/verify/1/row/12) |
| `"DayOfWeek"` | `"Trulic.Runtime.DayOfWeek"` | ["Scalar ABI mapping", row 13](Trulic.Compiler.Naming.TypeMappingPolicy.md#/functions/CsType/verify/1/row/13) |
| `"Zone"` | `"Trulic.Runtime.Zone"` | ["Scalar ABI mapping", row 14](Trulic.Compiler.Naming.TypeMappingPolicy.md#/functions/CsType/verify/1/row/14) |
| `"Collation"` | `"Trulic.Runtime.Collation"` | ["Scalar ABI mapping", row 15](Trulic.Compiler.Naming.TypeMappingPolicy.md#/functions/CsType/verify/1/row/15) |
| `"Void"` | `"void"` | ["Scalar ABI mapping", row 16](Trulic.Compiler.Naming.TypeMappingPolicy.md#/functions/CsType/verify/1/row/16) |
| `"Bytes"` | `"TrulicBytes"` | ["Scalar ABI mapping", row 17](Trulic.Compiler.Naming.TypeMappingPolicy.md#/functions/CsType/verify/1/row/17) |
| `_` | `name` | ["Scalar ABI mapping", row 18](Trulic.Compiler.Naming.TypeMappingPolicy.md#/functions/CsType/verify/1/row/18) |

**Verified behaviors:**

- **Scalar ABI mapping** _[verified]_ — listed examples checked
  - <a id="/functions/CsType/verify/1/row/1"></a>`"Integer"` == "long" _[verified]_ — returned `"long"`
  - <a id="/functions/CsType/verify/1/row/2"></a>`"Decimal"` == "decimal" _[verified]_ — returned `"decimal"`
  - <a id="/functions/CsType/verify/1/row/3"></a>`"Rational"` == "Trulic.Runtime.Rational" _[verified]_ — returned `"Trulic.Runtime.Rational"`
  - <a id="/functions/CsType/verify/1/row/4"></a>`"String"` == "string" _[verified]_ — returned `"string"`
  - <a id="/functions/CsType/verify/1/row/5"></a>`"Boolean"` == "bool" _[verified]_ — returned `"bool"`
  - <a id="/functions/CsType/verify/1/row/6"></a>`"Uuid"` == "Guid" _[verified]_ — returned `"Guid"`
  - <a id="/functions/CsType/verify/1/row/7"></a>`"Instant"` == "DateTimeOffset" _[verified]_ — returned `"DateTimeOffset"`
  - <a id="/functions/CsType/verify/1/row/8"></a>`"LocalDateTime"` == "System.DateTime" _[verified]_ — returned `"System.DateTime"`
  - <a id="/functions/CsType/verify/1/row/9"></a>`"Date"` == "DateOnly" _[verified]_ — returned `"DateOnly"`
  - <a id="/functions/CsType/verify/1/row/10"></a>`"Time"` == "TimeOnly" _[verified]_ — returned `"TimeOnly"`
  - <a id="/functions/CsType/verify/1/row/11"></a>`"Duration"` == "TimeSpan" _[verified]_ — returned `"TimeSpan"`
  - <a id="/functions/CsType/verify/1/row/12"></a>`"CalendarDuration"` == "Trulic.Runtime.CalendarDuration" _[verified]_ — returned `"Trulic.Runtime.CalendarDuration"`
  - <a id="/functions/CsType/verify/1/row/13"></a>`"DayOfWeek"` == "Trulic.Runtime.DayOfWeek" _[verified]_ — returned `"Trulic.Runtime.DayOfWeek"`
  - <a id="/functions/CsType/verify/1/row/14"></a>`"Zone"` == "Trulic.Runtime.Zone" _[verified]_ — returned `"Trulic.Runtime.Zone"`
  - <a id="/functions/CsType/verify/1/row/15"></a>`"Collation"` == "Trulic.Runtime.Collation" _[verified]_ — returned `"Trulic.Runtime.Collation"`
  - <a id="/functions/CsType/verify/1/row/16"></a>`"Void"` == "void" _[verified]_ — returned `"void"`
  - <a id="/functions/CsType/verify/1/row/17"></a>`"Bytes"` == "TrulicBytes" _[verified]_ — returned `"TrulicBytes"`
  - <a id="/functions/CsType/verify/1/row/18"></a>`"Invoice"` == "Invoice" _[verified]_ — returned a value

**Evidence:** 18 outcomes · 18 by rows · CC 18

**Mutation:** No changes tested

<a id="/declarations/function/49734f7264657261626c65"></a>

### `private pure IsOrderable`(name: `String`): `Boolean`

Whether the runtime type for a built-in scalar implements IComparable.
Bytes stays orderless although its host wrapper could gain unrelated members.

**Rule:** cases of `name`

| case | result | shown by |
|---|---|---|
| `"Integer"` | `true` | ["orderable runtime scalars", row 1](Trulic.Compiler.Naming.TypeMappingPolicy.md#/functions/IsOrderable/verify/1/row/1) |
| `"Decimal"` | `true` | ["orderable runtime scalars", row 2](Trulic.Compiler.Naming.TypeMappingPolicy.md#/functions/IsOrderable/verify/1/row/2) |
| `"Rational"` | `true` | ["orderable runtime scalars", row 3](Trulic.Compiler.Naming.TypeMappingPolicy.md#/functions/IsOrderable/verify/1/row/3) |
| `"String"` | `true` | ["orderable runtime scalars", row 4](Trulic.Compiler.Naming.TypeMappingPolicy.md#/functions/IsOrderable/verify/1/row/4) |
| `"Boolean"` | `true` | ["orderable runtime scalars", row 5](Trulic.Compiler.Naming.TypeMappingPolicy.md#/functions/IsOrderable/verify/1/row/5) |
| `"Uuid"` | `true` | ["orderable runtime scalars", row 6](Trulic.Compiler.Naming.TypeMappingPolicy.md#/functions/IsOrderable/verify/1/row/6) |
| `"Instant"` | `true` | ["orderable runtime scalars", row 7](Trulic.Compiler.Naming.TypeMappingPolicy.md#/functions/IsOrderable/verify/1/row/7) |
| `"LocalDateTime"` | `true` | ["orderable runtime scalars", row 8](Trulic.Compiler.Naming.TypeMappingPolicy.md#/functions/IsOrderable/verify/1/row/8) |
| `"Date"` | `true` | ["orderable runtime scalars", row 9](Trulic.Compiler.Naming.TypeMappingPolicy.md#/functions/IsOrderable/verify/1/row/9) |
| `"Time"` | `true` | ["orderable runtime scalars", row 10](Trulic.Compiler.Naming.TypeMappingPolicy.md#/functions/IsOrderable/verify/1/row/10) |
| `"Duration"` | `true` | ["orderable runtime scalars", row 11](Trulic.Compiler.Naming.TypeMappingPolicy.md#/functions/IsOrderable/verify/1/row/11) |
| `_` | `false` | ["orderable runtime scalars", row 12](Trulic.Compiler.Naming.TypeMappingPolicy.md#/functions/IsOrderable/verify/1/row/12), ["orderable runtime scalars", row 13](Trulic.Compiler.Naming.TypeMappingPolicy.md#/functions/IsOrderable/verify/1/row/13), ["orderable runtime scalars", row 14](Trulic.Compiler.Naming.TypeMappingPolicy.md#/functions/IsOrderable/verify/1/row/14), ["orderable runtime scalars", row 15](Trulic.Compiler.Naming.TypeMappingPolicy.md#/functions/IsOrderable/verify/1/row/15), ["orderable runtime scalars", row 16](Trulic.Compiler.Naming.TypeMappingPolicy.md#/functions/IsOrderable/verify/1/row/16), ["orderable runtime scalars", row 17](Trulic.Compiler.Naming.TypeMappingPolicy.md#/functions/IsOrderable/verify/1/row/17), ["orderable runtime scalars", row 18](Trulic.Compiler.Naming.TypeMappingPolicy.md#/functions/IsOrderable/verify/1/row/18) |

**Verified behaviors:**

- **orderable runtime scalars** _[verified]_ — listed examples checked
  - <a id="/functions/IsOrderable/verify/1/row/1"></a>`"Integer"` == true _[verified]_ — returned `true`
  - <a id="/functions/IsOrderable/verify/1/row/2"></a>`"Decimal"` == true _[verified]_ — returned `true`
  - <a id="/functions/IsOrderable/verify/1/row/3"></a>`"Rational"` == true _[verified]_ — returned `true`
  - <a id="/functions/IsOrderable/verify/1/row/4"></a>`"String"` == true _[verified]_ — returned `true`
  - <a id="/functions/IsOrderable/verify/1/row/5"></a>`"Boolean"` == true _[verified]_ — returned `true`
  - <a id="/functions/IsOrderable/verify/1/row/6"></a>`"Uuid"` == true _[verified]_ — returned `true`
  - <a id="/functions/IsOrderable/verify/1/row/7"></a>`"Instant"` == true _[verified]_ — returned `true`
  - <a id="/functions/IsOrderable/verify/1/row/8"></a>`"LocalDateTime"` == true _[verified]_ — returned `true`
  - <a id="/functions/IsOrderable/verify/1/row/9"></a>`"Date"` == true _[verified]_ — returned `true`
  - <a id="/functions/IsOrderable/verify/1/row/10"></a>`"Time"` == true _[verified]_ — returned `true`
  - <a id="/functions/IsOrderable/verify/1/row/11"></a>`"Duration"` == true _[verified]_ — returned `true`
  - <a id="/functions/IsOrderable/verify/1/row/12"></a>`"Bytes"` == false _[verified]_ — returned `false`
  - <a id="/functions/IsOrderable/verify/1/row/13"></a>`"Locale"` == false _[verified]_ — returned `false`
  - <a id="/functions/IsOrderable/verify/1/row/14"></a>`"DayOfWeek"` == false _[verified]_ — returned `false`
  - <a id="/functions/IsOrderable/verify/1/row/15"></a>`"Zone"` == false _[verified]_ — returned `false`
  - <a id="/functions/IsOrderable/verify/1/row/16"></a>`"CalendarDuration"` == false _[verified]_ — returned `false`
  - <a id="/functions/IsOrderable/verify/1/row/17"></a>`"Collation"` == false _[verified]_ — returned `false`
  - <a id="/functions/IsOrderable/verify/1/row/18"></a>`"ExternFault"` == false _[verified]_ — returned `false`

**Evidence:** 12 outcomes · 12 by rows · CC 12

**Mutation:** 12 changes · 12 caught by examples

- `true -> false` (occurrence 1) caught by `Trulic.Compiler.Naming.TypeMappingPolicy.IsOrderable` ["orderable runtime scalars", row 1](Trulic.Compiler.Naming.TypeMappingPolicy.md#/functions/IsOrderable/verify/1/row/1)
- `true -> false` (occurrence 2) caught by `Trulic.Compiler.Naming.TypeMappingPolicy.IsOrderable` ["orderable runtime scalars", row 2](Trulic.Compiler.Naming.TypeMappingPolicy.md#/functions/IsOrderable/verify/1/row/2)
- `true -> false` (occurrence 3) caught by `Trulic.Compiler.Naming.TypeMappingPolicy.IsOrderable` ["orderable runtime scalars", row 3](Trulic.Compiler.Naming.TypeMappingPolicy.md#/functions/IsOrderable/verify/1/row/3)
- `true -> false` (occurrence 4) caught by `Trulic.Compiler.Naming.TypeMappingPolicy.IsOrderable` ["orderable runtime scalars", row 4](Trulic.Compiler.Naming.TypeMappingPolicy.md#/functions/IsOrderable/verify/1/row/4)
- `true -> false` (occurrence 5) caught by `Trulic.Compiler.Naming.TypeMappingPolicy.IsOrderable` ["orderable runtime scalars", row 5](Trulic.Compiler.Naming.TypeMappingPolicy.md#/functions/IsOrderable/verify/1/row/5)
- `true -> false` (occurrence 6) caught by `Trulic.Compiler.Naming.TypeMappingPolicy.IsOrderable` ["orderable runtime scalars", row 6](Trulic.Compiler.Naming.TypeMappingPolicy.md#/functions/IsOrderable/verify/1/row/6)
- `true -> false` (occurrence 7) caught by `Trulic.Compiler.Naming.TypeMappingPolicy.IsOrderable` ["orderable runtime scalars", row 7](Trulic.Compiler.Naming.TypeMappingPolicy.md#/functions/IsOrderable/verify/1/row/7)
- `true -> false` (occurrence 8) caught by `Trulic.Compiler.Naming.TypeMappingPolicy.IsOrderable` ["orderable runtime scalars", row 8](Trulic.Compiler.Naming.TypeMappingPolicy.md#/functions/IsOrderable/verify/1/row/8)
- `true -> false` (occurrence 9) caught by `Trulic.Compiler.Naming.TypeMappingPolicy.IsOrderable` ["orderable runtime scalars", row 9](Trulic.Compiler.Naming.TypeMappingPolicy.md#/functions/IsOrderable/verify/1/row/9)
- `true -> false` (occurrence 10) caught by `Trulic.Compiler.Naming.TypeMappingPolicy.IsOrderable` ["orderable runtime scalars", row 10](Trulic.Compiler.Naming.TypeMappingPolicy.md#/functions/IsOrderable/verify/1/row/10)
- `true -> false` (occurrence 11) caught by `Trulic.Compiler.Naming.TypeMappingPolicy.IsOrderable` ["orderable runtime scalars", row 11](Trulic.Compiler.Naming.TypeMappingPolicy.md#/functions/IsOrderable/verify/1/row/11)
- `false -> true` (occurrence 1) caught by `Trulic.Compiler.Naming.TypeMappingPolicy.IsOrderable` ["orderable runtime scalars", row 12](Trulic.Compiler.Naming.TypeMappingPolicy.md#/functions/IsOrderable/verify/1/row/12), `Trulic.Compiler.Naming.TypeMappingPolicy.IsOrderable` ["orderable runtime scalars", row 13](Trulic.Compiler.Naming.TypeMappingPolicy.md#/functions/IsOrderable/verify/1/row/13), `Trulic.Compiler.Naming.TypeMappingPolicy.IsOrderable` ["orderable runtime scalars", row 14](Trulic.Compiler.Naming.TypeMappingPolicy.md#/functions/IsOrderable/verify/1/row/14), `Trulic.Compiler.Naming.TypeMappingPolicy.IsOrderable` ["orderable runtime scalars", row 15](Trulic.Compiler.Naming.TypeMappingPolicy.md#/functions/IsOrderable/verify/1/row/15), `Trulic.Compiler.Naming.TypeMappingPolicy.IsOrderable` ["orderable runtime scalars", row 16](Trulic.Compiler.Naming.TypeMappingPolicy.md#/functions/IsOrderable/verify/1/row/16), `Trulic.Compiler.Naming.TypeMappingPolicy.IsOrderable` ["orderable runtime scalars", row 17](Trulic.Compiler.Naming.TypeMappingPolicy.md#/functions/IsOrderable/verify/1/row/17), `Trulic.Compiler.Naming.TypeMappingPolicy.IsOrderable` ["orderable runtime scalars", row 18](Trulic.Compiler.Naming.TypeMappingPolicy.md#/functions/IsOrderable/verify/1/row/18)

<a id="/declarations/function/4e656564734669656c64436f6e766572746572"></a>

### `private pure NeedsFieldConverter`(name: `String`, opaque: `Boolean`): `Boolean`

Field types that need Trulic wire handling, exact numeric validation, or
the boundary text rule of a time scalar (IsTimeScalar).

**Rule:** cases of `name`

| case | result | shown by |
|---|---|---|
| `"Set"` | `true` | ["wire forms", row 16](Trulic.Compiler.Naming.TypeMappingPolicy.md#/functions/NeedsFieldConverter/verify/1/row/16), ["wire forms", row 9](Trulic.Compiler.Naming.TypeMappingPolicy.md#/functions/NeedsFieldConverter/verify/1/row/9) |
| `"Map"` | `true` | ["wire forms", row 1](Trulic.Compiler.Naming.TypeMappingPolicy.md#/functions/NeedsFieldConverter/verify/1/row/1), ["wire forms", row 13](Trulic.Compiler.Naming.TypeMappingPolicy.md#/functions/NeedsFieldConverter/verify/1/row/13) |
| `"Rational"` | `true` | ["wire forms", row 14](Trulic.Compiler.Naming.TypeMappingPolicy.md#/functions/NeedsFieldConverter/verify/1/row/14), ["wire forms", row 2](Trulic.Compiler.Naming.TypeMappingPolicy.md#/functions/NeedsFieldConverter/verify/1/row/2) |
| `"Decimal"` | `true` | ["wire forms", row 15](Trulic.Compiler.Naming.TypeMappingPolicy.md#/functions/NeedsFieldConverter/verify/1/row/15), ["wire forms", row 3](Trulic.Compiler.Naming.TypeMappingPolicy.md#/functions/NeedsFieldConverter/verify/1/row/3) |
| `_` | `opaque \|\| IsTimeScalar(name)` | ["wire forms", row 10](Trulic.Compiler.Naming.TypeMappingPolicy.md#/functions/NeedsFieldConverter/verify/1/row/10), ["wire forms", row 11](Trulic.Compiler.Naming.TypeMappingPolicy.md#/functions/NeedsFieldConverter/verify/1/row/11), ["wire forms", row 12](Trulic.Compiler.Naming.TypeMappingPolicy.md#/functions/NeedsFieldConverter/verify/1/row/12), ["wire forms", row 17](Trulic.Compiler.Naming.TypeMappingPolicy.md#/functions/NeedsFieldConverter/verify/1/row/17), ["wire forms", row 18](Trulic.Compiler.Naming.TypeMappingPolicy.md#/functions/NeedsFieldConverter/verify/1/row/18), ["wire forms", row 19](Trulic.Compiler.Naming.TypeMappingPolicy.md#/functions/NeedsFieldConverter/verify/1/row/19), ["wire forms", row 4](Trulic.Compiler.Naming.TypeMappingPolicy.md#/functions/NeedsFieldConverter/verify/1/row/4), ["wire forms", row 5](Trulic.Compiler.Naming.TypeMappingPolicy.md#/functions/NeedsFieldConverter/verify/1/row/5), ["wire forms", row 6](Trulic.Compiler.Naming.TypeMappingPolicy.md#/functions/NeedsFieldConverter/verify/1/row/6), ["wire forms", row 7](Trulic.Compiler.Naming.TypeMappingPolicy.md#/functions/NeedsFieldConverter/verify/1/row/7), ["wire forms", row 8](Trulic.Compiler.Naming.TypeMappingPolicy.md#/functions/NeedsFieldConverter/verify/1/row/8) |

**Calls:** [Trulic.Compiler.Naming.TypeMappingPolicy.IsTimeScalar](Trulic.Compiler.Naming.TypeMappingPolicy.md#/declarations/function/497354696d655363616c6172)

**Verified behaviors:**

- **wire forms** _[verified]_ — listed examples checked
  - <a id="/functions/NeedsFieldConverter/verify/1/row/1"></a>`("Map", false)` == true _[verified]_ — returned `true`
  - <a id="/functions/NeedsFieldConverter/verify/1/row/2"></a>`("Rational", false)` == true _[verified]_ — returned `true`
  - <a id="/functions/NeedsFieldConverter/verify/1/row/3"></a>`("Decimal", false)` == true _[verified]_ — returned `true`
  - <a id="/functions/NeedsFieldConverter/verify/1/row/4"></a>`("Instant", false)` == true _[verified]_ — returned `true`
  - <a id="/functions/NeedsFieldConverter/verify/1/row/5"></a>`("LocalDateTime", false)` == true _[verified]_ — returned `true`
  - <a id="/functions/NeedsFieldConverter/verify/1/row/6"></a>`("Duration", false)` == true _[verified]_ — returned `true`
  - <a id="/functions/NeedsFieldConverter/verify/1/row/7"></a>`("Date", false)` == true _[verified]_ — returned `true`
  - <a id="/functions/NeedsFieldConverter/verify/1/row/8"></a>`("Time", false)` == true _[verified]_ — returned `true`
  - <a id="/functions/NeedsFieldConverter/verify/1/row/9"></a>`("Set", false)` == true _[verified]_ — returned `true`
  - <a id="/functions/NeedsFieldConverter/verify/1/row/10"></a>`("List", false)` == false _[verified]_ — returned a value
  - <a id="/functions/NeedsFieldConverter/verify/1/row/11"></a>`("String", false)` == false _[verified]_ — returned a value
  - <a id="/functions/NeedsFieldConverter/verify/1/row/12"></a>`("T", false)` == false _[verified]_ — returned a value
  - <a id="/functions/NeedsFieldConverter/verify/1/row/13"></a>`("Map", true)` == true _[verified]_ — returned `true`
  - <a id="/functions/NeedsFieldConverter/verify/1/row/14"></a>`("Rational", true)` == true _[verified]_ — returned `true`
  - <a id="/functions/NeedsFieldConverter/verify/1/row/15"></a>`("Decimal", true)` == true _[verified]_ — returned `true`
  - <a id="/functions/NeedsFieldConverter/verify/1/row/16"></a>`("Set", true)` == true _[verified]_ — returned `true`
  - <a id="/functions/NeedsFieldConverter/verify/1/row/17"></a>`("List", true)` == true _[verified]_ — returned `true`
  - <a id="/functions/NeedsFieldConverter/verify/1/row/18"></a>`("String", true)` == true _[verified]_ — returned `true`
  - <a id="/functions/NeedsFieldConverter/verify/1/row/19"></a>`("T", true)` == true _[verified]_ — returned `true`

**Evidence:** 5 outcomes · 5 by rows · CC 5

**Mutation:** 5 changes · 5 caught by examples

- `true -> false` (occurrence 1) caught by `Trulic.Compiler.Naming.TypeMappingPolicy.NeedsFieldConverter` ["wire forms", row 16](Trulic.Compiler.Naming.TypeMappingPolicy.md#/functions/NeedsFieldConverter/verify/1/row/16), `Trulic.Compiler.Naming.TypeMappingPolicy.NeedsFieldConverter` ["wire forms", row 9](Trulic.Compiler.Naming.TypeMappingPolicy.md#/functions/NeedsFieldConverter/verify/1/row/9)
- `true -> false` (occurrence 2) caught by `Trulic.Compiler.Naming.TypeMappingPolicy.NeedsFieldConverter` ["wire forms", row 1](Trulic.Compiler.Naming.TypeMappingPolicy.md#/functions/NeedsFieldConverter/verify/1/row/1), `Trulic.Compiler.Naming.TypeMappingPolicy.NeedsFieldConverter` ["wire forms", row 13](Trulic.Compiler.Naming.TypeMappingPolicy.md#/functions/NeedsFieldConverter/verify/1/row/13)
- `true -> false` (occurrence 3) caught by `Trulic.Compiler.Naming.TypeMappingPolicy.NeedsFieldConverter` ["wire forms", row 14](Trulic.Compiler.Naming.TypeMappingPolicy.md#/functions/NeedsFieldConverter/verify/1/row/14), `Trulic.Compiler.Naming.TypeMappingPolicy.NeedsFieldConverter` ["wire forms", row 2](Trulic.Compiler.Naming.TypeMappingPolicy.md#/functions/NeedsFieldConverter/verify/1/row/2)
- `true -> false` (occurrence 4) caught by `Trulic.Compiler.Naming.TypeMappingPolicy.NeedsFieldConverter` ["wire forms", row 15](Trulic.Compiler.Naming.TypeMappingPolicy.md#/functions/NeedsFieldConverter/verify/1/row/15), `Trulic.Compiler.Naming.TypeMappingPolicy.NeedsFieldConverter` ["wire forms", row 3](Trulic.Compiler.Naming.TypeMappingPolicy.md#/functions/NeedsFieldConverter/verify/1/row/3)
- `|| -> &&` (occurrence 1) caught by `Trulic.Compiler.Naming.TypeMappingPolicy.NeedsFieldConverter` ["wire forms", row 17](Trulic.Compiler.Naming.TypeMappingPolicy.md#/functions/NeedsFieldConverter/verify/1/row/17), `Trulic.Compiler.Naming.TypeMappingPolicy.NeedsFieldConverter` ["wire forms", row 18](Trulic.Compiler.Naming.TypeMappingPolicy.md#/functions/NeedsFieldConverter/verify/1/row/18), `Trulic.Compiler.Naming.TypeMappingPolicy.NeedsFieldConverter` ["wire forms", row 19](Trulic.Compiler.Naming.TypeMappingPolicy.md#/functions/NeedsFieldConverter/verify/1/row/19), `Trulic.Compiler.Naming.TypeMappingPolicy.NeedsFieldConverter` ["wire forms", row 4](Trulic.Compiler.Naming.TypeMappingPolicy.md#/functions/NeedsFieldConverter/verify/1/row/4), `Trulic.Compiler.Naming.TypeMappingPolicy.NeedsFieldConverter` ["wire forms", row 5](Trulic.Compiler.Naming.TypeMappingPolicy.md#/functions/NeedsFieldConverter/verify/1/row/5), `Trulic.Compiler.Naming.TypeMappingPolicy.NeedsFieldConverter` ["wire forms", row 6](Trulic.Compiler.Naming.TypeMappingPolicy.md#/functions/NeedsFieldConverter/verify/1/row/6), `Trulic.Compiler.Naming.TypeMappingPolicy.NeedsFieldConverter` ["wire forms", row 7](Trulic.Compiler.Naming.TypeMappingPolicy.md#/functions/NeedsFieldConverter/verify/1/row/7), `Trulic.Compiler.Naming.TypeMappingPolicy.NeedsFieldConverter` ["wire forms", row 8](Trulic.Compiler.Naming.TypeMappingPolicy.md#/functions/NeedsFieldConverter/verify/1/row/8)

<a id="/declarations/function/4e65656473426f756e646172794669656c64436f6e766572746572"></a>

### `private pure NeedsBoundaryFieldConverter`(name: `String`, genericCase: `Boolean`): `Boolean`

Fields whose wire form needs the boundary parser in a shape or entity,
or in a generic union case.

**Rule:** cases of `name`

| case | result | shown by |
|---|---|---|
| `"Option"` | `true` | ["host fields", row 1](Trulic.Compiler.Naming.TypeMappingPolicy.md#/functions/NeedsBoundaryFieldConverter/verify/1/row/1), ["host fields", row 10](Trulic.Compiler.Naming.TypeMappingPolicy.md#/functions/NeedsBoundaryFieldConverter/verify/1/row/10) |
| `"Set"` | `true` | ["host fields", row 11](Trulic.Compiler.Naming.TypeMappingPolicy.md#/functions/NeedsBoundaryFieldConverter/verify/1/row/11), ["host fields", row 2](Trulic.Compiler.Naming.TypeMappingPolicy.md#/functions/NeedsBoundaryFieldConverter/verify/1/row/2) |
| `"List"` | `true` | ["host fields", row 12](Trulic.Compiler.Naming.TypeMappingPolicy.md#/functions/NeedsBoundaryFieldConverter/verify/1/row/12), ["host fields", row 3](Trulic.Compiler.Naming.TypeMappingPolicy.md#/functions/NeedsBoundaryFieldConverter/verify/1/row/3) |
| `"Map"` | `genericCase` | ["host fields", row 13](Trulic.Compiler.Naming.TypeMappingPolicy.md#/functions/NeedsBoundaryFieldConverter/verify/1/row/13), ["host fields", row 8](Trulic.Compiler.Naming.TypeMappingPolicy.md#/functions/NeedsBoundaryFieldConverter/verify/1/row/8) |
| `"String"` | `!genericCase` | ["host fields", row 14](Trulic.Compiler.Naming.TypeMappingPolicy.md#/functions/NeedsBoundaryFieldConverter/verify/1/row/14), ["host fields", row 4](Trulic.Compiler.Naming.TypeMappingPolicy.md#/functions/NeedsBoundaryFieldConverter/verify/1/row/4) |
| `"Integer"` | `!genericCase` | ["host fields", row 15](Trulic.Compiler.Naming.TypeMappingPolicy.md#/functions/NeedsBoundaryFieldConverter/verify/1/row/15), ["host fields", row 5](Trulic.Compiler.Naming.TypeMappingPolicy.md#/functions/NeedsBoundaryFieldConverter/verify/1/row/5) |
| `"Boolean"` | `!genericCase` | ["host fields", row 16](Trulic.Compiler.Naming.TypeMappingPolicy.md#/functions/NeedsBoundaryFieldConverter/verify/1/row/16), ["host fields", row 6](Trulic.Compiler.Naming.TypeMappingPolicy.md#/functions/NeedsBoundaryFieldConverter/verify/1/row/6) |
| `"Uuid"` | `!genericCase` | ["host fields", row 17](Trulic.Compiler.Naming.TypeMappingPolicy.md#/functions/NeedsBoundaryFieldConverter/verify/1/row/17), ["host fields", row 7](Trulic.Compiler.Naming.TypeMappingPolicy.md#/functions/NeedsBoundaryFieldConverter/verify/1/row/7) |
| `_` | `false` | ["host fields", row 18](Trulic.Compiler.Naming.TypeMappingPolicy.md#/functions/NeedsBoundaryFieldConverter/verify/1/row/18), ["host fields", row 9](Trulic.Compiler.Naming.TypeMappingPolicy.md#/functions/NeedsBoundaryFieldConverter/verify/1/row/9) |

**Verified behaviors:**

- **host fields** _[verified]_ — listed examples checked
  - <a id="/functions/NeedsBoundaryFieldConverter/verify/1/row/1"></a>`("Option", false)` == true _[verified]_ — returned `true`
  - <a id="/functions/NeedsBoundaryFieldConverter/verify/1/row/2"></a>`("Set", false)` == true _[verified]_ — returned `true`
  - <a id="/functions/NeedsBoundaryFieldConverter/verify/1/row/3"></a>`("List", false)` == true _[verified]_ — returned `true`
  - <a id="/functions/NeedsBoundaryFieldConverter/verify/1/row/4"></a>`("String", false)` == true _[verified]_ — returned `true`
  - <a id="/functions/NeedsBoundaryFieldConverter/verify/1/row/5"></a>`("Integer", false)` == true _[verified]_ — returned `true`
  - <a id="/functions/NeedsBoundaryFieldConverter/verify/1/row/6"></a>`("Boolean", false)` == true _[verified]_ — returned `true`
  - <a id="/functions/NeedsBoundaryFieldConverter/verify/1/row/7"></a>`("Uuid", false)` == true _[verified]_ — returned `true`
  - <a id="/functions/NeedsBoundaryFieldConverter/verify/1/row/8"></a>`("Map", false)` == false _[verified]_ — returned `false`
  - <a id="/functions/NeedsBoundaryFieldConverter/verify/1/row/9"></a>`("Zone", false)` == false _[verified]_ — returned `false`
  - <a id="/functions/NeedsBoundaryFieldConverter/verify/1/row/10"></a>`("Option", true)` == true _[verified]_ — returned `true`
  - <a id="/functions/NeedsBoundaryFieldConverter/verify/1/row/11"></a>`("Set", true)` == true _[verified]_ — returned `true`
  - <a id="/functions/NeedsBoundaryFieldConverter/verify/1/row/12"></a>`("List", true)` == true _[verified]_ — returned `true`
  - <a id="/functions/NeedsBoundaryFieldConverter/verify/1/row/13"></a>`("Map", true)` == true _[verified]_ — returned `true`
  - <a id="/functions/NeedsBoundaryFieldConverter/verify/1/row/14"></a>`("String", true)` == false _[verified]_ — returned `false`
  - <a id="/functions/NeedsBoundaryFieldConverter/verify/1/row/15"></a>`("Integer", true)` == false _[verified]_ — returned `false`
  - <a id="/functions/NeedsBoundaryFieldConverter/verify/1/row/16"></a>`("Boolean", true)` == false _[verified]_ — returned `false`
  - <a id="/functions/NeedsBoundaryFieldConverter/verify/1/row/17"></a>`("Uuid", true)` == false _[verified]_ — returned `false`
  - <a id="/functions/NeedsBoundaryFieldConverter/verify/1/row/18"></a>`("Zone", true)` == false _[verified]_ — returned `false`

**Evidence:** 9 outcomes · 9 by rows · CC 9

**Mutation:** 8 changes · 8 caught by examples

- `true -> false` (occurrence 1) caught by `Trulic.Compiler.Naming.TypeMappingPolicy.NeedsBoundaryFieldConverter` ["host fields", row 1](Trulic.Compiler.Naming.TypeMappingPolicy.md#/functions/NeedsBoundaryFieldConverter/verify/1/row/1), `Trulic.Compiler.Naming.TypeMappingPolicy.NeedsBoundaryFieldConverter` ["host fields", row 10](Trulic.Compiler.Naming.TypeMappingPolicy.md#/functions/NeedsBoundaryFieldConverter/verify/1/row/10)
- `true -> false` (occurrence 2) caught by `Trulic.Compiler.Naming.TypeMappingPolicy.NeedsBoundaryFieldConverter` ["host fields", row 11](Trulic.Compiler.Naming.TypeMappingPolicy.md#/functions/NeedsBoundaryFieldConverter/verify/1/row/11), `Trulic.Compiler.Naming.TypeMappingPolicy.NeedsBoundaryFieldConverter` ["host fields", row 2](Trulic.Compiler.Naming.TypeMappingPolicy.md#/functions/NeedsBoundaryFieldConverter/verify/1/row/2)
- `true -> false` (occurrence 3) caught by `Trulic.Compiler.Naming.TypeMappingPolicy.NeedsBoundaryFieldConverter` ["host fields", row 12](Trulic.Compiler.Naming.TypeMappingPolicy.md#/functions/NeedsBoundaryFieldConverter/verify/1/row/12), `Trulic.Compiler.Naming.TypeMappingPolicy.NeedsBoundaryFieldConverter` ["host fields", row 3](Trulic.Compiler.Naming.TypeMappingPolicy.md#/functions/NeedsBoundaryFieldConverter/verify/1/row/3)
- `!genericCase -> genericCase` (occurrence 1) caught by `Trulic.Compiler.Naming.TypeMappingPolicy.NeedsBoundaryFieldConverter` ["host fields", row 14](Trulic.Compiler.Naming.TypeMappingPolicy.md#/functions/NeedsBoundaryFieldConverter/verify/1/row/14), `Trulic.Compiler.Naming.TypeMappingPolicy.NeedsBoundaryFieldConverter` ["host fields", row 4](Trulic.Compiler.Naming.TypeMappingPolicy.md#/functions/NeedsBoundaryFieldConverter/verify/1/row/4)
- `!genericCase -> genericCase` (occurrence 2) caught by `Trulic.Compiler.Naming.TypeMappingPolicy.NeedsBoundaryFieldConverter` ["host fields", row 15](Trulic.Compiler.Naming.TypeMappingPolicy.md#/functions/NeedsBoundaryFieldConverter/verify/1/row/15), `Trulic.Compiler.Naming.TypeMappingPolicy.NeedsBoundaryFieldConverter` ["host fields", row 5](Trulic.Compiler.Naming.TypeMappingPolicy.md#/functions/NeedsBoundaryFieldConverter/verify/1/row/5)
- `!genericCase -> genericCase` (occurrence 3) caught by `Trulic.Compiler.Naming.TypeMappingPolicy.NeedsBoundaryFieldConverter` ["host fields", row 16](Trulic.Compiler.Naming.TypeMappingPolicy.md#/functions/NeedsBoundaryFieldConverter/verify/1/row/16), `Trulic.Compiler.Naming.TypeMappingPolicy.NeedsBoundaryFieldConverter` ["host fields", row 6](Trulic.Compiler.Naming.TypeMappingPolicy.md#/functions/NeedsBoundaryFieldConverter/verify/1/row/6)
- `!genericCase -> genericCase` (occurrence 4) caught by `Trulic.Compiler.Naming.TypeMappingPolicy.NeedsBoundaryFieldConverter` ["host fields", row 17](Trulic.Compiler.Naming.TypeMappingPolicy.md#/functions/NeedsBoundaryFieldConverter/verify/1/row/17), `Trulic.Compiler.Naming.TypeMappingPolicy.NeedsBoundaryFieldConverter` ["host fields", row 7](Trulic.Compiler.Naming.TypeMappingPolicy.md#/functions/NeedsBoundaryFieldConverter/verify/1/row/7)
- `false -> true` (occurrence 1) caught by `Trulic.Compiler.Naming.TypeMappingPolicy.NeedsBoundaryFieldConverter` ["host fields", row 18](Trulic.Compiler.Naming.TypeMappingPolicy.md#/functions/NeedsBoundaryFieldConverter/verify/1/row/18), `Trulic.Compiler.Naming.TypeMappingPolicy.NeedsBoundaryFieldConverter` ["host fields", row 9](Trulic.Compiler.Naming.TypeMappingPolicy.md#/functions/NeedsBoundaryFieldConverter/verify/1/row/9)

<a id="/declarations/function/497354696d655363616c6172"></a>

### `private pure IsTimeScalar`(name: `String`): `Boolean`

The time scalars, whose boundary text rule (an Instant only with an
offset, a LocalDateTime only without one, an ISO 8601 Duration) the
host's own JSON converter does not follow.

**Rule:** cases of `name`

| case | result | shown by |
|---|---|---|
| `"Instant"` | `true` | ["time scalars", row 1](Trulic.Compiler.Naming.TypeMappingPolicy.md#/functions/IsTimeScalar/verify/1/row/1), ["wire forms", row 4](Trulic.Compiler.Naming.TypeMappingPolicy.md#/functions/NeedsFieldConverter/verify/1/row/4) |
| `"LocalDateTime"` | `true` | ["time scalars", row 2](Trulic.Compiler.Naming.TypeMappingPolicy.md#/functions/IsTimeScalar/verify/1/row/2), ["wire forms", row 5](Trulic.Compiler.Naming.TypeMappingPolicy.md#/functions/NeedsFieldConverter/verify/1/row/5) |
| `"Duration"` | `true` | ["time scalars", row 3](Trulic.Compiler.Naming.TypeMappingPolicy.md#/functions/IsTimeScalar/verify/1/row/3), ["wire forms", row 6](Trulic.Compiler.Naming.TypeMappingPolicy.md#/functions/NeedsFieldConverter/verify/1/row/6) |
| `"Date"` | `true` | ["time scalars", row 4](Trulic.Compiler.Naming.TypeMappingPolicy.md#/functions/IsTimeScalar/verify/1/row/4), ["wire forms", row 7](Trulic.Compiler.Naming.TypeMappingPolicy.md#/functions/NeedsFieldConverter/verify/1/row/7) |
| `"Time"` | `true` | ["time scalars", row 5](Trulic.Compiler.Naming.TypeMappingPolicy.md#/functions/IsTimeScalar/verify/1/row/5), ["wire forms", row 8](Trulic.Compiler.Naming.TypeMappingPolicy.md#/functions/NeedsFieldConverter/verify/1/row/8) |
| `_` | `false` | ["time scalars", row 6](Trulic.Compiler.Naming.TypeMappingPolicy.md#/functions/IsTimeScalar/verify/1/row/6), ["time scalars", row 7](Trulic.Compiler.Naming.TypeMappingPolicy.md#/functions/IsTimeScalar/verify/1/row/7), ["time scalars", row 8](Trulic.Compiler.Naming.TypeMappingPolicy.md#/functions/IsTimeScalar/verify/1/row/8), ["wire forms", row 10](Trulic.Compiler.Naming.TypeMappingPolicy.md#/functions/NeedsFieldConverter/verify/1/row/10), ["wire forms", row 11](Trulic.Compiler.Naming.TypeMappingPolicy.md#/functions/NeedsFieldConverter/verify/1/row/11), ["wire forms", row 12](Trulic.Compiler.Naming.TypeMappingPolicy.md#/functions/NeedsFieldConverter/verify/1/row/12) |

**Called by Trulic functions:** [Trulic.Compiler.Naming.TypeMappingPolicy.NeedsFieldConverter](Trulic.Compiler.Naming.TypeMappingPolicy.md#/declarations/function/4e656564734669656c64436f6e766572746572)

**Verified behaviors:**

- **time scalars** _[verified]_ — listed examples checked
  - <a id="/functions/IsTimeScalar/verify/1/row/1"></a>`"Instant"` == true _[verified]_ — returned `true`
  - <a id="/functions/IsTimeScalar/verify/1/row/2"></a>`"LocalDateTime"` == true _[verified]_ — returned `true`
  - <a id="/functions/IsTimeScalar/verify/1/row/3"></a>`"Duration"` == true _[verified]_ — returned `true`
  - <a id="/functions/IsTimeScalar/verify/1/row/4"></a>`"Date"` == true _[verified]_ — returned `true`
  - <a id="/functions/IsTimeScalar/verify/1/row/5"></a>`"Time"` == true _[verified]_ — returned `true`
  - <a id="/functions/IsTimeScalar/verify/1/row/6"></a>`"CalendarDuration"` == false _[verified]_ — returned `false`
  - <a id="/functions/IsTimeScalar/verify/1/row/7"></a>`"Zone"` == false _[verified]_ — returned `false`
  - <a id="/functions/IsTimeScalar/verify/1/row/8"></a>`"String"` == false _[verified]_ — returned `false`

**Evidence:** 6 outcomes · 6 by rows · CC 6

**Mutation:** 6 changes · 6 caught by examples

- `true -> false` (occurrence 1) caught by `Trulic.Compiler.Naming.TypeMappingPolicy.IsTimeScalar` ["time scalars", row 1](Trulic.Compiler.Naming.TypeMappingPolicy.md#/functions/IsTimeScalar/verify/1/row/1), `Trulic.Compiler.Naming.TypeMappingPolicy.NeedsFieldConverter` ["wire forms", row 4](Trulic.Compiler.Naming.TypeMappingPolicy.md#/functions/NeedsFieldConverter/verify/1/row/4)
- `true -> false` (occurrence 2) caught by `Trulic.Compiler.Naming.TypeMappingPolicy.IsTimeScalar` ["time scalars", row 2](Trulic.Compiler.Naming.TypeMappingPolicy.md#/functions/IsTimeScalar/verify/1/row/2), `Trulic.Compiler.Naming.TypeMappingPolicy.NeedsFieldConverter` ["wire forms", row 5](Trulic.Compiler.Naming.TypeMappingPolicy.md#/functions/NeedsFieldConverter/verify/1/row/5)
- `true -> false` (occurrence 3) caught by `Trulic.Compiler.Naming.TypeMappingPolicy.IsTimeScalar` ["time scalars", row 3](Trulic.Compiler.Naming.TypeMappingPolicy.md#/functions/IsTimeScalar/verify/1/row/3), `Trulic.Compiler.Naming.TypeMappingPolicy.NeedsFieldConverter` ["wire forms", row 6](Trulic.Compiler.Naming.TypeMappingPolicy.md#/functions/NeedsFieldConverter/verify/1/row/6)
- `true -> false` (occurrence 4) caught by `Trulic.Compiler.Naming.TypeMappingPolicy.IsTimeScalar` ["time scalars", row 4](Trulic.Compiler.Naming.TypeMappingPolicy.md#/functions/IsTimeScalar/verify/1/row/4), `Trulic.Compiler.Naming.TypeMappingPolicy.NeedsFieldConverter` ["wire forms", row 7](Trulic.Compiler.Naming.TypeMappingPolicy.md#/functions/NeedsFieldConverter/verify/1/row/7)
- `true -> false` (occurrence 5) caught by `Trulic.Compiler.Naming.TypeMappingPolicy.IsTimeScalar` ["time scalars", row 5](Trulic.Compiler.Naming.TypeMappingPolicy.md#/functions/IsTimeScalar/verify/1/row/5), `Trulic.Compiler.Naming.TypeMappingPolicy.NeedsFieldConverter` ["wire forms", row 8](Trulic.Compiler.Naming.TypeMappingPolicy.md#/functions/NeedsFieldConverter/verify/1/row/8)
- `false -> true` (occurrence 1) caught by `Trulic.Compiler.Naming.TypeMappingPolicy.IsTimeScalar` ["time scalars", row 6](Trulic.Compiler.Naming.TypeMappingPolicy.md#/functions/IsTimeScalar/verify/1/row/6), `Trulic.Compiler.Naming.TypeMappingPolicy.IsTimeScalar` ["time scalars", row 7](Trulic.Compiler.Naming.TypeMappingPolicy.md#/functions/IsTimeScalar/verify/1/row/7), `Trulic.Compiler.Naming.TypeMappingPolicy.IsTimeScalar` ["time scalars", row 8](Trulic.Compiler.Naming.TypeMappingPolicy.md#/functions/IsTimeScalar/verify/1/row/8), `Trulic.Compiler.Naming.TypeMappingPolicy.NeedsFieldConverter` ["wire forms", row 10](Trulic.Compiler.Naming.TypeMappingPolicy.md#/functions/NeedsFieldConverter/verify/1/row/10), `Trulic.Compiler.Naming.TypeMappingPolicy.NeedsFieldConverter` ["wire forms", row 11](Trulic.Compiler.Naming.TypeMappingPolicy.md#/functions/NeedsFieldConverter/verify/1/row/11), `Trulic.Compiler.Naming.TypeMappingPolicy.NeedsFieldConverter` ["wire forms", row 12](Trulic.Compiler.Naming.TypeMappingPolicy.md#/functions/NeedsFieldConverter/verify/1/row/12)

## Verification work

- `Trulic.Compiler.Naming.TypeMappingPolicy.CsType` arguments · routine check · reached the input budget. Distinct inputs 10 of 10, checked 10, excluded 0, lost 0. Evaluator calls 10. Evaluator only. Sources Example 9, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Compiler.Naming.TypeMappingPolicy.IsOrderable` arguments · routine check · reached the input budget. Distinct inputs 10 of 10, checked 10, excluded 0, lost 0. Evaluator calls 10. Evaluator only. Sources Example 9, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Compiler.Naming.TypeMappingPolicy.NeedsFieldConverter` arguments · routine check · reached the input budget. Distinct inputs 10 of 10, checked 10, excluded 0, lost 0. Evaluator calls 10. Evaluator only. Sources Example 9, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Compiler.Naming.TypeMappingPolicy.NeedsBoundaryFieldConverter` arguments · routine check · reached the input budget. Distinct inputs 10 of 10, checked 10, excluded 0, lost 0. Evaluator calls 10. Evaluator only. Sources Example 9, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Compiler.Naming.TypeMappingPolicy.IsTimeScalar` arguments · routine check · reached the input budget. Distinct inputs 10 of 10, checked 10, excluded 0, lost 0. Evaluator calls 10. Evaluator only. Sources Example 8, Trace 1, Boundary 1, Draw 1. Independent draws 1. Generator 5, seed 42.
- Exploration · questions 5, failures 0, unresolved 5.
- Inputs from the budget 50. Evaluator calls 50, emitted calls 0, reused observations 0.
- Engine agreements 0, shared defects 0, disagreements 0. Lost inputs 0.

Exploration does not prove a claim. Counts exclude fresh confirmation, reduction and draft comparisons. One input can have several sources.

<a id="/evidence"></a>

## Module evidence

**Evidence:** 50 outcomes · 50 by rows · CC 50

**Mutation:** 31 changes · 31 caught by examples

## Trust

No trust entries.

