# Module: Examples.AdvancedPatterns

## Rationale

> This file keeps common advanced patterns in one place: contextual
> capabilities, generic envelopes, and small binary payload handling.

**Claims:** verified

## Functions

### `pure AttachmentSize(a: Attachment): Integer`

**Rule:** `a.Content.Length`

**Verified behaviors:**

- **Attachment size** _[verified]_
  - `Attachment.Tiny` == 2

**Evidence:** no decision · CC 1

**Mutation:** no variants

### `pure DiscountTier(amount: Money): String`

**Rule:** cases of `amount`

| case | result | shown by |
|---|---|---|
| `>= 1000.00` | `"platinum"` | ["Discount tiers", row 1](Examples.AdvancedPatterns.md#/functions/DiscountTier/verify/1/row/1) |
| `>= 100.00` | `"gold"` | ["Discount tiers", row 2](Examples.AdvancedPatterns.md#/functions/DiscountTier/verify/1/row/2) |
| `_` | `"standard"` | ["Discount tiers", row 3](Examples.AdvancedPatterns.md#/functions/DiscountTier/verify/1/row/3) |

**Verified behaviors:**

- **Discount tiers** _[verified]_
  - <a id="/functions/DiscountTier/verify/1/row/1"></a>`1000.00` == "platinum"
  - <a id="/functions/DiscountTier/verify/1/row/2"></a>`100.00` == "gold"
  - <a id="/functions/DiscountTier/verify/1/row/3"></a>`0.00` == "standard"

**Evidence:** 3 outcomes · 3 by rows · CC 3

**Mutation:** no variants

### `contextual CreateAuditStamp(userId: UserId): String`

**Uses capabilities:** `Moment`, `CauseId`

**Rule:** `userId`

**Verified behaviors:**

- **Audit stamp** _[verified]_
  - `("user-1", Moment: "2026-02-01T10:00:00Z", CauseId: "10000000-0000-0000-0000-000000000001")` == "user-1"

**Evidence:** no decision · CC 1

**Mutation:** no variants

### `pure FirstPage(products: List<Product>): Page<Product>`

**Rule:**

```trulic
Page<Product> {
    Items: products,
    PageNumber: 1,
    PageSize: 50,
    TotalCount: products.Length,
}
```

**Verified behaviors:**

- **First page envelope** _[verified]_
  - `[Product.Widget]` is { PageNumber: 1, PageSize: 50, TotalCount: 1 }

**Evidence:** no decision · CC 1

**Mutation:** no variants

## Types

### `UserId`

**Base type:** `String`

**Constraints:**

- `value.Length > 0` rejects `InvalidUserId("User ID cannot be empty")`

**Verified construction:**

- **not empty** _[verified]_
  - `""` rejects InvalidUserId — inferred: `InvalidUserId: ValidationError`
  - `"u"` == "u"

**Evidence:**

- checks: 2 outcomes · 2 by rows · CC 2; mutation: 2 variants · 2 by rows

## Shapes

### `Page<T>`

| Field | Type |
|-------|------|
| `Items` | `List<T>` |
| `PageNumber` | `Integer` |
| `PageSize` | `Integer` |
| `TotalCount` | `Integer` |

### `ApiResult<T>`

| Field | Type |
|-------|------|
| `Data` | `Option<T>` |
| `Message` | `String` |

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

### `Customer`

**Identity:** `Email`

| Field | Type |
|-------|------|
| `Email` | `Email` |
| `Name` | `String` |

### `Enrollment`

**Identity:** `StudentId`, `CourseId`

| Field | Type |
|-------|------|
| `StudentId` | `Uuid` |
| `CourseId` | `Uuid` |
| `Grade` | `Option<String>` |

## Module evidence

**Evidence:** 5 outcomes · 5 by rows · CC 8

**Mutation:** 2 variants · 2 by rows

## Trust

No trust entries.

