# Module: Trulic.Compiler.Analysis.TypeSpellingPolicy

[Source file](../../src/Trulic.Compiler/Analysis/TypeSpellingPolicy.trulic)

_Project: `src/Trulic.Compiler`_

## Rationale

> Each built-in has exactly one spelling (ADR-0038). A name another
> language uses for a built-in is not an alias: in a type position it is
> TRULIC2159, and the message names the Trulic type to write. The width
> spellings name Integer and a check clause, because Integer is the only
> whole number and a bound is the author's to state. DateTime names
> LocalDateTime, the zoneless label, or Instant, the point in time. A
> name outside this table is no foreign spelling and resolves, or not, as
> any other name. Compiled into Trulic.Compiler through the checked-in
> bootstrap snapshot (ADR-0018).

## Scenarios

- whole-number spellings · `ForeignSpellingAdvice` · verified
- the other spellings · `ForeignSpellingAdvice` · verified
- names that are no foreign spelling · `ForeignSpellingAdvice` · verified
- closed vocabulary · `ArticleOf` · verified
- closed vocabulary · `ExactRepresentationMember` · verified
- literal kinds · `DefaultLiteralType` · verified

**Evidence in this build** · source `71198ecc769f`

- **Build:** passed
- **Examples:** 46 passed ([ForeignSpellingAdvice](Trulic.Compiler.Analysis.TypeSpellingPolicy.md#/declarations/function/466f726569676e5370656c6c696e67416476696365) 20, [ArticleOf](Trulic.Compiler.Analysis.TypeSpellingPolicy.md#/declarations/function/41727469636c654f66) 16, [ExactRepresentationMember](Trulic.Compiler.Analysis.TypeSpellingPolicy.md#/declarations/function/4578616374526570726573656e746174696f6e4d656d626572) 3, [DefaultLiteralType](Trulic.Compiler.Analysis.TypeSpellingPolicy.md#/declarations/function/44656661756c744c69746572616c54797065) 7)
- **Claims about all inputs:** none
- **Outcomes:** 42 of 42 with passing evidence (42 by examples: [ForeignSpellingAdvice](Trulic.Compiler.Analysis.TypeSpellingPolicy.md#/declarations/function/466f726569676e5370656c6c696e67416476696365) 16, [ArticleOf](Trulic.Compiler.Analysis.TypeSpellingPolicy.md#/declarations/function/41727469636c654f66) 16, [ExactRepresentationMember](Trulic.Compiler.Analysis.TypeSpellingPolicy.md#/declarations/function/4578616374526570726573656e746174696f6e4d656d626572) 3, [DefaultLiteralType](Trulic.Compiler.Analysis.TypeSpellingPolicy.md#/declarations/function/44656661756c744c69746572616c54797065) 7)
- **Would we notice a change?** no changes tested
- **Assumptions and limits:** none listed in the trust report

## Private

Only this module uses these declarations: another module cannot import them, and the host cannot call or name them.

<a id="/declarations/function/466f726569676e5370656c6c696e67416476696365"></a>

### `private pure ForeignSpellingAdvice`(name: `String`): `String`

The advice the pointing error gives for a foreign spelling of a
built-in. Empty for a name that is no known foreign spelling.

**Rule:** cases of `name`

| case | result | shown by |
|---|---|---|
| `"Int64"` | ``"write `Integer`; bound it with a `check` clause"`` | ["whole-number spellings", row 1](Trulic.Compiler.Analysis.TypeSpellingPolicy.md#/functions/ForeignSpellingAdvice/verify/1/row/1) |
| `"Int32"` | ``"write `Integer`; bound it with a `check` clause"`` | ["whole-number spellings", row 2](Trulic.Compiler.Analysis.TypeSpellingPolicy.md#/functions/ForeignSpellingAdvice/verify/1/row/2) |
| `"Byte"` | ``"write `Integer`; bound it with a `check` clause"`` | ["whole-number spellings", row 3](Trulic.Compiler.Analysis.TypeSpellingPolicy.md#/functions/ForeignSpellingAdvice/verify/1/row/3) |
| `"int"` | ``"write `Integer`; bound it with a `check` clause"`` | ["whole-number spellings", row 4](Trulic.Compiler.Analysis.TypeSpellingPolicy.md#/functions/ForeignSpellingAdvice/verify/1/row/4) |
| `"long"` | ``"write `Integer`; bound it with a `check` clause"`` | ["whole-number spellings", row 5](Trulic.Compiler.Analysis.TypeSpellingPolicy.md#/functions/ForeignSpellingAdvice/verify/1/row/5) |
| `"short"` | ``"write `Integer`; bound it with a `check` clause"`` | ["whole-number spellings", row 6](Trulic.Compiler.Analysis.TypeSpellingPolicy.md#/functions/ForeignSpellingAdvice/verify/1/row/6) |
| `"uint"` | ``"write `Integer`; bound it with a `check` clause"`` | ["whole-number spellings", row 7](Trulic.Compiler.Analysis.TypeSpellingPolicy.md#/functions/ForeignSpellingAdvice/verify/1/row/7) |
| `"ulong"` | ``"write `Integer`; bound it with a `check` clause"`` | ["whole-number spellings", row 8](Trulic.Compiler.Analysis.TypeSpellingPolicy.md#/functions/ForeignSpellingAdvice/verify/1/row/8) |
| `"DateTime"` | ``"it names no zone; write `LocalDateTime`, or `Instant` for a point in time"`` | ["the other spellings", row 1](Trulic.Compiler.Analysis.TypeSpellingPolicy.md#/functions/ForeignSpellingAdvice/verify/2/row/1) |
| `"Guid"` | ``"write `Uuid`"`` | ["the other spellings", row 2](Trulic.Compiler.Analysis.TypeSpellingPolicy.md#/functions/ForeignSpellingAdvice/verify/2/row/2) |
| `"string"` | ``"write `String`"`` | ["the other spellings", row 3](Trulic.Compiler.Analysis.TypeSpellingPolicy.md#/functions/ForeignSpellingAdvice/verify/2/row/3) |
| `"bool"` | ``"write `Boolean`"`` | ["the other spellings", row 4](Trulic.Compiler.Analysis.TypeSpellingPolicy.md#/functions/ForeignSpellingAdvice/verify/2/row/4) |
| `"decimal"` | ``"write `Decimal`"`` | ["the other spellings", row 5](Trulic.Compiler.Analysis.TypeSpellingPolicy.md#/functions/ForeignSpellingAdvice/verify/2/row/5) |
| `"double"` | ``"Trulic has no floating point (ADR-0007); write `Rational` for exact arithmetic, or `Decimal` for bounded storage (ADR-0044)"`` | ["the other spellings", row 6](Trulic.Compiler.Analysis.TypeSpellingPolicy.md#/functions/ForeignSpellingAdvice/verify/2/row/6) |
| `"float"` | ``"Trulic has no floating point (ADR-0007); write `Rational` for exact arithmetic, or `Decimal` for bounded storage (ADR-0044)"`` | ["the other spellings", row 7](Trulic.Compiler.Analysis.TypeSpellingPolicy.md#/functions/ForeignSpellingAdvice/verify/2/row/7) |
| `_` | `""` | ["names that are no foreign spelling", row 1](Trulic.Compiler.Analysis.TypeSpellingPolicy.md#/functions/ForeignSpellingAdvice/verify/3/row/1), ["names that are no foreign spelling", row 2](Trulic.Compiler.Analysis.TypeSpellingPolicy.md#/functions/ForeignSpellingAdvice/verify/3/row/2), ["names that are no foreign spelling", row 3](Trulic.Compiler.Analysis.TypeSpellingPolicy.md#/functions/ForeignSpellingAdvice/verify/3/row/3), ["names that are no foreign spelling", row 4](Trulic.Compiler.Analysis.TypeSpellingPolicy.md#/functions/ForeignSpellingAdvice/verify/3/row/4), ["names that are no foreign spelling", row 5](Trulic.Compiler.Analysis.TypeSpellingPolicy.md#/functions/ForeignSpellingAdvice/verify/3/row/5) |

**Verified behaviors:**

- **whole-number spellings** _[verified]_ — listed examples checked
  - <a id="/functions/ForeignSpellingAdvice/verify/1/row/1"></a>`"Int64"` == "write \`Integer\`; bound it with a \`check\` clause" _[verified]_ — returned ``"write `Integer`; bound it with a `check` clause"``
  - <a id="/functions/ForeignSpellingAdvice/verify/1/row/2"></a>`"Int32"` == "write \`Integer\`; bound it with a \`check\` clause" _[verified]_ — returned ``"write `Integer`; bound it with a `check` clause"``
  - <a id="/functions/ForeignSpellingAdvice/verify/1/row/3"></a>`"Byte"` == "write \`Integer\`; bound it with a \`check\` clause" _[verified]_ — returned ``"write `Integer`; bound it with a `check` clause"``
  - <a id="/functions/ForeignSpellingAdvice/verify/1/row/4"></a>`"int"` == "write \`Integer\`; bound it with a \`check\` clause" _[verified]_ — returned ``"write `Integer`; bound it with a `check` clause"``
  - <a id="/functions/ForeignSpellingAdvice/verify/1/row/5"></a>`"long"` == "write \`Integer\`; bound it with a \`check\` clause" _[verified]_ — returned ``"write `Integer`; bound it with a `check` clause"``
  - <a id="/functions/ForeignSpellingAdvice/verify/1/row/6"></a>`"short"` == "write \`Integer\`; bound it with a \`check\` clause" _[verified]_ — returned ``"write `Integer`; bound it with a `check` clause"``
  - <a id="/functions/ForeignSpellingAdvice/verify/1/row/7"></a>`"uint"` == "write \`Integer\`; bound it with a \`check\` clause" _[verified]_ — returned ``"write `Integer`; bound it with a `check` clause"``
  - <a id="/functions/ForeignSpellingAdvice/verify/1/row/8"></a>`"ulong"` == "write \`Integer\`; bound it with a \`check\` clause" _[verified]_ — returned ``"write `Integer`; bound it with a `check` clause"``
- **the other spellings** _[verified]_ — listed examples checked
  - <a id="/functions/ForeignSpellingAdvice/verify/2/row/1"></a>`"DateTime"` == "it names no zone; write \`LocalDateTime\`, or \`Instant\` for a point in time" _[verified]_ — returned ``"it names no zone; write `LocalDateTime`, or `Instant` for a point in time"``
  - <a id="/functions/ForeignSpellingAdvice/verify/2/row/2"></a>`"Guid"` == "write \`Uuid\`" _[verified]_ — returned ``"write `Uuid`"``
  - <a id="/functions/ForeignSpellingAdvice/verify/2/row/3"></a>`"string"` == "write \`String\`" _[verified]_ — returned ``"write `String`"``
  - <a id="/functions/ForeignSpellingAdvice/verify/2/row/4"></a>`"bool"` == "write \`Boolean\`" _[verified]_ — returned ``"write `Boolean`"``
  - <a id="/functions/ForeignSpellingAdvice/verify/2/row/5"></a>`"decimal"` == "write \`Decimal\`" _[verified]_ — returned ``"write `Decimal`"``
  - <a id="/functions/ForeignSpellingAdvice/verify/2/row/6"></a>`"double"` == "Trulic has no floating point (ADR-0007); write \`Rational\` for exact arithmetic, or \`Decimal\` for bounded storage (ADR-0044)" _[verified]_ — returned ``"Trulic has no floating point (ADR-0007); write `Rational` for exact arithmetic, or `Decimal` for bounded storage (ADR-0044)"``
  - <a id="/functions/ForeignSpellingAdvice/verify/2/row/7"></a>`"float"` == "Trulic has no floating point (ADR-0007); write \`Rational\` for exact arithmetic, or \`Decimal\` for bounded storage (ADR-0044)" _[verified]_ — returned ``"Trulic has no floating point (ADR-0007); write `Rational` for exact arithmetic, or `Decimal` for bounded storage (ADR-0044)"``
- **names that are no foreign spelling** _[verified]_ — listed examples checked
  - <a id="/functions/ForeignSpellingAdvice/verify/3/row/1"></a>`"Integer"` == "" _[verified]_ — returned `""`
  - <a id="/functions/ForeignSpellingAdvice/verify/3/row/2"></a>`"LocalDateTime"` == "" _[verified]_ — returned `""`
  - <a id="/functions/ForeignSpellingAdvice/verify/3/row/3"></a>`"Uuid"` == "" _[verified]_ — returned `""`
  - <a id="/functions/ForeignSpellingAdvice/verify/3/row/4"></a>`"Bytes"` == "" _[verified]_ — returned `""`
  - <a id="/functions/ForeignSpellingAdvice/verify/3/row/5"></a>`"Invoice"` == "" _[verified]_ — returned `""`

**Evidence:** 16 outcomes · 16 by rows · CC 16

**Mutation:** No changes tested

<a id="/declarations/function/41727469636c654f66"></a>

### `private pure ArticleOf`(name: `String`): `String`

**Rule:** cases of `name`

| case | result | shown by |
|---|---|---|
| `"Boolean"` | `"a"` | ["closed vocabulary", row 1](Trulic.Compiler.Analysis.TypeSpellingPolicy.md#/functions/ArticleOf/verify/1/row/1) |
| `"Bytes"` | `"a"` | ["closed vocabulary", row 2](Trulic.Compiler.Analysis.TypeSpellingPolicy.md#/functions/ArticleOf/verify/1/row/2) |
| `"CalendarDuration"` | `"a"` | ["closed vocabulary", row 3](Trulic.Compiler.Analysis.TypeSpellingPolicy.md#/functions/ArticleOf/verify/1/row/3) |
| `"Date"` | `"a"` | ["closed vocabulary", row 4](Trulic.Compiler.Analysis.TypeSpellingPolicy.md#/functions/ArticleOf/verify/1/row/4) |
| `"DayOfWeek"` | `"a"` | ["closed vocabulary", row 5](Trulic.Compiler.Analysis.TypeSpellingPolicy.md#/functions/ArticleOf/verify/1/row/5) |
| `"Decimal"` | `"a"` | ["closed vocabulary", row 6](Trulic.Compiler.Analysis.TypeSpellingPolicy.md#/functions/ArticleOf/verify/1/row/6) |
| `"Duration"` | `"a"` | ["closed vocabulary", row 7](Trulic.Compiler.Analysis.TypeSpellingPolicy.md#/functions/ArticleOf/verify/1/row/7) |
| `"Instant"` | `"an"` | ["closed vocabulary", row 8](Trulic.Compiler.Analysis.TypeSpellingPolicy.md#/functions/ArticleOf/verify/1/row/8) |
| `"Integer"` | `"an"` | ["closed vocabulary", row 9](Trulic.Compiler.Analysis.TypeSpellingPolicy.md#/functions/ArticleOf/verify/1/row/9) |
| `"LocalDateTime"` | `"a"` | ["closed vocabulary", row 10](Trulic.Compiler.Analysis.TypeSpellingPolicy.md#/functions/ArticleOf/verify/1/row/10) |
| `"Rational"` | `"a"` | ["closed vocabulary", row 11](Trulic.Compiler.Analysis.TypeSpellingPolicy.md#/functions/ArticleOf/verify/1/row/11) |
| `"String"` | `"a"` | ["closed vocabulary", row 12](Trulic.Compiler.Analysis.TypeSpellingPolicy.md#/functions/ArticleOf/verify/1/row/12) |
| `"Time"` | `"a"` | ["closed vocabulary", row 13](Trulic.Compiler.Analysis.TypeSpellingPolicy.md#/functions/ArticleOf/verify/1/row/13) |
| `"Uuid"` | `"a"` | ["closed vocabulary", row 14](Trulic.Compiler.Analysis.TypeSpellingPolicy.md#/functions/ArticleOf/verify/1/row/14) |
| `"Zone"` | `"a"` | ["closed vocabulary", row 15](Trulic.Compiler.Analysis.TypeSpellingPolicy.md#/functions/ArticleOf/verify/1/row/15) |
| `_` | `""` | ["closed vocabulary", row 16](Trulic.Compiler.Analysis.TypeSpellingPolicy.md#/functions/ArticleOf/verify/1/row/16) |

**Verified behaviors:**

- **closed vocabulary** _[verified]_ — listed examples checked
  - <a id="/functions/ArticleOf/verify/1/row/1"></a>`"Boolean"` == "a" _[verified]_ — returned `"a"`
  - <a id="/functions/ArticleOf/verify/1/row/2"></a>`"Bytes"` == "a" _[verified]_ — returned `"a"`
  - <a id="/functions/ArticleOf/verify/1/row/3"></a>`"CalendarDuration"` == "a" _[verified]_ — returned `"a"`
  - <a id="/functions/ArticleOf/verify/1/row/4"></a>`"Date"` == "a" _[verified]_ — returned `"a"`
  - <a id="/functions/ArticleOf/verify/1/row/5"></a>`"DayOfWeek"` == "a" _[verified]_ — returned `"a"`
  - <a id="/functions/ArticleOf/verify/1/row/6"></a>`"Decimal"` == "a" _[verified]_ — returned `"a"`
  - <a id="/functions/ArticleOf/verify/1/row/7"></a>`"Duration"` == "a" _[verified]_ — returned `"a"`
  - <a id="/functions/ArticleOf/verify/1/row/8"></a>`"Instant"` == "an" _[verified]_ — returned `"an"`
  - <a id="/functions/ArticleOf/verify/1/row/9"></a>`"Integer"` == "an" _[verified]_ — returned `"an"`
  - <a id="/functions/ArticleOf/verify/1/row/10"></a>`"LocalDateTime"` == "a" _[verified]_ — returned `"a"`
  - <a id="/functions/ArticleOf/verify/1/row/11"></a>`"Rational"` == "a" _[verified]_ — returned `"a"`
  - <a id="/functions/ArticleOf/verify/1/row/12"></a>`"String"` == "a" _[verified]_ — returned `"a"`
  - <a id="/functions/ArticleOf/verify/1/row/13"></a>`"Time"` == "a" _[verified]_ — returned `"a"`
  - <a id="/functions/ArticleOf/verify/1/row/14"></a>`"Uuid"` == "a" _[verified]_ — returned `"a"`
  - <a id="/functions/ArticleOf/verify/1/row/15"></a>`"Zone"` == "a" _[verified]_ — returned `"a"`
  - <a id="/functions/ArticleOf/verify/1/row/16"></a>`"Invoice"` == "" _[verified]_ — returned `""`

**Evidence:** 16 outcomes · 16 by rows · CC 16

**Mutation:** No changes tested

<a id="/declarations/function/4578616374526570726573656e746174696f6e4d656d626572"></a>

### `private pure ExactRepresentationMember`(name: `String`): `String`

**Rule:** cases of `name`

| case | result | shown by |
|---|---|---|
| `"Integer"` | `"toIntegerExact()"` | ["closed vocabulary", row 1](Trulic.Compiler.Analysis.TypeSpellingPolicy.md#/functions/ExactRepresentationMember/verify/1/row/1) |
| `"Decimal"` | `"toDecimalExact()"` | ["closed vocabulary", row 2](Trulic.Compiler.Analysis.TypeSpellingPolicy.md#/functions/ExactRepresentationMember/verify/1/row/2) |
| `_` | `""` | ["closed vocabulary", row 3](Trulic.Compiler.Analysis.TypeSpellingPolicy.md#/functions/ExactRepresentationMember/verify/1/row/3) |

**Verified behaviors:**

- **closed vocabulary** _[verified]_ — listed examples checked
  - <a id="/functions/ExactRepresentationMember/verify/1/row/1"></a>`"Integer"` == "toIntegerExact()" _[verified]_ — returned `"toIntegerExact()"`
  - <a id="/functions/ExactRepresentationMember/verify/1/row/2"></a>`"Decimal"` == "toDecimalExact()" _[verified]_ — returned `"toDecimalExact()"`
  - <a id="/functions/ExactRepresentationMember/verify/1/row/3"></a>`"Invoice"` == "" _[verified]_ — returned `""`

**Evidence:** 3 outcomes · 3 by rows · CC 3

**Mutation:** No changes tested

<a id="/declarations/function/44656661756c744c69746572616c54797065"></a>

### `private pure DefaultLiteralType`(kind: `String`): `String`

The type of an uncaptured literal. Empty means the literal needs a slot.

**Rule:** cases of `kind`

| case | result | shown by |
|---|---|---|
| `"String"` | `"String"` | ["literal kinds", row 1](Trulic.Compiler.Analysis.TypeSpellingPolicy.md#/functions/DefaultLiteralType/verify/1/row/1) |
| `"Integer"` | `"Integer"` | ["literal kinds", row 2](Trulic.Compiler.Analysis.TypeSpellingPolicy.md#/functions/DefaultLiteralType/verify/1/row/2) |
| `"Decimal"` | `"Rational"` | ["literal kinds", row 3](Trulic.Compiler.Analysis.TypeSpellingPolicy.md#/functions/DefaultLiteralType/verify/1/row/3) |
| `"Boolean"` | `"Boolean"` | ["literal kinds", row 4](Trulic.Compiler.Analysis.TypeSpellingPolicy.md#/functions/DefaultLiteralType/verify/1/row/4) |
| `"None"` | `""` | ["literal kinds", row 5](Trulic.Compiler.Analysis.TypeSpellingPolicy.md#/functions/DefaultLiteralType/verify/1/row/5) |
| `"HexByte"` | `"Integer"` | ["literal kinds", row 6](Trulic.Compiler.Analysis.TypeSpellingPolicy.md#/functions/DefaultLiteralType/verify/1/row/6) |
| `_` | `""` | ["literal kinds", row 7](Trulic.Compiler.Analysis.TypeSpellingPolicy.md#/functions/DefaultLiteralType/verify/1/row/7) |

**Verified behaviors:**

- **literal kinds** _[verified]_ — listed examples checked
  - <a id="/functions/DefaultLiteralType/verify/1/row/1"></a>`"String"` == "String" _[verified]_ — returned `"String"`
  - <a id="/functions/DefaultLiteralType/verify/1/row/2"></a>`"Integer"` == "Integer" _[verified]_ — returned `"Integer"`
  - <a id="/functions/DefaultLiteralType/verify/1/row/3"></a>`"Decimal"` == "Rational" _[verified]_ — returned `"Rational"`
  - <a id="/functions/DefaultLiteralType/verify/1/row/4"></a>`"Boolean"` == "Boolean" _[verified]_ — returned `"Boolean"`
  - <a id="/functions/DefaultLiteralType/verify/1/row/5"></a>`"None"` == "" _[verified]_ — returned `""`
  - <a id="/functions/DefaultLiteralType/verify/1/row/6"></a>`"HexByte"` == "Integer" _[verified]_ — returned `"Integer"`
  - <a id="/functions/DefaultLiteralType/verify/1/row/7"></a>`"unknown"` == "" _[verified]_ — returned `""`

**Evidence:** 7 outcomes · 7 by rows · CC 7

**Mutation:** No changes tested

## Verification work

- `Trulic.Compiler.Analysis.TypeSpellingPolicy.ForeignSpellingAdvice` arguments · routine check · reached the input budget. Distinct inputs 15 of 15, checked 15, excluded 0, lost 0. Evaluator calls 15. Evaluator only. Sources Example 14, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Compiler.Analysis.TypeSpellingPolicy.ArticleOf` arguments · routine check · reached the input budget. Distinct inputs 15 of 15, checked 15, excluded 0, lost 0. Evaluator calls 15. Evaluator only. Sources Example 14, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Compiler.Analysis.TypeSpellingPolicy.ExactRepresentationMember` arguments · routine check · reached the input budget. Distinct inputs 15 of 15, checked 15, excluded 0, lost 0. Evaluator calls 15. Evaluator only. Sources Example 3, Boundary 6, Draw 13. Independent draws 1. Generator 5, seed 42.
- `Trulic.Compiler.Analysis.TypeSpellingPolicy.DefaultLiteralType` arguments · routine check · reached the input budget. Distinct inputs 15 of 15, checked 15, excluded 0, lost 0. Evaluator calls 15. Evaluator only. Sources Example 7, Boundary 9, Draw 9. Independent draws 1. Generator 5, seed 42.
- Exploration · questions 4, failures 0, unresolved 4.
- Inputs from the budget 60. Evaluator calls 60, emitted calls 0, reused observations 0.
- Engine agreements 0, shared defects 0, disagreements 0. Lost inputs 0.

Exploration does not prove a claim. Counts exclude fresh confirmation, reduction and draft comparisons. One input can have several sources.

<a id="/evidence"></a>

## Module evidence

**Evidence:** 42 outcomes · 42 by rows · CC 42

**Mutation:** No changes tested

## Trust

No trust entries.

