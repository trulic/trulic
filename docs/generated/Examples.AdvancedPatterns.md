# Module: Examples.AdvancedPatterns

[Source file](../../examples/AdvancedPatterns.trulic)

_Project: `examples`_

**Imports:** [Examples.Shared](Examples.Shared.md)

## Rationale

> This file keeps common advanced patterns in one place: contextual
> capabilities, generic envelopes, and small binary payload handling.

## Scenarios

- Attachment size · `AttachmentSize` · verified
- Discount tiers · `DiscountTier` · verified
- Audit stamp · `CreateAuditStamp` · verified
- First page envelope · `FirstPage` · verified
- not empty · `UserId` · verified

**Evidence in this build** · source `6fbde467a6ef`

- **Build:** passed
- **Examples:** 8 passed ([AttachmentSize](Examples.AdvancedPatterns.md#/declarations/function/4174746163686d656e7453697a65) 1, [DiscountTier](Examples.AdvancedPatterns.md#/declarations/function/446973636f756e7454696572) 3, [CreateAuditStamp](Examples.AdvancedPatterns.md#/declarations/function/43726561746541756469745374616d70) 1, [FirstPage](Examples.AdvancedPatterns.md#/declarations/function/466972737450616765) 1, [UserId](Examples.AdvancedPatterns.md#/declarations/alias/557365724964) 2)
- **Claims about all inputs:** none
- **Outcomes:** 5 of 5 with passing evidence (5 by examples: [DiscountTier](Examples.AdvancedPatterns.md#/declarations/function/446973636f756e7454696572) 3, [UserId](Examples.AdvancedPatterns.md#/declarations/alias/557365724964) 2)
- **Would we notice a change?** [4 changes](Examples.AdvancedPatterns.md#/evidence) · 4 detected
- **Assumptions and limits:** none listed in the trust report

## Functions

<a id="/declarations/function/4174746163686d656e7453697a65"></a>

### `pure AttachmentSize`(a: [Attachment](Examples.AdvancedPatterns.md#/declarations/shape/4174746163686d656e74)): `Integer`

**Rule:** `a.Content.Length`

**Verified behaviors:**

- **Attachment size** _[verified]_ — listed examples checked
  - `Attachment.Tiny` == 2 _[verified]_ — returned a value

**Evidence:** no branch outcomes to cover · CC 1

**Mutation:** No changes tested

<a id="/declarations/function/446973636f756e7454696572"></a>

### `pure DiscountTier`(amount: [Money](Examples.Shared.md#/declarations/alias/4d6f6e6579)): `String`

**Rule:** cases of `amount`

| case | result | shown by |
|---|---|---|
| `>= 1000.00` | `"platinum"` | ["Discount tiers", row 1](Examples.AdvancedPatterns.md#/functions/DiscountTier/verify/1/row/1) |
| `>= 100.00` | `"gold"` | ["Discount tiers", row 2](Examples.AdvancedPatterns.md#/functions/DiscountTier/verify/1/row/2) |
| `_` | `"standard"` | ["Discount tiers", row 3](Examples.AdvancedPatterns.md#/functions/DiscountTier/verify/1/row/3) |

**Verified behaviors:**

- **Discount tiers** _[verified]_ — listed examples checked
  - <a id="/functions/DiscountTier/verify/1/row/1"></a>`1000.00` == "platinum" _[verified]_ — returned `"platinum"`
  - <a id="/functions/DiscountTier/verify/1/row/2"></a>`100.00` == "gold" _[verified]_ — returned `"gold"`
  - <a id="/functions/DiscountTier/verify/1/row/3"></a>`0.00` == "standard" _[verified]_ — returned `"standard"`

**Evidence:** 3 outcomes · 3 by rows · CC 3

**Mutation:** 2 changes · 2 caught by examples

- `>= -> >` (occurrence 1) caught by `Examples.AdvancedPatterns.DiscountTier` ["Discount tiers", row 1](Examples.AdvancedPatterns.md#/functions/DiscountTier/verify/1/row/1)
- `>= -> >` (occurrence 2) caught by `Examples.AdvancedPatterns.DiscountTier` ["Discount tiers", row 2](Examples.AdvancedPatterns.md#/functions/DiscountTier/verify/1/row/2)

<a id="/declarations/function/43726561746541756469745374616d70"></a>

### `contextual CreateAuditStamp`(userId: [UserId](Examples.AdvancedPatterns.md#/declarations/alias/557365724964)): `String`

**Uses capabilities:** `Moment`, `CauseId`

**Rule:** `userId`

**Verified behaviors:**

- **Audit stamp** _[verified]_ — listed examples checked
  - `("user-1", Moment: "2026-02-01T10:00:00Z", CauseId: "10000000-0000-0000-0000-000000000001")` == "user-1" _[verified]_ — returned a value

**Evidence:** no branch outcomes to cover · CC 1

**Mutation:** No changes tested

<a id="/declarations/function/466972737450616765"></a>

### `pure FirstPage`(products: List\<[Product](Examples.AdvancedPatterns.md#/declarations/entity/50726f64756374)\>): [Page](Examples.AdvancedPatterns.md#/declarations/shape/50616765)\<[Product](Examples.AdvancedPatterns.md#/declarations/entity/50726f64756374)\>

**Rule:**

```trulic
Page<Product> {
    Items: products
    PageNumber: 1
    PageSize: 50
    TotalCount: products.Length
}
```

**Verified behaviors:**

- **First page envelope** _[verified]_ — listed examples checked
  - `[Product.Widget]` is { PageNumber: 1, PageSize: 50, TotalCount: 1 } _[verified]_ — returned a value
    - checks `result.PageNumber`, `result.PageSize`, `result.TotalCount`

**Evidence:** no branch outcomes to cover · CC 1

**Mutation:** No changes tested

## Types

<a id="/declarations/alias/557365724964"></a>

### `UserId`

**Base type:** `String`

**Constraints:**

- `value.Length > 0` rejects `InvalidUserId("User ID cannot be empty")`

**Verified construction:**

- **not empty** _[verified]_ — listed examples checked
  - <a id="/types/UserId/verify/1/row/1"></a>`""` rejects InvalidUserId — inferred: `InvalidUserId: ValidationError` _[verified]_ — execution unknown
  - `"u"` == "u" _[verified]_ — execution unknown

**Evidence:**

- checks: 2 outcomes · 2 by rows · CC 2; mutation: 2 changes · 2 caught by examples

- `value.Length > 0 -> true` (occurrence 1) caught by `check:Examples.AdvancedPatterns.UserId` ["not empty", row 1](Examples.AdvancedPatterns.md#/types/UserId/verify/1/row/1)
- `> -> >=` (occurrence 1) caught by `check:Examples.AdvancedPatterns.UserId` ["not empty", row 1](Examples.AdvancedPatterns.md#/types/UserId/verify/1/row/1)

## Shapes

<a id="/declarations/shape/50616765"></a>

### `Page<T>`

| Field | Type |
|-------|------|
| `Items` | `List<T>` |
| `PageNumber` | `Integer` |
| `PageSize` | `Integer` |
| `TotalCount` | `Integer` |

<a id="/declarations/shape/417069526573756c74"></a>

### `ApiResult<T>`

| Field | Type |
|-------|------|
| `Data` | `Option<T>` |
| `Message` | `String` |

<a id="/declarations/shape/4174746163686d656e74"></a>

### `Attachment`

| Field | Type |
|-------|------|
| `Name` | `String` |
| `Content` | `Bytes` |

**Example `Tiny`**

```trulic
Name: "hello.bin"
Content: [0x48, 0x69]  // Bytes
```

## Entities

<a id="/declarations/entity/50726f64756374"></a>

### `Product`

**Identity:** `ProductId`

| Field | Type |
|-------|------|
| `ProductId` | `Uuid` |
| `Name` | `String` |

**Example `Widget`**

```trulic
ProductId: "11111111-1111-1111-1111-111111111111"
Name: "Widget"
```

<a id="/declarations/entity/437573746f6d6572"></a>

### `Customer`

**Identity:** `Email`

| Field | Type |
|-------|------|
| `Email` | [Email](Examples.Shared.md#/declarations/alias/456d61696c) |
| `Name` | `String` |

<a id="/declarations/entity/456e726f6c6c6d656e74"></a>

### `Enrollment`

**Identity:** `StudentId`, `CourseId`

| Field | Type |
|-------|------|
| `StudentId` | `Uuid` |
| `CourseId` | `Uuid` |
| `Grade` | `Option<String>` |

## Verification work

- `Examples.AdvancedPatterns.AttachmentSize` arguments · routine check · reached the input budget. Distinct inputs 18 of 18, checked 18, excluded 0, lost 0. Evaluator calls 18. Evaluator only. Sources Example 1, Boundary 6, Draw 16. Independent draws 1. Generator 5, seed withheld.
- `Examples.AdvancedPatterns.DiscountTier` arguments · routine check · reached the input budget. Distinct inputs 18 of 18, checked 18, excluded 0, lost 0. Evaluator calls 18. Evaluator only. Sources Example 3, Boundary 11, Draw 10. Independent draws 1. Generator 5, seed withheld.
- `Examples.AdvancedPatterns.CreateAuditStamp` arguments · routine check · reached the input budget. Distinct inputs 18 of 18, checked 18, excluded 0, lost 0. Evaluator calls 18. Evaluator only. Sources Example 1, Boundary 15, Draw 2. Independent draws 1. Generator 5, seed withheld.
- `Examples.AdvancedPatterns.FirstPage` arguments · routine check · reached the input budget. Distinct inputs 18 of 18, checked 18, excluded 0, lost 0. Evaluator calls 18. Evaluator only. Sources Example 1, Boundary 16, Draw 6. Independent draws 1. Generator 5, seed withheld.
- Exploration · questions 4, failures 0, unresolved 4.
- Inputs from the budget 72. Evaluator calls 72, emitted calls 0, reused observations 0.
- Engine agreements 0, shared defects 0, disagreements 0. Lost inputs 0.

Exploration does not prove a claim. Counts exclude fresh confirmation, reduction and draft comparisons. One input can have several sources.

<a id="/evidence"></a>

## Module evidence

**Evidence:** 5 outcomes · 5 by rows · CC 8

**Mutation:** 4 changes · 4 caught by examples

## Trust

No trust entries.

