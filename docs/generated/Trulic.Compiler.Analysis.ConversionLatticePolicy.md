# Module: Trulic.Compiler.Analysis.ConversionLatticePolicy

## Rationale

> The conversion lattice of the typing pass (#1241, the language reference's
> "Type inference" section): which step a value of one type takes to fill a
> slot of another, which type two numbers join at, and what a join over
> candidate traits gives. The C# adapter ConversionLattice classifies a pair
> of bound types into this vocabulary, and the typing pass, the emitter and
> the slot rules read the one answer. Compiled into Trulic.Compiler through
> the checked-in bootstrap snapshot (ADR-0018).

## Unions

### `Step`

The step a value takes to fill a slot. Identity is no step. Refused is a
positive statement that no step exists, not "unknown".

- **`Identity`**
- **`Widen`**
- **`ToBase`**
- **`ToAlias`**
- **`ToTrait`**
- **`Narrow`**
- **`Refused`**

### `Relation`

How the adapter relates a value's type to a slot's type.

- **`SameType`** — The two are one type.
- **`Scalars`(Value: String, Slot: String)** — Two built-in scalars, by name.
- **`AlongAliasChain`** — The slot is a type along the value's alias chain.
- **`IntoAliasChain`** — The value is a type along the slot's alias chain: the alias checks it.
- **`DeclaredTrait`** — The slot is a trait the value's shape or entity declares.
- **`WholeNumberConstant`(Slot: String, Fits: Boolean)** — The value is a whole-number constant. Fits is whether it fits the slot's width.
- **`Unrelated`** — Nothing above.

### `JoinOutcome`

What a join over the candidates of a hole gives (D4).

- **`Joined`** — One candidate: the hole takes it.
- **`NoCandidate`** — No candidate holds every value.
- **`Ambiguous`** — Two candidates that neither holds the other.

## Functions

### `pure RankOf(name: String): Integer`

The rank of a numeric scalar on the lattice: Byte, then Int32, then
Integer and Int64 on one rank (one host type), then Decimal. Zero for a
name that is not a number.

**Obligations:** Happy paths 2/2

**Verified behaviors:**

- **numeric ranks** _[verified]_
  - `"Byte"` == 1
  - `"Int32"` == 2
  - `"Int64"` == 3
  - `"Integer"` == 3
  - `"Decimal"` == 4
  - `"String"` == 0

### `pure ScalarStep(value: String, slot: String): Step`

The step a built-in scalar takes to fill a slot of another. A number
widens to every number of a higher rank: a Byte to an Int32, an Int32 to
an Integer or an Int64, a whole number to a Decimal. Integer and Int64
share a rank, so each fills the other as it is. Every other pair of
distinct names is refused.

**Obligations:** Happy paths 2/2

**Verified behaviors:**

- **scalar steps** _[verified]_
  - `("Int32", "Int32")` == Step.Identity
  - `("String", "String")` == Step.Identity
  - `("Integer", "Int64")` == Step.Identity
  - `("Int64", "Integer")` == Step.Identity
  - `("Byte", "Int32")` == Step.Widen
  - `("Byte", "Integer")` == Step.Widen
  - `("Byte", "Decimal")` == Step.Widen
  - `("Int32", "Integer")` == Step.Widen
  - `("Int32", "Int64")` == Step.Widen
  - `("Int32", "Decimal")` == Step.Widen
  - `("Integer", "Decimal")` == Step.Widen
  - `("Int64", "Decimal")` == Step.Widen
  - `("Integer", "Int32")` == Step.Refused
  - `("Decimal", "Integer")` == Step.Refused
  - `("Int32", "Byte")` == Step.Refused
  - `("String", "Int32")` == Step.Refused
  - `("Int32", "String")` == Step.Refused
  - `("DateTime", "Instant")` == Step.Refused
  - `("String", "Uuid")` == Step.Refused

### `pure StepOf(relation: Relation): Step`

The step a value takes to fill a slot, by how the two relate. A known
whole-number constant narrows to a slot it fits (D1), and is refused at
one it does not fit.

**Obligations:** Happy paths 2/2

**Verified behaviors:**

- **steps** _[verified]_
  - `Relation.SameType` == Step.Identity
  - `Relation.Scalars { Value: "Int32", Slot: "Integer" }` == Step.Widen
  - `Relation.Scalars { Value: "Integer", Slot: "Int32" }` == Step.Refused
  - `Relation.AlongAliasChain` == Step.ToBase
  - `Relation.IntoAliasChain` == Step.ToAlias
  - `Relation.DeclaredTrait` == Step.ToTrait
  - `Relation.WholeNumberConstant { Slot: "Int32", Fits: true }` == Step.Narrow
  - `Relation.WholeNumberConstant { Slot: "Int32", Fits: false }` == Step.Refused
  - `Relation.Unrelated` == Step.Refused

### `pure NarrowWhenFits(fits: Boolean): Step`

Narrow where the constant fits, refused where it does not.

**Obligations:** Happy paths 1/1

**Verified behaviors:**

- **constant narrowing** _[verified]_
  - `true` == Step.Narrow
  - `false` == Step.Refused

### `pure Fills(step: Step): Boolean`

Whether a step lets the value fill the slot.

**Obligations:** Happy paths 1/1

**Verified behaviors:**

- **filling steps** _[verified]_
  - `Step.Identity` == true
  - `Step.Widen` == true
  - `Step.ToBase` == true
  - `Step.ToAlias` == true
  - `Step.ToTrait` == true
  - `Step.Narrow` == true
  - `Step.Refused` == false

### `pure NumericJoin(left: String, right: String): String`

The name two numbers join at: the one of the higher rank, whichever side
it is on (#1120). Integer beside Int64 is the left one, as the two are one
host type. An empty name is no join.

**Obligations:** Happy paths 2/2

**Verified behaviors:**

- **numeric joins** _[verified]_
  - `("Int32", "Int32")` == "Int32"
  - `("Int32", "Integer")` == "Integer"
  - `("Integer", "Int32")` == "Integer"
  - `("Int32", "Int64")` == "Int64"
  - `("Int64", "Int32")` == "Int64"
  - `("Integer", "Int64")` == "Integer"
  - `("Int64", "Integer")` == "Int64"
  - `("Int32", "Decimal")` == "Decimal"
  - `("Decimal", "Integer")` == "Decimal"
  - `("Byte", "Byte")` == "Byte"
  - `("Byte", "Int32")` == "Int32"
  - `("Int64", "Byte")` == "Int64"
  - `("String", "Int32")` == ""
  - `("Int32", "String")` == ""
  - `("String", "String")` == "String"

### `pure JoinOf(candidates: Integer): JoinOutcome`

What a join gives, from how many candidates hold every value (D4). One is
the join. None is an error that names the values; two or more an error
that names each candidate.

**Obligations:** Happy paths 1/1

**Verified behaviors:**

- **join outcomes** _[verified]_
  - `0` == JoinOutcome.NoCandidate
  - `1` == JoinOutcome.Joined
  - `2` == JoinOutcome.Ambiguous
  - `3` == JoinOutcome.Ambiguous

## Trust

No trust entries.

