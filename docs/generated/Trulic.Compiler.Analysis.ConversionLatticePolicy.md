# Module: Trulic.Compiler.Analysis.ConversionLatticePolicy

[Source file](../../src/Trulic.Compiler/Analysis/ConversionLatticePolicy.trulic)

_Project: `src/Trulic.Compiler`_

## Rationale

> The conversion lattice of the typing pass (#1241, the language reference's
> "Type inference" section): which step a value of one type takes to fill a
> slot of another, which type two numbers join at, and what a join over
> candidate traits gives. The C# adapter ConversionLattice classifies a pair
> of bound types into this vocabulary, and the typing pass, the emitter and
> the slot rules read the one answer. Compiled into Trulic.Compiler through
> the checked-in bootstrap snapshot (ADR-0018).

## Scenarios

- numeric ranks · `RankOf` · verified
- scalar steps · `ScalarStep` · verified
- steps · `StepOf` · verified
- filling steps · `Fills` · verified
- numeric joins · `NumericJoin` · verified
- join outcomes · `JoinOf` · verified
- case fits · `CaseFitOf` · verified
- case entries of an element · `EntersACaseAsAnElement` · verified
- type argument steps · `WidensAsATypeArgument` · verified
- comparison carriers · `ComparisonCarrier` · verified
- equality domains · `EqualityAccepts` · verified
- stored carriers · `StoredCarrier` · verified

**Evidence in this build** · source `4536ee6582d7`

- **Build:** passed
- **Examples:** 86 passed ([RankOf](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/declarations/function/52616e6b4f66) 4, [ScalarStep](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/declarations/function/5363616c617253746570) 8, [StepOf](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/declarations/function/537465704f66) 8, [Fills](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/declarations/function/46696c6c73) 7, [NumericJoin](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/declarations/function/4e756d657269634a6f696e) 6, [JoinOf](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/declarations/function/4a6f696e4f66) 4, [CaseFitOf](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/declarations/function/436173654669744f66) 5, [EntersACaseAsAnElement](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/declarations/function/456e7465727341436173654173416e456c656d656e74) 7, [WidensAsATypeArgument](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/declarations/function/576964656e7341734154797065417267756d656e74) 7, [ComparisonCarrier](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/declarations/function/436f6d70617269736f6e43617272696572) 9, [EqualityAccepts](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/declarations/function/457175616c69747941636365707473) 11, [StoredCarrier](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/declarations/function/53746f72656443617272696572) 10)
- **Claims about all inputs:** none
- **Outcomes:** 51 of 51 with passing evidence (51 by examples: [RankOf](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/declarations/function/52616e6b4f66) 4, [ScalarStep](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/declarations/function/5363616c617253746570) 10, [StepOf](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/declarations/function/537465704f66) 7, [Fills](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/declarations/function/46696c6c73) 2, [NumericJoin](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/declarations/function/4e756d657269634a6f696e) 10, [JoinOf](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/declarations/function/4a6f696e4f66) 4, [CaseFitOf](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/declarations/function/436173654669744f66) 6, [EntersACaseAsAnElement](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/declarations/function/456e7465727341436173654173416e456c656d656e74) 3, [WidensAsATypeArgument](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/declarations/function/576964656e7341734154797065417267756d656e74) 5)
- **Would we notice a change?** [78 changes](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/evidence) · 74 detected · 4 equivalent
- **Assumptions and limits:** none listed in the trust report

## Functions

<a id="/declarations/function/52616e6b4f66"></a>

### `pure RankOf`(name: `String`): `Integer`

The rank of a numeric scalar: Integer, then Decimal, then Rational. Zero
for a name that is not a number.

**Rule:** cases of `name`

| case | result | shown by |
|---|---|---|
| `"Integer"` | `1` | ["equality domains", row 10](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/EqualityAccepts/verify/1/row/10), ["equality domains", row 2](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/EqualityAccepts/verify/1/row/2), ["equality domains", row 4](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/EqualityAccepts/verify/1/row/4), ["numeric joins", row 2](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/NumericJoin/verify/1/row/2), ["numeric joins", row 3](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/NumericJoin/verify/1/row/3), ["numeric joins", row 4](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/NumericJoin/verify/1/row/4), ["numeric joins", row 5](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/NumericJoin/verify/1/row/5), ["numeric ranks", row 1](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/RankOf/verify/1/row/1), ["scalar steps", row 3](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/ScalarStep/verify/1/row/3), ["scalar steps", row 4](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/ScalarStep/verify/1/row/4), ["scalar steps", row 5](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/ScalarStep/verify/1/row/5), ["scalar steps", row 6](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/ScalarStep/verify/1/row/6), ["steps", row 2](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/StepOf/verify/1/row/2), ["steps", row 3](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/StepOf/verify/1/row/3) |
| `"Decimal"` | `2` | ["equality domains", row 2](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/EqualityAccepts/verify/1/row/2), ["equality domains", row 3](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/EqualityAccepts/verify/1/row/3), ["equality domains", row 8](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/EqualityAccepts/verify/1/row/8), ["numeric joins", row 2](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/NumericJoin/verify/1/row/2), ["numeric joins", row 3](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/NumericJoin/verify/1/row/3), ["numeric ranks", row 2](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/RankOf/verify/1/row/2), ["scalar steps", row 3](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/ScalarStep/verify/1/row/3), ["scalar steps", row 4](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/ScalarStep/verify/1/row/4), ["steps", row 2](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/StepOf/verify/1/row/2), ["steps", row 3](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/StepOf/verify/1/row/3) |
| `"Rational"` | `3` | ["equality domains", row 3](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/EqualityAccepts/verify/1/row/3), ["equality domains", row 4](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/EqualityAccepts/verify/1/row/4), ["equality domains", row 5](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/EqualityAccepts/verify/1/row/5), ["numeric ranks", row 3](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/RankOf/verify/1/row/3) |
| `_` | `0` | ["equality domains", row 10](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/EqualityAccepts/verify/1/row/10), ["equality domains", row 11](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/EqualityAccepts/verify/1/row/11), ["equality domains", row 5](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/EqualityAccepts/verify/1/row/5), ["equality domains", row 7](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/EqualityAccepts/verify/1/row/7), ["equality domains", row 8](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/EqualityAccepts/verify/1/row/8), ["equality domains", row 9](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/EqualityAccepts/verify/1/row/9), ["numeric joins", row 4](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/NumericJoin/verify/1/row/4), ["numeric joins", row 5](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/NumericJoin/verify/1/row/5), ["numeric ranks", row 4](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/RankOf/verify/1/row/4), ["scalar steps", row 5](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/ScalarStep/verify/1/row/5), ["scalar steps", row 6](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/ScalarStep/verify/1/row/6), ["scalar steps", row 7](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/ScalarStep/verify/1/row/7), ["scalar steps", row 8](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/ScalarStep/verify/1/row/8) |

**Called by Trulic functions:** [Trulic.Compiler.Analysis.ConversionLatticePolicy.EqualityAccepts](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/declarations/function/457175616c69747941636365707473), [Trulic.Compiler.Analysis.ConversionLatticePolicy.NumericJoin](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/declarations/function/4e756d657269634a6f696e), [Trulic.Compiler.Analysis.ConversionLatticePolicy.ScalarStep](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/declarations/function/5363616c617253746570)

**Verified behaviors:**

- **numeric ranks** _[verified]_ — listed examples checked
  - <a id="/functions/RankOf/verify/1/row/1"></a>`"Integer"` == 1 _[verified]_ — returned `1`
  - <a id="/functions/RankOf/verify/1/row/2"></a>`"Decimal"` == 2 _[verified]_ — returned `2`
  - <a id="/functions/RankOf/verify/1/row/3"></a>`"Rational"` == 3 _[verified]_ — returned `3`
  - <a id="/functions/RankOf/verify/1/row/4"></a>`"String"` == 0 _[verified]_ — returned `0`

**Evidence:** 4 outcomes · 4 by rows · CC 4

**Mutation:** No changes tested

<a id="/declarations/function/5363616c617253746570"></a>

### `pure ScalarStep`(value: `String`, slot: `String`): [Step](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/declarations/union/53746570)

The step a built-in scalar takes to fill a slot of another. An Integer
widens to Decimal or Rational; Decimal widens to Rational. Other distinct pairs refuse.

**Rule:**

<details><summary>Source</summary>

```trulic
{
    if (value == slot) {
        return Step.Identity
    }
    let valueRank = RankOf(value)
    let slotRank = RankOf(slot)
    if (valueRank == 0 || slotRank == 0) {
        return Step.Refused
    }
    if (valueRank > slotRank) {
        return Step.Refused
    }
    return Step.Widen
}
```

</details>

**Calls:** [Trulic.Compiler.Analysis.ConversionLatticePolicy.RankOf](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/declarations/function/52616e6b4f66)

**Called by Trulic functions:** [Trulic.Compiler.Analysis.ConversionLatticePolicy.StepOf](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/declarations/function/537465704f66)

**Verified behaviors:**

- **scalar steps** _[verified]_ — listed examples checked
  - <a id="/functions/ScalarStep/verify/1/row/1"></a>`(value: "Integer", slot: "Integer")` == Step.Identity _[verified]_ — returned a value
  - <a id="/functions/ScalarStep/verify/1/row/2"></a>`(value: "String", slot: "String")` == Step.Identity _[verified]_ — returned a value
  - <a id="/functions/ScalarStep/verify/1/row/3"></a>`(value: "Integer", slot: "Decimal")` == Step.Widen _[verified]_ — returned a value
  - <a id="/functions/ScalarStep/verify/1/row/4"></a>`(value: "Decimal", slot: "Integer")` == Step.Refused _[verified]_ — returned a value
  - <a id="/functions/ScalarStep/verify/1/row/5"></a>`(value: "String", slot: "Integer")` == Step.Refused _[verified]_ — returned a value
  - <a id="/functions/ScalarStep/verify/1/row/6"></a>`(value: "Integer", slot: "String")` == Step.Refused _[verified]_ — returned a value
  - <a id="/functions/ScalarStep/verify/1/row/7"></a>`(value: "LocalDateTime", slot: "Instant")` == Step.Refused _[verified]_ — returned a value
  - <a id="/functions/ScalarStep/verify/1/row/8"></a>`(value: "String", slot: "Uuid")` == Step.Refused _[verified]_ — returned a value

