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

The rank of a numeric scalar on the lattice: Integer, then Decimal. Zero
for a name that is not a number.

**Verified behaviors:**

- **numeric ranks** _[verified]_
  - `"Integer"` == 1
  - `"Decimal"` == 2
  - `"String"` == 0

### `pure ScalarStep(value: String, slot: String): Step`

The step a built-in scalar takes to fill a slot of another. An Integer
widens to a Decimal; every other pair of distinct names is refused.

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

## Trust

| Kind | Declaration | Rests on | Reason |
|------|-------------|----------|--------|
| accepted survivor | `NumericJoin` | `ParameterTransposition (left: String, right: String) -> (right: String, left: String) #1` | A join is symmetric: equal names give that name, a rank-0 side gives no join, and otherwise the higher rank wins on either side. Its Logic Hash moved when a match expression gained its scalar-subject fact (#1249); the text is unchanged. |
| accepted survivor | `NumericJoin` | `RelationalSwap < -> <= #1` | Two distinct numbers never share a rank now that Integer is the only whole number (#1246), and equal names return before the comparison, so `<=` differs from `<` only at equal ranks of distinct names, which no input reaches. Its Logic Hash moved when a match expression gained its scalar-subject fact (#1249); the text is unchanged. |
| accepted survivor | `ScalarStep` | `RelationalSwap > -> >= #1` | The declaration's text is unchanged; its Logic Hash moved when main's union transitions (#744) merged into the pattern grammar's syntax tree (#1241). Equal names return Identity before the comparison and no two distinct numbers share a rank (#1246), so `>=` differs from `>` only at an unreachable equal rank. Its Logic Hash moved when a match expression gained its scalar-subject fact (#1249); the text is unchanged. |

