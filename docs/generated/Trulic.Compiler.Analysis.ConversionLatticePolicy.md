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
- **`ToCase`**
- **`Refused`**

### `Relation`

How the adapter relates a value's type to a slot's type.

- **`SameType`** — The two are one type.
- **`Scalars`(Value: String, Slot: String)** — Two built-in scalars, by name.
- **`AlongAliasChain`** — The slot is a type along the value's alias chain.
- **`IntoAliasChain`** — The value is a type along the slot's alias chain: the alias checks it.
- **`DeclaredTrait`** — The slot is a trait the value's shape or entity declares.
- **`CaseOfUnion`** — The slot is a union that lists the value's type as a case, or whose case a pattern narrowed the value to: one step (#1241, D8).
- **`Unrelated`** — Nothing above.

### `JoinOutcome`

What a join over the candidates of a hole gives (D4).

- **`Joined`** — One candidate: the hole takes it.
- **`NoCandidate`** — No candidate holds every value.
- **`Ambiguous`** — Two candidates that neither holds the other.

### `CaseFit`

Which case of a union a value fills (#1241, D8b).

- **`OwnType`** — The case whose type is the value's own type.
- **`Converted`** — The one case the value converts to in one step.
- **`Ambiguous`** — Two or more cases the value converts to, and none is its own type: an error at the use that names each.
- **`NoCase`** — No case holds the value.

## Functions

### `pure RankOf(name: String): Integer`

The rank of a numeric scalar: Integer, then Decimal, then Rational. Zero
for a name that is not a number.

**Verified behaviors:**

- **numeric ranks** _[verified]_
  - `"Integer"` == 1
  - `"Decimal"` == 2
  - `"Rational"` == 3
  - `"String"` == 0

**Evidence:** 4 outcomes · 4 by rows · CC 4

**Mutation:** no variants

### `pure ScalarStep(value: String, slot: String): Step`

The step a built-in scalar takes to fill a slot of another. An Integer
widens to Decimal or Rational; Decimal widens to Rational. Other distinct pairs refuse.

**Verified behaviors:**

- **scalar steps** _[verified]_
  - `(value: "Integer", slot: "Integer")` == Step.Identity
  - `(value: "String", slot: "String")` == Step.Identity
  - `(value: "Integer", slot: "Decimal")` == Step.Widen
  - `(value: "Decimal", slot: "Integer")` == Step.Refused
  - `(value: "String", slot: "Integer")` == Step.Refused
  - `(value: "Integer", slot: "String")` == Step.Refused
  - `(value: "LocalDateTime", slot: "Instant")` == Step.Refused
  - `(value: "String", slot: "Uuid")` == Step.Refused

**Evidence:** 10 outcomes · 10 by rows · CC 5

**Mutation:** 13 variants · 12 by rows · 1 equivalent (Sampled)

### `pure StepOf(relation: Relation): Step`

The step a value takes to fill a slot, by how the two relate.

**Verified behaviors:**

- **steps** _[verified]_
  - `Relation.SameType` == Step.Identity
  - `Relation.Scalars { Value: "Integer", Slot: "Decimal" }` == Step.Widen
  - `Relation.Scalars { Value: "Decimal", Slot: "Integer" }` == Step.Refused
  - `Relation.AlongAliasChain` == Step.ToBase
  - `Relation.IntoAliasChain` == Step.ToAlias
  - `Relation.DeclaredTrait` == Step.ToTrait
  - `Relation.CaseOfUnion` == Step.ToCase
  - `Relation.Unrelated` == Step.Refused

**Evidence:** 7 outcomes · 7 by rows · CC 7

**Mutation:** 7 variants · 7 by rows

### `pure Fills(step: Step): Boolean`

Whether a step lets the value fill the slot.

**Verified behaviors:**

- **filling steps** _[verified]_
  - `Step.Identity` == true
  - `Step.Widen` == true
  - `Step.ToBase` == true
  - `Step.ToAlias` == true
  - `Step.ToTrait` == true
  - `Step.ToCase` == true
  - `Step.Refused` == false

**Evidence:** 2 outcomes · 2 by rows · CC 2

**Mutation:** 2 variants · 2 by rows

### `pure NumericJoin(left: String, right: String): String`

The name two numbers join at: the one of the higher rank, whichever side
it is on (#1120). An empty name is no join.

**Verified behaviors:**

- **numeric joins** _[verified]_
  - `(left: "Integer", right: "Integer")` == "Integer"
  - `(left: "Integer", right: "Decimal")` == "Decimal"
  - `(left: "Decimal", right: "Integer")` == "Decimal"
  - `(left: "String", right: "Integer")` == ""
  - `(left: "Integer", right: "String")` == ""
  - `(left: "String", right: "String")` == "String"

**Evidence:** 10 outcomes · 10 by rows · CC 5

**Mutation:** 9 variants · 7 by rows · 2 equivalent (Sampled)

### `pure JoinOf(candidates: Integer): JoinOutcome`

What a join gives, from how many candidates hold every value (D4). One is
the join. None is an error that names the values; two or more an error
that names each candidate.

**Verified behaviors:**

- **join outcomes** _[verified]_
  - `0` == JoinOutcome.NoCandidate
  - `1` == JoinOutcome.Joined
  - `2` == JoinOutcome.Ambiguous
  - `3` == JoinOutcome.Ambiguous

**Evidence:** 4 outcomes · 4 by rows · CC 3

**Mutation:** 7 variants · 7 by rows

### `pure CaseFitOf(ownType: Integer, converting: Integer): CaseFit`

The case a value fills, from how many of the union's cases are its own
type and how many it converts to in one step (D8b). A case whose type is
the value's own type wins, so `"a@b"` at `union Mail(Email, String)` is the
`String` case; otherwise the one case it converts to; two converting cases
are refused at the use. A declaration lists no type twice, so at most one
case is the value's own type.

**Verified behaviors:**

- **case fits** _[verified]_
  - `(ownType: 1, converting: 0)` == CaseFit.OwnType
  - `(ownType: 1, converting: 2)` == CaseFit.OwnType
  - `(ownType: 0, converting: 1)` == CaseFit.Converted
  - `(ownType: 0, converting: 2)` == CaseFit.Ambiguous
  - `(ownType: 0, converting: 0)` == CaseFit.NoCase

**Evidence:** 6 outcomes · 6 by rows · CC 4

**Mutation:** 11 variants · 11 by rows

### `pure ComparisonCarrier(name: String): Boolean`

Numeric comparison joins recurse through value containers, not Result contracts.

**Verified behaviors:**

- **comparison carriers** _[verified]_
  - `"List"` == true
  - `"Option"` == true
  - `"Map"` == true
  - `"Result"` == false
  - `"Integer"` == false
  - `"Decimal"` == false
  - `"Rational"` == false
  - `"String"` == false
  - `"Scalar"` == false

**Evidence:** no decision · CC 1

**Mutation:** 5 variants · 5 by rows

### `pure EqualityAccepts(left: String, right: String): Boolean`

Numeric equality compares exact values at their common numeric representation.

**Verified behaviors:**

- **equality domains** _[verified]_
  - `(left: "Integer", right: "Integer")` == true
  - `(left: "Integer", right: "Decimal")` == true
  - `(left: "Decimal", right: "Rational")` == true
  - `(left: "Rational", right: "Integer")` == true
  - `(left: "Rational", right: "String")` == false
  - `(left: "String", right: "String")` == true
  - `(left: "", right: "Decimal")` == false
  - `(left: "Decimal", right: "")` == false
  - `(left: "String", right: "Integer")` == false
  - `(left: "Integer", right: "String")` == false
  - `(left: "String", right: "Boolean")` == false

**Evidence:** no decision · CC 1

**Mutation:** 6 variants · 5 by rows · 1 equivalent (Sampled)

## Module evidence

**Evidence:** 43 outcomes · 43 by rows · CC 32

**Mutation:** 60 variants · 56 by rows · 4 equivalent (Sampled)

## Trust

| Kind | Declaration | Rests on | Reason |
|------|-------------|----------|--------|
| sampled equivalence | `EqualityAccepts` | `ParameterTransposition (left: String, right: String) -> (right: String, left: String) #1` | equivalent on 1000 sampled inputs; seed 1285; seed 1285; 1000 compared of 1000/1000 attempted; 0 excluded; 0 lost; 11 required boundary cases; inputs: left = "", right = ""; left = "", right = ""; left = "Decimal", right = ""; left = "Integer", right = ""; left = "Rational", right = ""; left = "__trulic_unseen", right = ""; left = "", right = ""; left = "", right = "Decimal"; left = "", right = "Integer"; left = "", right = "Rational"; left = "", right = "__trulic_unseen"; input SHA-256 41a3d4d077d6b952e1e5a04c80481e1bc8c198ba4969fe4984c0073461527b27 |
| sampled equivalence | `NumericJoin` | `ParameterTransposition (left: String, right: String) -> (right: String, left: String) #1` | equivalent on 1000 sampled inputs; seed 1285; seed 1285; 1000 compared of 1000/1000 attempted; 0 excluded; 0 lost; 11 required boundary cases; inputs: left = "", right = ""; left = "", right = ""; left = "Decimal", right = ""; left = "Integer", right = ""; left = "Rational", right = ""; left = "__trulic_unseen", right = ""; left = "", right = ""; left = "", right = "Decimal"; left = "", right = "Integer"; left = "", right = "Rational"; left = "", right = "__trulic_unseen"; input SHA-256 41a3d4d077d6b952e1e5a04c80481e1bc8c198ba4969fe4984c0073461527b27 |
| sampled equivalence | `NumericJoin` | `RelationalSwap < -> <= #1` | equivalent on 1000 sampled inputs; seed 1285; seed 1285; 1000 compared of 1000/1000 attempted; 0 excluded; 0 lost; 11 required boundary cases; inputs: left = "", right = ""; left = "", right = ""; left = "Decimal", right = ""; left = "Integer", right = ""; left = "Rational", right = ""; left = "__trulic_unseen", right = ""; left = "", right = ""; left = "", right = "Decimal"; left = "", right = "Integer"; left = "", right = "Rational"; left = "", right = "__trulic_unseen"; input SHA-256 41a3d4d077d6b952e1e5a04c80481e1bc8c198ba4969fe4984c0073461527b27 |
| sampled equivalence | `ScalarStep` | `RelationalSwap > -> >= #1` | equivalent on 1000 sampled inputs; seed 1285; seed 1285; 1000 compared of 1000/1000 attempted; 0 excluded; 0 lost; 11 required boundary cases; inputs: value = "", slot = ""; value = "", slot = ""; value = "Decimal", slot = ""; value = "Integer", slot = ""; value = "Rational", slot = ""; value = "__trulic_unseen", slot = ""; value = "", slot = ""; value = "", slot = "Decimal"; value = "", slot = "Integer"; value = "", slot = "Rational"; value = "", slot = "__trulic_unseen"; input SHA-256 e15c584d248ca4edea75d3371d92880c7c9d2792482b94e307d9b60b6a7dc516 |