**Evidence:** 10 outcomes · 10 by rows · CC 5

**Mutation:** 13 changes · 12 caught by examples · 1 equivalent on all inputs

- `(value: String, slot: String) -> (slot: String, value: String)` (occurrence 1) caught by `Trulic.Compiler.Analysis.ConversionLatticePolicy.ScalarStep` ["scalar steps", row 3](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/ScalarStep/verify/1/row/3), `Trulic.Compiler.Analysis.ConversionLatticePolicy.ScalarStep` ["scalar steps", row 4](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/ScalarStep/verify/1/row/4), `Trulic.Compiler.Analysis.ConversionLatticePolicy.StepOf` ["steps", row 2](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/StepOf/verify/1/row/2), `Trulic.Compiler.Analysis.ConversionLatticePolicy.StepOf` ["steps", row 3](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/StepOf/verify/1/row/3)
- `if (value == slot) { … } -> (removed)` (occurrence 1) caught by `Trulic.Compiler.Analysis.ConversionLatticePolicy.ScalarStep` ["scalar steps", row 1](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/ScalarStep/verify/1/row/1), `Trulic.Compiler.Analysis.ConversionLatticePolicy.ScalarStep` ["scalar steps", row 2](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/ScalarStep/verify/1/row/2)
- `== -> !=` (occurrence 1) caught by `Trulic.Compiler.Analysis.ConversionLatticePolicy.ScalarStep` ["scalar steps", row 1](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/ScalarStep/verify/1/row/1), `Trulic.Compiler.Analysis.ConversionLatticePolicy.ScalarStep` ["scalar steps", row 2](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/ScalarStep/verify/1/row/2), `Trulic.Compiler.Analysis.ConversionLatticePolicy.ScalarStep` ["scalar steps", row 3](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/ScalarStep/verify/1/row/3), `Trulic.Compiler.Analysis.ConversionLatticePolicy.ScalarStep` ["scalar steps", row 4](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/ScalarStep/verify/1/row/4), `Trulic.Compiler.Analysis.ConversionLatticePolicy.ScalarStep` ["scalar steps", row 5](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/ScalarStep/verify/1/row/5), `Trulic.Compiler.Analysis.ConversionLatticePolicy.ScalarStep` ["scalar steps", row 6](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/ScalarStep/verify/1/row/6), `Trulic.Compiler.Analysis.ConversionLatticePolicy.ScalarStep` ["scalar steps", row 7](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/ScalarStep/verify/1/row/7), `Trulic.Compiler.Analysis.ConversionLatticePolicy.ScalarStep` ["scalar steps", row 8](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/ScalarStep/verify/1/row/8), `Trulic.Compiler.Analysis.ConversionLatticePolicy.StepOf` ["steps", row 2](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/StepOf/verify/1/row/2), `Trulic.Compiler.Analysis.ConversionLatticePolicy.StepOf` ["steps", row 3](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/StepOf/verify/1/row/3)
- `Step.Identity -> Step.Widen` (occurrence 1) caught by `Trulic.Compiler.Analysis.ConversionLatticePolicy.ScalarStep` ["scalar steps", row 1](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/ScalarStep/verify/1/row/1), `Trulic.Compiler.Analysis.ConversionLatticePolicy.ScalarStep` ["scalar steps", row 2](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/ScalarStep/verify/1/row/2)
- `if (valueRank == 0 || slotRank == 0) { … } -> (removed)` (occurrence 1) caught by `Trulic.Compiler.Analysis.ConversionLatticePolicy.ScalarStep` ["scalar steps", row 5](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/ScalarStep/verify/1/row/5), `Trulic.Compiler.Analysis.ConversionLatticePolicy.ScalarStep` ["scalar steps", row 7](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/ScalarStep/verify/1/row/7), `Trulic.Compiler.Analysis.ConversionLatticePolicy.ScalarStep` ["scalar steps", row 8](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/ScalarStep/verify/1/row/8)
- `|| -> &&` (occurrence 1) caught by `Trulic.Compiler.Analysis.ConversionLatticePolicy.ScalarStep` ["scalar steps", row 5](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/ScalarStep/verify/1/row/5)
- `== -> !=` (occurrence 2) caught by `Trulic.Compiler.Analysis.ConversionLatticePolicy.ScalarStep` ["scalar steps", row 3](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/ScalarStep/verify/1/row/3), `Trulic.Compiler.Analysis.ConversionLatticePolicy.ScalarStep` ["scalar steps", row 5](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/ScalarStep/verify/1/row/5), `Trulic.Compiler.Analysis.ConversionLatticePolicy.StepOf` ["steps", row 2](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/StepOf/verify/1/row/2)
- `== -> !=` (occurrence 3) caught by `Trulic.Compiler.Analysis.ConversionLatticePolicy.ScalarStep` ["scalar steps", row 3](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/ScalarStep/verify/1/row/3), `Trulic.Compiler.Analysis.ConversionLatticePolicy.StepOf` ["steps", row 2](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/StepOf/verify/1/row/2)
- `Step.Refused -> Step.Identity` (occurrence 1) caught by `Trulic.Compiler.Analysis.ConversionLatticePolicy.ScalarStep` ["scalar steps", row 5](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/ScalarStep/verify/1/row/5), `Trulic.Compiler.Analysis.ConversionLatticePolicy.ScalarStep` ["scalar steps", row 6](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/ScalarStep/verify/1/row/6), `Trulic.Compiler.Analysis.ConversionLatticePolicy.ScalarStep` ["scalar steps", row 7](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/ScalarStep/verify/1/row/7), `Trulic.Compiler.Analysis.ConversionLatticePolicy.ScalarStep` ["scalar steps", row 8](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/ScalarStep/verify/1/row/8)
- `if (valueRank > slotRank) { … } -> (removed)` (occurrence 1) caught by `Trulic.Compiler.Analysis.ConversionLatticePolicy.ScalarStep` ["scalar steps", row 4](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/ScalarStep/verify/1/row/4), `Trulic.Compiler.Analysis.ConversionLatticePolicy.StepOf` ["steps", row 3](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/StepOf/verify/1/row/3)
- `Step.Refused -> Step.Identity` (occurrence 2) caught by `Trulic.Compiler.Analysis.ConversionLatticePolicy.ScalarStep` ["scalar steps", row 4](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/ScalarStep/verify/1/row/4), `Trulic.Compiler.Analysis.ConversionLatticePolicy.StepOf` ["steps", row 3](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/StepOf/verify/1/row/3)
- `Step.Widen -> Step.ToBase` (occurrence 1) caught by `Trulic.Compiler.Analysis.ConversionLatticePolicy.ScalarStep` ["scalar steps", row 3](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/ScalarStep/verify/1/row/3), `Trulic.Compiler.Analysis.ConversionLatticePolicy.StepOf` ["steps", row 2](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/StepOf/verify/1/row/2)

<a id="/declarations/function/537465704f66"></a>

### `pure StepOf`(relation: [Relation](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/declarations/union/52656c6174696f6e)): [Step](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/declarations/union/53746570)

The step a value takes to fill a slot, by how the two relate.

**Rule:** cases of `relation`

| case | result | shown by |
|---|---|---|
| `SameType` | `Step.Identity` | ["steps", row 1](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/StepOf/verify/1/row/1) |
| `Scalars { Value: value, Slot: slot }` | `ScalarStep(value, slot)` | ["steps", row 2](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/StepOf/verify/1/row/2), ["steps", row 3](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/StepOf/verify/1/row/3) |
| `AlongAliasChain` | `Step.ToBase` | ["steps", row 4](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/StepOf/verify/1/row/4) |
| `IntoAliasChain` | `Step.ToAlias` | ["steps", row 5](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/StepOf/verify/1/row/5) |
| `DeclaredTrait` | `Step.ToTrait` | ["steps", row 6](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/StepOf/verify/1/row/6) |
| `CaseOfUnion` | `Step.ToCase` | ["steps", row 7](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/StepOf/verify/1/row/7) |
| `Unrelated` | `Step.Refused` | ["steps", row 8](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/StepOf/verify/1/row/8) |

**Calls:** [Trulic.Compiler.Analysis.ConversionLatticePolicy.ScalarStep](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/declarations/function/5363616c617253746570)

**Verified behaviors:**

- **steps** _[verified]_ — listed examples checked
  - <a id="/functions/StepOf/verify/1/row/1"></a>`Relation.SameType` == Step.Identity _[verified]_ — returned a value
  - <a id="/functions/StepOf/verify/1/row/2"></a>`Relation.Scalars { Value: "Integer", Slot: "Decimal" }` == Step.Widen _[verified]_ — returned a value
  - <a id="/functions/StepOf/verify/1/row/3"></a>`Relation.Scalars { Value: "Decimal", Slot: "Integer" }` == Step.Refused _[verified]_ — returned a value
  - <a id="/functions/StepOf/verify/1/row/4"></a>`Relation.AlongAliasChain` == Step.ToBase _[verified]_ — returned a value
  - <a id="/functions/StepOf/verify/1/row/5"></a>`Relation.IntoAliasChain` == Step.ToAlias _[verified]_ — returned a value
  - <a id="/functions/StepOf/verify/1/row/6"></a>`Relation.DeclaredTrait` == Step.ToTrait _[verified]_ — returned a value
  - <a id="/functions/StepOf/verify/1/row/7"></a>`Relation.CaseOfUnion` == Step.ToCase _[verified]_ — returned a value
  - <a id="/functions/StepOf/verify/1/row/8"></a>`Relation.Unrelated` == Step.Refused _[verified]_ — returned a value

