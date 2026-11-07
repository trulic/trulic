# Module: Trulic.Verification.SmtEncodingPolicy

_Numeric model: `exact-rational-v1` (language reference §4.8)._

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

The causes a refused or undischarged obligation reaches (#897).

The set is a TAXONOMY OF CAUSES, not of messages. An earlier reading keyed
on the sentence the expression encoder writes when it has no case, and that
one sentence answered for a collection gap, a map gap, a string gap and a
language decision alike, so the census could not separate the work each
one asks for. Every variant below names work a reader can act on.

A variant may carry a count of zero. That zero is the measurement: the
census pins a count for every variant, and `RefusalCensusTests` drives each
variant from a fixture module so a zero says the corpus reaches nothing of
that kind rather than that the census cannot see it.

- **`UnencodedMatchExpression`** — A `match` FORM the expression encoder still declines. The encoder lowers the arms to a chain of conditional terms, so a wildcard, a literal, a variant and a variant with payload bindings all encode. What remains is a nested pattern, a payload slot that is itself a pattern, a block-bodied arm, arms naming two unions, arms that do not close the subject's domain, a match over a rejecting call, and a union whose effective variant list the binder cannot pin. Closing one means a recogniser over the payload's own sort, or a lowering of a statement body to a value.
- **`UnencodedExpressionForm`** — Another expression form the encoder has no case for. Closing it means a case for that form.
- **`OpaqueEquality`** — Equality over a type whose declared structure the encoder cannot expand. Collections, envelopes, unions, traits and bare type parameters remain opaque until the encoder gives them a declared equality model.
- **`UnencodedCall`** — A call the encoder cannot inline. A call to a visible same-module function IS inlined, on every tier, so what remains is a callee whose body this module cannot see — imported, or reached through an extern — a callee with no body at all, and a recursive one, which is a finite unfolding with no fixed point this tier builds. Closing the first means reading a body across the module boundary. A name no function of the module answers lands on the COLLECTION and string causes below rather than here, and the split is exact rather than a guess. After the UFCS rewrite an imported function and a collection intrinsic both arrive as a bare call, but the two name spaces cannot meet: a function name is a capitalised identifier — anything else is TRULIC1001 at the declaration, "expected a name after `pure` to name the function" — while every intrinsic member name is lower case (`IntrinsicMemberCalls.CollectionAndStringNames`). So a bare name the member table answers IS the member, and no imported function can be spelled to look like one.
- **`UnencodedStringMember`** — A member only a `String` carries. Closing it means the string theory, so the encoder can state length, prefix and slice rather than an opaque sort.
- **`UnencodedListMember`** — A member only a `List` carries. Closing it means a sequence carrying its real element type, so the member has terms to work over.
- **`UnencodedMapMember`** — A member only a `Map` carries. Closing it means a finite-set or map sort with membership, so a key question has an answer.
- **`UnencodedCollectionMember`** — A member more than one collection kind carries, so the receiver is not named. Closing it means whichever sort the receiver turns out to be; the census reports the ambiguity rather than guessing.
- **`UnencodedCapabilityInput`** — A verify row supplies a capability value that the proof tier does not encode. The tier refuses the whole row instead of dropping that value.
- **`UnencodableTableColumn`** — A decision-table column whose declared type reaches no encodable sort — a union, an enum, a date. A datatype sort for the column closes it.
- **`StringRefinementBeyondEquality`** — A `String` column carries a refinement the string-hybrid solver cannot state. It states equality and membership over string literals, and `.Length` against an integer literal; what remains is format (`matches`), prefix and suffix tests, ordering between strings, a comparison against a non-literal, and any relation between two string columns. The string theory closes those.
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

**Evidence:** 10 outcomes · 10 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 10

**Mutation:** 10 variants · 10 by rows · 0 by defect · 0 by analysis · 0 by proof · 0 equivalent (Z3) · 0 equivalent (Sampled)

**Verified behaviors:**

- **Sort classification** _[verified]_
  - `"Integer"` == SmtSort.IntSort
  - `"Boolean"` == SmtSort.BoolSort
  - `"Decimal"` == SmtSort.RealSort
  - `"Rational"` == SmtSort.RealSort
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
  - `"LocalDateTime"` == SmtSort.Uninterpreted

### `pure EqualityEncodingFor(typeName: String, declared: TypeDeclKind): EqualityEncoding`

Declared equality for a type name at an SMT equality site. A shape
compares field-wise, an entity by its identity projection, and a name
whose declared equality this module cannot read refuses. The built-in
scalar table is reached only for a name nothing declares — deciding by
name alone would let a hidden entity or a trait borrow the exact `=` of a
same-named built-in.

**Evidence:** 6 outcomes · 6 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 6

**Mutation:** 5 variants · 5 by rows · 0 by defect · 0 by analysis · 0 by proof · 0 equivalent (Z3) · 0 equivalent (Sampled)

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

**Evidence:** 11 outcomes · 11 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 11

**Mutation:** 10 variants · 10 by rows · 0 by defect · 0 by analysis · 0 by proof · 0 equivalent (Z3) · 0 equivalent (Sampled)

**Verified behaviors:**

- **Opaque scalars compare by value** _[verified]_
  - `"String"` == EqualityEncoding.ByValue
  - `"Uuid"` == EqualityEncoding.ByValue
  - `"Date"` == EqualityEncoding.ByValue
  - `"Time"` == EqualityEncoding.ByValue
  - `"Instant"` == EqualityEncoding.ByValue
  - `"LocalDateTime"` == EqualityEncoding.ByValue
  - `"Duration"` == EqualityEncoding.ByValue
  - `"Bytes"` == EqualityEncoding.ByValue
  - `"Zone"` == EqualityEncoding.ByValue
  - `"CalendarDuration"` == EqualityEncoding.ByValue
- **Numeric and boolean names reach a primitive sort** _[verified]_
  - `"Integer"` == EqualityEncoding.ByValue
  - `"Decimal"` == EqualityEncoding.ByValue
  - `"Boolean"` == EqualityEncoding.ByValue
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

**Evidence:** 5 outcomes · 5 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 5

**Mutation:** 5 variants · 5 by rows · 0 by defect · 0 by analysis · 0 by proof · 0 equivalent (Z3) · 0 equivalent (Sampled)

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

**Evidence:** 5 outcomes · 5 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 5

**Mutation:** no variants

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

Every missing encoding is the encoder's: an expression form with no case, a
member with no terms to work over, and a column sort with no datatype. The
language-intended causes cover civil conversion and unproved checked
arithmetic definedness. Exact fractional arithmetic has no storage-rounding
refusal; explicit conversions retain their representability obligations.

**Evidence:** 13 outcomes · 13 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 13

**Mutation:** 13 variants · 13 by rows · 0 by defect · 0 by analysis · 0 by proof · 0 equivalent (Z3) · 0 equivalent (Sampled)

**Verified behaviors:**

- **A missing expression case is the encoder's** _[verified]_
  - `RefusalCause.UnencodedMatchExpression` == RefusalOwnership.EncoderOwned
  - `RefusalCause.UnencodedExpressionForm` == RefusalOwnership.EncoderOwned
  - `RefusalCause.UnencodedCall` == RefusalOwnership.EncoderOwned
  - `RefusalCause.OpaqueEquality` == RefusalOwnership.EncoderOwned
- **A missing collection or string encoding is the encoder's** _[verified]_
  - `RefusalCause.UnencodedStringMember` == RefusalOwnership.EncoderOwned
  - `RefusalCause.UnencodedListMember` == RefusalOwnership.EncoderOwned
  - `RefusalCause.UnencodedMapMember` == RefusalOwnership.EncoderOwned
  - `RefusalCause.UnencodedCollectionMember` == RefusalOwnership.EncoderOwned
  - `RefusalCause.UnencodedCapabilityInput` == RefusalOwnership.EncoderOwned
  - `RefusalCause.UnencodableTableColumn` == RefusalOwnership.EncoderOwned
  - `RefusalCause.StringRefinementBeyondEquality` == RefusalOwnership.EncoderOwned
- **The language intends an answer a wider encoder would make wrong** _[verified]_
  - `RefusalCause.CivilConversion` == RefusalOwnership.LanguageIntended
  - `RefusalCause.DefectFreedomUnproven` == RefusalOwnership.LanguageIntended

### `pure HasDecimalDomain(typeName: String): Boolean`

A runtime Decimal representation carries bounds; Rational arithmetic does not.

**Evidence:** 0 outcomes · 0 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 1

**Mutation:** 1 variants · 1 by rows · 0 by defect · 0 by analysis · 0 by proof · 0 equivalent (Z3) · 0 equivalent (Sampled)

**Verified behaviors:**

- **representation bounds** _[verified]_
  - `"Decimal"` == true
  - `"Rational"` == false
  - `"Integer"` == false

### `pure SizeHasHostWidth(receiver: String, member: String): Boolean`

Supplied host collections and text expose a signed 32-bit length.

**Evidence:** 0 outcomes · 0 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 1

**Mutation:** 12 variants · 12 by rows · 0 by defect · 0 by analysis · 0 by proof · 0 equivalent (Z3) · 0 equivalent (Sampled)

**Verified behaviors:**

- **size projection ownership** _[verified]_
  - `(receiver: "String", member: "Length")` == true
  - `(receiver: "Bytes", member: "Length")` == true
  - `(receiver: "List", member: "Length")` == true
  - `(receiver: "Map", member: "Length")` == true
  - `(receiver: "Set", member: "Length")` == true
  - `(receiver: "Wallet", member: "Length")` == false
  - `(receiver: "Rational", member: "Length")` == false
  - `(receiver: "String", member: "Value")` == false

## Module evidence

**Evidence:** 50 outcomes · 50 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 52

**Mutation:** 56 variants · 56 by rows · 0 by defect · 0 by analysis · 0 by proof · 0 equivalent (Z3) · 0 equivalent (Sampled)

## Trust

**Totals:** 50 outcomes · 50 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 52; mutation: 56 variants · 56 by rows · 0 by defect · 0 by analysis · 0 by proof · 0 equivalent (Z3) · 0 equivalent (Sampled)

No trust entries.

