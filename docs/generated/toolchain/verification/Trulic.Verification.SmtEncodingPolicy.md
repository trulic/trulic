# Module: Trulic.Verification.SmtEncodingPolicy

## Rationale

> The #268 proof-encoding contract: which SMT sort family each Trulic
> type name is discharged under. Integer widths share the unbounded Int
> sort; Decimal and Money encode as Real (Money's currency tag rides on
> the Trulic type system, so the day-one encoder reasons about the
> amount only); List encodes as a sequence, so length and slicing carry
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

## Unions

### `SmtSort`

The sort families the day-one encoder discharges under.

- **`IntSort`**
- **`RealSort`**
- **`BoolSort`**
- **`SeqSort`** — A Z3 sequence, which carries length and slicing. `List` moves here so `take` and `drop` discharge rather than reporting undischarged (#729, ADR-0028). The ELEMENT stays opaque: no claim this encoder discharges reads an element, and equality at `List` is still Inexpressible below, so two lists are never related whatever they hold.
- **`Uninterpreted`**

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

### `EqualityEncoding`

How the encoder compares two values of a Trulic type (§3.7.5).

- **`ByValue`** — The SMT sort element is the value, so Z3 `=` is exact.
- **`ByFields`** — Expand to the conjunction of every declared field's equality.
- **`ByIdentity`** — Expand to the conjunction of the declared identity fields' equality.
- **`Inexpressible`** — The encoder cannot express this position: refuse the obligation.

### `RefusalOwnership`

Which side of the encoder boundary a refusal sits on. The distinction
decides whether a refusal is a candidate for encoder work at all: an
EncoderOwned refusal names a gap a wider encoding closes, while a
LanguageIntended one names a boundary the language chose, so widening the
encoder would make the answer wrong rather than better.

- **`EncoderOwned`**
- **`LanguageIntended`**

### `RefusalCause`

The refusal causes the tracked corpus reaches (#897).

The set is DEMAND-SIDE. Each variant is a cause the corpus census observed,
not a cause read out of the encoder, because a candidate list built from
what the solver could do generates the wrong candidates. A refusal the
census cannot place on one of these variants fails the census rather than
falling into a catch-all, and a variant the census no longer reaches fails
it too, so the set stays the measured one in both directions.
`RefusalCensusTests` in `Trulic.Verification.Tests` re-takes the counts.

- **`UnencodedExpressionForm`** — The SMT expression encoder has no case for the written expression form (a `match`, a call). A wider encoder closes it.
- **`UnencodableTableColumn`** — A decision-table column whose declared type reaches no encodable sort — a union, an enum, a date. A datatype sort for the column closes it.
- **`StringRefinementBeyondEquality`** — A `String` column carries a refinement past equality and membership, and the string-hybrid solver states neither length nor format nor ordering.
- **`NonExactDecimalDivision`** — `/` over Decimal whose operands are not statically exact. Under the Decimal-as-Real encoding the solver would accept a model the runtime rounds or rejects, so the tier declines (#268).
- **`CivilConversion`** — Reading a civil component off a temporal value. Civil conversion reads a table of calendar and zone rules, which is not linear integer arithmetic, so no term over the count the value encodes as gives the component (ADR-0029).
- **`DefectFreedomUnproven`** — An arithmetic intermediate can leave its runtime width over the quantified domain, so `Verified` cannot promise defect-freedom (ADR-0009). The author bounds the domain with a `where` clause or a `check`.

## Functions

### `pure SortFamily(typeName: String): SmtSort`

Sort family for a Trulic type name.

Four timeline names carry an integer count. So timeline arithmetic is
linear integer arithmetic, and it discharges (ADR-0029). `Instant` counts
ticks from the epoch. `Duration` counts ticks. `Date` counts days from the
epoch day. `Time` counts ticks from midnight. `CalendarDuration` and `Zone`
fall to the default arm. Month work and zone work are not linear integer
arithmetic.

`DateTime` falls to the default arm too, and that is deliberate. A
`DateTime` counts ticks, so an earlier revision gave it an `IntSort` row.
C# converts a `System.DateTime` to a `DateTimeOffset` implicitly. That
conversion reads `TimeZoneInfo.Local`. It shifts the value by the machine
offset, and it throws at the top of the range. So the two names do not
share one tick line. A proof that mixed them reported `Verified` and was
false on a machine in another zone (#831). No rule refuses a `DateTime` in
an `Instant` position yet, so this function leaves the whole name on the
uninterpreted family. Equality over it still holds, because an element of an
uninterpreted sort carries its own value. Arithmetic and ordering refuse.

Each row here is named, not derived from the scalar ABI table. The ABI
answers which host type carries a value. This function answers whether the
encoder has arithmetic for it. `Zone` holds an ABI row and no arithmetic.

**Verified behaviors:**

- **Sort classification** _[verified]_
  - `"Integer"` == SmtSort.IntSort
  - `"Int32"` == SmtSort.IntSort
  - `"Int64"` == SmtSort.IntSort
  - `"Boolean"` == SmtSort.BoolSort
  - `"Decimal"` == SmtSort.RealSort
  - `"Money"` == SmtSort.RealSort
  - `"String"` == SmtSort.Uninterpreted
  - `"Invoice"` == SmtSort.Uninterpreted
  - `"List"` == SmtSort.SeqSort
  - `"Map"` == SmtSort.Uninterpreted
- **The timeline names count, so they reach the Int sort** _[verified]_
  - `"Instant"` == SmtSort.IntSort
  - `"Duration"` == SmtSort.IntSort
  - `"Date"` == SmtSort.IntSort
  - `"Time"` == SmtSort.IntSort
- **Calendar, zone and datetime work is not linear, so it refuses** _[verified]_
  - `"CalendarShiftFault"` == SmtSort.Uninterpreted
  - `"CalendarDuration"` == SmtSort.Uninterpreted
  - `"Zone"` == SmtSort.Uninterpreted
  - `"DayOfWeek"` == SmtSort.Uninterpreted
  - `"DateTime"` == SmtSort.Uninterpreted

### `pure EqualityEncodingFor(typeName: String, declared: TypeDeclKind): EqualityEncoding`

Declared equality for a type name at an SMT equality site. A shape
compares field-wise, an entity by its identity projection, and a name
whose declared equality this module cannot read refuses. The built-in
scalar table is reached only for a name nothing declares — deciding by
name alone would let a hidden entity or a trait borrow the exact `=` of a
same-named built-in.

**Verified behaviors:**

- **Declared equality by declaration kind** _[verified]_
  - `("Order", TypeDeclKind.ShapeType)` == EqualityEncoding.ByFields
  - `("Customer", TypeDeclKind.EntityType)` == EqualityEncoding.ByIdentity
  - `("Order", TypeDeclKind.Ambiguous)` == EqualityEncoding.Inexpressible
  - `("String", TypeDeclKind.Undeclared)` == EqualityEncoding.ByValue
  - `("List", TypeDeclKind.Undeclared)` == EqualityEncoding.Inexpressible
- **A declared name never reaches the built-in scalar table** _[verified]_
  - `("Email", TypeDeclKind.NonAggregate)` == EqualityEncoding.Inexpressible
  - `("Sku", TypeDeclKind.Hidden)` == EqualityEncoding.Inexpressible

### `pure UndeclaredEquality(typeName: String): EqualityEncoding`

Equality for a name nothing in the parsed module set declares: the
built-in opaque scalars carry their value in the sort element, everything
else falls to its sort family.

**Verified behaviors:**

- **Opaque scalars compare by value** _[verified]_
  - `"String"` == EqualityEncoding.ByValue
  - `"Uuid"` == EqualityEncoding.ByValue
  - `"Date"` == EqualityEncoding.ByValue
  - `"Time"` == EqualityEncoding.ByValue
  - `"Instant"` == EqualityEncoding.ByValue
  - `"DateTime"` == EqualityEncoding.ByValue
  - `"Duration"` == EqualityEncoding.ByValue
  - `"Byte"` == EqualityEncoding.ByValue
  - `"Bytes"` == EqualityEncoding.ByValue
  - `"Sku"` == EqualityEncoding.ByValue
  - `"Email"` == EqualityEncoding.ByValue
  - `"Quantity"` == EqualityEncoding.ByValue
  - `"Weight"` == EqualityEncoding.ByValue
  - `"Length"` == EqualityEncoding.ByValue
  - `"Volume"` == EqualityEncoding.ByValue
  - `"Zone"` == EqualityEncoding.ByValue
  - `"CalendarDuration"` == EqualityEncoding.ByValue
- **Numeric and boolean names reach a primitive sort** _[verified]_
  - `"Integer"` == EqualityEncoding.ByValue
  - `"Decimal"` == EqualityEncoding.ByValue
  - `"Boolean"` == EqualityEncoding.ByValue
  - `"Money"` == EqualityEncoding.ByValue
- **Containers, envelopes, unions and type parameters refuse** _[verified]_
  - `"List"` == EqualityEncoding.Inexpressible
  - `"Map"` == EqualityEncoding.Inexpressible
  - `"Option"` == EqualityEncoding.Inexpressible
  - `"Result"` == EqualityEncoding.Inexpressible
  - `"OrderStatus"` == EqualityEncoding.Inexpressible
  - `"DayOfWeek"` == EqualityEncoding.Inexpressible
  - `"CalendarShiftFault"` == EqualityEncoding.Inexpressible
  - `"T"` == EqualityEncoding.Inexpressible

### `pure PrimitiveEquality(sort: SmtSort): EqualityEncoding`

A name that reaches a primitive sort carries its value in that sort, so
`=` is exact. A name left on the uninterpreted family is a container,
envelope, union, trait, or type parameter whose declared equality the
encoder has no fields to expand.

A sequence is the third case: it carries length and slicing, and NOT
equality. Z3 would happily equate two sequences of the same sort, and the
element sort is opaque and shared, so that answer would relate two lists
whose Trulic types differ. Refusing keeps the sort change to the claims it
was made for (#729, ADR-0028).

**Verified behaviors:**

- **Primitive sorts compare by value** _[verified]_
  - `SmtSort.IntSort` == EqualityEncoding.ByValue
  - `SmtSort.RealSort` == EqualityEncoding.ByValue
  - `SmtSort.BoolSort` == EqualityEncoding.ByValue
  - `SmtSort.Uninterpreted` == EqualityEncoding.Inexpressible
  - `SmtSort.SeqSort` == EqualityEncoding.Inexpressible

### `pure CanCarrySlotObligation(slotSort: SmtSort, termIsWholeNumber: Boolean): Boolean`

Whether a term bound into a declared slot can carry that slot's runtime
WIDTH obligation (ADR-0009). An integer slot's obligation can only be
recorded against a whole-number term: a wider term records no width, so the
arithmetic reading that slot raises no width obligation at all.

Every other slot family answers TRUE, and loses nothing by it: only an
integer slot has a width to lose, so there is no obligation for a non-Int
slot to block. A Decimal result does carry an obligation, against the
type's value bound rather than a width, and the encoder records that one
from the RESULT's sort without asking here (#910).

**Verified behaviors:**

- **An integer slot records its obligation only against a whole number** _[verified]_
  - `(SmtSort.IntSort, true)` == true
  - `(SmtSort.IntSort, false)` == false
- **Every other slot family carries no width obligation to lose** _[verified]_
  - `(SmtSort.RealSort, false)` == true
  - `(SmtSort.RealSort, true)` == true
  - `(SmtSort.BoolSort, false)` == true
  - `(SmtSort.BoolSort, true)` == true
  - `(SmtSort.SeqSort, false)` == true
  - `(SmtSort.SeqSort, true)` == true
  - `(SmtSort.Uninterpreted, false)` == true
  - `(SmtSort.Uninterpreted, true)` == true

### `pure RefusalOwnershipOf(cause: RefusalCause): RefusalOwnership`

Which side of the boundary a refusal cause sits on.

The three encoder-owned causes are missing encodings: an expression form
with no case, a column sort with no datatype, and a string refinement with
no theory. The three language-intended causes are answers the language
chose: a non-exact Decimal division must not be modelled as exact rational
arithmetic (#268), civil conversion is not linear integer arithmetic
(ADR-0029), and a claim over an unbounded domain must not promise
defect-freedom the runtime does not give (ADR-0009).

**Verified behaviors:**

- **The encoder owns a missing encoding** _[verified]_
  - `RefusalCause.UnencodedExpressionForm` == RefusalOwnership.EncoderOwned
  - `RefusalCause.UnencodableTableColumn` == RefusalOwnership.EncoderOwned
  - `RefusalCause.StringRefinementBeyondEquality` == RefusalOwnership.EncoderOwned
- **The language intends an answer a wider encoder would make wrong** _[verified]_
  - `RefusalCause.NonExactDecimalDivision` == RefusalOwnership.LanguageIntended
  - `RefusalCause.CivilConversion` == RefusalOwnership.LanguageIntended
  - `RefusalCause.DefectFreedomUnproven` == RefusalOwnership.LanguageIntended