**Evidence:** 7 outcomes · 7 by rows · CC 7

**Mutation:** 7 changes · 7 caught by examples

- `Step.Identity -> Step.Widen` (occurrence 1) caught by `Trulic.Compiler.Analysis.ConversionLatticePolicy.StepOf` ["steps", row 1](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/StepOf/verify/1/row/1)
- `ScalarStep(value, slot) -> ScalarStep(slot, value)` (occurrence 1) caught by `Trulic.Compiler.Analysis.ConversionLatticePolicy.StepOf` ["steps", row 2](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/StepOf/verify/1/row/2), `Trulic.Compiler.Analysis.ConversionLatticePolicy.StepOf` ["steps", row 3](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/StepOf/verify/1/row/3)
- `Step.ToBase -> Step.ToAlias` (occurrence 1) caught by `Trulic.Compiler.Analysis.ConversionLatticePolicy.StepOf` ["steps", row 4](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/StepOf/verify/1/row/4)
- `Step.ToAlias -> Step.ToTrait` (occurrence 1) caught by `Trulic.Compiler.Analysis.ConversionLatticePolicy.StepOf` ["steps", row 5](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/StepOf/verify/1/row/5)
- `Step.ToTrait -> Step.ToCase` (occurrence 1) caught by `Trulic.Compiler.Analysis.ConversionLatticePolicy.StepOf` ["steps", row 6](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/StepOf/verify/1/row/6)
- `Step.ToCase -> Step.Refused` (occurrence 1) caught by `Trulic.Compiler.Analysis.ConversionLatticePolicy.StepOf` ["steps", row 7](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/StepOf/verify/1/row/7)
- `Step.Refused -> Step.Identity` (occurrence 1) caught by `Trulic.Compiler.Analysis.ConversionLatticePolicy.StepOf` ["steps", row 8](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/StepOf/verify/1/row/8)

<a id="/declarations/function/46696c6c73"></a>

### `pure Fills`(step: [Step](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/declarations/union/53746570)): `Boolean`

Whether a step lets the value fill the slot.

**Rule:** cases of `step`

| case | result | shown by |
|---|---|---|
| `Refused` | `false` | ["filling steps", row 7](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/Fills/verify/1/row/7) |
| `_` | `true` | ["filling steps", row 1](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/Fills/verify/1/row/1), ["filling steps", row 2](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/Fills/verify/1/row/2), ["filling steps", row 3](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/Fills/verify/1/row/3), ["filling steps", row 4](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/Fills/verify/1/row/4), ["filling steps", row 5](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/Fills/verify/1/row/5), ["filling steps", row 6](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/Fills/verify/1/row/6) |

**Verified behaviors:**

- **filling steps** _[verified]_ — listed examples checked
  - <a id="/functions/Fills/verify/1/row/1"></a>`Step.Identity` == true _[verified]_ — returned `true`
  - <a id="/functions/Fills/verify/1/row/2"></a>`Step.Widen` == true _[verified]_ — returned `true`
  - <a id="/functions/Fills/verify/1/row/3"></a>`Step.ToBase` == true _[verified]_ — returned `true`
  - <a id="/functions/Fills/verify/1/row/4"></a>`Step.ToAlias` == true _[verified]_ — returned `true`
  - <a id="/functions/Fills/verify/1/row/5"></a>`Step.ToTrait` == true _[verified]_ — returned `true`
  - <a id="/functions/Fills/verify/1/row/6"></a>`Step.ToCase` == true _[verified]_ — returned `true`
  - <a id="/functions/Fills/verify/1/row/7"></a>`Step.Refused` == false _[verified]_ — returned `false`

**Evidence:** 2 outcomes · 2 by rows · CC 2

**Mutation:** 2 changes · 2 caught by examples

- `false -> true` (occurrence 1) caught by `Trulic.Compiler.Analysis.ConversionLatticePolicy.Fills` ["filling steps", row 7](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/Fills/verify/1/row/7)
- `true -> false` (occurrence 1) caught by `Trulic.Compiler.Analysis.ConversionLatticePolicy.Fills` ["filling steps", row 1](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/Fills/verify/1/row/1), `Trulic.Compiler.Analysis.ConversionLatticePolicy.Fills` ["filling steps", row 2](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/Fills/verify/1/row/2), `Trulic.Compiler.Analysis.ConversionLatticePolicy.Fills` ["filling steps", row 3](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/Fills/verify/1/row/3), `Trulic.Compiler.Analysis.ConversionLatticePolicy.Fills` ["filling steps", row 4](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/Fills/verify/1/row/4), `Trulic.Compiler.Analysis.ConversionLatticePolicy.Fills` ["filling steps", row 5](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/Fills/verify/1/row/5), `Trulic.Compiler.Analysis.ConversionLatticePolicy.Fills` ["filling steps", row 6](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/Fills/verify/1/row/6)

<a id="/declarations/function/4e756d657269634a6f696e"></a>

### `pure NumericJoin`(left: `String`, right: `String`): `String`

