# Module: Trulic.Compiler.Lowering.AliasPolicy

[Source file](../../src/Trulic.Compiler/Lowering/AliasPolicy.trulic)

_Project: `src/Trulic.Compiler`_

## Scenarios

- the representation determines which defaults need evaluation · `StorageOf` · verified
- an unchecked chain has no predicate to violate · `DefaultOf` · verified

**Evidence in this build** · source `24082048d634`

- **Build:** passed
- **Examples:** 20 passed ([StorageOf](Trulic.Compiler.Lowering.AliasPolicy.md#/declarations/function/53746f726167654f66) 14, [DefaultOf](Trulic.Compiler.Lowering.AliasPolicy.md#/declarations/function/44656661756c744f66) 6)
- **Claims about all inputs:** none
- **Outcomes:** 15 of 15 with passing evidence (15 by examples: [StorageOf](Trulic.Compiler.Lowering.AliasPolicy.md#/declarations/function/53746f726167654f66) 11, [DefaultOf](Trulic.Compiler.Lowering.AliasPolicy.md#/declarations/function/44656661756c744f66) 4)
- **Would we notice a change?** [18 changes](Trulic.Compiler.Lowering.AliasPolicy.md#/evidence) · 18 detected
- **Assumptions and limits:** none listed in the trust report

## Private

Only this module uses these declarations: another module cannot import them, and the host cannot call or name them.

<a id="/declarations/enum/53746f72616765"></a>

### `private enum Storage`

| Member | Value | Wire string |
|---|---|---|
| `Reference` | 0 | `Reference` |
| `Uninitialized` | 1 | `Uninitialized` |
| `Value` | 2 | `Value` |

<a id="/declarations/enum/44656661756c74416374696f6e"></a>

### `private enum DefaultAction`

| Member | Value | Wire string |
|---|---|---|
| `Accept` | 0 | `Accept` |
| `Refuse` | 1 | `Refuse` |
| `Evaluate` | 2 | `Evaluate` |

<a id="/declarations/function/53746f726167654f66"></a>

### `private pure StorageOf`(kind: `String`, hasTypeCases: `Boolean`): [Storage](Trulic.Compiler.Lowering.AliasPolicy.md#/declarations/enum/53746f72616765)

A named union has a null default. A type union has an empty discriminator.

**Rule:** cases of `kind`

| case | result | shown by |
|---|---|---|
| `"String"` | `Storage.Reference` | ["the representation determines which defaults need evaluation", row 1](Trulic.Compiler.Lowering.AliasPolicy.md#/functions/StorageOf/verify/1/row/1) |
| `"Case"` | `Storage.Reference` | ["the representation determines which defaults need evaluation", row 2](Trulic.Compiler.Lowering.AliasPolicy.md#/functions/StorageOf/verify/1/row/2) |
| `"Union"` | `hasTypeCases ? Storage.Uninitialized : Storage.Reference` | ["the representation determines which defaults need evaluation", row 3](Trulic.Compiler.Lowering.AliasPolicy.md#/functions/StorageOf/verify/1/row/3), ["the representation determines which defaults need evaluation", row 4](Trulic.Compiler.Lowering.AliasPolicy.md#/functions/StorageOf/verify/1/row/4) |
| `"Result"` | `Storage.Uninitialized` | ["the representation determines which defaults need evaluation", row 5](Trulic.Compiler.Lowering.AliasPolicy.md#/functions/StorageOf/verify/1/row/5) |
| `"Shape"` | `Storage.Reference` | ["the representation determines which defaults need evaluation", row 6](Trulic.Compiler.Lowering.AliasPolicy.md#/functions/StorageOf/verify/1/row/6) |
| `"Entity"` | `Storage.Reference` | ["the representation determines which defaults need evaluation", row 7](Trulic.Compiler.Lowering.AliasPolicy.md#/functions/StorageOf/verify/1/row/7) |
| `"Trait"` | `Storage.Reference` | ["the representation determines which defaults need evaluation", row 8](Trulic.Compiler.Lowering.AliasPolicy.md#/functions/StorageOf/verify/1/row/8) |
| `"Error"` | `Storage.Reference` | ["the representation determines which defaults need evaluation", row 9](Trulic.Compiler.Lowering.AliasPolicy.md#/functions/StorageOf/verify/1/row/9) |
| `_` | `Storage.Value` | ["the representation determines which defaults need evaluation", row 10](Trulic.Compiler.Lowering.AliasPolicy.md#/functions/StorageOf/verify/1/row/10), ["the representation determines which defaults need evaluation", row 11](Trulic.Compiler.Lowering.AliasPolicy.md#/functions/StorageOf/verify/1/row/11), ["the representation determines which defaults need evaluation", row 12](Trulic.Compiler.Lowering.AliasPolicy.md#/functions/StorageOf/verify/1/row/12), ["the representation determines which defaults need evaluation", row 13](Trulic.Compiler.Lowering.AliasPolicy.md#/functions/StorageOf/verify/1/row/13), ["the representation determines which defaults need evaluation", row 14](Trulic.Compiler.Lowering.AliasPolicy.md#/functions/StorageOf/verify/1/row/14) |

**Verified behaviors:**

- **the representation determines which defaults need evaluation** _[verified]_ — listed examples checked
  - <a id="/functions/StorageOf/verify/1/row/1"></a>`("String", false)` == Storage.Reference _[verified]_ — returned a value
  - <a id="/functions/StorageOf/verify/1/row/2"></a>`("Case", false)` == Storage.Reference _[verified]_ — returned a value
  - <a id="/functions/StorageOf/verify/1/row/3"></a>`("Union", false)` == Storage.Reference _[verified]_ — returned a value
  - <a id="/functions/StorageOf/verify/1/row/4"></a>`("Union", true)` == Storage.Uninitialized _[verified]_ — returned a value
  - <a id="/functions/StorageOf/verify/1/row/5"></a>`("Result", false)` == Storage.Uninitialized _[verified]_ — returned a value
  - <a id="/functions/StorageOf/verify/1/row/6"></a>`("Shape", false)` == Storage.Reference _[verified]_ — returned a value
  - <a id="/functions/StorageOf/verify/1/row/7"></a>`("Entity", false)` == Storage.Reference _[verified]_ — returned a value
  - <a id="/functions/StorageOf/verify/1/row/8"></a>`("Trait", false)` == Storage.Reference _[verified]_ — returned a value
  - <a id="/functions/StorageOf/verify/1/row/9"></a>`("Error", false)` == Storage.Reference _[verified]_ — returned a value
  - <a id="/functions/StorageOf/verify/1/row/10"></a>`("Alias", false)` == Storage.Value _[verified]_ — returned a value
  - <a id="/functions/StorageOf/verify/1/row/11"></a>`("Enum", false)` == Storage.Value _[verified]_ — returned a value
  - <a id="/functions/StorageOf/verify/1/row/12"></a>`("Integer", false)` == Storage.Value _[verified]_ — returned a value
  - <a id="/functions/StorageOf/verify/1/row/13"></a>`("Option", false)` == Storage.Value _[verified]_ — returned a value
  - <a id="/functions/StorageOf/verify/1/row/14"></a>`("", false)` == Storage.Value _[verified]_ — returned a value

**Evidence:** 11 outcomes · 11 by rows · CC 10

**Mutation:** 11 changes · 11 caught by examples

- `Storage.Reference -> Storage.Uninitialized` (occurrence 1) caught by `Trulic.Compiler.Lowering.AliasPolicy.StorageOf` ["the representation determines which defaults need evaluation", row 1](Trulic.Compiler.Lowering.AliasPolicy.md#/functions/StorageOf/verify/1/row/1)
- `Storage.Reference -> Storage.Uninitialized` (occurrence 2) caught by `Trulic.Compiler.Lowering.AliasPolicy.StorageOf` ["the representation determines which defaults need evaluation", row 2](Trulic.Compiler.Lowering.AliasPolicy.md#/functions/StorageOf/verify/1/row/2)
- `hasTypeCases ? … -> !hasTypeCases ? …` (occurrence 1) caught by `Trulic.Compiler.Lowering.AliasPolicy.StorageOf` ["the representation determines which defaults need evaluation", row 3](Trulic.Compiler.Lowering.AliasPolicy.md#/functions/StorageOf/verify/1/row/3), `Trulic.Compiler.Lowering.AliasPolicy.StorageOf` ["the representation determines which defaults need evaluation", row 4](Trulic.Compiler.Lowering.AliasPolicy.md#/functions/StorageOf/verify/1/row/4)
- `Storage.Uninitialized -> Storage.Value` (occurrence 1) caught by `Trulic.Compiler.Lowering.AliasPolicy.StorageOf` ["the representation determines which defaults need evaluation", row 4](Trulic.Compiler.Lowering.AliasPolicy.md#/functions/StorageOf/verify/1/row/4)
- `Storage.Reference -> Storage.Uninitialized` (occurrence 1) caught by `Trulic.Compiler.Lowering.AliasPolicy.StorageOf` ["the representation determines which defaults need evaluation", row 3](Trulic.Compiler.Lowering.AliasPolicy.md#/functions/StorageOf/verify/1/row/3)
- `Storage.Uninitialized -> Storage.Value` (occurrence 1) caught by `Trulic.Compiler.Lowering.AliasPolicy.StorageOf` ["the representation determines which defaults need evaluation", row 5](Trulic.Compiler.Lowering.AliasPolicy.md#/functions/StorageOf/verify/1/row/5)
- `Storage.Reference -> Storage.Uninitialized` (occurrence 3) caught by `Trulic.Compiler.Lowering.AliasPolicy.StorageOf` ["the representation determines which defaults need evaluation", row 6](Trulic.Compiler.Lowering.AliasPolicy.md#/functions/StorageOf/verify/1/row/6)
- `Storage.Reference -> Storage.Uninitialized` (occurrence 4) caught by `Trulic.Compiler.Lowering.AliasPolicy.StorageOf` ["the representation determines which defaults need evaluation", row 7](Trulic.Compiler.Lowering.AliasPolicy.md#/functions/StorageOf/verify/1/row/7)
- `Storage.Reference -> Storage.Uninitialized` (occurrence 5) caught by `Trulic.Compiler.Lowering.AliasPolicy.StorageOf` ["the representation determines which defaults need evaluation", row 8](Trulic.Compiler.Lowering.AliasPolicy.md#/functions/StorageOf/verify/1/row/8)
- `Storage.Reference -> Storage.Uninitialized` (occurrence 6) caught by `Trulic.Compiler.Lowering.AliasPolicy.StorageOf` ["the representation determines which defaults need evaluation", row 9](Trulic.Compiler.Lowering.AliasPolicy.md#/functions/StorageOf/verify/1/row/9)
- `Storage.Value -> Storage.Reference` (occurrence 1) caught by `Trulic.Compiler.Lowering.AliasPolicy.StorageOf` ["the representation determines which defaults need evaluation", row 10](Trulic.Compiler.Lowering.AliasPolicy.md#/functions/StorageOf/verify/1/row/10), `Trulic.Compiler.Lowering.AliasPolicy.StorageOf` ["the representation determines which defaults need evaluation", row 11](Trulic.Compiler.Lowering.AliasPolicy.md#/functions/StorageOf/verify/1/row/11), `Trulic.Compiler.Lowering.AliasPolicy.StorageOf` ["the representation determines which defaults need evaluation", row 12](Trulic.Compiler.Lowering.AliasPolicy.md#/functions/StorageOf/verify/1/row/12), `Trulic.Compiler.Lowering.AliasPolicy.StorageOf` ["the representation determines which defaults need evaluation", row 13](Trulic.Compiler.Lowering.AliasPolicy.md#/functions/StorageOf/verify/1/row/13), `Trulic.Compiler.Lowering.AliasPolicy.StorageOf` ["the representation determines which defaults need evaluation", row 14](Trulic.Compiler.Lowering.AliasPolicy.md#/functions/StorageOf/verify/1/row/14)

<a id="/declarations/function/44656661756c744f66"></a>

### `private pure DefaultOf`(checkedChain: `Boolean`, storage: [Storage](Trulic.Compiler.Lowering.AliasPolicy.md#/declarations/enum/53746f72616765)): [DefaultAction](Trulic.Compiler.Lowering.AliasPolicy.md#/declarations/enum/44656661756c74416374696f6e)

**Rule:** conditional

| when | result | shown by |
|---|---|---|
| checkedChain is false (`!checkedChain`) | `DefaultAction.Accept` | ["an unchecked chain has no predicate to violate", row 1](Trulic.Compiler.Lowering.AliasPolicy.md#/functions/DefaultOf/verify/1/row/1), ["an unchecked chain has no predicate to violate", row 2](Trulic.Compiler.Lowering.AliasPolicy.md#/functions/DefaultOf/verify/1/row/2), ["an unchecked chain has no predicate to violate", row 3](Trulic.Compiler.Lowering.AliasPolicy.md#/functions/DefaultOf/verify/1/row/3) |
| checkedChain is true | `storage == Storage.Value ? DefaultAction.Evaluate : DefaultAction.Refuse` | ["an unchecked chain has no predicate to violate", row 4](Trulic.Compiler.Lowering.AliasPolicy.md#/functions/DefaultOf/verify/1/row/4), ["an unchecked chain has no predicate to violate", row 5](Trulic.Compiler.Lowering.AliasPolicy.md#/functions/DefaultOf/verify/1/row/5), ["an unchecked chain has no predicate to violate", row 6](Trulic.Compiler.Lowering.AliasPolicy.md#/functions/DefaultOf/verify/1/row/6) |

**Verified behaviors:**

- **an unchecked chain has no predicate to violate** _[verified]_ — listed examples checked
  - <a id="/functions/DefaultOf/verify/1/row/1"></a>`(false, Storage.Reference)` == DefaultAction.Accept _[verified]_ — returned a value
  - <a id="/functions/DefaultOf/verify/1/row/2"></a>`(false, Storage.Uninitialized)` == DefaultAction.Accept _[verified]_ — returned a value
  - <a id="/functions/DefaultOf/verify/1/row/3"></a>`(false, Storage.Value)` == DefaultAction.Accept _[verified]_ — returned a value
  - <a id="/functions/DefaultOf/verify/1/row/4"></a>`(true, Storage.Reference)` == DefaultAction.Refuse _[verified]_ — returned a value
  - <a id="/functions/DefaultOf/verify/1/row/5"></a>`(true, Storage.Uninitialized)` == DefaultAction.Refuse _[verified]_ — returned a value
  - <a id="/functions/DefaultOf/verify/1/row/6"></a>`(true, Storage.Value)` == DefaultAction.Evaluate _[verified]_ — returned a value

**Evidence:** 4 outcomes · 4 by rows · CC 3

**Mutation:** 7 changes · 7 caught by examples

- `if (!checkedChain) { … } -> (removed)` (occurrence 1) caught by `Trulic.Compiler.Lowering.AliasPolicy.DefaultOf` ["an unchecked chain has no predicate to violate", row 1](Trulic.Compiler.Lowering.AliasPolicy.md#/functions/DefaultOf/verify/1/row/1), `Trulic.Compiler.Lowering.AliasPolicy.DefaultOf` ["an unchecked chain has no predicate to violate", row 2](Trulic.Compiler.Lowering.AliasPolicy.md#/functions/DefaultOf/verify/1/row/2), `Trulic.Compiler.Lowering.AliasPolicy.DefaultOf` ["an unchecked chain has no predicate to violate", row 3](Trulic.Compiler.Lowering.AliasPolicy.md#/functions/DefaultOf/verify/1/row/3)
- `!checkedChain -> checkedChain` (occurrence 1) caught by `Trulic.Compiler.Lowering.AliasPolicy.DefaultOf` ["an unchecked chain has no predicate to violate", row 1](Trulic.Compiler.Lowering.AliasPolicy.md#/functions/DefaultOf/verify/1/row/1), `Trulic.Compiler.Lowering.AliasPolicy.DefaultOf` ["an unchecked chain has no predicate to violate", row 2](Trulic.Compiler.Lowering.AliasPolicy.md#/functions/DefaultOf/verify/1/row/2), `Trulic.Compiler.Lowering.AliasPolicy.DefaultOf` ["an unchecked chain has no predicate to violate", row 3](Trulic.Compiler.Lowering.AliasPolicy.md#/functions/DefaultOf/verify/1/row/3), `Trulic.Compiler.Lowering.AliasPolicy.DefaultOf` ["an unchecked chain has no predicate to violate", row 4](Trulic.Compiler.Lowering.AliasPolicy.md#/functions/DefaultOf/verify/1/row/4), `Trulic.Compiler.Lowering.AliasPolicy.DefaultOf` ["an unchecked chain has no predicate to violate", row 5](Trulic.Compiler.Lowering.AliasPolicy.md#/functions/DefaultOf/verify/1/row/5), `Trulic.Compiler.Lowering.AliasPolicy.DefaultOf` ["an unchecked chain has no predicate to violate", row 6](Trulic.Compiler.Lowering.AliasPolicy.md#/functions/DefaultOf/verify/1/row/6)
- `DefaultAction.Accept -> DefaultAction.Refuse` (occurrence 1) caught by `Trulic.Compiler.Lowering.AliasPolicy.DefaultOf` ["an unchecked chain has no predicate to violate", row 1](Trulic.Compiler.Lowering.AliasPolicy.md#/functions/DefaultOf/verify/1/row/1), `Trulic.Compiler.Lowering.AliasPolicy.DefaultOf` ["an unchecked chain has no predicate to violate", row 2](Trulic.Compiler.Lowering.AliasPolicy.md#/functions/DefaultOf/verify/1/row/2), `Trulic.Compiler.Lowering.AliasPolicy.DefaultOf` ["an unchecked chain has no predicate to violate", row 3](Trulic.Compiler.Lowering.AliasPolicy.md#/functions/DefaultOf/verify/1/row/3)
- `== -> !=` (occurrence 1) caught by `Trulic.Compiler.Lowering.AliasPolicy.DefaultOf` ["an unchecked chain has no predicate to violate", row 4](Trulic.Compiler.Lowering.AliasPolicy.md#/functions/DefaultOf/verify/1/row/4), `Trulic.Compiler.Lowering.AliasPolicy.DefaultOf` ["an unchecked chain has no predicate to violate", row 5](Trulic.Compiler.Lowering.AliasPolicy.md#/functions/DefaultOf/verify/1/row/5), `Trulic.Compiler.Lowering.AliasPolicy.DefaultOf` ["an unchecked chain has no predicate to violate", row 6](Trulic.Compiler.Lowering.AliasPolicy.md#/functions/DefaultOf/verify/1/row/6)
- `Storage.Value -> Storage.Reference` (occurrence 1) caught by `Trulic.Compiler.Lowering.AliasPolicy.DefaultOf` ["an unchecked chain has no predicate to violate", row 4](Trulic.Compiler.Lowering.AliasPolicy.md#/functions/DefaultOf/verify/1/row/4), `Trulic.Compiler.Lowering.AliasPolicy.DefaultOf` ["an unchecked chain has no predicate to violate", row 6](Trulic.Compiler.Lowering.AliasPolicy.md#/functions/DefaultOf/verify/1/row/6)
- `DefaultAction.Evaluate -> DefaultAction.Accept` (occurrence 1) caught by `Trulic.Compiler.Lowering.AliasPolicy.DefaultOf` ["an unchecked chain has no predicate to violate", row 6](Trulic.Compiler.Lowering.AliasPolicy.md#/functions/DefaultOf/verify/1/row/6)
- `DefaultAction.Refuse -> DefaultAction.Evaluate` (occurrence 1) caught by `Trulic.Compiler.Lowering.AliasPolicy.DefaultOf` ["an unchecked chain has no predicate to violate", row 4](Trulic.Compiler.Lowering.AliasPolicy.md#/functions/DefaultOf/verify/1/row/4), `Trulic.Compiler.Lowering.AliasPolicy.DefaultOf` ["an unchecked chain has no predicate to violate", row 5](Trulic.Compiler.Lowering.AliasPolicy.md#/functions/DefaultOf/verify/1/row/5)

## Verification work

- `Trulic.Compiler.Lowering.AliasPolicy.StorageOf` arguments · routine check · reached the input budget. Distinct inputs 10 of 10, checked 10, excluded 0, lost 0. Evaluator calls 10. Evaluator only. Sources Example 9, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Compiler.Lowering.AliasPolicy.DefaultOf` arguments · routine check · checked the full admitted domain. Population 6 before admission. Distinct inputs 6 of 6, checked 6, excluded 0, lost 0. Evaluator calls 6. Evaluator only. Sources Example 6, Draw 1. Independent draws 1. Generator 5, seed 42.
- Exploration · questions 2, failures 0, unresolved 1.
- Inputs from the budget 16. Evaluator calls 16, emitted calls 0, reused observations 0.
- Engine agreements 0, shared defects 0, disagreements 0. Lost inputs 0.

Exploration does not prove a claim. Counts exclude fresh confirmation, reduction and draft comparisons. One input can have several sources.

<a id="/evidence"></a>

## Module evidence

**Evidence:** 15 outcomes · 15 by rows · CC 13

**Mutation:** 18 changes · 18 caught by examples

## Trust

No trust entries.

