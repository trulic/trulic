# Module: Trulic.Compiler.Analysis.Mutation

[Source file](../../src/Trulic.Compiler/Analysis/Mutation.trulic)

_Project: `src/Trulic.Compiler`_

## Guarantees

- two comparison swaps restore the operator · `Rewrite` · proven
- two arithmetic swaps restore the operator · `Rewrite` · proven
- two connective swaps restore the operator · `Rewrite` · proven
- two paired mode flips restore the operator · `Rewrite` · proven

## Scenarios

- the family of each operator · `BinaryKind` · verified
- comparisons, arithmetic and connectives · `Rewrite` · verified
- HalfEven enters the HalfUp and HalfDown pair · `Rewrite` · verified
- try addition when division changes the type · `TypeKeepingFallback` · verified
- both spellings · `IsNegation` · verified

**Evidence in this build** · source `c4d4bd6c87c9`

- **Build:** passed
- **Examples:** 40 passed ([BinaryKind](Trulic.Compiler.Analysis.Mutation.md#/declarations/function/42696e6172794b696e64) 13, [Rewrite](Trulic.Compiler.Analysis.Mutation.md#/declarations/function/52657772697465) 21, [TypeKeepingFallback](Trulic.Compiler.Analysis.Mutation.md#/declarations/function/547970654b656570696e6746616c6c6261636b) 3, [IsNegation](Trulic.Compiler.Analysis.Mutation.md#/declarations/function/49734e65676174696f6e) 3)
- **Claims about all inputs:** 4 proven: [Rewrite “two comparison swaps restore the operator”](Trulic.Compiler.Analysis.Mutation.md#/functions/Rewrite/forall/1) `forall (token)`, [Rewrite “two arithmetic swaps restore the operator”](Trulic.Compiler.Analysis.Mutation.md#/functions/Rewrite/forall/2) `forall (token)`, [Rewrite “two connective swaps restore the operator”](Trulic.Compiler.Analysis.Mutation.md#/functions/Rewrite/forall/3) `forall (token)`, [Rewrite “two paired mode flips restore the operator”](Trulic.Compiler.Analysis.Mutation.md#/functions/Rewrite/forall/4) `forall (token) where token != SwapToken.HalfEven`
- **Outcomes:** 39 of 39 with passing evidence (39 by examples: [BinaryKind](Trulic.Compiler.Analysis.Mutation.md#/declarations/function/42696e6172794b696e64) 13, [Rewrite](Trulic.Compiler.Analysis.Mutation.md#/declarations/function/52657772697465) 20, [TypeKeepingFallback](Trulic.Compiler.Analysis.Mutation.md#/declarations/function/547970654b656570696e6746616c6c6261636b) 6)
- **Would we notice a change?** [40 changes](Trulic.Compiler.Analysis.Mutation.md#/evidence) · 40 detected
- **Assumptions and limits:** none listed in the trust report

## Private

Only this module uses these declarations: another module cannot import them, and the host cannot call or name them.

<a id="/declarations/enum/4d75746174696f6e4f70"></a>

### `private enum MutationOp`

| Member | Value | Wire string |
|---|---|---|
| `RelationalSwap` | 0 | `RelationalSwap` |
| `ArithmeticSwap` | 1 | `ArithmeticSwap` |
| `BooleanConnectiveSwap` | 2 | `BooleanConnectiveSwap` |
| `CheckOperandDrop` | 3 | `CheckOperandDrop` |
| `NegationRemoval` | 4 | `NegationRemoval` |
| `RoundingModeFlip` | 5 | `RoundingModeFlip` |
| `RejectionKindSwap` | 6 | `RejectionKindSwap` |
| `TableCellFlip` | 7 | `TableCellFlip` |
| `MatchArmResultStep` | 8 | `MatchArmResultStep` |
| `IntrinsicCallReplacement` | 9 | `IntrinsicCallReplacement` |
| `CollationCapabilityElision` | 10 | `CollationCapabilityElision` |
| `ArrowTargetSwap` | 11 | `ArrowTargetSwap` |
| `ArrowGuardEdit` | 12 | `ArrowGuardEdit` |
| `ArrowReorder` | 13 | `ArrowReorder` |
| `EventDeletion` | 14 | `EventDeletion` |
| `EventReorder` | 15 | `EventReorder` |
| `ArgumentTransposition` | 16 | `ArgumentTransposition` |
| `ParameterTransposition` | 17 | `ParameterTransposition` |
| `RoundingDigitStep` | 18 | `RoundingDigitStep` |
| `VariantValueStep` | 19 | `VariantValueStep` |
| `GuardDeletion` | 20 | `GuardDeletion` |
| `ConditionNegation` | 21 | `ConditionNegation` |
| `ArmReorder` | 22 | `ArmReorder` |
| `CheckReorder` | 23 | `CheckReorder` |
| `UpdateDeletion` | 24 | `UpdateDeletion` |
| `UpdateLiteralStep` | 25 | `UpdateLiteralStep` |

<a id="/declarations/enum/53776170546f6b656e"></a>

### `private enum SwapToken`

| Member | Value | Wire string |
|---|---|---|
| `Less` | 0 | `<` |
| `AtMost` | 1 | `<=` |
| `Greater` | 2 | `>` |
| `AtLeast` | 3 | `>=` |
| `Equal` | 4 | `==` |
| `Unequal` | 5 | `!=` |
| `Add` | 6 | `+` |
| `Subtract` | 7 | `-` |
| `Multiply` | 8 | `*` |
| `Divide` | 9 | `/` |
| `And` | 10 | `&&` |
| `Or` | 11 | `\|\|` |
| `Ceiling` | 12 | `Ceiling` |
| `Floor` | 13 | `Floor` |
| `HalfUp` | 14 | `HalfUp` |
| `HalfDown` | 15 | `HalfDown` |
| `HalfEven` | 16 | `HalfEven` |
| `Truncate` | 17 | `Truncate` |
| `Away` | 18 | `Away` |

<a id="/declarations/function/42696e6172794b696e64"></a>

### `private pure BinaryKind`(token: [SwapToken](Trulic.Compiler.Analysis.Mutation.md#/declarations/enum/53776170546f6b656e)): Option\<[MutationOp](Trulic.Compiler.Analysis.Mutation.md#/declarations/enum/4d75746174696f6e4f70)\>

A binary operator and its replacement belong to the same family.

**Rule:** cases of `token`

| case | result | shown by |
|---|---|---|
| `SwapToken.Less` | `Some(MutationOp.RelationalSwap)` | ["the family of each operator", row 1](Trulic.Compiler.Analysis.Mutation.md#/functions/BinaryKind/verify/1/row/1) |
| `SwapToken.AtMost` | `Some(MutationOp.RelationalSwap)` | ["the family of each operator", row 2](Trulic.Compiler.Analysis.Mutation.md#/functions/BinaryKind/verify/1/row/2) |
| `SwapToken.Greater` | `Some(MutationOp.RelationalSwap)` | ["the family of each operator", row 3](Trulic.Compiler.Analysis.Mutation.md#/functions/BinaryKind/verify/1/row/3) |
| `SwapToken.AtLeast` | `Some(MutationOp.RelationalSwap)` | ["the family of each operator", row 4](Trulic.Compiler.Analysis.Mutation.md#/functions/BinaryKind/verify/1/row/4) |
| `SwapToken.Equal` | `Some(MutationOp.RelationalSwap)` | ["the family of each operator", row 5](Trulic.Compiler.Analysis.Mutation.md#/functions/BinaryKind/verify/1/row/5) |
| `SwapToken.Unequal` | `Some(MutationOp.RelationalSwap)` | ["the family of each operator", row 6](Trulic.Compiler.Analysis.Mutation.md#/functions/BinaryKind/verify/1/row/6) |
| `SwapToken.Add` | `Some(MutationOp.ArithmeticSwap)` | ["the family of each operator", row 7](Trulic.Compiler.Analysis.Mutation.md#/functions/BinaryKind/verify/1/row/7) |
| `SwapToken.Subtract` | `Some(MutationOp.ArithmeticSwap)` | ["the family of each operator", row 8](Trulic.Compiler.Analysis.Mutation.md#/functions/BinaryKind/verify/1/row/8) |
| `SwapToken.Multiply` | `Some(MutationOp.ArithmeticSwap)` | ["the family of each operator", row 9](Trulic.Compiler.Analysis.Mutation.md#/functions/BinaryKind/verify/1/row/9) |
| `SwapToken.Divide` | `Some(MutationOp.ArithmeticSwap)` | ["the family of each operator", row 10](Trulic.Compiler.Analysis.Mutation.md#/functions/BinaryKind/verify/1/row/10) |
| `SwapToken.And` | `Some(MutationOp.BooleanConnectiveSwap)` | ["the family of each operator", row 11](Trulic.Compiler.Analysis.Mutation.md#/functions/BinaryKind/verify/1/row/11) |
| `SwapToken.Or` | `Some(MutationOp.BooleanConnectiveSwap)` | ["the family of each operator", row 12](Trulic.Compiler.Analysis.Mutation.md#/functions/BinaryKind/verify/1/row/12) |
| `_` | `None` | ["the family of each operator", row 13](Trulic.Compiler.Analysis.Mutation.md#/functions/BinaryKind/verify/1/row/13) |

**Verified behaviors:**

- **the family of each operator** _[verified]_ — listed examples checked
  - <a id="/functions/BinaryKind/verify/1/row/1"></a>`SwapToken.Less` == Some(MutationOp.RelationalSwap) _[verified]_ — returned a value
  - <a id="/functions/BinaryKind/verify/1/row/2"></a>`SwapToken.AtMost` == Some(MutationOp.RelationalSwap) _[verified]_ — returned a value
  - <a id="/functions/BinaryKind/verify/1/row/3"></a>`SwapToken.Greater` == Some(MutationOp.RelationalSwap) _[verified]_ — returned a value
  - <a id="/functions/BinaryKind/verify/1/row/4"></a>`SwapToken.AtLeast` == Some(MutationOp.RelationalSwap) _[verified]_ — returned a value
  - <a id="/functions/BinaryKind/verify/1/row/5"></a>`SwapToken.Equal` == Some(MutationOp.RelationalSwap) _[verified]_ — returned a value
  - <a id="/functions/BinaryKind/verify/1/row/6"></a>`SwapToken.Unequal` == Some(MutationOp.RelationalSwap) _[verified]_ — returned a value
  - <a id="/functions/BinaryKind/verify/1/row/7"></a>`SwapToken.Add` == Some(MutationOp.ArithmeticSwap) _[verified]_ — returned a value
  - <a id="/functions/BinaryKind/verify/1/row/8"></a>`SwapToken.Subtract` == Some(MutationOp.ArithmeticSwap) _[verified]_ — returned a value
  - <a id="/functions/BinaryKind/verify/1/row/9"></a>`SwapToken.Multiply` == Some(MutationOp.ArithmeticSwap) _[verified]_ — returned a value
  - <a id="/functions/BinaryKind/verify/1/row/10"></a>`SwapToken.Divide` == Some(MutationOp.ArithmeticSwap) _[verified]_ — returned a value
  - <a id="/functions/BinaryKind/verify/1/row/11"></a>`SwapToken.And` == Some(MutationOp.BooleanConnectiveSwap) _[verified]_ — returned a value
  - <a id="/functions/BinaryKind/verify/1/row/12"></a>`SwapToken.Or` == Some(MutationOp.BooleanConnectiveSwap) _[verified]_ — returned a value
  - <a id="/functions/BinaryKind/verify/1/row/13"></a>`SwapToken.Ceiling` == None — inferred: `None: Option<MutationOp>` _[verified]_ — returned a value

**Evidence:** 13 outcomes · 13 by rows · CC 13

**Mutation:** 12 changes · 12 caught by examples

- `MutationOp.RelationalSwap -> MutationOp.ArithmeticSwap` (occurrence 1) caught by `Trulic.Compiler.Analysis.Mutation.BinaryKind` ["the family of each operator", row 1](Trulic.Compiler.Analysis.Mutation.md#/functions/BinaryKind/verify/1/row/1)
- `MutationOp.RelationalSwap -> MutationOp.ArithmeticSwap` (occurrence 2) caught by `Trulic.Compiler.Analysis.Mutation.BinaryKind` ["the family of each operator", row 2](Trulic.Compiler.Analysis.Mutation.md#/functions/BinaryKind/verify/1/row/2)
- `MutationOp.RelationalSwap -> MutationOp.ArithmeticSwap` (occurrence 3) caught by `Trulic.Compiler.Analysis.Mutation.BinaryKind` ["the family of each operator", row 3](Trulic.Compiler.Analysis.Mutation.md#/functions/BinaryKind/verify/1/row/3)
- `MutationOp.RelationalSwap -> MutationOp.ArithmeticSwap` (occurrence 4) caught by `Trulic.Compiler.Analysis.Mutation.BinaryKind` ["the family of each operator", row 4](Trulic.Compiler.Analysis.Mutation.md#/functions/BinaryKind/verify/1/row/4)
- `MutationOp.RelationalSwap -> MutationOp.ArithmeticSwap` (occurrence 5) caught by `Trulic.Compiler.Analysis.Mutation.BinaryKind` ["the family of each operator", row 5](Trulic.Compiler.Analysis.Mutation.md#/functions/BinaryKind/verify/1/row/5)
- `MutationOp.RelationalSwap -> MutationOp.ArithmeticSwap` (occurrence 6) caught by `Trulic.Compiler.Analysis.Mutation.BinaryKind` ["the family of each operator", row 6](Trulic.Compiler.Analysis.Mutation.md#/functions/BinaryKind/verify/1/row/6)
- `MutationOp.ArithmeticSwap -> MutationOp.BooleanConnectiveSwap` (occurrence 1) caught by `Trulic.Compiler.Analysis.Mutation.BinaryKind` ["the family of each operator", row 7](Trulic.Compiler.Analysis.Mutation.md#/functions/BinaryKind/verify/1/row/7)
- `MutationOp.ArithmeticSwap -> MutationOp.BooleanConnectiveSwap` (occurrence 2) caught by `Trulic.Compiler.Analysis.Mutation.BinaryKind` ["the family of each operator", row 8](Trulic.Compiler.Analysis.Mutation.md#/functions/BinaryKind/verify/1/row/8)
- `MutationOp.ArithmeticSwap -> MutationOp.BooleanConnectiveSwap` (occurrence 3) caught by `Trulic.Compiler.Analysis.Mutation.BinaryKind` ["the family of each operator", row 9](Trulic.Compiler.Analysis.Mutation.md#/functions/BinaryKind/verify/1/row/9)
- `MutationOp.ArithmeticSwap -> MutationOp.BooleanConnectiveSwap` (occurrence 4) caught by `Trulic.Compiler.Analysis.Mutation.BinaryKind` ["the family of each operator", row 10](Trulic.Compiler.Analysis.Mutation.md#/functions/BinaryKind/verify/1/row/10)
- `MutationOp.BooleanConnectiveSwap -> MutationOp.CheckOperandDrop` (occurrence 1) caught by `Trulic.Compiler.Analysis.Mutation.BinaryKind` ["the family of each operator", row 11](Trulic.Compiler.Analysis.Mutation.md#/functions/BinaryKind/verify/1/row/11)
- `MutationOp.BooleanConnectiveSwap -> MutationOp.CheckOperandDrop` (occurrence 2) caught by `Trulic.Compiler.Analysis.Mutation.BinaryKind` ["the family of each operator", row 12](Trulic.Compiler.Analysis.Mutation.md#/functions/BinaryKind/verify/1/row/12)

<a id="/declarations/function/52657772697465"></a>

### `private pure Rewrite`(kind: [MutationOp](Trulic.Compiler.Analysis.Mutation.md#/declarations/enum/4d75746174696f6e4f70), token: [SwapToken](Trulic.Compiler.Analysis.Mutation.md#/declarations/enum/53776170546f6b656e)): [SwapToken](Trulic.Compiler.Analysis.Mutation.md#/declarations/enum/53776170546f6b656e)

An operator outside the selected family stays unchanged.

**Rule:** decision table

| `kind` | `token` | result | shown by |
|---|---|---|---|
| `MutationOp.RelationalSwap` | `SwapToken.Less` | `SwapToken.AtMost` | ["comparisons, arithmetic and connectives", row 1](Trulic.Compiler.Analysis.Mutation.md#/functions/Rewrite/verify/1/row/1) |
| `MutationOp.RelationalSwap` | `SwapToken.AtMost` | `SwapToken.Less` | ["comparisons, arithmetic and connectives", row 2](Trulic.Compiler.Analysis.Mutation.md#/functions/Rewrite/verify/1/row/2) |
| `MutationOp.RelationalSwap` | `SwapToken.Greater` | `SwapToken.AtLeast` | ["comparisons, arithmetic and connectives", row 3](Trulic.Compiler.Analysis.Mutation.md#/functions/Rewrite/verify/1/row/3) |
| `MutationOp.RelationalSwap` | `SwapToken.AtLeast` | `SwapToken.Greater` | ["comparisons, arithmetic and connectives", row 4](Trulic.Compiler.Analysis.Mutation.md#/functions/Rewrite/verify/1/row/4) |
| `MutationOp.RelationalSwap` | `SwapToken.Equal` | `SwapToken.Unequal` | ["comparisons, arithmetic and connectives", row 5](Trulic.Compiler.Analysis.Mutation.md#/functions/Rewrite/verify/1/row/5) |
| `MutationOp.RelationalSwap` | `SwapToken.Unequal` | `SwapToken.Equal` | ["comparisons, arithmetic and connectives", row 6](Trulic.Compiler.Analysis.Mutation.md#/functions/Rewrite/verify/1/row/6) |
| `MutationOp.ArithmeticSwap` | `SwapToken.Add` | `SwapToken.Subtract` | ["comparisons, arithmetic and connectives", row 7](Trulic.Compiler.Analysis.Mutation.md#/functions/Rewrite/verify/1/row/7) |
| `MutationOp.ArithmeticSwap` | `SwapToken.Subtract` | `SwapToken.Add` | ["comparisons, arithmetic and connectives", row 8](Trulic.Compiler.Analysis.Mutation.md#/functions/Rewrite/verify/1/row/8) |
| `MutationOp.ArithmeticSwap` | `SwapToken.Multiply` | `SwapToken.Divide` | ["comparisons, arithmetic and connectives", row 9](Trulic.Compiler.Analysis.Mutation.md#/functions/Rewrite/verify/1/row/9) |
| `MutationOp.ArithmeticSwap` | `SwapToken.Divide` | `SwapToken.Multiply` | ["comparisons, arithmetic and connectives", row 10](Trulic.Compiler.Analysis.Mutation.md#/functions/Rewrite/verify/1/row/10) |
| `MutationOp.BooleanConnectiveSwap` | `SwapToken.And` | `SwapToken.Or` | ["comparisons, arithmetic and connectives", row 11](Trulic.Compiler.Analysis.Mutation.md#/functions/Rewrite/verify/1/row/11) |
| `MutationOp.BooleanConnectiveSwap` | `SwapToken.Or` | `SwapToken.And` | ["comparisons, arithmetic and connectives", row 12](Trulic.Compiler.Analysis.Mutation.md#/functions/Rewrite/verify/1/row/12) |
| `MutationOp.RoundingModeFlip` | `SwapToken.Ceiling` | `SwapToken.Floor` | ["HalfEven enters the HalfUp and HalfDown pair", row 4](Trulic.Compiler.Analysis.Mutation.md#/functions/Rewrite/verify/2/row/4) |
| `MutationOp.RoundingModeFlip` | `SwapToken.Floor` | `SwapToken.Ceiling` | ["HalfEven enters the HalfUp and HalfDown pair", row 5](Trulic.Compiler.Analysis.Mutation.md#/functions/Rewrite/verify/2/row/5) |
| `MutationOp.RoundingModeFlip` | `SwapToken.HalfUp` | `SwapToken.HalfDown` | ["HalfEven enters the HalfUp and HalfDown pair", row 2](Trulic.Compiler.Analysis.Mutation.md#/functions/Rewrite/verify/2/row/2) |
| `MutationOp.RoundingModeFlip` | `SwapToken.HalfDown` | `SwapToken.HalfUp` | ["HalfEven enters the HalfUp and HalfDown pair", row 3](Trulic.Compiler.Analysis.Mutation.md#/functions/Rewrite/verify/2/row/3) |
| `MutationOp.RoundingModeFlip` | `SwapToken.HalfEven` | `SwapToken.HalfUp` | ["HalfEven enters the HalfUp and HalfDown pair", row 1](Trulic.Compiler.Analysis.Mutation.md#/functions/Rewrite/verify/2/row/1) |
| `MutationOp.RoundingModeFlip` | `SwapToken.Truncate` | `SwapToken.Away` | ["HalfEven enters the HalfUp and HalfDown pair", row 7](Trulic.Compiler.Analysis.Mutation.md#/functions/Rewrite/verify/2/row/7) |
| `MutationOp.RoundingModeFlip` | `SwapToken.Away` | `SwapToken.Truncate` | ["HalfEven enters the HalfUp and HalfDown pair", row 6](Trulic.Compiler.Analysis.Mutation.md#/functions/Rewrite/verify/2/row/6) |
| `_` | `_` | `token` | ["comparisons, arithmetic and connectives", row 13](Trulic.Compiler.Analysis.Mutation.md#/functions/Rewrite/verify/1/row/13), ["comparisons, arithmetic and connectives", row 14](Trulic.Compiler.Analysis.Mutation.md#/functions/Rewrite/verify/1/row/14) |

**Verified behaviors:**

- **comparisons, arithmetic and connectives** _[verified]_ — listed examples checked
  - <a id="/functions/Rewrite/verify/1/row/1"></a>`(MutationOp.RelationalSwap, SwapToken.Less)` == SwapToken.AtMost _[verified]_ — returned a value
  - <a id="/functions/Rewrite/verify/1/row/2"></a>`(MutationOp.RelationalSwap, SwapToken.AtMost)` == SwapToken.Less _[verified]_ — returned a value
  - <a id="/functions/Rewrite/verify/1/row/3"></a>`(MutationOp.RelationalSwap, SwapToken.Greater)` == SwapToken.AtLeast _[verified]_ — returned a value
  - <a id="/functions/Rewrite/verify/1/row/4"></a>`(MutationOp.RelationalSwap, SwapToken.AtLeast)` == SwapToken.Greater _[verified]_ — returned a value
  - <a id="/functions/Rewrite/verify/1/row/5"></a>`(MutationOp.RelationalSwap, SwapToken.Equal)` == SwapToken.Unequal _[verified]_ — returned a value
  - <a id="/functions/Rewrite/verify/1/row/6"></a>`(MutationOp.RelationalSwap, SwapToken.Unequal)` == SwapToken.Equal _[verified]_ — returned a value
  - <a id="/functions/Rewrite/verify/1/row/7"></a>`(MutationOp.ArithmeticSwap, SwapToken.Add)` == SwapToken.Subtract _[verified]_ — returned a value
  - <a id="/functions/Rewrite/verify/1/row/8"></a>`(MutationOp.ArithmeticSwap, SwapToken.Subtract)` == SwapToken.Add _[verified]_ — returned a value
  - <a id="/functions/Rewrite/verify/1/row/9"></a>`(MutationOp.ArithmeticSwap, SwapToken.Multiply)` == SwapToken.Divide _[verified]_ — returned a value
  - <a id="/functions/Rewrite/verify/1/row/10"></a>`(MutationOp.ArithmeticSwap, SwapToken.Divide)` == SwapToken.Multiply _[verified]_ — returned a value
  - <a id="/functions/Rewrite/verify/1/row/11"></a>`(MutationOp.BooleanConnectiveSwap, SwapToken.And)` == SwapToken.Or _[verified]_ — returned a value
  - <a id="/functions/Rewrite/verify/1/row/12"></a>`(MutationOp.BooleanConnectiveSwap, SwapToken.Or)` == SwapToken.And _[verified]_ — returned a value
  - <a id="/functions/Rewrite/verify/1/row/13"></a>`(MutationOp.ArithmeticSwap, SwapToken.Equal)` == SwapToken.Equal _[verified]_ — returned a value
  - <a id="/functions/Rewrite/verify/1/row/14"></a>`(MutationOp.CheckOperandDrop, SwapToken.And)` == SwapToken.And _[verified]_ — returned a value
- **HalfEven enters the HalfUp and HalfDown pair** _[verified]_ — listed examples checked
  - <a id="/functions/Rewrite/verify/2/row/1"></a>`(MutationOp.RoundingModeFlip, SwapToken.HalfEven)` == SwapToken.HalfUp _[verified]_ — returned a value
  - <a id="/functions/Rewrite/verify/2/row/2"></a>`(MutationOp.RoundingModeFlip, SwapToken.HalfUp)` == SwapToken.HalfDown _[verified]_ — returned a value
  - <a id="/functions/Rewrite/verify/2/row/3"></a>`(MutationOp.RoundingModeFlip, SwapToken.HalfDown)` == SwapToken.HalfUp _[verified]_ — returned a value
  - <a id="/functions/Rewrite/verify/2/row/4"></a>`(MutationOp.RoundingModeFlip, SwapToken.Ceiling)` == SwapToken.Floor _[verified]_ — returned a value
  - <a id="/functions/Rewrite/verify/2/row/5"></a>`(MutationOp.RoundingModeFlip, SwapToken.Floor)` == SwapToken.Ceiling _[verified]_ — returned a value
  - <a id="/functions/Rewrite/verify/2/row/6"></a>`(MutationOp.RoundingModeFlip, SwapToken.Away)` == SwapToken.Truncate _[verified]_ — returned a value
  - <a id="/functions/Rewrite/verify/2/row/7"></a>`(MutationOp.RoundingModeFlip, SwapToken.Truncate)` == SwapToken.Away _[verified]_ — returned a value

**Claims about all inputs:**

- <a id="/functions/Rewrite/forall/1"></a>**two comparison swaps restore the operator** _[proven]_ — proved for every input in the stated scope; value comparisons assume applicable preconditions — `forall (token)`
  - law `it(MutationOp.RelationalSwap, it(MutationOp.RelationalSwap, token)) == token`
- <a id="/functions/Rewrite/forall/2"></a>**two arithmetic swaps restore the operator** _[proven]_ — proved for every input in the stated scope; value comparisons assume applicable preconditions — `forall (token)`
  - law `it(MutationOp.ArithmeticSwap, it(MutationOp.ArithmeticSwap, token)) == token`
- <a id="/functions/Rewrite/forall/3"></a>**two connective swaps restore the operator** _[proven]_ — proved for every input in the stated scope; value comparisons assume applicable preconditions — `forall (token)`
  - law `it(MutationOp.BooleanConnectiveSwap, it(MutationOp.BooleanConnectiveSwap, token)) == token`
- <a id="/functions/Rewrite/forall/4"></a>**two paired mode flips restore the operator** _[proven]_ — proved for every input in the stated scope; value comparisons assume applicable preconditions — `forall (token) where token != SwapToken.HalfEven`
  - law `it(MutationOp.RoundingModeFlip, it(MutationOp.RoundingModeFlip, token)) == token`

**Evidence:** 20 outcomes · 20 by rows · CC 20

**Mutation:** 19 changes · 19 caught by examples

- `SwapToken.AtMost -> SwapToken.Greater` (occurrence 1) caught by `Trulic.Compiler.Analysis.Mutation.Rewrite` ["comparisons, arithmetic and connectives", row 1](Trulic.Compiler.Analysis.Mutation.md#/functions/Rewrite/verify/1/row/1)
- `SwapToken.Less -> SwapToken.AtMost` (occurrence 1) caught by `Trulic.Compiler.Analysis.Mutation.Rewrite` ["comparisons, arithmetic and connectives", row 2](Trulic.Compiler.Analysis.Mutation.md#/functions/Rewrite/verify/1/row/2)
- `SwapToken.AtLeast -> SwapToken.Equal` (occurrence 1) caught by `Trulic.Compiler.Analysis.Mutation.Rewrite` ["comparisons, arithmetic and connectives", row 3](Trulic.Compiler.Analysis.Mutation.md#/functions/Rewrite/verify/1/row/3)
- `SwapToken.Greater -> SwapToken.AtLeast` (occurrence 1) caught by `Trulic.Compiler.Analysis.Mutation.Rewrite` ["comparisons, arithmetic and connectives", row 4](Trulic.Compiler.Analysis.Mutation.md#/functions/Rewrite/verify/1/row/4)
- `SwapToken.Unequal -> SwapToken.Add` (occurrence 1) caught by `Trulic.Compiler.Analysis.Mutation.Rewrite` ["comparisons, arithmetic and connectives", row 5](Trulic.Compiler.Analysis.Mutation.md#/functions/Rewrite/verify/1/row/5)
- `SwapToken.Equal -> SwapToken.Unequal` (occurrence 1) caught by `Trulic.Compiler.Analysis.Mutation.Rewrite` ["comparisons, arithmetic and connectives", row 6](Trulic.Compiler.Analysis.Mutation.md#/functions/Rewrite/verify/1/row/6)
- `SwapToken.Subtract -> SwapToken.Multiply` (occurrence 1) caught by `Trulic.Compiler.Analysis.Mutation.Rewrite` ["comparisons, arithmetic and connectives", row 7](Trulic.Compiler.Analysis.Mutation.md#/functions/Rewrite/verify/1/row/7)
- `SwapToken.Add -> SwapToken.Subtract` (occurrence 1) caught by `Trulic.Compiler.Analysis.Mutation.Rewrite` ["comparisons, arithmetic and connectives", row 8](Trulic.Compiler.Analysis.Mutation.md#/functions/Rewrite/verify/1/row/8)
- `SwapToken.Divide -> SwapToken.And` (occurrence 1) caught by `Trulic.Compiler.Analysis.Mutation.Rewrite` ["comparisons, arithmetic and connectives", row 9](Trulic.Compiler.Analysis.Mutation.md#/functions/Rewrite/verify/1/row/9)
- `SwapToken.Multiply -> SwapToken.Divide` (occurrence 1) caught by `Trulic.Compiler.Analysis.Mutation.Rewrite` ["comparisons, arithmetic and connectives", row 10](Trulic.Compiler.Analysis.Mutation.md#/functions/Rewrite/verify/1/row/10)
- `SwapToken.Or -> SwapToken.Ceiling` (occurrence 1) caught by `Trulic.Compiler.Analysis.Mutation.Rewrite` ["comparisons, arithmetic and connectives", row 11](Trulic.Compiler.Analysis.Mutation.md#/functions/Rewrite/verify/1/row/11)
- `SwapToken.And -> SwapToken.Or` (occurrence 1) caught by `Trulic.Compiler.Analysis.Mutation.Rewrite` ["comparisons, arithmetic and connectives", row 12](Trulic.Compiler.Analysis.Mutation.md#/functions/Rewrite/verify/1/row/12)
- `SwapToken.Floor -> SwapToken.HalfUp` (occurrence 1) caught by `Trulic.Compiler.Analysis.Mutation.Rewrite` ["HalfEven enters the HalfUp and HalfDown pair", row 4](Trulic.Compiler.Analysis.Mutation.md#/functions/Rewrite/verify/2/row/4)
- `SwapToken.Ceiling -> SwapToken.Floor` (occurrence 1) caught by `Trulic.Compiler.Analysis.Mutation.Rewrite` ["HalfEven enters the HalfUp and HalfDown pair", row 5](Trulic.Compiler.Analysis.Mutation.md#/functions/Rewrite/verify/2/row/5)
- `SwapToken.HalfDown -> SwapToken.HalfEven` (occurrence 1) caught by `Trulic.Compiler.Analysis.Mutation.Rewrite` ["HalfEven enters the HalfUp and HalfDown pair", row 2](Trulic.Compiler.Analysis.Mutation.md#/functions/Rewrite/verify/2/row/2)
- `SwapToken.HalfUp -> SwapToken.HalfDown` (occurrence 1) caught by `Trulic.Compiler.Analysis.Mutation.Rewrite` ["HalfEven enters the HalfUp and HalfDown pair", row 3](Trulic.Compiler.Analysis.Mutation.md#/functions/Rewrite/verify/2/row/3)
- `SwapToken.HalfUp -> SwapToken.HalfDown` (occurrence 2) caught by `Trulic.Compiler.Analysis.Mutation.Rewrite` ["HalfEven enters the HalfUp and HalfDown pair", row 1](Trulic.Compiler.Analysis.Mutation.md#/functions/Rewrite/verify/2/row/1)
- `SwapToken.Away -> SwapToken.Less` (occurrence 1) caught by `Trulic.Compiler.Analysis.Mutation.Rewrite` ["HalfEven enters the HalfUp and HalfDown pair", row 7](Trulic.Compiler.Analysis.Mutation.md#/functions/Rewrite/verify/2/row/7)
- `SwapToken.Truncate -> SwapToken.Away` (occurrence 1) caught by `Trulic.Compiler.Analysis.Mutation.Rewrite` ["HalfEven enters the HalfUp and HalfDown pair", row 6](Trulic.Compiler.Analysis.Mutation.md#/functions/Rewrite/verify/2/row/6)

<a id="/declarations/function/547970654b656570696e6746616c6c6261636b"></a>

### `private pure TypeKeepingFallback`(kind: [MutationOp](Trulic.Compiler.Analysis.Mutation.md#/declarations/enum/4d75746174696f6e4f70), token: [SwapToken](Trulic.Compiler.Analysis.Mutation.md#/declarations/enum/53776170546f6b656e)): Option\<[SwapToken](Trulic.Compiler.Analysis.Mutation.md#/declarations/enum/53776170546f6b656e)\>

**Rule:** conditional

| when | result | shown by |
|---|---|---|
| `kind == MutationOp.ArithmeticSwap && token == SwapToken.Multiply` | `Some(SwapToken.Add)` | ["try addition when division changes the type", row 1](Trulic.Compiler.Analysis.Mutation.md#/functions/TypeKeepingFallback/verify/1/row/1) |
| _otherwise_ | `None` | ["try addition when division changes the type", row 2](Trulic.Compiler.Analysis.Mutation.md#/functions/TypeKeepingFallback/verify/1/row/2), ["try addition when division changes the type", row 3](Trulic.Compiler.Analysis.Mutation.md#/functions/TypeKeepingFallback/verify/1/row/3) |

**Verified behaviors:**

- **try addition when division changes the type** _[verified]_ — listed examples checked
  - <a id="/functions/TypeKeepingFallback/verify/1/row/1"></a>`(MutationOp.ArithmeticSwap, SwapToken.Multiply)` == Some(SwapToken.Add) _[verified]_ — returned a value
  - <a id="/functions/TypeKeepingFallback/verify/1/row/2"></a>`(MutationOp.ArithmeticSwap, SwapToken.Divide)` == None — inferred: `None: Option<SwapToken>` _[verified]_ — returned a value
  - <a id="/functions/TypeKeepingFallback/verify/1/row/3"></a>`(MutationOp.RelationalSwap, SwapToken.Multiply)` == None — inferred: `None: Option<SwapToken>` _[verified]_ — returned a value

**Evidence:** 6 outcomes · 6 by rows · CC 3

**Mutation:** 6 changes · 6 caught by examples

- `&& -> ||` (occurrence 1) caught by `Trulic.Compiler.Analysis.Mutation.TypeKeepingFallback` ["try addition when division changes the type", row 2](Trulic.Compiler.Analysis.Mutation.md#/functions/TypeKeepingFallback/verify/1/row/2), `Trulic.Compiler.Analysis.Mutation.TypeKeepingFallback` ["try addition when division changes the type", row 3](Trulic.Compiler.Analysis.Mutation.md#/functions/TypeKeepingFallback/verify/1/row/3)
- `== -> !=` (occurrence 1) caught by `Trulic.Compiler.Analysis.Mutation.TypeKeepingFallback` ["try addition when division changes the type", row 1](Trulic.Compiler.Analysis.Mutation.md#/functions/TypeKeepingFallback/verify/1/row/1), `Trulic.Compiler.Analysis.Mutation.TypeKeepingFallback` ["try addition when division changes the type", row 3](Trulic.Compiler.Analysis.Mutation.md#/functions/TypeKeepingFallback/verify/1/row/3)
- `MutationOp.ArithmeticSwap -> MutationOp.BooleanConnectiveSwap` (occurrence 1) caught by `Trulic.Compiler.Analysis.Mutation.TypeKeepingFallback` ["try addition when division changes the type", row 1](Trulic.Compiler.Analysis.Mutation.md#/functions/TypeKeepingFallback/verify/1/row/1)
- `== -> !=` (occurrence 2) caught by `Trulic.Compiler.Analysis.Mutation.TypeKeepingFallback` ["try addition when division changes the type", row 1](Trulic.Compiler.Analysis.Mutation.md#/functions/TypeKeepingFallback/verify/1/row/1), `Trulic.Compiler.Analysis.Mutation.TypeKeepingFallback` ["try addition when division changes the type", row 2](Trulic.Compiler.Analysis.Mutation.md#/functions/TypeKeepingFallback/verify/1/row/2)
- `SwapToken.Multiply -> SwapToken.Divide` (occurrence 1) caught by `Trulic.Compiler.Analysis.Mutation.TypeKeepingFallback` ["try addition when division changes the type", row 1](Trulic.Compiler.Analysis.Mutation.md#/functions/TypeKeepingFallback/verify/1/row/1), `Trulic.Compiler.Analysis.Mutation.TypeKeepingFallback` ["try addition when division changes the type", row 2](Trulic.Compiler.Analysis.Mutation.md#/functions/TypeKeepingFallback/verify/1/row/2)
- `SwapToken.Add -> SwapToken.Subtract` (occurrence 1) caught by `Trulic.Compiler.Analysis.Mutation.TypeKeepingFallback` ["try addition when division changes the type", row 1](Trulic.Compiler.Analysis.Mutation.md#/functions/TypeKeepingFallback/verify/1/row/1)

<a id="/declarations/function/49734e65676174696f6e"></a>

### `private pure IsNegation`(token: `String`): `Boolean`

**Rule:** `token == "!" || token == "not"`

**Verified behaviors:**

- **both spellings** _[verified]_ — listed examples checked
  - <a id="/functions/IsNegation/verify/1/row/1"></a>`"!"` == true _[verified]_ — returned a value
  - <a id="/functions/IsNegation/verify/1/row/2"></a>`"not"` == true _[verified]_ — returned a value
  - <a id="/functions/IsNegation/verify/1/row/3"></a>`"-"` == false _[verified]_ — returned a value

**Evidence:** no branch outcomes to cover · CC 1

**Mutation:** 3 changes · 3 caught by examples

- `|| -> &&` (occurrence 1) caught by `Trulic.Compiler.Analysis.Mutation.IsNegation` ["both spellings", row 1](Trulic.Compiler.Analysis.Mutation.md#/functions/IsNegation/verify/1/row/1), `Trulic.Compiler.Analysis.Mutation.IsNegation` ["both spellings", row 2](Trulic.Compiler.Analysis.Mutation.md#/functions/IsNegation/verify/1/row/2)
- `== -> !=` (occurrence 1) caught by `Trulic.Compiler.Analysis.Mutation.IsNegation` ["both spellings", row 1](Trulic.Compiler.Analysis.Mutation.md#/functions/IsNegation/verify/1/row/1), `Trulic.Compiler.Analysis.Mutation.IsNegation` ["both spellings", row 3](Trulic.Compiler.Analysis.Mutation.md#/functions/IsNegation/verify/1/row/3)
- `== -> !=` (occurrence 2) caught by `Trulic.Compiler.Analysis.Mutation.IsNegation` ["both spellings", row 2](Trulic.Compiler.Analysis.Mutation.md#/functions/IsNegation/verify/1/row/2), `Trulic.Compiler.Analysis.Mutation.IsNegation` ["both spellings", row 3](Trulic.Compiler.Analysis.Mutation.md#/functions/IsNegation/verify/1/row/3)

## Verification work

- `Trulic.Compiler.Analysis.Mutation.Rewrite` at 139:3 · proven. Independent check confirms the solver result on the inputs it checked. The evaluator confirmed a solver input for assertion 1.
- `Trulic.Compiler.Analysis.Mutation.Rewrite` at 142:3 · proven. Independent check confirms the solver result on the inputs it checked. The evaluator confirmed a solver input for assertion 1.
- `Trulic.Compiler.Analysis.Mutation.Rewrite` at 145:3 · proven. Independent check confirms the solver result on the inputs it checked. The evaluator confirmed a solver input for assertion 1.
- `Trulic.Compiler.Analysis.Mutation.Rewrite` at 148:3 · proven. Independent check confirms the solver result on the inputs it checked. The evaluator confirmed a solver input for assertion 1.
- `Trulic.Compiler.Analysis.Mutation.BinaryKind` arguments · routine check · reached the input budget. Population 19 before admission. Distinct inputs 11 of 11, checked 11, excluded 0, lost 0. Evaluator calls 11. Evaluator only. Sources Example 11, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Compiler.Analysis.Mutation.Rewrite` arguments · routine check · reached the input budget. Population 494 before admission. Distinct inputs 11 of 11, checked 11, excluded 0, lost 0. Evaluator calls 11. Evaluator only. Sources Example 10, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Compiler.Analysis.Mutation.TypeKeepingFallback` arguments · routine check · reached the input budget. Population 494 before admission. Distinct inputs 11 of 11, checked 11, excluded 0, lost 0. Evaluator calls 11. Evaluator only. Sources Example 3, Boundary 9, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Compiler.Analysis.Mutation.IsNegation` arguments · routine check · reached the input budget. Distinct inputs 11 of 11, checked 11, excluded 0, lost 0. Evaluator calls 11. Evaluator only. Sources Example 3, Boundary 4, Draw 10. Independent draws 1. Generator 5, seed 42.
- `Trulic.Compiler.Analysis.Mutation.Rewrite` claim at 139:3, assertion 1 bindings · proof control on prior inputs only · checked only the available bindings. Population 19 before admission. Distinct inputs 11 of 11, checked 11, excluded 0, lost 0. Evaluator calls 22. Evaluator only. Sources Example 10, Draw 1. Independent draws 0. Generator 5, seed 42.
- `Trulic.Compiler.Analysis.Mutation.Rewrite` claim at 142:3, assertion 1 bindings · proof control on prior inputs only · checked only the available bindings. Population 19 before admission. Distinct inputs 11 of 11, checked 11, excluded 0, lost 0. Evaluator calls 22. Evaluator only. Sources Example 10, Draw 1. Independent draws 0. Generator 5, seed 42.
- `Trulic.Compiler.Analysis.Mutation.Rewrite` claim at 145:3, assertion 1 bindings · proof control on prior inputs only · checked only the available bindings. Population 19 before admission. Distinct inputs 11 of 11, checked 11, excluded 0, lost 0. Evaluator calls 22. Evaluator only. Sources Example 10, Draw 1. Independent draws 0. Generator 5, seed 42.
- `Trulic.Compiler.Analysis.Mutation.Rewrite` claim at 148:3, assertion 1 bindings · proof control on prior inputs only · checked only the available bindings. Population 19 before admission. Distinct inputs 11 of 11, checked 11, excluded 0, lost 0. Evaluator calls 22. Evaluator only. Sources Example 10, Draw 1. Independent draws 0. Generator 5, seed 42.
- Exploration · questions 8, failures 0, unresolved 4.
- Inputs from the budget 44. Evaluator calls 132, emitted calls 0, reused observations 0.
- Engine agreements 0, shared defects 0, disagreements 0. Lost inputs 0.

Exploration does not prove a claim. Counts exclude fresh confirmation, reduction and draft comparisons. One input can have several sources.

<a id="/evidence"></a>

## Module evidence

**Evidence:** 39 outcomes · 39 by rows · CC 37

**Mutation:** 40 changes · 40 caught by examples

## Trust

No trust entries.