The name two numbers join at: the one of the higher rank, whichever side
it is on (#1120). An empty name is no join.

**Rule:**

<details><summary>Source</summary>

```trulic
{
    if (left == right) {
        return left
    }
    let leftRank = RankOf(left)
    let rightRank = RankOf(right)
    if (leftRank == 0 || rightRank == 0) {
        return ""
    }
    if (leftRank < rightRank) {
        return right
    }
    return left
}
```

</details>

**Calls:** [Trulic.Compiler.Analysis.ConversionLatticePolicy.RankOf](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/declarations/function/52616e6b4f66)

**Verified behaviors:**

- **numeric joins** _[verified]_ — listed examples checked
  - `(left: "Integer", right: "Integer")` == "Integer" _[verified]_ — returned a value
  - <a id="/functions/NumericJoin/verify/1/row/2"></a>`(left: "Integer", right: "Decimal")` == "Decimal" _[verified]_ — returned a value
  - <a id="/functions/NumericJoin/verify/1/row/3"></a>`(left: "Decimal", right: "Integer")` == "Decimal" _[verified]_ — returned a value
  - <a id="/functions/NumericJoin/verify/1/row/4"></a>`(left: "String", right: "Integer")` == "" _[verified]_ — returned a value
  - <a id="/functions/NumericJoin/verify/1/row/5"></a>`(left: "Integer", right: "String")` == "" _[verified]_ — returned a value
  - <a id="/functions/NumericJoin/verify/1/row/6"></a>`(left: "String", right: "String")` == "String" _[verified]_ — returned a value

**Evidence:** 10 outcomes · 10 by rows · CC 5

**Mutation:** 9 changes · 7 caught by examples · 2 equivalent on all inputs

- `if (left == right) { … } -> (removed)` (occurrence 1) caught by `Trulic.Compiler.Analysis.ConversionLatticePolicy.NumericJoin` ["numeric joins", row 6](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/NumericJoin/verify/1/row/6)
- `== -> !=` (occurrence 1) caught by `Trulic.Compiler.Analysis.ConversionLatticePolicy.NumericJoin` ["numeric joins", row 2](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/NumericJoin/verify/1/row/2), `Trulic.Compiler.Analysis.ConversionLatticePolicy.NumericJoin` ["numeric joins", row 4](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/NumericJoin/verify/1/row/4), `Trulic.Compiler.Analysis.ConversionLatticePolicy.NumericJoin` ["numeric joins", row 5](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/NumericJoin/verify/1/row/5), `Trulic.Compiler.Analysis.ConversionLatticePolicy.NumericJoin` ["numeric joins", row 6](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/NumericJoin/verify/1/row/6)
- `if (leftRank == 0 || rightRank == 0) { … } -> (removed)` (occurrence 1) caught by `Trulic.Compiler.Analysis.ConversionLatticePolicy.NumericJoin` ["numeric joins", row 4](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/NumericJoin/verify/1/row/4), `Trulic.Compiler.Analysis.ConversionLatticePolicy.NumericJoin` ["numeric joins", row 5](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/NumericJoin/verify/1/row/5)
- `|| -> &&` (occurrence 1) caught by `Trulic.Compiler.Analysis.ConversionLatticePolicy.NumericJoin` ["numeric joins", row 4](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/NumericJoin/verify/1/row/4), `Trulic.Compiler.Analysis.ConversionLatticePolicy.NumericJoin` ["numeric joins", row 5](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/NumericJoin/verify/1/row/5)
- `== -> !=` (occurrence 2) caught by `Trulic.Compiler.Analysis.ConversionLatticePolicy.NumericJoin` ["numeric joins", row 2](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/NumericJoin/verify/1/row/2), `Trulic.Compiler.Analysis.ConversionLatticePolicy.NumericJoin` ["numeric joins", row 3](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/NumericJoin/verify/1/row/3), `Trulic.Compiler.Analysis.ConversionLatticePolicy.NumericJoin` ["numeric joins", row 4](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/NumericJoin/verify/1/row/4)
- `== -> !=` (occurrence 3) caught by `Trulic.Compiler.Analysis.ConversionLatticePolicy.NumericJoin` ["numeric joins", row 2](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/NumericJoin/verify/1/row/2), `Trulic.Compiler.Analysis.ConversionLatticePolicy.NumericJoin` ["numeric joins", row 3](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/NumericJoin/verify/1/row/3), `Trulic.Compiler.Analysis.ConversionLatticePolicy.NumericJoin` ["numeric joins", row 5](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/NumericJoin/verify/1/row/5)
- `if (leftRank < rightRank) { … } -> (removed)` (occurrence 1) caught by `Trulic.Compiler.Analysis.ConversionLatticePolicy.NumericJoin` ["numeric joins", row 2](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/NumericJoin/verify/1/row/2)

<a id="/declarations/function/4a6f696e4f66"></a>

### `pure JoinOf`(candidates: `Integer`): [JoinOutcome](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/declarations/union/4a6f696e4f7574636f6d65)

What a join gives, from how many candidates hold every value (D4). One is
the join. None is an error that names the values; two or more an error
that names each candidate.

**Rule:**

<details><summary>Source</summary>

```trulic
{
    if (candidates == 0) {
        return JoinOutcome.NoCandidate
    }
    if (candidates == 1) {
        return JoinOutcome.Joined
    }
    return JoinOutcome.Ambiguous
}
```

</details>

**Verified behaviors:**

- **join outcomes** _[verified]_ — listed examples checked
  - <a id="/functions/JoinOf/verify/1/row/1"></a>`0` == JoinOutcome.NoCandidate _[verified]_ — returned a value
  - <a id="/functions/JoinOf/verify/1/row/2"></a>`1` == JoinOutcome.Joined _[verified]_ — returned a value
  - <a id="/functions/JoinOf/verify/1/row/3"></a>`2` == JoinOutcome.Ambiguous _[verified]_ — returned a value
  - <a id="/functions/JoinOf/verify/1/row/4"></a>`3` == JoinOutcome.Ambiguous _[verified]_ — returned a value

**Generated questions**

Ask the policy owner for the expected result. Each replay shows what the current rule does.

- <a id="/declarations/function/4a6f696e4f66/questions/FABED8E59FA07E658A200412149067E6560C313E4D43805999D881541192FD01"></a>**Should JoinOf return a value when candidates is -1?**
  `JoinOf(-1)` returned `JoinOutcome.Ambiguous`. Based on ["join outcomes", row 1](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/JoinOf/verify/1/row/1).

**Evidence:** 4 outcomes · 4 by rows · CC 3

**Mutation:** 7 changes · 7 caught by examples

- `if (candidates == 0) { … } -> (removed)` (occurrence 1) caught by `Trulic.Compiler.Analysis.ConversionLatticePolicy.JoinOf` ["join outcomes", row 1](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/JoinOf/verify/1/row/1)
- `== -> !=` (occurrence 1) caught by `Trulic.Compiler.Analysis.ConversionLatticePolicy.JoinOf` ["join outcomes", row 1](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/JoinOf/verify/1/row/1), `Trulic.Compiler.Analysis.ConversionLatticePolicy.JoinOf` ["join outcomes", row 2](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/JoinOf/verify/1/row/2), `Trulic.Compiler.Analysis.ConversionLatticePolicy.JoinOf` ["join outcomes", row 3](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/JoinOf/verify/1/row/3), `Trulic.Compiler.Analysis.ConversionLatticePolicy.JoinOf` ["join outcomes", row 4](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/JoinOf/verify/1/row/4)
- `JoinOutcome.NoCandidate -> JoinOutcome.Ambiguous` (occurrence 1) caught by `Trulic.Compiler.Analysis.ConversionLatticePolicy.JoinOf` ["join outcomes", row 1](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/JoinOf/verify/1/row/1)
- `if (candidates == 1) { … } -> (removed)` (occurrence 1) caught by `Trulic.Compiler.Analysis.ConversionLatticePolicy.JoinOf` ["join outcomes", row 2](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/JoinOf/verify/1/row/2)
- `== -> !=` (occurrence 2) caught by `Trulic.Compiler.Analysis.ConversionLatticePolicy.JoinOf` ["join outcomes", row 2](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/JoinOf/verify/1/row/2), `Trulic.Compiler.Analysis.ConversionLatticePolicy.JoinOf` ["join outcomes", row 3](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/JoinOf/verify/1/row/3), `Trulic.Compiler.Analysis.ConversionLatticePolicy.JoinOf` ["join outcomes", row 4](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/JoinOf/verify/1/row/4)
- `JoinOutcome.Joined -> JoinOutcome.NoCandidate` (occurrence 1) caught by `Trulic.Compiler.Analysis.ConversionLatticePolicy.JoinOf` ["join outcomes", row 2](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/JoinOf/verify/1/row/2)
- `JoinOutcome.Ambiguous -> JoinOutcome.Joined` (occurrence 1) caught by `Trulic.Compiler.Analysis.ConversionLatticePolicy.JoinOf` ["join outcomes", row 3](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/JoinOf/verify/1/row/3), `Trulic.Compiler.Analysis.ConversionLatticePolicy.JoinOf` ["join outcomes", row 4](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/JoinOf/verify/1/row/4)

<a id="/declarations/function/436173654669744f66"></a>

### `pure CaseFitOf`(ownType: `Integer`, converting: `Integer`): [CaseFit](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/declarations/union/43617365466974)

The case a value fills, from how many of the union's cases are its own
type and how many it converts to in one step (D8b). A case whose type is
the value's own type wins, so `"a@b"` at `union Mail(Email, String)` is the
`String` case; otherwise the one case it converts to; two converting cases
are refused at the use. A declaration lists no type twice, so at most one
case is the value's own type.

**Rule:**

<details><summary>Source</summary>

```trulic
{
    if (ownType > 0) {
        return CaseFit.OwnType
    }
    if (converting == 0) {
        return CaseFit.NoCase
    }
    if (converting == 1) {
        return CaseFit.Converted
    }
    return CaseFit.Ambiguous
}
```

</details>

**Verified behaviors:**

- **case fits** _[verified]_ — listed examples checked
  - <a id="/functions/CaseFitOf/verify/1/row/1"></a>`(ownType: 1, converting: 0)` == CaseFit.OwnType _[verified]_ — returned a value
  - <a id="/functions/CaseFitOf/verify/1/row/2"></a>`(ownType: 1, converting: 2)` == CaseFit.OwnType _[verified]_ — returned a value
  - <a id="/functions/CaseFitOf/verify/1/row/3"></a>`(ownType: 0, converting: 1)` == CaseFit.Converted _[verified]_ — returned a value
  - <a id="/functions/CaseFitOf/verify/1/row/4"></a>`(ownType: 0, converting: 2)` == CaseFit.Ambiguous _[verified]_ — returned a value
  - <a id="/functions/CaseFitOf/verify/1/row/5"></a>`(ownType: 0, converting: 0)` == CaseFit.NoCase _[verified]_ — returned a value

**Generated questions**

Ask the policy owner for the expected result. Each replay shows what the current rule does.

- <a id="/declarations/function/436173654669744f66/questions/0F51D250162CBD15FD53C969BAACDD5318778FC55F77202488B1B1A69EF3999A"></a>**Should CaseFitOf return a value when ownType is -1?**
  `CaseFitOf(-1, 0)` returned `CaseFit.NoCase`. Based on ["case fits", row 1](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/CaseFitOf/verify/1/row/1).
- <a id="/declarations/function/436173654669744f66/questions/63C5602C80D05D31AD8A0F71B6E194477B20E079D6F9331B7F9C3B7ACC08F2CB"></a>**Should CaseFitOf return a value when ownType is -1?**
  `CaseFitOf(-1, 2)` returned `CaseFit.Ambiguous`. Based on ["case fits", row 2](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/CaseFitOf/verify/1/row/2).

**Evidence:** 6 outcomes · 6 by rows · CC 4

**Mutation:** 11 changes · 11 caught by examples

- `(ownType: Integer, converting: Integer) -> (converting: Integer, ownType: Integer)` (occurrence 1) caught by `Trulic.Compiler.Analysis.ConversionLatticePolicy.CaseFitOf` ["case fits", row 1](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/CaseFitOf/verify/1/row/1), `Trulic.Compiler.Analysis.ConversionLatticePolicy.CaseFitOf` ["case fits", row 3](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/CaseFitOf/verify/1/row/3), `Trulic.Compiler.Analysis.ConversionLatticePolicy.CaseFitOf` ["case fits", row 4](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/CaseFitOf/verify/1/row/4)
- `if (ownType > 0) { … } -> (removed)` (occurrence 1) caught by `Trulic.Compiler.Analysis.ConversionLatticePolicy.CaseFitOf` ["case fits", row 1](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/CaseFitOf/verify/1/row/1), `Trulic.Compiler.Analysis.ConversionLatticePolicy.CaseFitOf` ["case fits", row 2](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/CaseFitOf/verify/1/row/2)
- `> -> >=` (occurrence 1) caught by `Trulic.Compiler.Analysis.ConversionLatticePolicy.CaseFitOf` ["case fits", row 3](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/CaseFitOf/verify/1/row/3), `Trulic.Compiler.Analysis.ConversionLatticePolicy.CaseFitOf` ["case fits", row 4](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/CaseFitOf/verify/1/row/4), `Trulic.Compiler.Analysis.ConversionLatticePolicy.CaseFitOf` ["case fits", row 5](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/CaseFitOf/verify/1/row/5)
- `CaseFit.OwnType -> CaseFit.Converted` (occurrence 1) caught by `Trulic.Compiler.Analysis.ConversionLatticePolicy.CaseFitOf` ["case fits", row 1](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/CaseFitOf/verify/1/row/1), `Trulic.Compiler.Analysis.ConversionLatticePolicy.CaseFitOf` ["case fits", row 2](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/CaseFitOf/verify/1/row/2)
- `if (converting == 0) { … } -> (removed)` (occurrence 1) caught by `Trulic.Compiler.Analysis.ConversionLatticePolicy.CaseFitOf` ["case fits", row 5](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/CaseFitOf/verify/1/row/5)
- `== -> !=` (occurrence 1) caught by `Trulic.Compiler.Analysis.ConversionLatticePolicy.CaseFitOf` ["case fits", row 3](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/CaseFitOf/verify/1/row/3), `Trulic.Compiler.Analysis.ConversionLatticePolicy.CaseFitOf` ["case fits", row 4](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/CaseFitOf/verify/1/row/4), `Trulic.Compiler.Analysis.ConversionLatticePolicy.CaseFitOf` ["case fits", row 5](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/CaseFitOf/verify/1/row/5)
- `CaseFit.NoCase -> CaseFit.OwnType` (occurrence 1) caught by `Trulic.Compiler.Analysis.ConversionLatticePolicy.CaseFitOf` ["case fits", row 5](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/CaseFitOf/verify/1/row/5)
- `if (converting == 1) { … } -> (removed)` (occurrence 1) caught by `Trulic.Compiler.Analysis.ConversionLatticePolicy.CaseFitOf` ["case fits", row 3](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/CaseFitOf/verify/1/row/3)
- `== -> !=` (occurrence 2) caught by `Trulic.Compiler.Analysis.ConversionLatticePolicy.CaseFitOf` ["case fits", row 3](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/CaseFitOf/verify/1/row/3), `Trulic.Compiler.Analysis.ConversionLatticePolicy.CaseFitOf` ["case fits", row 4](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/CaseFitOf/verify/1/row/4)
- `CaseFit.Converted -> CaseFit.Ambiguous` (occurrence 1) caught by `Trulic.Compiler.Analysis.ConversionLatticePolicy.CaseFitOf` ["case fits", row 3](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/CaseFitOf/verify/1/row/3)
- `CaseFit.Ambiguous -> CaseFit.NoCase` (occurrence 1) caught by `Trulic.Compiler.Analysis.ConversionLatticePolicy.CaseFitOf` ["case fits", row 4](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/CaseFitOf/verify/1/row/4)

<a id="/declarations/function/456e7465727341436173654173416e456c656d656e74"></a>

### `pure EntersACaseAsAnElement`(step: [Step](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/declarations/union/53746570)): `Boolean`

Whether a stored container's element enters a case of the slot's union by
the step it takes to the case's type (§3.5.3): as the case's own type, or
down its alias chain to it. A stored element enters a case by no other
step, so a case reached by widening, by entering an alias or through a
trait is no landing inside a container.

**Rule:** cases of `step`

| case | result | shown by |
|---|---|---|
| `Identity` | `true` | ["case entries of an element", row 1](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/EntersACaseAsAnElement/verify/1/row/1) |
| `ToBase` | `true` | ["case entries of an element", row 2](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/EntersACaseAsAnElement/verify/1/row/2) |
| `_` | `false` | ["case entries of an element", row 3](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/EntersACaseAsAnElement/verify/1/row/3), ["case entries of an element", row 4](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/EntersACaseAsAnElement/verify/1/row/4), ["case entries of an element", row 5](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/EntersACaseAsAnElement/verify/1/row/5), ["case entries of an element", row 6](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/EntersACaseAsAnElement/verify/1/row/6), ["case entries of an element", row 7](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/EntersACaseAsAnElement/verify/1/row/7) |

**Verified behaviors:**

- **case entries of an element** _[verified]_ — listed examples checked
  - <a id="/functions/EntersACaseAsAnElement/verify/1/row/1"></a>`Step.Identity` == true _[verified]_ — returned `true`
  - <a id="/functions/EntersACaseAsAnElement/verify/1/row/2"></a>`Step.ToBase` == true _[verified]_ — returned `true`
  - <a id="/functions/EntersACaseAsAnElement/verify/1/row/3"></a>`Step.Widen` == false _[verified]_ — returned `false`
  - <a id="/functions/EntersACaseAsAnElement/verify/1/row/4"></a>`Step.ToAlias` == false _[verified]_ — returned `false`
  - <a id="/functions/EntersACaseAsAnElement/verify/1/row/5"></a>`Step.ToTrait` == false _[verified]_ — returned `false`
  - <a id="/functions/EntersACaseAsAnElement/verify/1/row/6"></a>`Step.ToCase` == false _[verified]_ — returned `false`
  - <a id="/functions/EntersACaseAsAnElement/verify/1/row/7"></a>`Step.Refused` == false _[verified]_ — returned `false`

**Evidence:** 3 outcomes · 3 by rows · CC 3

**Mutation:** 3 changes · 3 caught by examples

- `true -> false` (occurrence 1) caught by `Trulic.Compiler.Analysis.ConversionLatticePolicy.EntersACaseAsAnElement` ["case entries of an element", row 1](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/EntersACaseAsAnElement/verify/1/row/1)
- `true -> false` (occurrence 2) caught by `Trulic.Compiler.Analysis.ConversionLatticePolicy.EntersACaseAsAnElement` ["case entries of an element", row 2](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/EntersACaseAsAnElement/verify/1/row/2)
- `false -> true` (occurrence 1) caught by `Trulic.Compiler.Analysis.ConversionLatticePolicy.EntersACaseAsAnElement` ["case entries of an element", row 3](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/EntersACaseAsAnElement/verify/1/row/3), `Trulic.Compiler.Analysis.ConversionLatticePolicy.EntersACaseAsAnElement` ["case entries of an element", row 4](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/EntersACaseAsAnElement/verify/1/row/4), `Trulic.Compiler.Analysis.ConversionLatticePolicy.EntersACaseAsAnElement` ["case entries of an element", row 5](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/EntersACaseAsAnElement/verify/1/row/5), `Trulic.Compiler.Analysis.ConversionLatticePolicy.EntersACaseAsAnElement` ["case entries of an element", row 6](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/EntersACaseAsAnElement/verify/1/row/6), `Trulic.Compiler.Analysis.ConversionLatticePolicy.EntersACaseAsAnElement` ["case entries of an element", row 7](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/EntersACaseAsAnElement/verify/1/row/7)

<a id="/declarations/function/576964656e7341734154797065417267756d656e74"></a>

### `pure WidensAsATypeArgument`(step: [Step](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/declarations/union/53746570)): `Boolean`

Whether a type argument of a stored generic instance takes the step to
the slot instance's argument (§3.9): it stays, reads down its alias chain,
widens as a number, or enters the case of a union. A type argument never
narrows, so it enters no alias and no trait.

**Rule:** cases of `step`

| case | result | shown by |
|---|---|---|
| `Identity` | `true` | ["type argument steps", row 1](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/WidensAsATypeArgument/verify/1/row/1) |
| `ToBase` | `true` | ["type argument steps", row 2](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/WidensAsATypeArgument/verify/1/row/2) |
| `Widen` | `true` | ["type argument steps", row 3](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/WidensAsATypeArgument/verify/1/row/3) |
| `ToCase` | `true` | ["type argument steps", row 4](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/WidensAsATypeArgument/verify/1/row/4) |
| `_` | `false` | ["type argument steps", row 5](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/WidensAsATypeArgument/verify/1/row/5), ["type argument steps", row 6](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/WidensAsATypeArgument/verify/1/row/6), ["type argument steps", row 7](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/WidensAsATypeArgument/verify/1/row/7) |

**Verified behaviors:**

- **type argument steps** _[verified]_ — listed examples checked
  - <a id="/functions/WidensAsATypeArgument/verify/1/row/1"></a>`Step.Identity` == true _[verified]_ — returned `true`
  - <a id="/functions/WidensAsATypeArgument/verify/1/row/2"></a>`Step.ToBase` == true _[verified]_ — returned `true`
  - <a id="/functions/WidensAsATypeArgument/verify/1/row/3"></a>`Step.Widen` == true _[verified]_ — returned `true`
  - <a id="/functions/WidensAsATypeArgument/verify/1/row/4"></a>`Step.ToCase` == true _[verified]_ — returned `true`
  - <a id="/functions/WidensAsATypeArgument/verify/1/row/5"></a>`Step.ToAlias` == false _[verified]_ — returned `false`
  - <a id="/functions/WidensAsATypeArgument/verify/1/row/6"></a>`Step.ToTrait` == false _[verified]_ — returned `false`
  - <a id="/functions/WidensAsATypeArgument/verify/1/row/7"></a>`Step.Refused` == false _[verified]_ — returned `false`

**Evidence:** 5 outcomes · 5 by rows · CC 5

**Mutation:** 5 changes · 5 caught by examples

- `true -> false` (occurrence 1) caught by `Trulic.Compiler.Analysis.ConversionLatticePolicy.WidensAsATypeArgument` ["type argument steps", row 1](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/WidensAsATypeArgument/verify/1/row/1)
- `true -> false` (occurrence 2) caught by `Trulic.Compiler.Analysis.ConversionLatticePolicy.WidensAsATypeArgument` ["type argument steps", row 2](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/WidensAsATypeArgument/verify/1/row/2)
- `true -> false` (occurrence 3) caught by `Trulic.Compiler.Analysis.ConversionLatticePolicy.WidensAsATypeArgument` ["type argument steps", row 3](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/WidensAsATypeArgument/verify/1/row/3)
- `true -> false` (occurrence 4) caught by `Trulic.Compiler.Analysis.ConversionLatticePolicy.WidensAsATypeArgument` ["type argument steps", row 4](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/WidensAsATypeArgument/verify/1/row/4)
- `false -> true` (occurrence 1) caught by `Trulic.Compiler.Analysis.ConversionLatticePolicy.WidensAsATypeArgument` ["type argument steps", row 5](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/WidensAsATypeArgument/verify/1/row/5), `Trulic.Compiler.Analysis.ConversionLatticePolicy.WidensAsATypeArgument` ["type argument steps", row 6](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/WidensAsATypeArgument/verify/1/row/6), `Trulic.Compiler.Analysis.ConversionLatticePolicy.WidensAsATypeArgument` ["type argument steps", row 7](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/WidensAsATypeArgument/verify/1/row/7)

<a id="/declarations/function/436f6d70617269736f6e43617272696572"></a>

### `pure ComparisonCarrier`(name: `String`): `Boolean`

Numeric comparison joins recurse through every container a stored value
converts in: a list, an option, a map and either arm of a result.

**Rule:** `name == "List" || name == "Option" || name == "Map" || name == "Result"`

**Verified behaviors:**

- **comparison carriers** _[verified]_ — listed examples checked
  - <a id="/functions/ComparisonCarrier/verify/1/row/1"></a>`"List"` == true _[verified]_ — returned a value
  - <a id="/functions/ComparisonCarrier/verify/1/row/2"></a>`"Option"` == true _[verified]_ — returned a value
  - <a id="/functions/ComparisonCarrier/verify/1/row/3"></a>`"Map"` == true _[verified]_ — returned a value
  - <a id="/functions/ComparisonCarrier/verify/1/row/4"></a>`"Result"` == true _[verified]_ — returned a value
  - <a id="/functions/ComparisonCarrier/verify/1/row/5"></a>`"Integer"` == false _[verified]_ — returned a value
  - <a id="/functions/ComparisonCarrier/verify/1/row/6"></a>`"Decimal"` == false _[verified]_ — returned a value
  - <a id="/functions/ComparisonCarrier/verify/1/row/7"></a>`"Rational"` == false _[verified]_ — returned a value
  - <a id="/functions/ComparisonCarrier/verify/1/row/8"></a>`"String"` == false _[verified]_ — returned a value
  - <a id="/functions/ComparisonCarrier/verify/1/row/9"></a>`"Scalar"` == false _[verified]_ — returned a value

**Evidence:** no branch outcomes to cover · CC 1

**Mutation:** 7 changes · 7 caught by examples

- `|| -> &&` (occurrence 1) caught by `Trulic.Compiler.Analysis.ConversionLatticePolicy.ComparisonCarrier` ["comparison carriers", row 1](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/ComparisonCarrier/verify/1/row/1), `Trulic.Compiler.Analysis.ConversionLatticePolicy.ComparisonCarrier` ["comparison carriers", row 2](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/ComparisonCarrier/verify/1/row/2), `Trulic.Compiler.Analysis.ConversionLatticePolicy.ComparisonCarrier` ["comparison carriers", row 3](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/ComparisonCarrier/verify/1/row/3), `Trulic.Compiler.Analysis.ConversionLatticePolicy.ComparisonCarrier` ["comparison carriers", row 4](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/ComparisonCarrier/verify/1/row/4)
- `|| -> &&` (occurrence 2) caught by `Trulic.Compiler.Analysis.ConversionLatticePolicy.ComparisonCarrier` ["comparison carriers", row 1](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/ComparisonCarrier/verify/1/row/1), `Trulic.Compiler.Analysis.ConversionLatticePolicy.ComparisonCarrier` ["comparison carriers", row 2](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/ComparisonCarrier/verify/1/row/2), `Trulic.Compiler.Analysis.ConversionLatticePolicy.ComparisonCarrier` ["comparison carriers", row 3](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/ComparisonCarrier/verify/1/row/3)
- `|| -> &&` (occurrence 3) caught by `Trulic.Compiler.Analysis.ConversionLatticePolicy.ComparisonCarrier` ["comparison carriers", row 1](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/ComparisonCarrier/verify/1/row/1), `Trulic.Compiler.Analysis.ConversionLatticePolicy.ComparisonCarrier` ["comparison carriers", row 2](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/ComparisonCarrier/verify/1/row/2)
- `== -> !=` (occurrence 1) caught by `Trulic.Compiler.Analysis.ConversionLatticePolicy.ComparisonCarrier` ["comparison carriers", row 1](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/ComparisonCarrier/verify/1/row/1), `Trulic.Compiler.Analysis.ConversionLatticePolicy.ComparisonCarrier` ["comparison carriers", row 5](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/ComparisonCarrier/verify/1/row/5), `Trulic.Compiler.Analysis.ConversionLatticePolicy.ComparisonCarrier` ["comparison carriers", row 6](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/ComparisonCarrier/verify/1/row/6), `Trulic.Compiler.Analysis.ConversionLatticePolicy.ComparisonCarrier` ["comparison carriers", row 7](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/ComparisonCarrier/verify/1/row/7), `Trulic.Compiler.Analysis.ConversionLatticePolicy.ComparisonCarrier` ["comparison carriers", row 8](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/ComparisonCarrier/verify/1/row/8), `Trulic.Compiler.Analysis.ConversionLatticePolicy.ComparisonCarrier` ["comparison carriers", row 9](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/ComparisonCarrier/verify/1/row/9)
- `== -> !=` (occurrence 2) caught by `Trulic.Compiler.Analysis.ConversionLatticePolicy.ComparisonCarrier` ["comparison carriers", row 2](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/ComparisonCarrier/verify/1/row/2), `Trulic.Compiler.Analysis.ConversionLatticePolicy.ComparisonCarrier` ["comparison carriers", row 5](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/ComparisonCarrier/verify/1/row/5), `Trulic.Compiler.Analysis.ConversionLatticePolicy.ComparisonCarrier` ["comparison carriers", row 6](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/ComparisonCarrier/verify/1/row/6), `Trulic.Compiler.Analysis.ConversionLatticePolicy.ComparisonCarrier` ["comparison carriers", row 7](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/ComparisonCarrier/verify/1/row/7), `Trulic.Compiler.Analysis.ConversionLatticePolicy.ComparisonCarrier` ["comparison carriers", row 8](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/ComparisonCarrier/verify/1/row/8), `Trulic.Compiler.Analysis.ConversionLatticePolicy.ComparisonCarrier` ["comparison carriers", row 9](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/ComparisonCarrier/verify/1/row/9)
- `== -> !=` (occurrence 3) caught by `Trulic.Compiler.Analysis.ConversionLatticePolicy.ComparisonCarrier` ["comparison carriers", row 3](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/ComparisonCarrier/verify/1/row/3), `Trulic.Compiler.Analysis.ConversionLatticePolicy.ComparisonCarrier` ["comparison carriers", row 5](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/ComparisonCarrier/verify/1/row/5), `Trulic.Compiler.Analysis.ConversionLatticePolicy.ComparisonCarrier` ["comparison carriers", row 6](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/ComparisonCarrier/verify/1/row/6), `Trulic.Compiler.Analysis.ConversionLatticePolicy.ComparisonCarrier` ["comparison carriers", row 7](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/ComparisonCarrier/verify/1/row/7), `Trulic.Compiler.Analysis.ConversionLatticePolicy.ComparisonCarrier` ["comparison carriers", row 8](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/ComparisonCarrier/verify/1/row/8), `Trulic.Compiler.Analysis.ConversionLatticePolicy.ComparisonCarrier` ["comparison carriers", row 9](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/ComparisonCarrier/verify/1/row/9)
- `== -> !=` (occurrence 4) caught by `Trulic.Compiler.Analysis.ConversionLatticePolicy.ComparisonCarrier` ["comparison carriers", row 4](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/ComparisonCarrier/verify/1/row/4), `Trulic.Compiler.Analysis.ConversionLatticePolicy.ComparisonCarrier` ["comparison carriers", row 5](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/ComparisonCarrier/verify/1/row/5), `Trulic.Compiler.Analysis.ConversionLatticePolicy.ComparisonCarrier` ["comparison carriers", row 6](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/ComparisonCarrier/verify/1/row/6), `Trulic.Compiler.Analysis.ConversionLatticePolicy.ComparisonCarrier` ["comparison carriers", row 7](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/ComparisonCarrier/verify/1/row/7), `Trulic.Compiler.Analysis.ConversionLatticePolicy.ComparisonCarrier` ["comparison carriers", row 8](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/ComparisonCarrier/verify/1/row/8), `Trulic.Compiler.Analysis.ConversionLatticePolicy.ComparisonCarrier` ["comparison carriers", row 9](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/ComparisonCarrier/verify/1/row/9)

<a id="/declarations/function/457175616c69747941636365707473"></a>

### `pure EqualityAccepts`(left: `String`, right: `String`): `Boolean`

Numeric equality compares exact values at their common numeric representation.

**Rule:** `left == right || RankOf(left) > 0 && RankOf(right) > 0`

**Calls:** [Trulic.Compiler.Analysis.ConversionLatticePolicy.RankOf](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/declarations/function/52616e6b4f66)

**Verified behaviors:**

- **equality domains** _[verified]_ — listed examples checked
  - `(left: "Integer", right: "Integer")` == true _[verified]_ — returned a value
  - <a id="/functions/EqualityAccepts/verify/1/row/2"></a>`(left: "Integer", right: "Decimal")` == true _[verified]_ — returned a value
  - <a id="/functions/EqualityAccepts/verify/1/row/3"></a>`(left: "Decimal", right: "Rational")` == true _[verified]_ — returned a value
  - <a id="/functions/EqualityAccepts/verify/1/row/4"></a>`(left: "Rational", right: "Integer")` == true _[verified]_ — returned a value
  - <a id="/functions/EqualityAccepts/verify/1/row/5"></a>`(left: "Rational", right: "String")` == false _[verified]_ — returned a value
  - <a id="/functions/EqualityAccepts/verify/1/row/6"></a>`(left: "String", right: "String")` == true _[verified]_ — returned a value
  - <a id="/functions/EqualityAccepts/verify/1/row/7"></a>`(left: "", right: "Decimal")` == false _[verified]_ — returned a value
  - <a id="/functions/EqualityAccepts/verify/1/row/8"></a>`(left: "Decimal", right: "")` == false _[verified]_ — returned a value
  - <a id="/functions/EqualityAccepts/verify/1/row/9"></a>`(left: "String", right: "Integer")` == false _[verified]_ — returned a value
  - <a id="/functions/EqualityAccepts/verify/1/row/10"></a>`(left: "Integer", right: "String")` == false _[verified]_ — returned a value
  - <a id="/functions/EqualityAccepts/verify/1/row/11"></a>`(left: "String", right: "Boolean")` == false _[verified]_ — returned a value

**Evidence:** no branch outcomes to cover · CC 1

**Mutation:** 6 changes · 5 caught by examples · 1 equivalent on all inputs

- `|| -> &&` (occurrence 1) caught by `Trulic.Compiler.Analysis.ConversionLatticePolicy.EqualityAccepts` ["equality domains", row 2](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/EqualityAccepts/verify/1/row/2), `Trulic.Compiler.Analysis.ConversionLatticePolicy.EqualityAccepts` ["equality domains", row 3](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/EqualityAccepts/verify/1/row/3), `Trulic.Compiler.Analysis.ConversionLatticePolicy.EqualityAccepts` ["equality domains", row 4](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/EqualityAccepts/verify/1/row/4), `Trulic.Compiler.Analysis.ConversionLatticePolicy.EqualityAccepts` ["equality domains", row 6](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/EqualityAccepts/verify/1/row/6)
- `== -> !=` (occurrence 1) caught by `Trulic.Compiler.Analysis.ConversionLatticePolicy.EqualityAccepts` ["equality domains", row 10](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/EqualityAccepts/verify/1/row/10), `Trulic.Compiler.Analysis.ConversionLatticePolicy.EqualityAccepts` ["equality domains", row 11](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/EqualityAccepts/verify/1/row/11), `Trulic.Compiler.Analysis.ConversionLatticePolicy.EqualityAccepts` ["equality domains", row 5](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/EqualityAccepts/verify/1/row/5), `Trulic.Compiler.Analysis.ConversionLatticePolicy.EqualityAccepts` ["equality domains", row 6](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/EqualityAccepts/verify/1/row/6), `Trulic.Compiler.Analysis.ConversionLatticePolicy.EqualityAccepts` ["equality domains", row 7](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/EqualityAccepts/verify/1/row/7), `Trulic.Compiler.Analysis.ConversionLatticePolicy.EqualityAccepts` ["equality domains", row 8](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/EqualityAccepts/verify/1/row/8), `Trulic.Compiler.Analysis.ConversionLatticePolicy.EqualityAccepts` ["equality domains", row 9](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/EqualityAccepts/verify/1/row/9)
- `&& -> ||` (occurrence 1) caught by `Trulic.Compiler.Analysis.ConversionLatticePolicy.EqualityAccepts` ["equality domains", row 10](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/EqualityAccepts/verify/1/row/10), `Trulic.Compiler.Analysis.ConversionLatticePolicy.EqualityAccepts` ["equality domains", row 5](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/EqualityAccepts/verify/1/row/5), `Trulic.Compiler.Analysis.ConversionLatticePolicy.EqualityAccepts` ["equality domains", row 7](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/EqualityAccepts/verify/1/row/7), `Trulic.Compiler.Analysis.ConversionLatticePolicy.EqualityAccepts` ["equality domains", row 8](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/EqualityAccepts/verify/1/row/8), `Trulic.Compiler.Analysis.ConversionLatticePolicy.EqualityAccepts` ["equality domains", row 9](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/EqualityAccepts/verify/1/row/9)
- `> -> >=` (occurrence 1) caught by `Trulic.Compiler.Analysis.ConversionLatticePolicy.EqualityAccepts` ["equality domains", row 7](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/EqualityAccepts/verify/1/row/7), `Trulic.Compiler.Analysis.ConversionLatticePolicy.EqualityAccepts` ["equality domains", row 9](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/EqualityAccepts/verify/1/row/9)
- `> -> >=` (occurrence 2) caught by `Trulic.Compiler.Analysis.ConversionLatticePolicy.EqualityAccepts` ["equality domains", row 10](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/EqualityAccepts/verify/1/row/10), `Trulic.Compiler.Analysis.ConversionLatticePolicy.EqualityAccepts` ["equality domains", row 5](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/EqualityAccepts/verify/1/row/5), `Trulic.Compiler.Analysis.ConversionLatticePolicy.EqualityAccepts` ["equality domains", row 8](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/EqualityAccepts/verify/1/row/8)

<a id="/declarations/function/53746f72656443617272696572"></a>

### `pure StoredCarrier`(name: `String`, resultArms: `Boolean`): `Boolean`

Which stored container a conversion walks. Generic payload admission uses
the List/Option/Map boundary; existing consumers also walk Result arms.

**Rule:** `name == "List" || name == "Option" || name == "Map" || resultArms && name == "Result"`

**Verified behaviors:**

- **stored carriers** _[verified]_ — listed examples checked
  - <a id="/functions/StoredCarrier/verify/1/row/1"></a>`(name: "List", resultArms: false)` == true _[verified]_ — returned a value
  - <a id="/functions/StoredCarrier/verify/1/row/2"></a>`(name: "Option", resultArms: false)` == true _[verified]_ — returned a value
  - <a id="/functions/StoredCarrier/verify/1/row/3"></a>`(name: "Map", resultArms: false)` == true _[verified]_ — returned a value
  - <a id="/functions/StoredCarrier/verify/1/row/4"></a>`(name: "Result", resultArms: false)` == false _[verified]_ — returned a value
  - <a id="/functions/StoredCarrier/verify/1/row/5"></a>`(name: "String", resultArms: false)` == false _[verified]_ — returned a value
  - <a id="/functions/StoredCarrier/verify/1/row/6"></a>`(name: "List", resultArms: true)` == true _[verified]_ — returned a value
  - <a id="/functions/StoredCarrier/verify/1/row/7"></a>`(name: "Option", resultArms: true)` == true _[verified]_ — returned a value
  - <a id="/functions/StoredCarrier/verify/1/row/8"></a>`(name: "Map", resultArms: true)` == true _[verified]_ — returned a value
  - <a id="/functions/StoredCarrier/verify/1/row/9"></a>`(name: "Result", resultArms: true)` == true _[verified]_ — returned a value
  - <a id="/functions/StoredCarrier/verify/1/row/10"></a>`(name: "String", resultArms: true)` == false _[verified]_ — returned a value

**Evidence:** no branch outcomes to cover · CC 1

**Mutation:** 8 changes · 8 caught by examples

- `|| -> &&` (occurrence 1) caught by `Trulic.Compiler.Analysis.ConversionLatticePolicy.StoredCarrier` ["stored carriers", row 1](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/StoredCarrier/verify/1/row/1), `Trulic.Compiler.Analysis.ConversionLatticePolicy.StoredCarrier` ["stored carriers", row 2](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/StoredCarrier/verify/1/row/2), `Trulic.Compiler.Analysis.ConversionLatticePolicy.StoredCarrier` ["stored carriers", row 3](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/StoredCarrier/verify/1/row/3), `Trulic.Compiler.Analysis.ConversionLatticePolicy.StoredCarrier` ["stored carriers", row 6](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/StoredCarrier/verify/1/row/6), `Trulic.Compiler.Analysis.ConversionLatticePolicy.StoredCarrier` ["stored carriers", row 7](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/StoredCarrier/verify/1/row/7), `Trulic.Compiler.Analysis.ConversionLatticePolicy.StoredCarrier` ["stored carriers", row 8](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/StoredCarrier/verify/1/row/8), `Trulic.Compiler.Analysis.ConversionLatticePolicy.StoredCarrier` ["stored carriers", row 9](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/StoredCarrier/verify/1/row/9)
- `|| -> &&` (occurrence 2) caught by `Trulic.Compiler.Analysis.ConversionLatticePolicy.StoredCarrier` ["stored carriers", row 1](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/StoredCarrier/verify/1/row/1), `Trulic.Compiler.Analysis.ConversionLatticePolicy.StoredCarrier` ["stored carriers", row 2](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/StoredCarrier/verify/1/row/2), `Trulic.Compiler.Analysis.ConversionLatticePolicy.StoredCarrier` ["stored carriers", row 3](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/StoredCarrier/verify/1/row/3), `Trulic.Compiler.Analysis.ConversionLatticePolicy.StoredCarrier` ["stored carriers", row 6](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/StoredCarrier/verify/1/row/6), `Trulic.Compiler.Analysis.ConversionLatticePolicy.StoredCarrier` ["stored carriers", row 7](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/StoredCarrier/verify/1/row/7), `Trulic.Compiler.Analysis.ConversionLatticePolicy.StoredCarrier` ["stored carriers", row 8](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/StoredCarrier/verify/1/row/8)
- `|| -> &&` (occurrence 3) caught by `Trulic.Compiler.Analysis.ConversionLatticePolicy.StoredCarrier` ["stored carriers", row 1](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/StoredCarrier/verify/1/row/1), `Trulic.Compiler.Analysis.ConversionLatticePolicy.StoredCarrier` ["stored carriers", row 2](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/StoredCarrier/verify/1/row/2), `Trulic.Compiler.Analysis.ConversionLatticePolicy.StoredCarrier` ["stored carriers", row 6](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/StoredCarrier/verify/1/row/6), `Trulic.Compiler.Analysis.ConversionLatticePolicy.StoredCarrier` ["stored carriers", row 7](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/StoredCarrier/verify/1/row/7)
- `== -> !=` (occurrence 1) caught by `Trulic.Compiler.Analysis.ConversionLatticePolicy.StoredCarrier` ["stored carriers", row 1](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/StoredCarrier/verify/1/row/1), `Trulic.Compiler.Analysis.ConversionLatticePolicy.StoredCarrier` ["stored carriers", row 10](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/StoredCarrier/verify/1/row/10), `Trulic.Compiler.Analysis.ConversionLatticePolicy.StoredCarrier` ["stored carriers", row 4](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/StoredCarrier/verify/1/row/4), `Trulic.Compiler.Analysis.ConversionLatticePolicy.StoredCarrier` ["stored carriers", row 5](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/StoredCarrier/verify/1/row/5), `Trulic.Compiler.Analysis.ConversionLatticePolicy.StoredCarrier` ["stored carriers", row 6](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/StoredCarrier/verify/1/row/6)
- `== -> !=` (occurrence 2) caught by `Trulic.Compiler.Analysis.ConversionLatticePolicy.StoredCarrier` ["stored carriers", row 10](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/StoredCarrier/verify/1/row/10), `Trulic.Compiler.Analysis.ConversionLatticePolicy.StoredCarrier` ["stored carriers", row 2](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/StoredCarrier/verify/1/row/2), `Trulic.Compiler.Analysis.ConversionLatticePolicy.StoredCarrier` ["stored carriers", row 4](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/StoredCarrier/verify/1/row/4), `Trulic.Compiler.Analysis.ConversionLatticePolicy.StoredCarrier` ["stored carriers", row 5](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/StoredCarrier/verify/1/row/5), `Trulic.Compiler.Analysis.ConversionLatticePolicy.StoredCarrier` ["stored carriers", row 7](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/StoredCarrier/verify/1/row/7)
- `== -> !=` (occurrence 3) caught by `Trulic.Compiler.Analysis.ConversionLatticePolicy.StoredCarrier` ["stored carriers", row 10](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/StoredCarrier/verify/1/row/10), `Trulic.Compiler.Analysis.ConversionLatticePolicy.StoredCarrier` ["stored carriers", row 3](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/StoredCarrier/verify/1/row/3), `Trulic.Compiler.Analysis.ConversionLatticePolicy.StoredCarrier` ["stored carriers", row 4](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/StoredCarrier/verify/1/row/4), `Trulic.Compiler.Analysis.ConversionLatticePolicy.StoredCarrier` ["stored carriers", row 5](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/StoredCarrier/verify/1/row/5), `Trulic.Compiler.Analysis.ConversionLatticePolicy.StoredCarrier` ["stored carriers", row 8](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/StoredCarrier/verify/1/row/8)
- `&& -> ||` (occurrence 1) caught by `Trulic.Compiler.Analysis.ConversionLatticePolicy.StoredCarrier` ["stored carriers", row 10](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/StoredCarrier/verify/1/row/10), `Trulic.Compiler.Analysis.ConversionLatticePolicy.StoredCarrier` ["stored carriers", row 4](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/StoredCarrier/verify/1/row/4)
- `== -> !=` (occurrence 4) caught by `Trulic.Compiler.Analysis.ConversionLatticePolicy.StoredCarrier` ["stored carriers", row 10](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/StoredCarrier/verify/1/row/10), `Trulic.Compiler.Analysis.ConversionLatticePolicy.StoredCarrier` ["stored carriers", row 9](Trulic.Compiler.Analysis.ConversionLatticePolicy.md#/functions/StoredCarrier/verify/1/row/9)

## Unions

<a id="/declarations/union/53746570"></a>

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

<a id="/declarations/union/52656c6174696f6e"></a>

### `Relation`

How the adapter relates a value's type to a slot's type.

- **`SameType`** — The two are one type.
- **`Scalars`(Value: `String`, Slot: `String`)** — Two built-in scalars, by name.
- **`AlongAliasChain`** — The slot is a type along the value's alias chain.
- **`IntoAliasChain`** — The value is a type along the slot's alias chain: the alias checks it.
- **`DeclaredTrait`** — The slot is a trait the value's shape or entity declares.
- **`CaseOfUnion`** — The slot is a union that lists the value's type as a case, or whose case a pattern narrowed the value to: one step (#1241, D8).
- **`Unrelated`** — Nothing above.

<a id="/declarations/union/4a6f696e4f7574636f6d65"></a>

### `JoinOutcome`

What a join over the candidates of a hole gives (D4).

- **`Joined`** — One candidate: the hole takes it.
- **`NoCandidate`** — No candidate holds every value.
- **`Ambiguous`** — Two candidates that neither holds the other.

<a id="/declarations/union/43617365466974"></a>

### `CaseFit`

Which case of a union a value fills (#1241, D8b).

- **`OwnType`** — The case whose type is the value's own type.
- **`Converted`** — The one case the value converts to in one step.
- **`Ambiguous`** — Two or more cases the value converts to, and none is its own type: an error at the use that names each.
- **`NoCase`** — No case holds the value.

## Verification work

- `Trulic.Compiler.Analysis.ConversionLatticePolicy.RankOf` arguments · routine check · reached the input budget. Distinct inputs 16 of 16, checked 16, excluded 0, lost 0. Evaluator calls 16. Evaluator only. Sources Example 4, Trace 1, Boundary 5, Draw 15. Independent draws 1. Generator 4, seed 42.
- `Trulic.Compiler.Analysis.ConversionLatticePolicy.ScalarStep` arguments · routine check · reached the input budget. Distinct inputs 16 of 16, checked 16, excluded 0, lost 0. Evaluator calls 16. Evaluator only. Sources Example 8, Trace 1, Boundary 7, Draw 1. Independent draws 1. Generator 4, seed 42.
- `Trulic.Compiler.Analysis.ConversionLatticePolicy.StepOf` arguments · routine check · reached the input budget. Distinct inputs 16 of 16, checked 16, excluded 0, lost 0. Evaluator calls 16. Evaluator only. Sources Example 8, Boundary 9, Draw 1. Independent draws 1. Generator 4, seed 42.
- `Trulic.Compiler.Analysis.ConversionLatticePolicy.NumericJoin` arguments · routine check · reached the input budget. Distinct inputs 16 of 16, checked 16, excluded 0, lost 0. Evaluator calls 16. Evaluator only. Sources Example 6, Boundary 9, Draw 1. Independent draws 1. Generator 4, seed 42.
- `Trulic.Compiler.Analysis.ConversionLatticePolicy.JoinOf` arguments · routine check · reached the input budget. Distinct inputs 16 of 16, checked 16, excluded 0, lost 0. Evaluator calls 16. Evaluator only. Sources Example 4, Boundary 9, Draw 7. Independent draws 1. Generator 4, seed 42.
- `Trulic.Compiler.Analysis.ConversionLatticePolicy.CaseFitOf` arguments · routine check · reached the input budget. Distinct inputs 16 of 16, checked 16, excluded 0, lost 0. Evaluator calls 16. Evaluator only. Sources Example 5, Boundary 13, Draw 1. Independent draws 1. Generator 4, seed 42.
- `Trulic.Compiler.Analysis.ConversionLatticePolicy.ComparisonCarrier` arguments · routine check · reached the input budget. Distinct inputs 16 of 16, checked 16, excluded 0, lost 0. Evaluator calls 16. Evaluator only. Sources Example 9, Boundary 6, Draw 9. Independent draws 1. Generator 4, seed 42.
- `Trulic.Compiler.Analysis.ConversionLatticePolicy.EqualityAccepts` arguments · routine check · reached the input budget. Distinct inputs 16 of 16, checked 16, excluded 0, lost 0. Evaluator calls 16. Evaluator only. Sources Example 11, Boundary 6, Draw 1. Independent draws 1. Generator 4, seed 42.
- `Trulic.Compiler.Analysis.ConversionLatticePolicy.StoredCarrier` arguments · routine check · reached the input budget. Distinct inputs 16 of 16, checked 16, excluded 0, lost 0. Evaluator calls 16. Evaluator only. Sources Example 10, Boundary 7, Draw 7. Independent draws 1. Generator 4, seed 42.
- `Trulic.Compiler.Analysis.ConversionLatticePolicy.Fills` arguments · routine check · checked the full admitted domain. Population 7 before admission. Distinct inputs 7 of 7, checked 7, excluded 0, lost 0. Evaluator calls 7. Evaluator only. Sources Example 7, Draw 1. Independent draws 1. Generator 4, seed 42.
- `Trulic.Compiler.Analysis.ConversionLatticePolicy.EntersACaseAsAnElement` arguments · routine check · checked the full admitted domain. Population 7 before admission. Distinct inputs 7 of 7, checked 7, excluded 0, lost 0. Evaluator calls 7. Evaluator only. Sources Example 7, Draw 1. Independent draws 1. Generator 4, seed 42.
- `Trulic.Compiler.Analysis.ConversionLatticePolicy.WidensAsATypeArgument` arguments · routine check · checked the full admitted domain. Population 7 before admission. Distinct inputs 7 of 7, checked 7, excluded 0, lost 0. Evaluator calls 7. Evaluator only. Sources Example 7, Draw 1. Independent draws 1. Generator 4, seed 42.
- Exploration · questions 12, failures 0, unresolved 9.
- Inputs from the budget 165. Evaluator calls 165, emitted calls 0, reused observations 0.
- Engine agreements 0, shared defects 0, disagreements 0. Lost inputs 0.

Exploration does not prove a claim. Counts exclude fresh confirmation, reduction and draft comparisons. One input can have several sources.

<a id="/evidence"></a>

## Module evidence

**Evidence:** 51 outcomes · 51 by rows · CC 41

**Mutation:** 78 changes · 74 caught by examples · 4 equivalent on all inputs

## Trust

No trust entries.

