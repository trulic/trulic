# Module: Trulic.Verification.SmtEncodingPolicy

[Source file](../../src/Trulic.Verification/SmtEncodingPolicy.trulic)

_Project: `src/Trulic.Verification`_

## Rationale

> The #268 proof-encoding contract: which SMT sort family each Trulic
> type name is discharged under. Integer widths share the unbounded Int
> sort; Decimal and Rational encode as Real; List encodes as a sequence, so length and slicing carry
> (#729, ADR-0028); everything else — strings, shapes, traits, maps — is
> a per-name uninterpreted sort. Alongside it, the #367 equality
> contract: which declared equality (§3.7.5) the encoder expands at an
> `==` site, so an entity compares by its identity projection and a
> position the encoder cannot express refuses instead of discharging.
> A wider sort is not a wider equality: a sequence has a structural `=`
> in Z3 and still answers Inexpressible below.
> The encoder calls the functions generated from this module; widening
> the mapping (datatype encodings for unions, an element-typed sequence)
> means changing this file.

## Scenarios

- Sort classification · `SortFamily` · verified
- The timeline names count, so they reach the Int sort · `SortFamily` · verified
- Calendar, zone and datetime work is not linear, so it refuses · `SortFamily` · verified
- Declared equality by declaration kind · `EqualityEncodingFor` · verified
- A declared name never reaches the built-in scalar table · `EqualityEncodingFor` · verified
- Opaque scalars compare by value · `UndeclaredEquality` · verified
- Numeric and boolean names reach a primitive sort · `UndeclaredEquality` · verified
- Containers, envelopes, unions and type parameters refuse · `UndeclaredEquality` · verified
- Primitive sorts compare by value · `PrimitiveEquality` · verified
- An integer slot records its obligation only against a whole number · `CanCarrySlotObligation` · verified
- Every other slot family carries no width obligation to lose · `CanCarrySlotObligation` · verified
- A missing expression case is the encoder's · `RefusalOwnershipOf` · verified
- A missing collection or string encoding is the encoder's · `RefusalOwnershipOf` · verified
- The language intends an answer a wider encoder would make wrong · `RefusalOwnershipOf` · verified
- representation bounds · `HasDecimalDomain` · verified
- size projection ownership · `SizeHasHostWidth` · verified
- the unit and origin · `TimelineOf` · verified
- time arithmetic · `IsTimeline` · verified

**Evidence in this build** · source `1fbf63ef6660`

- **Build:** passed
- **Examples:** 99 passed ([SortFamily](Trulic.Verification.SmtEncodingPolicy.md#/declarations/function/536f727446616d696c79) 17, [EqualityEncodingFor](Trulic.Verification.SmtEncodingPolicy.md#/declarations/function/457175616c697479456e636f64696e67466f72) 7, [UndeclaredEquality](Trulic.Verification.SmtEncodingPolicy.md#/declarations/function/556e6465636c61726564457175616c697479) 21, [PrimitiveEquality](Trulic.Verification.SmtEncodingPolicy.md#/declarations/function/5072696d6974697665457175616c697479) 5, [CanCarrySlotObligation](Trulic.Verification.SmtEncodingPolicy.md#/declarations/function/43616e4361727279536c6f744f626c69676174696f6e) 10, [RefusalOwnershipOf](Trulic.Verification.SmtEncodingPolicy.md#/declarations/function/5265667573616c4f776e6572736869704f66) 15, [HasDecimalDomain](Trulic.Verification.SmtEncodingPolicy.md#/declarations/function/486173446563696d616c446f6d61696e) 3, [SizeHasHostWidth](Trulic.Verification.SmtEncodingPolicy.md#/declarations/function/53697a65486173486f73745769647468) 8, [TimelineOf](Trulic.Verification.SmtEncodingPolicy.md#/declarations/function/54696d656c696e654f66) 7, [IsTimeline](Trulic.Verification.SmtEncodingPolicy.md#/declarations/function/497354696d656c696e65) 6)
- **Claims about all inputs:** none
- **Outcomes:** 55 of 55 with passing evidence (55 by examples: [SortFamily](Trulic.Verification.SmtEncodingPolicy.md#/declarations/function/536f727446616d696c79) 8, [EqualityEncodingFor](Trulic.Verification.SmtEncodingPolicy.md#/declarations/function/457175616c697479456e636f64696e67466f72) 6, [UndeclaredEquality](Trulic.Verification.SmtEncodingPolicy.md#/declarations/function/556e6465636c61726564457175616c697479) 11, [PrimitiveEquality](Trulic.Verification.SmtEncodingPolicy.md#/declarations/function/5072696d6974697665457175616c697479) 5, [CanCarrySlotObligation](Trulic.Verification.SmtEncodingPolicy.md#/declarations/function/43616e4361727279536c6f744f626c69676174696f6e) 5, [RefusalOwnershipOf](Trulic.Verification.SmtEncodingPolicy.md#/declarations/function/5265667573616c4f776e6572736869704f66) 15, [TimelineOf](Trulic.Verification.SmtEncodingPolicy.md#/declarations/function/54696d656c696e654f66) 5)
- **Would we notice a change?** [67 changes](Trulic.Verification.SmtEncodingPolicy.md#/evidence) · 67 detected
- **Assumptions and limits:** none listed in the trust report

## Functions

<a id="/declarations/function/536f727446616d696c79"></a>

### `pure SortFamily`(typeName: `String`): [SmtSort](Trulic.Verification.SmtEncodingPolicy.md#/declarations/union/536d74536f7274)

Sort family for a Trulic type name.

Four timeline names carry an integer count. So timeline arithmetic is
linear integer arithmetic, and it discharges (ADR-0029). `Instant` counts
ticks from the epoch. `Duration` counts ticks. `Date` counts days from the
epoch day. `Time` counts ticks from midnight. `CalendarDuration` and `Zone`
fall to the default arm. Month work and zone work are not linear integer
arithmetic.

`LocalDateTime` falls to the default arm too, and that is deliberate. A
`LocalDateTime` counts ticks, so an earlier revision gave it an `IntSort` row.
C# converts a `System.DateTime` to a `DateTimeOffset` implicitly. That
conversion reads `TimeZoneInfo.Local`. It shifts the value by the machine
offset, and it throws at the top of the range. So the two names do not
share one tick line. A proof that mixed them reported `Verified` and was
false on a machine in another zone (#831). TRULIC2115 now refuses a
`LocalDateTime` in an `Instant` slot, and this function still leaves the
whole name on the uninterpreted family. Equality over it still holds, because an element of an
uninterpreted sort carries its own value. Arithmetic and ordering refuse.

Each row here is named, not derived from the scalar ABI table. The ABI
answers which host type carries a value. This function answers whether the
encoder has arithmetic for it. `Zone` holds an ABI row and no arithmetic.

**Rule:** cases of `typeName`

| case | result | shown by |
|---|---|---|
| `"Integer"` | `SmtSort.IntSort` | ["Sort classification", row 1](Trulic.Verification.SmtEncodingPolicy.md#/functions/SortFamily/verify/1/row/1), ["Numeric and boolean names reach a primitive sort", row 1](Trulic.Verification.SmtEncodingPolicy.md#/functions/UndeclaredEquality/verify/2/row/1) |
| `"Boolean"` | `SmtSort.BoolSort` | ["Sort classification", row 2](Trulic.Verification.SmtEncodingPolicy.md#/functions/SortFamily/verify/1/row/2), ["Numeric and boolean names reach a primitive sort", row 3](Trulic.Verification.SmtEncodingPolicy.md#/functions/UndeclaredEquality/verify/2/row/3) |
| `"Decimal"` | `SmtSort.RealSort` | ["Sort classification", row 3](Trulic.Verification.SmtEncodingPolicy.md#/functions/SortFamily/verify/1/row/3), ["Numeric and boolean names reach a primitive sort", row 2](Trulic.Verification.SmtEncodingPolicy.md#/functions/UndeclaredEquality/verify/2/row/2) |
| `"Rational"` | `SmtSort.RealSort` | ["Sort classification", row 4](Trulic.Verification.SmtEncodingPolicy.md#/functions/SortFamily/verify/1/row/4) |
| `"List"` | `SmtSort.SeqSort` | ["Declared equality by declaration kind", row 5](Trulic.Verification.SmtEncodingPolicy.md#/functions/EqualityEncodingFor/verify/1/row/5), ["Sort classification", row 7](Trulic.Verification.SmtEncodingPolicy.md#/functions/SortFamily/verify/1/row/7), ["Containers, envelopes, unions and type parameters refuse", row 1](Trulic.Verification.SmtEncodingPolicy.md#/functions/UndeclaredEquality/verify/3/row/1) |
| `_` | `IsTimeline(typeName) ? SmtSort.IntSort : SmtSort.Uninterpreted` | ["Calendar, zone and datetime work is not linear, so it refuses", row 1](Trulic.Verification.SmtEncodingPolicy.md#/functions/SortFamily/verify/3/row/1), ["Calendar, zone and datetime work is not linear, so it refuses", row 2](Trulic.Verification.SmtEncodingPolicy.md#/functions/SortFamily/verify/3/row/2), ["Calendar, zone and datetime work is not linear, so it refuses", row 3](Trulic.Verification.SmtEncodingPolicy.md#/functions/SortFamily/verify/3/row/3), ["Calendar, zone and datetime work is not linear, so it refuses", row 4](Trulic.Verification.SmtEncodingPolicy.md#/functions/SortFamily/verify/3/row/4), ["Calendar, zone and datetime work is not linear, so it refuses", row 5](Trulic.Verification.SmtEncodingPolicy.md#/functions/SortFamily/verify/3/row/5), ["Sort classification", row 5](Trulic.Verification.SmtEncodingPolicy.md#/functions/SortFamily/verify/1/row/5), ["Sort classification", row 6](Trulic.Verification.SmtEncodingPolicy.md#/functions/SortFamily/verify/1/row/6), ["Sort classification", row 8](Trulic.Verification.SmtEncodingPolicy.md#/functions/SortFamily/verify/1/row/8), ["The timeline names count, so they reach the Int sort", row 1](Trulic.Verification.SmtEncodingPolicy.md#/functions/SortFamily/verify/2/row/1), ["The timeline names count, so they reach the Int sort", row 2](Trulic.Verification.SmtEncodingPolicy.md#/functions/SortFamily/verify/2/row/2), ["The timeline names count, so they reach the Int sort", row 3](Trulic.Verification.SmtEncodingPolicy.md#/functions/SortFamily/verify/2/row/3), ["The timeline names count, so they reach the Int sort", row 4](Trulic.Verification.SmtEncodingPolicy.md#/functions/SortFamily/verify/2/row/4), ["Containers, envelopes, unions and type parameters refuse", row 2](Trulic.Verification.SmtEncodingPolicy.md#/functions/UndeclaredEquality/verify/3/row/2), ["Containers, envelopes, unions and type parameters refuse", row 3](Trulic.Verification.SmtEncodingPolicy.md#/functions/UndeclaredEquality/verify/3/row/3), ["Containers, envelopes, unions and type parameters refuse", row 4](Trulic.Verification.SmtEncodingPolicy.md#/functions/UndeclaredEquality/verify/3/row/4), ["Containers, envelopes, unions and type parameters refuse", row 5](Trulic.Verification.SmtEncodingPolicy.md#/functions/UndeclaredEquality/verify/3/row/5), ["Containers, envelopes, unions and type parameters refuse", row 6](Trulic.Verification.SmtEncodingPolicy.md#/functions/UndeclaredEquality/verify/3/row/6), ["Containers, envelopes, unions and type parameters refuse", row 7](Trulic.Verification.SmtEncodingPolicy.md#/functions/UndeclaredEquality/verify/3/row/7), ["Containers, envelopes, unions and type parameters refuse", row 8](Trulic.Verification.SmtEncodingPolicy.md#/functions/UndeclaredEquality/verify/3/row/8) |

**Calls:** [Trulic.Verification.SmtEncodingPolicy.IsTimeline](Trulic.Verification.SmtEncodingPolicy.md#/declarations/function/497354696d656c696e65)

**Called by Trulic functions:** [Trulic.Verification.SmtEncodingPolicy.UndeclaredEquality](Trulic.Verification.SmtEncodingPolicy.md#/declarations/function/556e6465636c61726564457175616c697479)

**Verified behaviors:**

- **Sort classification** _[verified]_ — listed examples checked
  - <a id="/functions/SortFamily/verify/1/row/1"></a>`"Integer"` == SmtSort.IntSort _[verified]_ — returned a value
  - <a id="/functions/SortFamily/verify/1/row/2"></a>`"Boolean"` == SmtSort.BoolSort _[verified]_ — returned a value
  - <a id="/functions/SortFamily/verify/1/row/3"></a>`"Decimal"` == SmtSort.RealSort _[verified]_ — returned a value
  - <a id="/functions/SortFamily/verify/1/row/4"></a>`"Rational"` == SmtSort.RealSort _[verified]_ — returned a value
  - <a id="/functions/SortFamily/verify/1/row/5"></a>`"String"` == SmtSort.Uninterpreted _[verified]_ — returned a value
  - <a id="/functions/SortFamily/verify/1/row/6"></a>`"Invoice"` == SmtSort.Uninterpreted _[verified]_ — returned a value
  - <a id="/functions/SortFamily/verify/1/row/7"></a>`"List"` == SmtSort.SeqSort _[verified]_ — returned a value
  - <a id="/functions/SortFamily/verify/1/row/8"></a>`"Map"` == SmtSort.Uninterpreted _[verified]_ — returned a value
- **The timeline names count, so they reach the Int sort** _[verified]_ — listed examples checked
  - <a id="/functions/SortFamily/verify/2/row/1"></a>`"Instant"` == SmtSort.IntSort _[verified]_ — returned a value
  - <a id="/functions/SortFamily/verify/2/row/2"></a>`"Duration"` == SmtSort.IntSort _[verified]_ — returned a value
  - <a id="/functions/SortFamily/verify/2/row/3"></a>`"Date"` == SmtSort.IntSort _[verified]_ — returned a value
  - <a id="/functions/SortFamily/verify/2/row/4"></a>`"Time"` == SmtSort.IntSort _[verified]_ — returned a value
- **Calendar, zone and datetime work is not linear, so it refuses** _[verified]_ — listed examples checked
  - <a id="/functions/SortFamily/verify/3/row/1"></a>`"CalendarShiftFault"` == SmtSort.Uninterpreted _[verified]_ — returned a value
  - <a id="/functions/SortFamily/verify/3/row/2"></a>`"CalendarDuration"` == SmtSort.Uninterpreted _[verified]_ — returned a value
  - <a id="/functions/SortFamily/verify/3/row/3"></a>`"Zone"` == SmtSort.Uninterpreted _[verified]_ — returned a value
  - <a id="/functions/SortFamily/verify/3/row/4"></a>`"DayOfWeek"` == SmtSort.Uninterpreted _[verified]_ — returned a value
  - <a id="/functions/SortFamily/verify/3/row/5"></a>`"LocalDateTime"` == SmtSort.Uninterpreted _[verified]_ — returned a value

**Evidence:** 8 outcomes · 8 by rows · CC 7

**Mutation:** 8 changes · 8 caught by examples

- `SmtSort.IntSort -> SmtSort.RealSort` (occurrence 1) caught by `Trulic.Verification.SmtEncodingPolicy.SortFamily` ["Sort classification", row 1](Trulic.Verification.SmtEncodingPolicy.md#/functions/SortFamily/verify/1/row/1)
- `SmtSort.BoolSort -> SmtSort.SeqSort` (occurrence 1) caught by `Trulic.Verification.SmtEncodingPolicy.SortFamily` ["Sort classification", row 2](Trulic.Verification.SmtEncodingPolicy.md#/functions/SortFamily/verify/1/row/2), `Trulic.Verification.SmtEncodingPolicy.UndeclaredEquality` ["Numeric and boolean names reach a primitive sort", row 3](Trulic.Verification.SmtEncodingPolicy.md#/functions/UndeclaredEquality/verify/2/row/3)
- `SmtSort.RealSort -> SmtSort.BoolSort` (occurrence 1) caught by `Trulic.Verification.SmtEncodingPolicy.SortFamily` ["Sort classification", row 3](Trulic.Verification.SmtEncodingPolicy.md#/functions/SortFamily/verify/1/row/3)
- `SmtSort.RealSort -> SmtSort.BoolSort` (occurrence 2) caught by `Trulic.Verification.SmtEncodingPolicy.SortFamily` ["Sort classification", row 4](Trulic.Verification.SmtEncodingPolicy.md#/functions/SortFamily/verify/1/row/4)
- `SmtSort.SeqSort -> SmtSort.Uninterpreted` (occurrence 1) caught by `Trulic.Verification.SmtEncodingPolicy.SortFamily` ["Sort classification", row 7](Trulic.Verification.SmtEncodingPolicy.md#/functions/SortFamily/verify/1/row/7)
- `IsTimeline(typeName) ? … -> !IsTimeline(typeName) ? …` (occurrence 1) caught by `Trulic.Verification.SmtEncodingPolicy.SortFamily` ["Calendar, zone and datetime work is not linear, so it refuses", row 1](Trulic.Verification.SmtEncodingPolicy.md#/functions/SortFamily/verify/3/row/1), `Trulic.Verification.SmtEncodingPolicy.SortFamily` ["Calendar, zone and datetime work is not linear, so it refuses", row 2](Trulic.Verification.SmtEncodingPolicy.md#/functions/SortFamily/verify/3/row/2), `Trulic.Verification.SmtEncodingPolicy.SortFamily` ["Calendar, zone and datetime work is not linear, so it refuses", row 3](Trulic.Verification.SmtEncodingPolicy.md#/functions/SortFamily/verify/3/row/3), `Trulic.Verification.SmtEncodingPolicy.SortFamily` ["Calendar, zone and datetime work is not linear, so it refuses", row 4](Trulic.Verification.SmtEncodingPolicy.md#/functions/SortFamily/verify/3/row/4), `Trulic.Verification.SmtEncodingPolicy.SortFamily` ["Calendar, zone and datetime work is not linear, so it refuses", row 5](Trulic.Verification.SmtEncodingPolicy.md#/functions/SortFamily/verify/3/row/5), `Trulic.Verification.SmtEncodingPolicy.SortFamily` ["Sort classification", row 5](Trulic.Verification.SmtEncodingPolicy.md#/functions/SortFamily/verify/1/row/5), `Trulic.Verification.SmtEncodingPolicy.SortFamily` ["Sort classification", row 6](Trulic.Verification.SmtEncodingPolicy.md#/functions/SortFamily/verify/1/row/6), `Trulic.Verification.SmtEncodingPolicy.SortFamily` ["Sort classification", row 8](Trulic.Verification.SmtEncodingPolicy.md#/functions/SortFamily/verify/1/row/8), `Trulic.Verification.SmtEncodingPolicy.SortFamily` ["The timeline names count, so they reach the Int sort", row 1](Trulic.Verification.SmtEncodingPolicy.md#/functions/SortFamily/verify/2/row/1), `Trulic.Verification.SmtEncodingPolicy.SortFamily` ["The timeline names count, so they reach the Int sort", row 2](Trulic.Verification.SmtEncodingPolicy.md#/functions/SortFamily/verify/2/row/2), `Trulic.Verification.SmtEncodingPolicy.SortFamily` ["The timeline names count, so they reach the Int sort", row 3](Trulic.Verification.SmtEncodingPolicy.md#/functions/SortFamily/verify/2/row/3), `Trulic.Verification.SmtEncodingPolicy.SortFamily` ["The timeline names count, so they reach the Int sort", row 4](Trulic.Verification.SmtEncodingPolicy.md#/functions/SortFamily/verify/2/row/4), `Trulic.Verification.SmtEncodingPolicy.UndeclaredEquality` ["Containers, envelopes, unions and type parameters refuse", row 2](Trulic.Verification.SmtEncodingPolicy.md#/functions/UndeclaredEquality/verify/3/row/2), `Trulic.Verification.SmtEncodingPolicy.UndeclaredEquality` ["Containers, envelopes, unions and type parameters refuse", row 3](Trulic.Verification.SmtEncodingPolicy.md#/functions/UndeclaredEquality/verify/3/row/3), `Trulic.Verification.SmtEncodingPolicy.UndeclaredEquality` ["Containers, envelopes, unions and type parameters refuse", row 4](Trulic.Verification.SmtEncodingPolicy.md#/functions/UndeclaredEquality/verify/3/row/4), `Trulic.Verification.SmtEncodingPolicy.UndeclaredEquality` ["Containers, envelopes, unions and type parameters refuse", row 5](Trulic.Verification.SmtEncodingPolicy.md#/functions/UndeclaredEquality/verify/3/row/5), `Trulic.Verification.SmtEncodingPolicy.UndeclaredEquality` ["Containers, envelopes, unions and type parameters refuse", row 6](Trulic.Verification.SmtEncodingPolicy.md#/functions/UndeclaredEquality/verify/3/row/6), `Trulic.Verification.SmtEncodingPolicy.UndeclaredEquality` ["Containers, envelopes, unions and type parameters refuse", row 7](Trulic.Verification.SmtEncodingPolicy.md#/functions/UndeclaredEquality/verify/3/row/7), `Trulic.Verification.SmtEncodingPolicy.UndeclaredEquality` ["Containers, envelopes, unions and type parameters refuse", row 8](Trulic.Verification.SmtEncodingPolicy.md#/functions/UndeclaredEquality/verify/3/row/8)
- `SmtSort.IntSort -> SmtSort.RealSort` (occurrence 1) caught by `Trulic.Verification.SmtEncodingPolicy.SortFamily` ["The timeline names count, so they reach the Int sort", row 1](Trulic.Verification.SmtEncodingPolicy.md#/functions/SortFamily/verify/2/row/1), `Trulic.Verification.SmtEncodingPolicy.SortFamily` ["The timeline names count, so they reach the Int sort", row 2](Trulic.Verification.SmtEncodingPolicy.md#/functions/SortFamily/verify/2/row/2), `Trulic.Verification.SmtEncodingPolicy.SortFamily` ["The timeline names count, so they reach the Int sort", row 3](Trulic.Verification.SmtEncodingPolicy.md#/functions/SortFamily/verify/2/row/3), `Trulic.Verification.SmtEncodingPolicy.SortFamily` ["The timeline names count, so they reach the Int sort", row 4](Trulic.Verification.SmtEncodingPolicy.md#/functions/SortFamily/verify/2/row/4)
- `SmtSort.Uninterpreted -> SmtSort.IntSort` (occurrence 1) caught by `Trulic.Verification.SmtEncodingPolicy.SortFamily` ["Calendar, zone and datetime work is not linear, so it refuses", row 1](Trulic.Verification.SmtEncodingPolicy.md#/functions/SortFamily/verify/3/row/1), `Trulic.Verification.SmtEncodingPolicy.SortFamily` ["Calendar, zone and datetime work is not linear, so it refuses", row 2](Trulic.Verification.SmtEncodingPolicy.md#/functions/SortFamily/verify/3/row/2), `Trulic.Verification.SmtEncodingPolicy.SortFamily` ["Calendar, zone and datetime work is not linear, so it refuses", row 3](Trulic.Verification.SmtEncodingPolicy.md#/functions/SortFamily/verify/3/row/3), `Trulic.Verification.SmtEncodingPolicy.SortFamily` ["Calendar, zone and datetime work is not linear, so it refuses", row 4](Trulic.Verification.SmtEncodingPolicy.md#/functions/SortFamily/verify/3/row/4), `Trulic.Verification.SmtEncodingPolicy.SortFamily` ["Calendar, zone and datetime work is not linear, so it refuses", row 5](Trulic.Verification.SmtEncodingPolicy.md#/functions/SortFamily/verify/3/row/5), `Trulic.Verification.SmtEncodingPolicy.SortFamily` ["Sort classification", row 5](Trulic.Verification.SmtEncodingPolicy.md#/functions/SortFamily/verify/1/row/5), `Trulic.Verification.SmtEncodingPolicy.SortFamily` ["Sort classification", row 6](Trulic.Verification.SmtEncodingPolicy.md#/functions/SortFamily/verify/1/row/6), `Trulic.Verification.SmtEncodingPolicy.SortFamily` ["Sort classification", row 8](Trulic.Verification.SmtEncodingPolicy.md#/functions/SortFamily/verify/1/row/8), `Trulic.Verification.SmtEncodingPolicy.UndeclaredEquality` ["Containers, envelopes, unions and type parameters refuse", row 2](Trulic.Verification.SmtEncodingPolicy.md#/functions/UndeclaredEquality/verify/3/row/2), `Trulic.Verification.SmtEncodingPolicy.UndeclaredEquality` ["Containers, envelopes, unions and type parameters refuse", row 3](Trulic.Verification.SmtEncodingPolicy.md#/functions/UndeclaredEquality/verify/3/row/3), `Trulic.Verification.SmtEncodingPolicy.UndeclaredEquality` ["Containers, envelopes, unions and type parameters refuse", row 4](Trulic.Verification.SmtEncodingPolicy.md#/functions/UndeclaredEquality/verify/3/row/4), `Trulic.Verification.SmtEncodingPolicy.UndeclaredEquality` ["Containers, envelopes, unions and type parameters refuse", row 5](Trulic.Verification.SmtEncodingPolicy.md#/functions/UndeclaredEquality/verify/3/row/5), `Trulic.Verification.SmtEncodingPolicy.UndeclaredEquality` ["Containers, envelopes, unions and type parameters refuse", row 6](Trulic.Verification.SmtEncodingPolicy.md#/functions/UndeclaredEquality/verify/3/row/6), `Trulic.Verification.SmtEncodingPolicy.UndeclaredEquality` ["Containers, envelopes, unions and type parameters refuse", row 7](Trulic.Verification.SmtEncodingPolicy.md#/functions/UndeclaredEquality/verify/3/row/7), `Trulic.Verification.SmtEncodingPolicy.UndeclaredEquality` ["Containers, envelopes, unions and type parameters refuse", row 8](Trulic.Verification.SmtEncodingPolicy.md#/functions/UndeclaredEquality/verify/3/row/8)

<a id="/declarations/function/457175616c697479456e636f64696e67466f72"></a>

### `pure EqualityEncodingFor`(typeName: `String`, declared: [TypeDeclKind](Trulic.Verification.SmtEncodingPolicy.md#/declarations/union/547970654465636c4b696e64)): [EqualityEncoding](Trulic.Verification.SmtEncodingPolicy.md#/declarations/union/457175616c697479456e636f64696e67)

Declared equality for a type name at an SMT equality site. A shape
compares field-wise, an entity by its identity projection, and a name
whose declared equality this module cannot read refuses. The built-in
scalar table is reached only for a name nothing declares — deciding by
name alone would let a hidden entity or a trait borrow the exact `=` of a
same-named built-in.

**Rule:** cases of `declared`

| case | result | shown by |
|---|---|---|
| `TypeDeclKind.ShapeType` | `EqualityEncoding.ByFields` | ["Declared equality by declaration kind", row 1](Trulic.Verification.SmtEncodingPolicy.md#/functions/EqualityEncodingFor/verify/1/row/1) |
| `TypeDeclKind.EntityType` | `EqualityEncoding.ByIdentity` | ["Declared equality by declaration kind", row 2](Trulic.Verification.SmtEncodingPolicy.md#/functions/EqualityEncodingFor/verify/1/row/2) |
| `TypeDeclKind.NonAggregate` | `EqualityEncoding.Inexpressible` | ["A declared name never reaches the built-in scalar table", row 1](Trulic.Verification.SmtEncodingPolicy.md#/functions/EqualityEncodingFor/verify/2/row/1) |
| `TypeDeclKind.Hidden` | `EqualityEncoding.Inexpressible` | ["A declared name never reaches the built-in scalar table", row 2](Trulic.Verification.SmtEncodingPolicy.md#/functions/EqualityEncodingFor/verify/2/row/2) |
| `TypeDeclKind.Ambiguous` | `EqualityEncoding.Inexpressible` | ["Declared equality by declaration kind", row 3](Trulic.Verification.SmtEncodingPolicy.md#/functions/EqualityEncodingFor/verify/1/row/3) |
| `TypeDeclKind.Undeclared` | `UndeclaredEquality(typeName)` | ["Declared equality by declaration kind", row 4](Trulic.Verification.SmtEncodingPolicy.md#/functions/EqualityEncodingFor/verify/1/row/4), ["Declared equality by declaration kind", row 5](Trulic.Verification.SmtEncodingPolicy.md#/functions/EqualityEncodingFor/verify/1/row/5) |

**Calls:** [Trulic.Verification.SmtEncodingPolicy.UndeclaredEquality](Trulic.Verification.SmtEncodingPolicy.md#/declarations/function/556e6465636c61726564457175616c697479)

**Verified behaviors:**

- **Declared equality by declaration kind** _[verified]_ — listed examples checked
  - <a id="/functions/EqualityEncodingFor/verify/1/row/1"></a>`("Order", TypeDeclKind.ShapeType)` == EqualityEncoding.ByFields _[verified]_ — returned a value
  - <a id="/functions/EqualityEncodingFor/verify/1/row/2"></a>`("Customer", TypeDeclKind.EntityType)` == EqualityEncoding.ByIdentity _[verified]_ — returned a value
  - <a id="/functions/EqualityEncodingFor/verify/1/row/3"></a>`("Order", TypeDeclKind.Ambiguous)` == EqualityEncoding.Inexpressible _[verified]_ — returned a value
  - <a id="/functions/EqualityEncodingFor/verify/1/row/4"></a>`("String", TypeDeclKind.Undeclared)` == EqualityEncoding.ByValue _[verified]_ — returned a value
  - <a id="/functions/EqualityEncodingFor/verify/1/row/5"></a>`("List", TypeDeclKind.Undeclared)` == EqualityEncoding.Inexpressible _[verified]_ — returned a value
- **A declared name never reaches the built-in scalar table** _[verified]_ — listed examples checked
  - <a id="/functions/EqualityEncodingFor/verify/2/row/1"></a>`("Email", TypeDeclKind.NonAggregate)` == EqualityEncoding.Inexpressible _[verified]_ — returned a value
  - <a id="/functions/EqualityEncodingFor/verify/2/row/2"></a>`("Sku", TypeDeclKind.Hidden)` == EqualityEncoding.Inexpressible _[verified]_ — returned a value

**Evidence:** 6 outcomes · 6 by rows · CC 6

**Mutation:** 5 changes · 5 caught by examples

- `EqualityEncoding.ByFields -> EqualityEncoding.ByIdentity` (occurrence 1) caught by `Trulic.Verification.SmtEncodingPolicy.EqualityEncodingFor` ["Declared equality by declaration kind", row 1](Trulic.Verification.SmtEncodingPolicy.md#/functions/EqualityEncodingFor/verify/1/row/1)
- `EqualityEncoding.ByIdentity -> EqualityEncoding.Inexpressible` (occurrence 1) caught by `Trulic.Verification.SmtEncodingPolicy.EqualityEncodingFor` ["Declared equality by declaration kind", row 2](Trulic.Verification.SmtEncodingPolicy.md#/functions/EqualityEncodingFor/verify/1/row/2)
- `EqualityEncoding.Inexpressible -> EqualityEncoding.ByValue` (occurrence 1) caught by `Trulic.Verification.SmtEncodingPolicy.EqualityEncodingFor` ["A declared name never reaches the built-in scalar table", row 1](Trulic.Verification.SmtEncodingPolicy.md#/functions/EqualityEncodingFor/verify/2/row/1)
- `EqualityEncoding.Inexpressible -> EqualityEncoding.ByValue` (occurrence 2) caught by `Trulic.Verification.SmtEncodingPolicy.EqualityEncodingFor` ["A declared name never reaches the built-in scalar table", row 2](Trulic.Verification.SmtEncodingPolicy.md#/functions/EqualityEncodingFor/verify/2/row/2)
- `EqualityEncoding.Inexpressible -> EqualityEncoding.ByValue` (occurrence 3) caught by `Trulic.Verification.SmtEncodingPolicy.EqualityEncodingFor` ["Declared equality by declaration kind", row 3](Trulic.Verification.SmtEncodingPolicy.md#/functions/EqualityEncodingFor/verify/1/row/3)

<a id="/declarations/function/556e6465636c61726564457175616c697479"></a>

### `pure UndeclaredEquality`(typeName: `String`): [EqualityEncoding](Trulic.Verification.SmtEncodingPolicy.md#/declarations/union/457175616c697479456e636f64696e67)

Equality for a name nothing in the parsed module set declares: the
built-in opaque scalars carry their value in the sort element, everything
else falls to its sort family.

**Rule:** cases of `typeName`

| case | result | shown by |
|---|---|---|
| `"String"` | `EqualityEncoding.ByValue` | ["Declared equality by declaration kind", row 4](Trulic.Verification.SmtEncodingPolicy.md#/functions/EqualityEncodingFor/verify/1/row/4), ["Opaque scalars compare by value", row 1](Trulic.Verification.SmtEncodingPolicy.md#/functions/UndeclaredEquality/verify/1/row/1) |
| `"Uuid"` | `EqualityEncoding.ByValue` | ["Opaque scalars compare by value", row 2](Trulic.Verification.SmtEncodingPolicy.md#/functions/UndeclaredEquality/verify/1/row/2) |
| `"Date"` | `EqualityEncoding.ByValue` | ["Opaque scalars compare by value", row 3](Trulic.Verification.SmtEncodingPolicy.md#/functions/UndeclaredEquality/verify/1/row/3) |
| `"Time"` | `EqualityEncoding.ByValue` | ["Opaque scalars compare by value", row 4](Trulic.Verification.SmtEncodingPolicy.md#/functions/UndeclaredEquality/verify/1/row/4) |
| `"Instant"` | `EqualityEncoding.ByValue` | ["Opaque scalars compare by value", row 5](Trulic.Verification.SmtEncodingPolicy.md#/functions/UndeclaredEquality/verify/1/row/5) |
| `"LocalDateTime"` | `EqualityEncoding.ByValue` | ["Opaque scalars compare by value", row 6](Trulic.Verification.SmtEncodingPolicy.md#/functions/UndeclaredEquality/verify/1/row/6) |
| `"Duration"` | `EqualityEncoding.ByValue` | ["Opaque scalars compare by value", row 7](Trulic.Verification.SmtEncodingPolicy.md#/functions/UndeclaredEquality/verify/1/row/7) |
| `"Bytes"` | `EqualityEncoding.ByValue` | ["Opaque scalars compare by value", row 8](Trulic.Verification.SmtEncodingPolicy.md#/functions/UndeclaredEquality/verify/1/row/8) |
| `"Zone"` | `EqualityEncoding.ByValue` | ["Opaque scalars compare by value", row 9](Trulic.Verification.SmtEncodingPolicy.md#/functions/UndeclaredEquality/verify/1/row/9) |
| `"CalendarDuration"` | `EqualityEncoding.ByValue` | ["Opaque scalars compare by value", row 10](Trulic.Verification.SmtEncodingPolicy.md#/functions/UndeclaredEquality/verify/1/row/10) |
| `_` | `PrimitiveEquality(SortFamily(typeName))` | ["Declared equality by declaration kind", row 5](Trulic.Verification.SmtEncodingPolicy.md#/functions/EqualityEncodingFor/verify/1/row/5), ["Containers, envelopes, unions and type parameters refuse", row 1](Trulic.Verification.SmtEncodingPolicy.md#/functions/UndeclaredEquality/verify/3/row/1), ["Containers, envelopes, unions and type parameters refuse", row 2](Trulic.Verification.SmtEncodingPolicy.md#/functions/UndeclaredEquality/verify/3/row/2), ["Containers, envelopes, unions and type parameters refuse", row 3](Trulic.Verification.SmtEncodingPolicy.md#/functions/UndeclaredEquality/verify/3/row/3), ["Containers, envelopes, unions and type parameters refuse", row 4](Trulic.Verification.SmtEncodingPolicy.md#/functions/UndeclaredEquality/verify/3/row/4), ["Containers, envelopes, unions and type parameters refuse", row 5](Trulic.Verification.SmtEncodingPolicy.md#/functions/UndeclaredEquality/verify/3/row/5), ["Containers, envelopes, unions and type parameters refuse", row 6](Trulic.Verification.SmtEncodingPolicy.md#/functions/UndeclaredEquality/verify/3/row/6), ["Containers, envelopes, unions and type parameters refuse", row 7](Trulic.Verification.SmtEncodingPolicy.md#/functions/UndeclaredEquality/verify/3/row/7), ["Containers, envelopes, unions and type parameters refuse", row 8](Trulic.Verification.SmtEncodingPolicy.md#/functions/UndeclaredEquality/verify/3/row/8), ["Numeric and boolean names reach a primitive sort", row 1](Trulic.Verification.SmtEncodingPolicy.md#/functions/UndeclaredEquality/verify/2/row/1), ["Numeric and boolean names reach a primitive sort", row 2](Trulic.Verification.SmtEncodingPolicy.md#/functions/UndeclaredEquality/verify/2/row/2), ["Numeric and boolean names reach a primitive sort", row 3](Trulic.Verification.SmtEncodingPolicy.md#/functions/UndeclaredEquality/verify/2/row/3) |

**Calls:** [Trulic.Verification.SmtEncodingPolicy.PrimitiveEquality](Trulic.Verification.SmtEncodingPolicy.md#/declarations/function/5072696d6974697665457175616c697479), [Trulic.Verification.SmtEncodingPolicy.SortFamily](Trulic.Verification.SmtEncodingPolicy.md#/declarations/function/536f727446616d696c79)

**Called by Trulic functions:** [Trulic.Verification.SmtEncodingPolicy.EqualityEncodingFor](Trulic.Verification.SmtEncodingPolicy.md#/declarations/function/457175616c697479456e636f64696e67466f72)

**Verified behaviors:**

- **Opaque scalars compare by value** _[verified]_ — listed examples checked
  - <a id="/functions/UndeclaredEquality/verify/1/row/1"></a>`"String"` == EqualityEncoding.ByValue _[verified]_ — returned a value
  - <a id="/functions/UndeclaredEquality/verify/1/row/2"></a>`"Uuid"` == EqualityEncoding.ByValue _[verified]_ — returned a value
  - <a id="/functions/UndeclaredEquality/verify/1/row/3"></a>`"Date"` == EqualityEncoding.ByValue _[verified]_ — returned a value
  - <a id="/functions/UndeclaredEquality/verify/1/row/4"></a>`"Time"` == EqualityEncoding.ByValue _[verified]_ — returned a value
  - <a id="/functions/UndeclaredEquality/verify/1/row/5"></a>`"Instant"` == EqualityEncoding.ByValue _[verified]_ — returned a value
  - <a id="/functions/UndeclaredEquality/verify/1/row/6"></a>`"LocalDateTime"` == EqualityEncoding.ByValue _[verified]_ — returned a value
  - <a id="/functions/UndeclaredEquality/verify/1/row/7"></a>`"Duration"` == EqualityEncoding.ByValue _[verified]_ — returned a value
  - <a id="/functions/UndeclaredEquality/verify/1/row/8"></a>`"Bytes"` == EqualityEncoding.ByValue _[verified]_ — returned a value
  - <a id="/functions/UndeclaredEquality/verify/1/row/9"></a>`"Zone"` == EqualityEncoding.ByValue _[verified]_ — returned a value
  - <a id="/functions/UndeclaredEquality/verify/1/row/10"></a>`"CalendarDuration"` == EqualityEncoding.ByValue _[verified]_ — returned a value
- **Numeric and boolean names reach a primitive sort** _[verified]_ — listed examples checked
  - <a id="/functions/UndeclaredEquality/verify/2/row/1"></a>`"Integer"` == EqualityEncoding.ByValue _[verified]_ — returned a value
  - <a id="/functions/UndeclaredEquality/verify/2/row/2"></a>`"Decimal"` == EqualityEncoding.ByValue _[verified]_ — returned a value
  - <a id="/functions/UndeclaredEquality/verify/2/row/3"></a>`"Boolean"` == EqualityEncoding.ByValue _[verified]_ — returned a value
- **Containers, envelopes, unions and type parameters refuse** _[verified]_ — listed examples checked
  - <a id="/functions/UndeclaredEquality/verify/3/row/1"></a>`"List"` == EqualityEncoding.Inexpressible _[verified]_ — returned a value
  - <a id="/functions/UndeclaredEquality/verify/3/row/2"></a>`"Map"` == EqualityEncoding.Inexpressible _[verified]_ — returned a value
  - <a id="/functions/UndeclaredEquality/verify/3/row/3"></a>`"Option"` == EqualityEncoding.Inexpressible _[verified]_ — returned a value
  - <a id="/functions/UndeclaredEquality/verify/3/row/4"></a>`"Result"` == EqualityEncoding.Inexpressible _[verified]_ — returned a value
  - <a id="/functions/UndeclaredEquality/verify/3/row/5"></a>`"OrderStatus"` == EqualityEncoding.Inexpressible _[verified]_ — returned a value
  - <a id="/functions/UndeclaredEquality/verify/3/row/6"></a>`"DayOfWeek"` == EqualityEncoding.Inexpressible _[verified]_ — returned a value
  - <a id="/functions/UndeclaredEquality/verify/3/row/7"></a>`"CalendarShiftFault"` == EqualityEncoding.Inexpressible _[verified]_ — returned a value
  - <a id="/functions/UndeclaredEquality/verify/3/row/8"></a>`"T"` == EqualityEncoding.Inexpressible _[verified]_ — returned a value

**Evidence:** 11 outcomes · 11 by rows · CC 11

**Mutation:** 10 changes · 10 caught by examples

- `EqualityEncoding.ByValue -> EqualityEncoding.ByFields` (occurrence 1) caught by `Trulic.Verification.SmtEncodingPolicy.EqualityEncodingFor` ["Declared equality by declaration kind", row 4](Trulic.Verification.SmtEncodingPolicy.md#/functions/EqualityEncodingFor/verify/1/row/4), `Trulic.Verification.SmtEncodingPolicy.UndeclaredEquality` ["Opaque scalars compare by value", row 1](Trulic.Verification.SmtEncodingPolicy.md#/functions/UndeclaredEquality/verify/1/row/1)
- `EqualityEncoding.ByValue -> EqualityEncoding.ByFields` (occurrence 2) caught by `Trulic.Verification.SmtEncodingPolicy.UndeclaredEquality` ["Opaque scalars compare by value", row 2](Trulic.Verification.SmtEncodingPolicy.md#/functions/UndeclaredEquality/verify/1/row/2)
- `EqualityEncoding.ByValue -> EqualityEncoding.ByFields` (occurrence 3) caught by `Trulic.Verification.SmtEncodingPolicy.UndeclaredEquality` ["Opaque scalars compare by value", row 3](Trulic.Verification.SmtEncodingPolicy.md#/functions/UndeclaredEquality/verify/1/row/3)
- `EqualityEncoding.ByValue -> EqualityEncoding.ByFields` (occurrence 4) caught by `Trulic.Verification.SmtEncodingPolicy.UndeclaredEquality` ["Opaque scalars compare by value", row 4](Trulic.Verification.SmtEncodingPolicy.md#/functions/UndeclaredEquality/verify/1/row/4)
- `EqualityEncoding.ByValue -> EqualityEncoding.ByFields` (occurrence 5) caught by `Trulic.Verification.SmtEncodingPolicy.UndeclaredEquality` ["Opaque scalars compare by value", row 5](Trulic.Verification.SmtEncodingPolicy.md#/functions/UndeclaredEquality/verify/1/row/5)
- `EqualityEncoding.ByValue -> EqualityEncoding.ByFields` (occurrence 6) caught by `Trulic.Verification.SmtEncodingPolicy.UndeclaredEquality` ["Opaque scalars compare by value", row 6](Trulic.Verification.SmtEncodingPolicy.md#/functions/UndeclaredEquality/verify/1/row/6)
- `EqualityEncoding.ByValue -> EqualityEncoding.ByFields` (occurrence 7) caught by `Trulic.Verification.SmtEncodingPolicy.UndeclaredEquality` ["Opaque scalars compare by value", row 7](Trulic.Verification.SmtEncodingPolicy.md#/functions/UndeclaredEquality/verify/1/row/7)
- `EqualityEncoding.ByValue -> EqualityEncoding.ByFields` (occurrence 8) caught by `Trulic.Verification.SmtEncodingPolicy.UndeclaredEquality` ["Opaque scalars compare by value", row 8](Trulic.Verification.SmtEncodingPolicy.md#/functions/UndeclaredEquality/verify/1/row/8)
- `EqualityEncoding.ByValue -> EqualityEncoding.ByFields` (occurrence 9) caught by `Trulic.Verification.SmtEncodingPolicy.UndeclaredEquality` ["Opaque scalars compare by value", row 9](Trulic.Verification.SmtEncodingPolicy.md#/functions/UndeclaredEquality/verify/1/row/9)
- `EqualityEncoding.ByValue -> EqualityEncoding.ByFields` (occurrence 10) caught by `Trulic.Verification.SmtEncodingPolicy.UndeclaredEquality` ["Opaque scalars compare by value", row 10](Trulic.Verification.SmtEncodingPolicy.md#/functions/UndeclaredEquality/verify/1/row/10)

<a id="/declarations/function/5072696d6974697665457175616c697479"></a>

### `pure PrimitiveEquality`(sort: [SmtSort](Trulic.Verification.SmtEncodingPolicy.md#/declarations/union/536d74536f7274)): [EqualityEncoding](Trulic.Verification.SmtEncodingPolicy.md#/declarations/union/457175616c697479456e636f64696e67)

A name that reaches a primitive sort carries its value in that sort, so
`=` is exact. A name left on the uninterpreted family is a container,
envelope, union, trait, or type parameter whose declared equality the
encoder has no fields to expand.

A sequence is the third case: it carries length and slicing, and NOT
equality. Z3 would happily equate two sequences of the same sort, and the
element sort is opaque and shared, so that answer would relate two lists
whose Trulic types differ. Refusing keeps the sort change to the claims it
was made for (#729, ADR-0028).

**Rule:** cases of `sort`

| case | result | shown by |
|---|---|---|
| `SmtSort.IntSort` | `EqualityEncoding.ByValue` | ["Primitive sorts compare by value", row 1](Trulic.Verification.SmtEncodingPolicy.md#/functions/PrimitiveEquality/verify/1/row/1), ["Numeric and boolean names reach a primitive sort", row 1](Trulic.Verification.SmtEncodingPolicy.md#/functions/UndeclaredEquality/verify/2/row/1) |
| `SmtSort.RealSort` | `EqualityEncoding.ByValue` | ["Primitive sorts compare by value", row 2](Trulic.Verification.SmtEncodingPolicy.md#/functions/PrimitiveEquality/verify/1/row/2), ["Numeric and boolean names reach a primitive sort", row 2](Trulic.Verification.SmtEncodingPolicy.md#/functions/UndeclaredEquality/verify/2/row/2) |
| `SmtSort.BoolSort` | `EqualityEncoding.ByValue` | ["Primitive sorts compare by value", row 3](Trulic.Verification.SmtEncodingPolicy.md#/functions/PrimitiveEquality/verify/1/row/3), ["Numeric and boolean names reach a primitive sort", row 3](Trulic.Verification.SmtEncodingPolicy.md#/functions/UndeclaredEquality/verify/2/row/3) |
| `SmtSort.SeqSort` | `EqualityEncoding.Inexpressible` | ["Declared equality by declaration kind", row 5](Trulic.Verification.SmtEncodingPolicy.md#/functions/EqualityEncodingFor/verify/1/row/5), ["Primitive sorts compare by value", row 5](Trulic.Verification.SmtEncodingPolicy.md#/functions/PrimitiveEquality/verify/1/row/5), ["Containers, envelopes, unions and type parameters refuse", row 1](Trulic.Verification.SmtEncodingPolicy.md#/functions/UndeclaredEquality/verify/3/row/1) |
| `SmtSort.Uninterpreted` | `EqualityEncoding.Inexpressible` | ["Primitive sorts compare by value", row 4](Trulic.Verification.SmtEncodingPolicy.md#/functions/PrimitiveEquality/verify/1/row/4), ["Containers, envelopes, unions and type parameters refuse", row 2](Trulic.Verification.SmtEncodingPolicy.md#/functions/UndeclaredEquality/verify/3/row/2), ["Containers, envelopes, unions and type parameters refuse", row 3](Trulic.Verification.SmtEncodingPolicy.md#/functions/UndeclaredEquality/verify/3/row/3), ["Containers, envelopes, unions and type parameters refuse", row 4](Trulic.Verification.SmtEncodingPolicy.md#/functions/UndeclaredEquality/verify/3/row/4), ["Containers, envelopes, unions and type parameters refuse", row 5](Trulic.Verification.SmtEncodingPolicy.md#/functions/UndeclaredEquality/verify/3/row/5), ["Containers, envelopes, unions and type parameters refuse", row 6](Trulic.Verification.SmtEncodingPolicy.md#/functions/UndeclaredEquality/verify/3/row/6), ["Containers, envelopes, unions and type parameters refuse", row 7](Trulic.Verification.SmtEncodingPolicy.md#/functions/UndeclaredEquality/verify/3/row/7), ["Containers, envelopes, unions and type parameters refuse", row 8](Trulic.Verification.SmtEncodingPolicy.md#/functions/UndeclaredEquality/verify/3/row/8) |

**Called by Trulic functions:** [Trulic.Verification.SmtEncodingPolicy.UndeclaredEquality](Trulic.Verification.SmtEncodingPolicy.md#/declarations/function/556e6465636c61726564457175616c697479)

**Verified behaviors:**

- **Primitive sorts compare by value** _[verified]_ — listed examples checked
  - <a id="/functions/PrimitiveEquality/verify/1/row/1"></a>`SmtSort.IntSort` == EqualityEncoding.ByValue _[verified]_ — returned a value
  - <a id="/functions/PrimitiveEquality/verify/1/row/2"></a>`SmtSort.RealSort` == EqualityEncoding.ByValue _[verified]_ — returned a value
  - <a id="/functions/PrimitiveEquality/verify/1/row/3"></a>`SmtSort.BoolSort` == EqualityEncoding.ByValue _[verified]_ — returned a value
  - <a id="/functions/PrimitiveEquality/verify/1/row/4"></a>`SmtSort.Uninterpreted` == EqualityEncoding.Inexpressible _[verified]_ — returned a value
  - <a id="/functions/PrimitiveEquality/verify/1/row/5"></a>`SmtSort.SeqSort` == EqualityEncoding.Inexpressible _[verified]_ — returned a value

**Evidence:** 5 outcomes · 5 by rows · CC 5

**Mutation:** 5 changes · 5 caught by examples

- `EqualityEncoding.ByValue -> EqualityEncoding.ByFields` (occurrence 1) caught by `Trulic.Verification.SmtEncodingPolicy.PrimitiveEquality` ["Primitive sorts compare by value", row 1](Trulic.Verification.SmtEncodingPolicy.md#/functions/PrimitiveEquality/verify/1/row/1), `Trulic.Verification.SmtEncodingPolicy.UndeclaredEquality` ["Numeric and boolean names reach a primitive sort", row 1](Trulic.Verification.SmtEncodingPolicy.md#/functions/UndeclaredEquality/verify/2/row/1)
- `EqualityEncoding.ByValue -> EqualityEncoding.ByFields` (occurrence 2) caught by `Trulic.Verification.SmtEncodingPolicy.PrimitiveEquality` ["Primitive sorts compare by value", row 2](Trulic.Verification.SmtEncodingPolicy.md#/functions/PrimitiveEquality/verify/1/row/2), `Trulic.Verification.SmtEncodingPolicy.UndeclaredEquality` ["Numeric and boolean names reach a primitive sort", row 2](Trulic.Verification.SmtEncodingPolicy.md#/functions/UndeclaredEquality/verify/2/row/2)
- `EqualityEncoding.ByValue -> EqualityEncoding.ByFields` (occurrence 3) caught by `Trulic.Verification.SmtEncodingPolicy.PrimitiveEquality` ["Primitive sorts compare by value", row 3](Trulic.Verification.SmtEncodingPolicy.md#/functions/PrimitiveEquality/verify/1/row/3), `Trulic.Verification.SmtEncodingPolicy.UndeclaredEquality` ["Numeric and boolean names reach a primitive sort", row 3](Trulic.Verification.SmtEncodingPolicy.md#/functions/UndeclaredEquality/verify/2/row/3)
- `EqualityEncoding.Inexpressible -> EqualityEncoding.ByValue` (occurrence 1) caught by `Trulic.Verification.SmtEncodingPolicy.EqualityEncodingFor` ["Declared equality by declaration kind", row 5](Trulic.Verification.SmtEncodingPolicy.md#/functions/EqualityEncodingFor/verify/1/row/5), `Trulic.Verification.SmtEncodingPolicy.PrimitiveEquality` ["Primitive sorts compare by value", row 5](Trulic.Verification.SmtEncodingPolicy.md#/functions/PrimitiveEquality/verify/1/row/5), `Trulic.Verification.SmtEncodingPolicy.UndeclaredEquality` ["Containers, envelopes, unions and type parameters refuse", row 1](Trulic.Verification.SmtEncodingPolicy.md#/functions/UndeclaredEquality/verify/3/row/1)
- `EqualityEncoding.Inexpressible -> EqualityEncoding.ByValue` (occurrence 2) caught by `Trulic.Verification.SmtEncodingPolicy.PrimitiveEquality` ["Primitive sorts compare by value", row 4](Trulic.Verification.SmtEncodingPolicy.md#/functions/PrimitiveEquality/verify/1/row/4), `Trulic.Verification.SmtEncodingPolicy.UndeclaredEquality` ["Containers, envelopes, unions and type parameters refuse", row 2](Trulic.Verification.SmtEncodingPolicy.md#/functions/UndeclaredEquality/verify/3/row/2), `Trulic.Verification.SmtEncodingPolicy.UndeclaredEquality` ["Containers, envelopes, unions and type parameters refuse", row 3](Trulic.Verification.SmtEncodingPolicy.md#/functions/UndeclaredEquality/verify/3/row/3), `Trulic.Verification.SmtEncodingPolicy.UndeclaredEquality` ["Containers, envelopes, unions and type parameters refuse", row 4](Trulic.Verification.SmtEncodingPolicy.md#/functions/UndeclaredEquality/verify/3/row/4), `Trulic.Verification.SmtEncodingPolicy.UndeclaredEquality` ["Containers, envelopes, unions and type parameters refuse", row 5](Trulic.Verification.SmtEncodingPolicy.md#/functions/UndeclaredEquality/verify/3/row/5), `Trulic.Verification.SmtEncodingPolicy.UndeclaredEquality` ["Containers, envelopes, unions and type parameters refuse", row 6](Trulic.Verification.SmtEncodingPolicy.md#/functions/UndeclaredEquality/verify/3/row/6), `Trulic.Verification.SmtEncodingPolicy.UndeclaredEquality` ["Containers, envelopes, unions and type parameters refuse", row 7](Trulic.Verification.SmtEncodingPolicy.md#/functions/UndeclaredEquality/verify/3/row/7), `Trulic.Verification.SmtEncodingPolicy.UndeclaredEquality` ["Containers, envelopes, unions and type parameters refuse", row 8](Trulic.Verification.SmtEncodingPolicy.md#/functions/UndeclaredEquality/verify/3/row/8)

<a id="/declarations/function/43616e4361727279536c6f744f626c69676174696f6e"></a>

### `pure CanCarrySlotObligation`(slotSort: [SmtSort](Trulic.Verification.SmtEncodingPolicy.md#/declarations/union/536d74536f7274), termIsWholeNumber: `Boolean`): `Boolean`

Whether a term bound into a declared slot can carry that slot's runtime
WIDTH obligation (ADR-0009). An integer slot's obligation can only be
recorded against a whole-number term: a wider term records no width, so the
arithmetic reading that slot raises no width obligation at all.

Every other slot family answers TRUE, and loses nothing by it: only an
integer slot has a width to lose, so there is no obligation for a non-Int
slot to block. A Decimal result does carry an obligation, against the
type's value bound rather than a width, and the encoder records that one
from the RESULT's sort without asking here (#910).

**Rule:** cases of `slotSort`

| case | result | shown by |
|---|---|---|
| `SmtSort.IntSort` | `termIsWholeNumber` | ["An integer slot records its obligation only against a whole number", row 1](Trulic.Verification.SmtEncodingPolicy.md#/functions/CanCarrySlotObligation/verify/1/row/1), ["An integer slot records its obligation only against a whole number", row 2](Trulic.Verification.SmtEncodingPolicy.md#/functions/CanCarrySlotObligation/verify/1/row/2) |
| `SmtSort.RealSort` | `true` | ["Every other slot family carries no width obligation to lose", row 1](Trulic.Verification.SmtEncodingPolicy.md#/functions/CanCarrySlotObligation/verify/2/row/1), ["Every other slot family carries no width obligation to lose", row 2](Trulic.Verification.SmtEncodingPolicy.md#/functions/CanCarrySlotObligation/verify/2/row/2) |
| `SmtSort.BoolSort` | `true` | ["Every other slot family carries no width obligation to lose", row 3](Trulic.Verification.SmtEncodingPolicy.md#/functions/CanCarrySlotObligation/verify/2/row/3), ["Every other slot family carries no width obligation to lose", row 4](Trulic.Verification.SmtEncodingPolicy.md#/functions/CanCarrySlotObligation/verify/2/row/4) |
| `SmtSort.SeqSort` | `true` | ["Every other slot family carries no width obligation to lose", row 5](Trulic.Verification.SmtEncodingPolicy.md#/functions/CanCarrySlotObligation/verify/2/row/5), ["Every other slot family carries no width obligation to lose", row 6](Trulic.Verification.SmtEncodingPolicy.md#/functions/CanCarrySlotObligation/verify/2/row/6) |
| `SmtSort.Uninterpreted` | `true` | ["Every other slot family carries no width obligation to lose", row 7](Trulic.Verification.SmtEncodingPolicy.md#/functions/CanCarrySlotObligation/verify/2/row/7), ["Every other slot family carries no width obligation to lose", row 8](Trulic.Verification.SmtEncodingPolicy.md#/functions/CanCarrySlotObligation/verify/2/row/8) |

**Verified behaviors:**

- **An integer slot records its obligation only against a whole number** _[verified]_ — listed examples checked
  - <a id="/functions/CanCarrySlotObligation/verify/1/row/1"></a>`(SmtSort.IntSort, true)` == true _[verified]_ — returned `true`
  - <a id="/functions/CanCarrySlotObligation/verify/1/row/2"></a>`(SmtSort.IntSort, false)` == false _[verified]_ — returned a value
- **Every other slot family carries no width obligation to lose** _[verified]_ — listed examples checked
  - <a id="/functions/CanCarrySlotObligation/verify/2/row/1"></a>`(SmtSort.RealSort, false)` == true _[verified]_ — returned `true`
  - <a id="/functions/CanCarrySlotObligation/verify/2/row/2"></a>`(SmtSort.RealSort, true)` == true _[verified]_ — returned `true`
  - <a id="/functions/CanCarrySlotObligation/verify/2/row/3"></a>`(SmtSort.BoolSort, false)` == true _[verified]_ — returned `true`
  - <a id="/functions/CanCarrySlotObligation/verify/2/row/4"></a>`(SmtSort.BoolSort, true)` == true _[verified]_ — returned `true`
  - <a id="/functions/CanCarrySlotObligation/verify/2/row/5"></a>`(SmtSort.SeqSort, false)` == true _[verified]_ — returned `true`
  - <a id="/functions/CanCarrySlotObligation/verify/2/row/6"></a>`(SmtSort.SeqSort, true)` == true _[verified]_ — returned `true`
  - <a id="/functions/CanCarrySlotObligation/verify/2/row/7"></a>`(SmtSort.Uninterpreted, false)` == true _[verified]_ — returned `true`
  - <a id="/functions/CanCarrySlotObligation/verify/2/row/8"></a>`(SmtSort.Uninterpreted, true)` == true _[verified]_ — returned `true`

**Evidence:** 5 outcomes · 5 by rows · CC 5

**Mutation:** 4 changes · 4 caught by examples

- `true -> false` (occurrence 1) caught by `Trulic.Verification.SmtEncodingPolicy.CanCarrySlotObligation` ["Every other slot family carries no width obligation to lose", row 1](Trulic.Verification.SmtEncodingPolicy.md#/functions/CanCarrySlotObligation/verify/2/row/1), `Trulic.Verification.SmtEncodingPolicy.CanCarrySlotObligation` ["Every other slot family carries no width obligation to lose", row 2](Trulic.Verification.SmtEncodingPolicy.md#/functions/CanCarrySlotObligation/verify/2/row/2)
- `true -> false` (occurrence 2) caught by `Trulic.Verification.SmtEncodingPolicy.CanCarrySlotObligation` ["Every other slot family carries no width obligation to lose", row 3](Trulic.Verification.SmtEncodingPolicy.md#/functions/CanCarrySlotObligation/verify/2/row/3), `Trulic.Verification.SmtEncodingPolicy.CanCarrySlotObligation` ["Every other slot family carries no width obligation to lose", row 4](Trulic.Verification.SmtEncodingPolicy.md#/functions/CanCarrySlotObligation/verify/2/row/4)
- `true -> false` (occurrence 3) caught by `Trulic.Verification.SmtEncodingPolicy.CanCarrySlotObligation` ["Every other slot family carries no width obligation to lose", row 5](Trulic.Verification.SmtEncodingPolicy.md#/functions/CanCarrySlotObligation/verify/2/row/5), `Trulic.Verification.SmtEncodingPolicy.CanCarrySlotObligation` ["Every other slot family carries no width obligation to lose", row 6](Trulic.Verification.SmtEncodingPolicy.md#/functions/CanCarrySlotObligation/verify/2/row/6)
- `true -> false` (occurrence 4) caught by `Trulic.Verification.SmtEncodingPolicy.CanCarrySlotObligation` ["Every other slot family carries no width obligation to lose", row 7](Trulic.Verification.SmtEncodingPolicy.md#/functions/CanCarrySlotObligation/verify/2/row/7), `Trulic.Verification.SmtEncodingPolicy.CanCarrySlotObligation` ["Every other slot family carries no width obligation to lose", row 8](Trulic.Verification.SmtEncodingPolicy.md#/functions/CanCarrySlotObligation/verify/2/row/8)

<a id="/declarations/function/5265667573616c4f776e6572736869704f66"></a>

### `pure RefusalOwnershipOf`(cause: [RefusalCause](Trulic.Verification.SmtEncodingPolicy.md#/declarations/union/5265667573616c4361757365)): [RefusalOwnership](Trulic.Verification.SmtEncodingPolicy.md#/declarations/union/5265667573616c4f776e657273686970)

Which side of the boundary a refusal cause sits on.

Every missing encoding is the encoder's: an expression form with no case, a
member with no terms to work over, and a column sort with no datatype. The
language-intended causes cover civil conversion and unproved checked
arithmetic definedness. Exact fractional arithmetic has no storage-rounding
refusal; explicit conversions retain their representability obligations.

**Rule:** cases of `cause`

| case | result | shown by |
|---|---|---|
| `CivilConversion` | `RefusalOwnership.LanguageIntended` | ["The language intends an answer a wider encoder would make wrong", row 1](Trulic.Verification.SmtEncodingPolicy.md#/functions/RefusalOwnershipOf/verify/3/row/1) |
| `DefectFreedomUnproven` | `RefusalOwnership.LanguageIntended` | ["The language intends an answer a wider encoder would make wrong", row 2](Trulic.Verification.SmtEncodingPolicy.md#/functions/RefusalOwnershipOf/verify/3/row/2) |
| `UnencodedMatchExpression` | `RefusalOwnership.EncoderOwned` | ["A missing expression case is the encoder's", row 1](Trulic.Verification.SmtEncodingPolicy.md#/functions/RefusalOwnershipOf/verify/1/row/1) |
| `UnencodedExpressionForm` | `RefusalOwnership.EncoderOwned` | ["A missing expression case is the encoder's", row 2](Trulic.Verification.SmtEncodingPolicy.md#/functions/RefusalOwnershipOf/verify/1/row/2) |
| `UnencodedStoredElementProof` | `RefusalOwnership.EncoderOwned` | ["A missing expression case is the encoder's", row 3](Trulic.Verification.SmtEncodingPolicy.md#/functions/RefusalOwnershipOf/verify/1/row/3) |
| `OpaqueEquality` | `RefusalOwnership.EncoderOwned` | ["A missing expression case is the encoder's", row 5](Trulic.Verification.SmtEncodingPolicy.md#/functions/RefusalOwnershipOf/verify/1/row/5) |
| `UnencodedCall` | `RefusalOwnership.EncoderOwned` | ["A missing expression case is the encoder's", row 4](Trulic.Verification.SmtEncodingPolicy.md#/functions/RefusalOwnershipOf/verify/1/row/4) |
| `UnresolvedRejectionProducibility` | `RefusalOwnership.EncoderOwned` | ["A missing expression case is the encoder's", row 6](Trulic.Verification.SmtEncodingPolicy.md#/functions/RefusalOwnershipOf/verify/1/row/6) |
| `UnencodedStringMember` | `RefusalOwnership.EncoderOwned` | ["A missing collection or string encoding is the encoder's", row 1](Trulic.Verification.SmtEncodingPolicy.md#/functions/RefusalOwnershipOf/verify/2/row/1) |
| `UnencodedListMember` | `RefusalOwnership.EncoderOwned` | ["A missing collection or string encoding is the encoder's", row 2](Trulic.Verification.SmtEncodingPolicy.md#/functions/RefusalOwnershipOf/verify/2/row/2) |
| `UnencodedMapMember` | `RefusalOwnership.EncoderOwned` | ["A missing collection or string encoding is the encoder's", row 3](Trulic.Verification.SmtEncodingPolicy.md#/functions/RefusalOwnershipOf/verify/2/row/3) |
| `UnencodedCollectionMember` | `RefusalOwnership.EncoderOwned` | ["A missing collection or string encoding is the encoder's", row 4](Trulic.Verification.SmtEncodingPolicy.md#/functions/RefusalOwnershipOf/verify/2/row/4) |
| `UnencodedCapabilityInput` | `RefusalOwnership.EncoderOwned` | ["A missing collection or string encoding is the encoder's", row 5](Trulic.Verification.SmtEncodingPolicy.md#/functions/RefusalOwnershipOf/verify/2/row/5) |
| `UnencodableTableColumn` | `RefusalOwnership.EncoderOwned` | ["A missing collection or string encoding is the encoder's", row 6](Trulic.Verification.SmtEncodingPolicy.md#/functions/RefusalOwnershipOf/verify/2/row/6) |
| `StringRefinementBeyondEquality` | `RefusalOwnership.EncoderOwned` | ["A missing collection or string encoding is the encoder's", row 7](Trulic.Verification.SmtEncodingPolicy.md#/functions/RefusalOwnershipOf/verify/2/row/7) |

**Verified behaviors:**

- **A missing expression case is the encoder's** _[verified]_ — listed examples checked
  - <a id="/functions/RefusalOwnershipOf/verify/1/row/1"></a>`RefusalCause.UnencodedMatchExpression` == RefusalOwnership.EncoderOwned _[verified]_ — returned a value
  - <a id="/functions/RefusalOwnershipOf/verify/1/row/2"></a>`RefusalCause.UnencodedExpressionForm` == RefusalOwnership.EncoderOwned _[verified]_ — returned a value
  - <a id="/functions/RefusalOwnershipOf/verify/1/row/3"></a>`RefusalCause.UnencodedStoredElementProof` == RefusalOwnership.EncoderOwned _[verified]_ — returned a value
  - <a id="/functions/RefusalOwnershipOf/verify/1/row/4"></a>`RefusalCause.UnencodedCall` == RefusalOwnership.EncoderOwned _[verified]_ — returned a value
  - <a id="/functions/RefusalOwnershipOf/verify/1/row/5"></a>`RefusalCause.OpaqueEquality` == RefusalOwnership.EncoderOwned _[verified]_ — returned a value
  - <a id="/functions/RefusalOwnershipOf/verify/1/row/6"></a>`RefusalCause.UnresolvedRejectionProducibility` == RefusalOwnership.EncoderOwned _[verified]_ — returned a value
- **A missing collection or string encoding is the encoder's** _[verified]_ — listed examples checked
  - <a id="/functions/RefusalOwnershipOf/verify/2/row/1"></a>`RefusalCause.UnencodedStringMember` == RefusalOwnership.EncoderOwned _[verified]_ — returned a value
  - <a id="/functions/RefusalOwnershipOf/verify/2/row/2"></a>`RefusalCause.UnencodedListMember` == RefusalOwnership.EncoderOwned _[verified]_ — returned a value
  - <a id="/functions/RefusalOwnershipOf/verify/2/row/3"></a>`RefusalCause.UnencodedMapMember` == RefusalOwnership.EncoderOwned _[verified]_ — returned a value
  - <a id="/functions/RefusalOwnershipOf/verify/2/row/4"></a>`RefusalCause.UnencodedCollectionMember` == RefusalOwnership.EncoderOwned _[verified]_ — returned a value
  - <a id="/functions/RefusalOwnershipOf/verify/2/row/5"></a>`RefusalCause.UnencodedCapabilityInput` == RefusalOwnership.EncoderOwned _[verified]_ — returned a value
  - <a id="/functions/RefusalOwnershipOf/verify/2/row/6"></a>`RefusalCause.UnencodableTableColumn` == RefusalOwnership.EncoderOwned _[verified]_ — returned a value
  - <a id="/functions/RefusalOwnershipOf/verify/2/row/7"></a>`RefusalCause.StringRefinementBeyondEquality` == RefusalOwnership.EncoderOwned _[verified]_ — returned a value
- **The language intends an answer a wider encoder would make wrong** _[verified]_ — listed examples checked
  - <a id="/functions/RefusalOwnershipOf/verify/3/row/1"></a>`RefusalCause.CivilConversion` == RefusalOwnership.LanguageIntended _[verified]_ — returned a value
  - <a id="/functions/RefusalOwnershipOf/verify/3/row/2"></a>`RefusalCause.DefectFreedomUnproven` == RefusalOwnership.LanguageIntended _[verified]_ — returned a value

**Evidence:** 15 outcomes · 15 by rows · CC 15

**Mutation:** 15 changes · 15 caught by examples

- `RefusalOwnership.LanguageIntended -> RefusalOwnership.EncoderOwned` (occurrence 1) caught by `Trulic.Verification.SmtEncodingPolicy.RefusalOwnershipOf` ["The language intends an answer a wider encoder would make wrong", row 1](Trulic.Verification.SmtEncodingPolicy.md#/functions/RefusalOwnershipOf/verify/3/row/1)
- `RefusalOwnership.LanguageIntended -> RefusalOwnership.EncoderOwned` (occurrence 2) caught by `Trulic.Verification.SmtEncodingPolicy.RefusalOwnershipOf` ["The language intends an answer a wider encoder would make wrong", row 2](Trulic.Verification.SmtEncodingPolicy.md#/functions/RefusalOwnershipOf/verify/3/row/2)
- `RefusalOwnership.EncoderOwned -> RefusalOwnership.LanguageIntended` (occurrence 1) caught by `Trulic.Verification.SmtEncodingPolicy.RefusalOwnershipOf` ["A missing expression case is the encoder's", row 1](Trulic.Verification.SmtEncodingPolicy.md#/functions/RefusalOwnershipOf/verify/1/row/1)
- `RefusalOwnership.EncoderOwned -> RefusalOwnership.LanguageIntended` (occurrence 2) caught by `Trulic.Verification.SmtEncodingPolicy.RefusalOwnershipOf` ["A missing expression case is the encoder's", row 2](Trulic.Verification.SmtEncodingPolicy.md#/functions/RefusalOwnershipOf/verify/1/row/2)
- `RefusalOwnership.EncoderOwned -> RefusalOwnership.LanguageIntended` (occurrence 3) caught by `Trulic.Verification.SmtEncodingPolicy.RefusalOwnershipOf` ["A missing expression case is the encoder's", row 3](Trulic.Verification.SmtEncodingPolicy.md#/functions/RefusalOwnershipOf/verify/1/row/3)
- `RefusalOwnership.EncoderOwned -> RefusalOwnership.LanguageIntended` (occurrence 4) caught by `Trulic.Verification.SmtEncodingPolicy.RefusalOwnershipOf` ["A missing expression case is the encoder's", row 5](Trulic.Verification.SmtEncodingPolicy.md#/functions/RefusalOwnershipOf/verify/1/row/5)
- `RefusalOwnership.EncoderOwned -> RefusalOwnership.LanguageIntended` (occurrence 5) caught by `Trulic.Verification.SmtEncodingPolicy.RefusalOwnershipOf` ["A missing expression case is the encoder's", row 4](Trulic.Verification.SmtEncodingPolicy.md#/functions/RefusalOwnershipOf/verify/1/row/4)
- `RefusalOwnership.EncoderOwned -> RefusalOwnership.LanguageIntended` (occurrence 6) caught by `Trulic.Verification.SmtEncodingPolicy.RefusalOwnershipOf` ["A missing expression case is the encoder's", row 6](Trulic.Verification.SmtEncodingPolicy.md#/functions/RefusalOwnershipOf/verify/1/row/6)
- `RefusalOwnership.EncoderOwned -> RefusalOwnership.LanguageIntended` (occurrence 7) caught by `Trulic.Verification.SmtEncodingPolicy.RefusalOwnershipOf` ["A missing collection or string encoding is the encoder's", row 1](Trulic.Verification.SmtEncodingPolicy.md#/functions/RefusalOwnershipOf/verify/2/row/1)
- `RefusalOwnership.EncoderOwned -> RefusalOwnership.LanguageIntended` (occurrence 8) caught by `Trulic.Verification.SmtEncodingPolicy.RefusalOwnershipOf` ["A missing collection or string encoding is the encoder's", row 2](Trulic.Verification.SmtEncodingPolicy.md#/functions/RefusalOwnershipOf/verify/2/row/2)
- `RefusalOwnership.EncoderOwned -> RefusalOwnership.LanguageIntended` (occurrence 9) caught by `Trulic.Verification.SmtEncodingPolicy.RefusalOwnershipOf` ["A missing collection or string encoding is the encoder's", row 3](Trulic.Verification.SmtEncodingPolicy.md#/functions/RefusalOwnershipOf/verify/2/row/3)
- `RefusalOwnership.EncoderOwned -> RefusalOwnership.LanguageIntended` (occurrence 10) caught by `Trulic.Verification.SmtEncodingPolicy.RefusalOwnershipOf` ["A missing collection or string encoding is the encoder's", row 4](Trulic.Verification.SmtEncodingPolicy.md#/functions/RefusalOwnershipOf/verify/2/row/4)
- `RefusalOwnership.EncoderOwned -> RefusalOwnership.LanguageIntended` (occurrence 11) caught by `Trulic.Verification.SmtEncodingPolicy.RefusalOwnershipOf` ["A missing collection or string encoding is the encoder's", row 5](Trulic.Verification.SmtEncodingPolicy.md#/functions/RefusalOwnershipOf/verify/2/row/5)
- `RefusalOwnership.EncoderOwned -> RefusalOwnership.LanguageIntended` (occurrence 12) caught by `Trulic.Verification.SmtEncodingPolicy.RefusalOwnershipOf` ["A missing collection or string encoding is the encoder's", row 6](Trulic.Verification.SmtEncodingPolicy.md#/functions/RefusalOwnershipOf/verify/2/row/6)
- `RefusalOwnership.EncoderOwned -> RefusalOwnership.LanguageIntended` (occurrence 13) caught by `Trulic.Verification.SmtEncodingPolicy.RefusalOwnershipOf` ["A missing collection or string encoding is the encoder's", row 7](Trulic.Verification.SmtEncodingPolicy.md#/functions/RefusalOwnershipOf/verify/2/row/7)

<a id="/declarations/function/486173446563696d616c446f6d61696e"></a>

### `pure HasDecimalDomain`(typeName: `String`): `Boolean`

A runtime Decimal representation carries bounds; Rational arithmetic does not.

**Rule:** `typeName == "Decimal"`

**Verified behaviors:**

- **representation bounds** _[verified]_ — listed examples checked
  - <a id="/functions/HasDecimalDomain/verify/1/row/1"></a>`"Decimal"` == true _[verified]_ — returned a value
  - <a id="/functions/HasDecimalDomain/verify/1/row/2"></a>`"Rational"` == false _[verified]_ — returned a value
  - <a id="/functions/HasDecimalDomain/verify/1/row/3"></a>`"Integer"` == false _[verified]_ — returned a value

**Evidence:** no branch outcomes to cover · CC 1

**Mutation:** 1 change · 1 caught by examples

- `== -> !=` (occurrence 1) caught by `Trulic.Verification.SmtEncodingPolicy.HasDecimalDomain` ["representation bounds", row 1](Trulic.Verification.SmtEncodingPolicy.md#/functions/HasDecimalDomain/verify/1/row/1), `Trulic.Verification.SmtEncodingPolicy.HasDecimalDomain` ["representation bounds", row 2](Trulic.Verification.SmtEncodingPolicy.md#/functions/HasDecimalDomain/verify/1/row/2), `Trulic.Verification.SmtEncodingPolicy.HasDecimalDomain` ["representation bounds", row 3](Trulic.Verification.SmtEncodingPolicy.md#/functions/HasDecimalDomain/verify/1/row/3)

<a id="/declarations/function/53697a65486173486f73745769647468"></a>

### `pure SizeHasHostWidth`(receiver: `String`, member: `String`): `Boolean`

Supplied host collections and text expose a signed 32-bit length.

**Rule:** `member == "Length" && (receiver == "String" || receiver == "Bytes" || receiver == "List" || receiver == "Map" || receiver == "Set")`

**Verified behaviors:**

- **size projection ownership** _[verified]_ — listed examples checked
  - <a id="/functions/SizeHasHostWidth/verify/1/row/1"></a>`(receiver: "String", member: "Length")` == true _[verified]_ — returned a value
  - <a id="/functions/SizeHasHostWidth/verify/1/row/2"></a>`(receiver: "Bytes", member: "Length")` == true _[verified]_ — returned a value
  - <a id="/functions/SizeHasHostWidth/verify/1/row/3"></a>`(receiver: "List", member: "Length")` == true _[verified]_ — returned a value
  - <a id="/functions/SizeHasHostWidth/verify/1/row/4"></a>`(receiver: "Map", member: "Length")` == true _[verified]_ — returned a value
  - <a id="/functions/SizeHasHostWidth/verify/1/row/5"></a>`(receiver: "Set", member: "Length")` == true _[verified]_ — returned a value
  - <a id="/functions/SizeHasHostWidth/verify/1/row/6"></a>`(receiver: "Wallet", member: "Length")` == false _[verified]_ — returned a value
  - <a id="/functions/SizeHasHostWidth/verify/1/row/7"></a>`(receiver: "Rational", member: "Length")` == false _[verified]_ — returned a value
  - <a id="/functions/SizeHasHostWidth/verify/1/row/8"></a>`(receiver: "String", member: "Value")` == false _[verified]_ — returned a value

**Evidence:** no branch outcomes to cover · CC 1

**Mutation:** 12 changes · 12 caught by examples

- `(receiver: String, member: String) -> (member: String, receiver: String)` (occurrence 1) caught by `Trulic.Verification.SmtEncodingPolicy.SizeHasHostWidth` ["size projection ownership", row 1](Trulic.Verification.SmtEncodingPolicy.md#/functions/SizeHasHostWidth/verify/1/row/1), `Trulic.Verification.SmtEncodingPolicy.SizeHasHostWidth` ["size projection ownership", row 2](Trulic.Verification.SmtEncodingPolicy.md#/functions/SizeHasHostWidth/verify/1/row/2), `Trulic.Verification.SmtEncodingPolicy.SizeHasHostWidth` ["size projection ownership", row 3](Trulic.Verification.SmtEncodingPolicy.md#/functions/SizeHasHostWidth/verify/1/row/3), `Trulic.Verification.SmtEncodingPolicy.SizeHasHostWidth` ["size projection ownership", row 4](Trulic.Verification.SmtEncodingPolicy.md#/functions/SizeHasHostWidth/verify/1/row/4), `Trulic.Verification.SmtEncodingPolicy.SizeHasHostWidth` ["size projection ownership", row 5](Trulic.Verification.SmtEncodingPolicy.md#/functions/SizeHasHostWidth/verify/1/row/5)
- `&& -> ||` (occurrence 1) caught by `Trulic.Verification.SmtEncodingPolicy.SizeHasHostWidth` ["size projection ownership", row 6](Trulic.Verification.SmtEncodingPolicy.md#/functions/SizeHasHostWidth/verify/1/row/6), `Trulic.Verification.SmtEncodingPolicy.SizeHasHostWidth` ["size projection ownership", row 7](Trulic.Verification.SmtEncodingPolicy.md#/functions/SizeHasHostWidth/verify/1/row/7), `Trulic.Verification.SmtEncodingPolicy.SizeHasHostWidth` ["size projection ownership", row 8](Trulic.Verification.SmtEncodingPolicy.md#/functions/SizeHasHostWidth/verify/1/row/8)
- `== -> !=` (occurrence 1) caught by `Trulic.Verification.SmtEncodingPolicy.SizeHasHostWidth` ["size projection ownership", row 1](Trulic.Verification.SmtEncodingPolicy.md#/functions/SizeHasHostWidth/verify/1/row/1), `Trulic.Verification.SmtEncodingPolicy.SizeHasHostWidth` ["size projection ownership", row 2](Trulic.Verification.SmtEncodingPolicy.md#/functions/SizeHasHostWidth/verify/1/row/2), `Trulic.Verification.SmtEncodingPolicy.SizeHasHostWidth` ["size projection ownership", row 3](Trulic.Verification.SmtEncodingPolicy.md#/functions/SizeHasHostWidth/verify/1/row/3), `Trulic.Verification.SmtEncodingPolicy.SizeHasHostWidth` ["size projection ownership", row 4](Trulic.Verification.SmtEncodingPolicy.md#/functions/SizeHasHostWidth/verify/1/row/4), `Trulic.Verification.SmtEncodingPolicy.SizeHasHostWidth` ["size projection ownership", row 5](Trulic.Verification.SmtEncodingPolicy.md#/functions/SizeHasHostWidth/verify/1/row/5), `Trulic.Verification.SmtEncodingPolicy.SizeHasHostWidth` ["size projection ownership", row 8](Trulic.Verification.SmtEncodingPolicy.md#/functions/SizeHasHostWidth/verify/1/row/8)
- `|| -> &&` (occurrence 1) caught by `Trulic.Verification.SmtEncodingPolicy.SizeHasHostWidth` ["size projection ownership", row 1](Trulic.Verification.SmtEncodingPolicy.md#/functions/SizeHasHostWidth/verify/1/row/1), `Trulic.Verification.SmtEncodingPolicy.SizeHasHostWidth` ["size projection ownership", row 2](Trulic.Verification.SmtEncodingPolicy.md#/functions/SizeHasHostWidth/verify/1/row/2), `Trulic.Verification.SmtEncodingPolicy.SizeHasHostWidth` ["size projection ownership", row 3](Trulic.Verification.SmtEncodingPolicy.md#/functions/SizeHasHostWidth/verify/1/row/3), `Trulic.Verification.SmtEncodingPolicy.SizeHasHostWidth` ["size projection ownership", row 4](Trulic.Verification.SmtEncodingPolicy.md#/functions/SizeHasHostWidth/verify/1/row/4), `Trulic.Verification.SmtEncodingPolicy.SizeHasHostWidth` ["size projection ownership", row 5](Trulic.Verification.SmtEncodingPolicy.md#/functions/SizeHasHostWidth/verify/1/row/5)
- `|| -> &&` (occurrence 2) caught by `Trulic.Verification.SmtEncodingPolicy.SizeHasHostWidth` ["size projection ownership", row 1](Trulic.Verification.SmtEncodingPolicy.md#/functions/SizeHasHostWidth/verify/1/row/1), `Trulic.Verification.SmtEncodingPolicy.SizeHasHostWidth` ["size projection ownership", row 2](Trulic.Verification.SmtEncodingPolicy.md#/functions/SizeHasHostWidth/verify/1/row/2), `Trulic.Verification.SmtEncodingPolicy.SizeHasHostWidth` ["size projection ownership", row 3](Trulic.Verification.SmtEncodingPolicy.md#/functions/SizeHasHostWidth/verify/1/row/3), `Trulic.Verification.SmtEncodingPolicy.SizeHasHostWidth` ["size projection ownership", row 4](Trulic.Verification.SmtEncodingPolicy.md#/functions/SizeHasHostWidth/verify/1/row/4)
- `|| -> &&` (occurrence 3) caught by `Trulic.Verification.SmtEncodingPolicy.SizeHasHostWidth` ["size projection ownership", row 1](Trulic.Verification.SmtEncodingPolicy.md#/functions/SizeHasHostWidth/verify/1/row/1), `Trulic.Verification.SmtEncodingPolicy.SizeHasHostWidth` ["size projection ownership", row 2](Trulic.Verification.SmtEncodingPolicy.md#/functions/SizeHasHostWidth/verify/1/row/2), `Trulic.Verification.SmtEncodingPolicy.SizeHasHostWidth` ["size projection ownership", row 3](Trulic.Verification.SmtEncodingPolicy.md#/functions/SizeHasHostWidth/verify/1/row/3)
- `|| -> &&` (occurrence 4) caught by `Trulic.Verification.SmtEncodingPolicy.SizeHasHostWidth` ["size projection ownership", row 1](Trulic.Verification.SmtEncodingPolicy.md#/functions/SizeHasHostWidth/verify/1/row/1), `Trulic.Verification.SmtEncodingPolicy.SizeHasHostWidth` ["size projection ownership", row 2](Trulic.Verification.SmtEncodingPolicy.md#/functions/SizeHasHostWidth/verify/1/row/2)
- `== -> !=` (occurrence 2) caught by `Trulic.Verification.SmtEncodingPolicy.SizeHasHostWidth` ["size projection ownership", row 1](Trulic.Verification.SmtEncodingPolicy.md#/functions/SizeHasHostWidth/verify/1/row/1), `Trulic.Verification.SmtEncodingPolicy.SizeHasHostWidth` ["size projection ownership", row 6](Trulic.Verification.SmtEncodingPolicy.md#/functions/SizeHasHostWidth/verify/1/row/6), `Trulic.Verification.SmtEncodingPolicy.SizeHasHostWidth` ["size projection ownership", row 7](Trulic.Verification.SmtEncodingPolicy.md#/functions/SizeHasHostWidth/verify/1/row/7)
- `== -> !=` (occurrence 3) caught by `Trulic.Verification.SmtEncodingPolicy.SizeHasHostWidth` ["size projection ownership", row 2](Trulic.Verification.SmtEncodingPolicy.md#/functions/SizeHasHostWidth/verify/1/row/2), `Trulic.Verification.SmtEncodingPolicy.SizeHasHostWidth` ["size projection ownership", row 6](Trulic.Verification.SmtEncodingPolicy.md#/functions/SizeHasHostWidth/verify/1/row/6), `Trulic.Verification.SmtEncodingPolicy.SizeHasHostWidth` ["size projection ownership", row 7](Trulic.Verification.SmtEncodingPolicy.md#/functions/SizeHasHostWidth/verify/1/row/7)
- `== -> !=` (occurrence 4) caught by `Trulic.Verification.SmtEncodingPolicy.SizeHasHostWidth` ["size projection ownership", row 3](Trulic.Verification.SmtEncodingPolicy.md#/functions/SizeHasHostWidth/verify/1/row/3), `Trulic.Verification.SmtEncodingPolicy.SizeHasHostWidth` ["size projection ownership", row 6](Trulic.Verification.SmtEncodingPolicy.md#/functions/SizeHasHostWidth/verify/1/row/6), `Trulic.Verification.SmtEncodingPolicy.SizeHasHostWidth` ["size projection ownership", row 7](Trulic.Verification.SmtEncodingPolicy.md#/functions/SizeHasHostWidth/verify/1/row/7)
- `== -> !=` (occurrence 5) caught by `Trulic.Verification.SmtEncodingPolicy.SizeHasHostWidth` ["size projection ownership", row 4](Trulic.Verification.SmtEncodingPolicy.md#/functions/SizeHasHostWidth/verify/1/row/4), `Trulic.Verification.SmtEncodingPolicy.SizeHasHostWidth` ["size projection ownership", row 6](Trulic.Verification.SmtEncodingPolicy.md#/functions/SizeHasHostWidth/verify/1/row/6), `Trulic.Verification.SmtEncodingPolicy.SizeHasHostWidth` ["size projection ownership", row 7](Trulic.Verification.SmtEncodingPolicy.md#/functions/SizeHasHostWidth/verify/1/row/7)
- `== -> !=` (occurrence 6) caught by `Trulic.Verification.SmtEncodingPolicy.SizeHasHostWidth` ["size projection ownership", row 5](Trulic.Verification.SmtEncodingPolicy.md#/functions/SizeHasHostWidth/verify/1/row/5), `Trulic.Verification.SmtEncodingPolicy.SizeHasHostWidth` ["size projection ownership", row 6](Trulic.Verification.SmtEncodingPolicy.md#/functions/SizeHasHostWidth/verify/1/row/6), `Trulic.Verification.SmtEncodingPolicy.SizeHasHostWidth` ["size projection ownership", row 7](Trulic.Verification.SmtEncodingPolicy.md#/functions/SizeHasHostWidth/verify/1/row/7)

<a id="/declarations/function/54696d656c696e654f66"></a>

### `pure TimelineOf`(typeName: `String`): [Timeline](Trulic.Verification.SmtEncodingPolicy.md#/declarations/enum/54696d656c696e65)

**Rule:** cases of `typeName`

| case | result | shown by |
|---|---|---|
| `"Instant"` | `Timeline.EpochTicks` | ["time arithmetic", row 1](Trulic.Verification.SmtEncodingPolicy.md#/functions/IsTimeline/verify/1/row/1), ["The timeline names count, so they reach the Int sort", row 1](Trulic.Verification.SmtEncodingPolicy.md#/functions/SortFamily/verify/2/row/1), ["the unit and origin", row 1](Trulic.Verification.SmtEncodingPolicy.md#/functions/TimelineOf/verify/1/row/1) |
| `"Date"` | `Timeline.EpochDays` | ["time arithmetic", row 2](Trulic.Verification.SmtEncodingPolicy.md#/functions/IsTimeline/verify/1/row/2), ["The timeline names count, so they reach the Int sort", row 3](Trulic.Verification.SmtEncodingPolicy.md#/functions/SortFamily/verify/2/row/3), ["the unit and origin", row 2](Trulic.Verification.SmtEncodingPolicy.md#/functions/TimelineOf/verify/1/row/2) |
| `"Time"` | `Timeline.MidnightTicks` | ["time arithmetic", row 3](Trulic.Verification.SmtEncodingPolicy.md#/functions/IsTimeline/verify/1/row/3), ["The timeline names count, so they reach the Int sort", row 4](Trulic.Verification.SmtEncodingPolicy.md#/functions/SortFamily/verify/2/row/4), ["the unit and origin", row 3](Trulic.Verification.SmtEncodingPolicy.md#/functions/TimelineOf/verify/1/row/3) |
| `"Duration"` | `Timeline.DurationTicks` | ["time arithmetic", row 4](Trulic.Verification.SmtEncodingPolicy.md#/functions/IsTimeline/verify/1/row/4), ["The timeline names count, so they reach the Int sort", row 2](Trulic.Verification.SmtEncodingPolicy.md#/functions/SortFamily/verify/2/row/2), ["the unit and origin", row 4](Trulic.Verification.SmtEncodingPolicy.md#/functions/TimelineOf/verify/1/row/4) |
| `_` | `Timeline.Other` | ["time arithmetic", row 5](Trulic.Verification.SmtEncodingPolicy.md#/functions/IsTimeline/verify/1/row/5), ["time arithmetic", row 6](Trulic.Verification.SmtEncodingPolicy.md#/functions/IsTimeline/verify/1/row/6), ["Calendar, zone and datetime work is not linear, so it refuses", row 1](Trulic.Verification.SmtEncodingPolicy.md#/functions/SortFamily/verify/3/row/1), ["Calendar, zone and datetime work is not linear, so it refuses", row 2](Trulic.Verification.SmtEncodingPolicy.md#/functions/SortFamily/verify/3/row/2), ["Calendar, zone and datetime work is not linear, so it refuses", row 3](Trulic.Verification.SmtEncodingPolicy.md#/functions/SortFamily/verify/3/row/3), ["Calendar, zone and datetime work is not linear, so it refuses", row 4](Trulic.Verification.SmtEncodingPolicy.md#/functions/SortFamily/verify/3/row/4), ["Calendar, zone and datetime work is not linear, so it refuses", row 5](Trulic.Verification.SmtEncodingPolicy.md#/functions/SortFamily/verify/3/row/5), ["Sort classification", row 5](Trulic.Verification.SmtEncodingPolicy.md#/functions/SortFamily/verify/1/row/5), ["Sort classification", row 6](Trulic.Verification.SmtEncodingPolicy.md#/functions/SortFamily/verify/1/row/6), ["Sort classification", row 8](Trulic.Verification.SmtEncodingPolicy.md#/functions/SortFamily/verify/1/row/8), ["the unit and origin", row 5](Trulic.Verification.SmtEncodingPolicy.md#/functions/TimelineOf/verify/1/row/5), ["the unit and origin", row 6](Trulic.Verification.SmtEncodingPolicy.md#/functions/TimelineOf/verify/1/row/6), ["the unit and origin", row 7](Trulic.Verification.SmtEncodingPolicy.md#/functions/TimelineOf/verify/1/row/7), ["Containers, envelopes, unions and type parameters refuse", row 2](Trulic.Verification.SmtEncodingPolicy.md#/functions/UndeclaredEquality/verify/3/row/2), ["Containers, envelopes, unions and type parameters refuse", row 3](Trulic.Verification.SmtEncodingPolicy.md#/functions/UndeclaredEquality/verify/3/row/3), ["Containers, envelopes, unions and type parameters refuse", row 4](Trulic.Verification.SmtEncodingPolicy.md#/functions/UndeclaredEquality/verify/3/row/4), ["Containers, envelopes, unions and type parameters refuse", row 5](Trulic.Verification.SmtEncodingPolicy.md#/functions/UndeclaredEquality/verify/3/row/5), ["Containers, envelopes, unions and type parameters refuse", row 6](Trulic.Verification.SmtEncodingPolicy.md#/functions/UndeclaredEquality/verify/3/row/6), ["Containers, envelopes, unions and type parameters refuse", row 7](Trulic.Verification.SmtEncodingPolicy.md#/functions/UndeclaredEquality/verify/3/row/7), ["Containers, envelopes, unions and type parameters refuse", row 8](Trulic.Verification.SmtEncodingPolicy.md#/functions/UndeclaredEquality/verify/3/row/8) |

**Called by Trulic functions:** [Trulic.Verification.SmtEncodingPolicy.IsTimeline](Trulic.Verification.SmtEncodingPolicy.md#/declarations/function/497354696d656c696e65)

**Verified behaviors:**

- **the unit and origin** _[verified]_ — listed examples checked
  - <a id="/functions/TimelineOf/verify/1/row/1"></a>`"Instant"` == Timeline.EpochTicks _[verified]_ — returned a value
  - <a id="/functions/TimelineOf/verify/1/row/2"></a>`"Date"` == Timeline.EpochDays _[verified]_ — returned a value
  - <a id="/functions/TimelineOf/verify/1/row/3"></a>`"Time"` == Timeline.MidnightTicks _[verified]_ — returned a value
  - <a id="/functions/TimelineOf/verify/1/row/4"></a>`"Duration"` == Timeline.DurationTicks _[verified]_ — returned a value
  - <a id="/functions/TimelineOf/verify/1/row/5"></a>`"Integer"` == Timeline.Other _[verified]_ — returned a value
  - <a id="/functions/TimelineOf/verify/1/row/6"></a>`"LocalDateTime"` == Timeline.Other _[verified]_ — returned a value
  - <a id="/functions/TimelineOf/verify/1/row/7"></a>`"CalendarDuration"` == Timeline.Other _[verified]_ — returned a value

**Evidence:** 5 outcomes · 5 by rows · CC 5

**Mutation:** 5 changes · 5 caught by examples

- `Timeline.EpochTicks -> Timeline.EpochDays` (occurrence 1) caught by `Trulic.Verification.SmtEncodingPolicy.TimelineOf` ["the unit and origin", row 1](Trulic.Verification.SmtEncodingPolicy.md#/functions/TimelineOf/verify/1/row/1)
- `Timeline.EpochDays -> Timeline.MidnightTicks` (occurrence 1) caught by `Trulic.Verification.SmtEncodingPolicy.TimelineOf` ["the unit and origin", row 2](Trulic.Verification.SmtEncodingPolicy.md#/functions/TimelineOf/verify/1/row/2)
- `Timeline.MidnightTicks -> Timeline.DurationTicks` (occurrence 1) caught by `Trulic.Verification.SmtEncodingPolicy.TimelineOf` ["the unit and origin", row 3](Trulic.Verification.SmtEncodingPolicy.md#/functions/TimelineOf/verify/1/row/3)
- `Timeline.DurationTicks -> Timeline.Other` (occurrence 1) caught by `Trulic.Verification.SmtEncodingPolicy.IsTimeline` ["time arithmetic", row 4](Trulic.Verification.SmtEncodingPolicy.md#/functions/IsTimeline/verify/1/row/4), `Trulic.Verification.SmtEncodingPolicy.SortFamily` ["The timeline names count, so they reach the Int sort", row 2](Trulic.Verification.SmtEncodingPolicy.md#/functions/SortFamily/verify/2/row/2), `Trulic.Verification.SmtEncodingPolicy.TimelineOf` ["the unit and origin", row 4](Trulic.Verification.SmtEncodingPolicy.md#/functions/TimelineOf/verify/1/row/4)
- `Timeline.Other -> Timeline.EpochTicks` (occurrence 1) caught by `Trulic.Verification.SmtEncodingPolicy.IsTimeline` ["time arithmetic", row 5](Trulic.Verification.SmtEncodingPolicy.md#/functions/IsTimeline/verify/1/row/5), `Trulic.Verification.SmtEncodingPolicy.IsTimeline` ["time arithmetic", row 6](Trulic.Verification.SmtEncodingPolicy.md#/functions/IsTimeline/verify/1/row/6), `Trulic.Verification.SmtEncodingPolicy.SortFamily` ["Calendar, zone and datetime work is not linear, so it refuses", row 1](Trulic.Verification.SmtEncodingPolicy.md#/functions/SortFamily/verify/3/row/1), `Trulic.Verification.SmtEncodingPolicy.SortFamily` ["Calendar, zone and datetime work is not linear, so it refuses", row 2](Trulic.Verification.SmtEncodingPolicy.md#/functions/SortFamily/verify/3/row/2), `Trulic.Verification.SmtEncodingPolicy.SortFamily` ["Calendar, zone and datetime work is not linear, so it refuses", row 3](Trulic.Verification.SmtEncodingPolicy.md#/functions/SortFamily/verify/3/row/3), `Trulic.Verification.SmtEncodingPolicy.SortFamily` ["Calendar, zone and datetime work is not linear, so it refuses", row 4](Trulic.Verification.SmtEncodingPolicy.md#/functions/SortFamily/verify/3/row/4), `Trulic.Verification.SmtEncodingPolicy.SortFamily` ["Calendar, zone and datetime work is not linear, so it refuses", row 5](Trulic.Verification.SmtEncodingPolicy.md#/functions/SortFamily/verify/3/row/5), `Trulic.Verification.SmtEncodingPolicy.SortFamily` ["Sort classification", row 5](Trulic.Verification.SmtEncodingPolicy.md#/functions/SortFamily/verify/1/row/5), `Trulic.Verification.SmtEncodingPolicy.SortFamily` ["Sort classification", row 6](Trulic.Verification.SmtEncodingPolicy.md#/functions/SortFamily/verify/1/row/6), `Trulic.Verification.SmtEncodingPolicy.SortFamily` ["Sort classification", row 8](Trulic.Verification.SmtEncodingPolicy.md#/functions/SortFamily/verify/1/row/8), `Trulic.Verification.SmtEncodingPolicy.TimelineOf` ["the unit and origin", row 5](Trulic.Verification.SmtEncodingPolicy.md#/functions/TimelineOf/verify/1/row/5), `Trulic.Verification.SmtEncodingPolicy.TimelineOf` ["the unit and origin", row 6](Trulic.Verification.SmtEncodingPolicy.md#/functions/TimelineOf/verify/1/row/6), `Trulic.Verification.SmtEncodingPolicy.TimelineOf` ["the unit and origin", row 7](Trulic.Verification.SmtEncodingPolicy.md#/functions/TimelineOf/verify/1/row/7), `Trulic.Verification.SmtEncodingPolicy.UndeclaredEquality` ["Containers, envelopes, unions and type parameters refuse", row 2](Trulic.Verification.SmtEncodingPolicy.md#/functions/UndeclaredEquality/verify/3/row/2), `Trulic.Verification.SmtEncodingPolicy.UndeclaredEquality` ["Containers, envelopes, unions and type parameters refuse", row 3](Trulic.Verification.SmtEncodingPolicy.md#/functions/UndeclaredEquality/verify/3/row/3), `Trulic.Verification.SmtEncodingPolicy.UndeclaredEquality` ["Containers, envelopes, unions and type parameters refuse", row 4](Trulic.Verification.SmtEncodingPolicy.md#/functions/UndeclaredEquality/verify/3/row/4), `Trulic.Verification.SmtEncodingPolicy.UndeclaredEquality` ["Containers, envelopes, unions and type parameters refuse", row 5](Trulic.Verification.SmtEncodingPolicy.md#/functions/UndeclaredEquality/verify/3/row/5), `Trulic.Verification.SmtEncodingPolicy.UndeclaredEquality` ["Containers, envelopes, unions and type parameters refuse", row 6](Trulic.Verification.SmtEncodingPolicy.md#/functions/UndeclaredEquality/verify/3/row/6), `Trulic.Verification.SmtEncodingPolicy.UndeclaredEquality` ["Containers, envelopes, unions and type parameters refuse", row 7](Trulic.Verification.SmtEncodingPolicy.md#/functions/UndeclaredEquality/verify/3/row/7), `Trulic.Verification.SmtEncodingPolicy.UndeclaredEquality` ["Containers, envelopes, unions and type parameters refuse", row 8](Trulic.Verification.SmtEncodingPolicy.md#/functions/UndeclaredEquality/verify/3/row/8)

<a id="/declarations/function/497354696d656c696e65"></a>

### `pure IsTimeline`(typeName: `String`): `Boolean`

**Rule:** `TimelineOf(typeName) != Timeline.Other`

**Calls:** [Trulic.Verification.SmtEncodingPolicy.TimelineOf](Trulic.Verification.SmtEncodingPolicy.md#/declarations/function/54696d656c696e654f66)

**Called by Trulic functions:** [Trulic.Verification.SmtEncodingPolicy.SortFamily](Trulic.Verification.SmtEncodingPolicy.md#/declarations/function/536f727446616d696c79)

**Verified behaviors:**

- **time arithmetic** _[verified]_ — listed examples checked
  - <a id="/functions/IsTimeline/verify/1/row/1"></a>`"Instant"` == true _[verified]_ — returned a value
  - <a id="/functions/IsTimeline/verify/1/row/2"></a>`"Date"` == true _[verified]_ — returned a value
  - <a id="/functions/IsTimeline/verify/1/row/3"></a>`"Time"` == true _[verified]_ — returned a value
  - <a id="/functions/IsTimeline/verify/1/row/4"></a>`"Duration"` == true _[verified]_ — returned a value
  - <a id="/functions/IsTimeline/verify/1/row/5"></a>`"LocalDateTime"` == false _[verified]_ — returned a value
  - <a id="/functions/IsTimeline/verify/1/row/6"></a>`"Integer"` == false _[verified]_ — returned a value

**Evidence:** no branch outcomes to cover · CC 1

**Mutation:** 2 changes · 2 caught by examples

- `!= -> ==` (occurrence 1) caught by `Trulic.Verification.SmtEncodingPolicy.IsTimeline` ["time arithmetic", row 1](Trulic.Verification.SmtEncodingPolicy.md#/functions/IsTimeline/verify/1/row/1), `Trulic.Verification.SmtEncodingPolicy.IsTimeline` ["time arithmetic", row 2](Trulic.Verification.SmtEncodingPolicy.md#/functions/IsTimeline/verify/1/row/2), `Trulic.Verification.SmtEncodingPolicy.IsTimeline` ["time arithmetic", row 3](Trulic.Verification.SmtEncodingPolicy.md#/functions/IsTimeline/verify/1/row/3), `Trulic.Verification.SmtEncodingPolicy.IsTimeline` ["time arithmetic", row 4](Trulic.Verification.SmtEncodingPolicy.md#/functions/IsTimeline/verify/1/row/4), `Trulic.Verification.SmtEncodingPolicy.IsTimeline` ["time arithmetic", row 5](Trulic.Verification.SmtEncodingPolicy.md#/functions/IsTimeline/verify/1/row/5), `Trulic.Verification.SmtEncodingPolicy.IsTimeline` ["time arithmetic", row 6](Trulic.Verification.SmtEncodingPolicy.md#/functions/IsTimeline/verify/1/row/6), `Trulic.Verification.SmtEncodingPolicy.SortFamily` ["Calendar, zone and datetime work is not linear, so it refuses", row 1](Trulic.Verification.SmtEncodingPolicy.md#/functions/SortFamily/verify/3/row/1), `Trulic.Verification.SmtEncodingPolicy.SortFamily` ["Calendar, zone and datetime work is not linear, so it refuses", row 2](Trulic.Verification.SmtEncodingPolicy.md#/functions/SortFamily/verify/3/row/2), `Trulic.Verification.SmtEncodingPolicy.SortFamily` ["Calendar, zone and datetime work is not linear, so it refuses", row 3](Trulic.Verification.SmtEncodingPolicy.md#/functions/SortFamily/verify/3/row/3), `Trulic.Verification.SmtEncodingPolicy.SortFamily` ["Calendar, zone and datetime work is not linear, so it refuses", row 4](Trulic.Verification.SmtEncodingPolicy.md#/functions/SortFamily/verify/3/row/4), `Trulic.Verification.SmtEncodingPolicy.SortFamily` ["Calendar, zone and datetime work is not linear, so it refuses", row 5](Trulic.Verification.SmtEncodingPolicy.md#/functions/SortFamily/verify/3/row/5), `Trulic.Verification.SmtEncodingPolicy.SortFamily` ["Sort classification", row 5](Trulic.Verification.SmtEncodingPolicy.md#/functions/SortFamily/verify/1/row/5), `Trulic.Verification.SmtEncodingPolicy.SortFamily` ["Sort classification", row 6](Trulic.Verification.SmtEncodingPolicy.md#/functions/SortFamily/verify/1/row/6), `Trulic.Verification.SmtEncodingPolicy.SortFamily` ["Sort classification", row 8](Trulic.Verification.SmtEncodingPolicy.md#/functions/SortFamily/verify/1/row/8), `Trulic.Verification.SmtEncodingPolicy.SortFamily` ["The timeline names count, so they reach the Int sort", row 1](Trulic.Verification.SmtEncodingPolicy.md#/functions/SortFamily/verify/2/row/1), `Trulic.Verification.SmtEncodingPolicy.SortFamily` ["The timeline names count, so they reach the Int sort", row 2](Trulic.Verification.SmtEncodingPolicy.md#/functions/SortFamily/verify/2/row/2), `Trulic.Verification.SmtEncodingPolicy.SortFamily` ["The timeline names count, so they reach the Int sort", row 3](Trulic.Verification.SmtEncodingPolicy.md#/functions/SortFamily/verify/2/row/3), `Trulic.Verification.SmtEncodingPolicy.SortFamily` ["The timeline names count, so they reach the Int sort", row 4](Trulic.Verification.SmtEncodingPolicy.md#/functions/SortFamily/verify/2/row/4), `Trulic.Verification.SmtEncodingPolicy.UndeclaredEquality` ["Containers, envelopes, unions and type parameters refuse", row 2](Trulic.Verification.SmtEncodingPolicy.md#/functions/UndeclaredEquality/verify/3/row/2), `Trulic.Verification.SmtEncodingPolicy.UndeclaredEquality` ["Containers, envelopes, unions and type parameters refuse", row 3](Trulic.Verification.SmtEncodingPolicy.md#/functions/UndeclaredEquality/verify/3/row/3), `Trulic.Verification.SmtEncodingPolicy.UndeclaredEquality` ["Containers, envelopes, unions and type parameters refuse", row 4](Trulic.Verification.SmtEncodingPolicy.md#/functions/UndeclaredEquality/verify/3/row/4), `Trulic.Verification.SmtEncodingPolicy.UndeclaredEquality` ["Containers, envelopes, unions and type parameters refuse", row 5](Trulic.Verification.SmtEncodingPolicy.md#/functions/UndeclaredEquality/verify/3/row/5), `Trulic.Verification.SmtEncodingPolicy.UndeclaredEquality` ["Containers, envelopes, unions and type parameters refuse", row 6](Trulic.Verification.SmtEncodingPolicy.md#/functions/UndeclaredEquality/verify/3/row/6), `Trulic.Verification.SmtEncodingPolicy.UndeclaredEquality` ["Containers, envelopes, unions and type parameters refuse", row 7](Trulic.Verification.SmtEncodingPolicy.md#/functions/UndeclaredEquality/verify/3/row/7), `Trulic.Verification.SmtEncodingPolicy.UndeclaredEquality` ["Containers, envelopes, unions and type parameters refuse", row 8](Trulic.Verification.SmtEncodingPolicy.md#/functions/UndeclaredEquality/verify/3/row/8)
- `Timeline.Other -> Timeline.EpochTicks` (occurrence 1) caught by `Trulic.Verification.SmtEncodingPolicy.IsTimeline` ["time arithmetic", row 1](Trulic.Verification.SmtEncodingPolicy.md#/functions/IsTimeline/verify/1/row/1), `Trulic.Verification.SmtEncodingPolicy.IsTimeline` ["time arithmetic", row 5](Trulic.Verification.SmtEncodingPolicy.md#/functions/IsTimeline/verify/1/row/5), `Trulic.Verification.SmtEncodingPolicy.IsTimeline` ["time arithmetic", row 6](Trulic.Verification.SmtEncodingPolicy.md#/functions/IsTimeline/verify/1/row/6), `Trulic.Verification.SmtEncodingPolicy.SortFamily` ["Calendar, zone and datetime work is not linear, so it refuses", row 1](Trulic.Verification.SmtEncodingPolicy.md#/functions/SortFamily/verify/3/row/1), `Trulic.Verification.SmtEncodingPolicy.SortFamily` ["Calendar, zone and datetime work is not linear, so it refuses", row 2](Trulic.Verification.SmtEncodingPolicy.md#/functions/SortFamily/verify/3/row/2), `Trulic.Verification.SmtEncodingPolicy.SortFamily` ["Calendar, zone and datetime work is not linear, so it refuses", row 3](Trulic.Verification.SmtEncodingPolicy.md#/functions/SortFamily/verify/3/row/3), `Trulic.Verification.SmtEncodingPolicy.SortFamily` ["Calendar, zone and datetime work is not linear, so it refuses", row 4](Trulic.Verification.SmtEncodingPolicy.md#/functions/SortFamily/verify/3/row/4), `Trulic.Verification.SmtEncodingPolicy.SortFamily` ["Calendar, zone and datetime work is not linear, so it refuses", row 5](Trulic.Verification.SmtEncodingPolicy.md#/functions/SortFamily/verify/3/row/5), `Trulic.Verification.SmtEncodingPolicy.SortFamily` ["Sort classification", row 5](Trulic.Verification.SmtEncodingPolicy.md#/functions/SortFamily/verify/1/row/5), `Trulic.Verification.SmtEncodingPolicy.SortFamily` ["Sort classification", row 6](Trulic.Verification.SmtEncodingPolicy.md#/functions/SortFamily/verify/1/row/6), `Trulic.Verification.SmtEncodingPolicy.SortFamily` ["Sort classification", row 8](Trulic.Verification.SmtEncodingPolicy.md#/functions/SortFamily/verify/1/row/8), `Trulic.Verification.SmtEncodingPolicy.SortFamily` ["The timeline names count, so they reach the Int sort", row 1](Trulic.Verification.SmtEncodingPolicy.md#/functions/SortFamily/verify/2/row/1), `Trulic.Verification.SmtEncodingPolicy.UndeclaredEquality` ["Containers, envelopes, unions and type parameters refuse", row 2](Trulic.Verification.SmtEncodingPolicy.md#/functions/UndeclaredEquality/verify/3/row/2), `Trulic.Verification.SmtEncodingPolicy.UndeclaredEquality` ["Containers, envelopes, unions and type parameters refuse", row 3](Trulic.Verification.SmtEncodingPolicy.md#/functions/UndeclaredEquality/verify/3/row/3), `Trulic.Verification.SmtEncodingPolicy.UndeclaredEquality` ["Containers, envelopes, unions and type parameters refuse", row 4](Trulic.Verification.SmtEncodingPolicy.md#/functions/UndeclaredEquality/verify/3/row/4), `Trulic.Verification.SmtEncodingPolicy.UndeclaredEquality` ["Containers, envelopes, unions and type parameters refuse", row 5](Trulic.Verification.SmtEncodingPolicy.md#/functions/UndeclaredEquality/verify/3/row/5), `Trulic.Verification.SmtEncodingPolicy.UndeclaredEquality` ["Containers, envelopes, unions and type parameters refuse", row 6](Trulic.Verification.SmtEncodingPolicy.md#/functions/UndeclaredEquality/verify/3/row/6), `Trulic.Verification.SmtEncodingPolicy.UndeclaredEquality` ["Containers, envelopes, unions and type parameters refuse", row 7](Trulic.Verification.SmtEncodingPolicy.md#/functions/UndeclaredEquality/verify/3/row/7), `Trulic.Verification.SmtEncodingPolicy.UndeclaredEquality` ["Containers, envelopes, unions and type parameters refuse", row 8](Trulic.Verification.SmtEncodingPolicy.md#/functions/UndeclaredEquality/verify/3/row/8)

## Unions

<a id="/declarations/union/536d74536f7274"></a>

### `SmtSort`

The sort families the day-one encoder discharges under.

- **`IntSort`**
- **`RealSort`**
- **`BoolSort`**
- **`SeqSort`** — A Z3 sequence, which carries length and slicing. `List` moves here so `take` and `drop` discharge rather than reporting undischarged (#729, ADR-0028). The ELEMENT stays opaque: no claim this encoder discharges reads an element, and equality at `List` is still Inexpressible below, so two lists are never related whatever they hold.
- **`Uninterpreted`**

<a id="/declarations/union/547970654465636c4b696e64"></a>

### `TypeDeclKind`

What the declarations say about a type name at an equality site. The
distinction that matters is EVIDENCE: only a name nothing declares can be
read as a built-in scalar, so every "declared but unreadable here" case is
its own variant rather than being folded into Undeclared.

- **`Undeclared`** — Nothing in the parsed module set declares the name, so it can only be a built-in.
- **`ShapeType`**
- **`EntityType`**
- **`NonAggregate`** — A union, error, trait, or type alias declares the name: there is a declared equality, but not one made of fields to expand.
- **`Hidden`** — A shape or entity declares the name, but not one this module can see (a non-imported module, or a selective import that did not select it), so its declared equality cannot be read here.
- **`Ambiguous`** — Two visible declarations claim the name with differing structure, so the name cannot pin one declared equality.

<a id="/declarations/union/457175616c697479456e636f64696e67"></a>

### `EqualityEncoding`

How the encoder compares two values of a Trulic type (§3.7.5).

- **`ByValue`** — The SMT sort element is the value, so Z3 `=` is exact.
- **`ByFields`** — Expand to the conjunction of every declared field's equality.
- **`ByIdentity`** — Expand to the conjunction of the declared identity fields' equality.
- **`Inexpressible`** — The encoder cannot express this position: refuse the obligation.

<a id="/declarations/union/5265667573616c4f776e657273686970"></a>

### `RefusalOwnership`

Which side of the encoder boundary a refusal sits on. The distinction
decides whether a refusal is a candidate for encoder work at all: an
EncoderOwned refusal names a gap a wider encoding closes, while a
LanguageIntended one names a boundary the language chose, so widening the
encoder would make the answer wrong rather than better.

- **`EncoderOwned`**
- **`LanguageIntended`**

<a id="/declarations/union/5265667573616c4361757365"></a>

### `RefusalCause`

The causes a refused or undischarged obligation reaches (#897).

The set is a TAXONOMY OF CAUSES, not of messages. An earlier reading keyed
on the sentence the expression encoder writes when it has no case, and that
one sentence answered for a collection gap, a map gap, a string gap and a
language decision alike, so the census could not separate the work each
one asks for. Every variant below names work a reader can act on.

A variant may carry a count of zero. That zero is the measurement: the
census pins a count for every variant, so a zero says the corpus reaches
nothing of that kind rather than that the census cannot see it.

- **`UnencodedMatchExpression`** — A `match` FORM the expression encoder still declines. The encoder lowers the arms to a chain of conditional terms, so a wildcard, a literal, a variant and a variant with payload bindings all encode. What remains is a nested pattern, a payload slot that is itself a pattern, arms naming two unions, arms that do not close the subject's domain, a match over a rejecting call, and a union whose effective variant list the binder cannot pin. A decision table reads its rows the same way, so rows that do not close the inputs refuse here too. Closing one means a recogniser over the payload's own sort.
- **`UnencodedExpressionForm`** — Another expression form the encoder has no case for. Closing it means a case for that form.
- **`UnencodedStoredElementProof`** — An implicit stored conversion needs a proof for every element.
- **`OpaqueEquality`** — Equality over a type whose declared structure the encoder cannot expand. Collections, envelopes, unions, traits and bare type parameters remain opaque until the encoder gives them a declared equality model.
- **`UnencodedCall`** — A call the encoder cannot inline. A call to a visible same-module function IS inlined, on every tier, so what remains is a callee whose body this module cannot see — imported, or reached through an extern — a callee with no body at all, and a recursive one, which is a finite unfolding with no fixed point this tier builds. Closing the first means reading a body across the module boundary. A collection or string operation has its own cause below. A declared function takes a capitalised name and its arguments follow that name.
- **`UnresolvedRejectionProducibility`** — The solver cannot establish which rejection values a function can produce.
- **`UnencodedStringMember`** — A member only a `String` carries. Closing it means the string theory, so the encoder can state length, prefix and slice rather than an opaque sort.
- **`UnencodedListMember`** — A member only a `List` carries. Closing it means a sequence carrying its real element type, so the member has terms to work over.
- **`UnencodedMapMember`** — A member only a `Map` carries. Closing it means a finite-set or map sort with membership, so a key question has an answer.
- **`UnencodedCollectionMember`** — A member more than one collection kind carries, so the receiver is not named. Closing it means whichever sort the receiver turns out to be; the census reports the ambiguity rather than guessing.
- **`UnencodedCapabilityInput`** — A verify row supplies a capability value that the proof tier does not encode. The tier refuses the whole row instead of dropping that value.
- **`UnencodableTableColumn`** — A decision-table column whose declared type reaches no encodable sort — a union, an enum, a date. A datatype sort for the column closes it.
- **`StringRefinementBeyondEquality`** — A `String` column carries a refinement the string-hybrid solver cannot state. It states equality and membership over string literals, and `.Length` against an integer literal; what remains is format (`matches`), prefix and suffix tests, ordering between strings, a comparison against a non-literal, and any relation between two string columns. The string theory closes those.
- **`CivilConversion`** — Reading a civil component off a temporal value. Civil conversion reads a table of calendar and zone rules, which is not linear integer arithmetic, so no term over the count the value encodes as gives the component (ADR-0029).
- **`DefectFreedomUnproven`** — An arithmetic intermediate can leave its runtime width over the quantified domain, so `Verified` cannot promise defect-freedom (ADR-0009). The author bounds the domain with a `where` clause or a `check`.

## Enums

<a id="/declarations/enum/54696d656c696e65"></a>

### `Timeline`

Only these counts support arithmetic on a timeline. A duration has no calendar bounds.

| Member | Value | Wire string |
|---|---|---|
| `EpochTicks` | 0 | `EpochTicks` |
| `EpochDays` | 1 | `EpochDays` |
| `MidnightTicks` | 2 | `MidnightTicks` |
| `DurationTicks` | 3 | `DurationTicks` |
| `Other` | 4 | `Other` |

## Verification work

- `Trulic.Verification.SmtEncodingPolicy.SortFamily` arguments · changed rule · reached the input budget. Distinct inputs 25 of 25, checked 25, excluded 0, lost 0. Evaluator calls 25. Evaluator only. Sources Example 17, Trace 2, Boundary 11, Draw 10. Independent draws 2. Generator 5, seed 42.
- `Trulic.Verification.SmtEncodingPolicy.EqualityEncodingFor` arguments · changed rule · reached the input budget. Distinct inputs 25 of 25, checked 25, excluded 0, lost 0. Evaluator calls 25. Evaluator only. Sources Example 7, Boundary 17, Draw 2. Independent draws 2. Generator 5, seed 42.
- `Trulic.Verification.SmtEncodingPolicy.UndeclaredEquality` arguments · changed rule · reached the input budget. Distinct inputs 25 of 25, checked 25, excluded 0, lost 0. Evaluator calls 25. Evaluator only. Sources Example 21, Trace 2, Boundary 12, Draw 2. Independent draws 2. Generator 5, seed 42.
- `Trulic.Verification.SmtEncodingPolicy.HasDecimalDomain` arguments · routine check · reached the input budget. Distinct inputs 15 of 15, checked 15, excluded 0, lost 0. Evaluator calls 15. Evaluator only. Sources Example 3, Boundary 3, Draw 13. Independent draws 1. Generator 5, seed 42.
- `Trulic.Verification.SmtEncodingPolicy.SizeHasHostWidth` arguments · routine check · reached the input budget. Distinct inputs 15 of 15, checked 15, excluded 0, lost 0. Evaluator calls 15. Evaluator only. Sources Example 8, Boundary 6, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Verification.SmtEncodingPolicy.TimelineOf` arguments · changed rule · reached the input budget. Distinct inputs 25 of 25, checked 25, excluded 0, lost 0. Evaluator calls 25. Evaluator only. Sources Example 7, Trace 2, Boundary 6, Draw 20. Independent draws 2. Generator 5, seed 42.
- `Trulic.Verification.SmtEncodingPolicy.IsTimeline` arguments · changed rule · reached the input budget. Distinct inputs 25 of 25, checked 25, excluded 0, lost 0. Evaluator calls 25. Evaluator only. Sources Example 6, Trace 2, Boundary 6, Draw 21. Independent draws 2. Generator 5, seed 42.
- `Trulic.Verification.SmtEncodingPolicy.PrimitiveEquality` arguments · changed rule · checked the full admitted domain. Population 5 before admission. Distinct inputs 5 of 5, checked 5, excluded 0, lost 0. Evaluator calls 5. Evaluator only. Sources Example 5, Trace 1, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Verification.SmtEncodingPolicy.CanCarrySlotObligation` arguments · routine check · checked the full admitted domain. Population 10 before admission. Distinct inputs 10 of 10, checked 10, excluded 0, lost 0. Evaluator calls 10. Evaluator only. Sources Example 10, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Verification.SmtEncodingPolicy.RefusalOwnershipOf` arguments · routine check · checked the full admitted domain. Population 15 before admission. Distinct inputs 15 of 15, checked 15, excluded 0, lost 0. Evaluator calls 15. Evaluator only. Sources Example 15, Draw 1. Independent draws 1. Generator 5, seed 42.
- Exploration · questions 10, failures 0, unresolved 7.
- Inputs from the budget 185. Evaluator calls 185, emitted calls 0, reused observations 0.
- Engine agreements 0, shared defects 0, disagreements 0. Lost inputs 0.

Exploration does not prove a claim. Counts exclude fresh confirmation, reduction and draft comparisons. One input can have several sources.

<a id="/evidence"></a>

## Module evidence

**Evidence:** 55 outcomes · 55 by rows · CC 57

**Mutation:** 67 changes · 67 caught by examples

## Trust

No trust entries.

