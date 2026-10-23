# Module: Examples.AdvancedPatterns

## Rationale

> This file keeps common advanced patterns in one place: contextual
> capabilities, generic envelopes, and small binary payload handling.

## Types

### `UserId`

**Base type:** `String`

**Constraints:**

- `value.length > 0` rejects `InvalidUserId("User ID cannot be empty")`

**Verified construction:**

- **not empty** _[verified]_
  - `""` rejects InvalidUserId — inferred: `InvalidUserId: ValidationError`
  - `"u"` == "u"

## Shapes

### `Page<T>`

| Field | Type | Tags | Description |
|-------|------|------|-------------|
| `Items` | `List<T>` | — | — |
| `PageNumber` | `Integer` | — | — |
| `PageSize` | `Integer` | — | — |
| `TotalCount` | `Integer` | — | — |

### `ApiResult<T>`

| Field | Type | Tags | Description |
|-------|------|------|-------------|
| `Data` | `Option<T>` | — | — |
| `Message` | `String` | — | — |

### `Attachment`

| Field | Type | Tags | Description |
|-------|------|------|-------------|
| `Name` | `String` | — | — |
| `Content` | `Bytes` | — | — |

**Example `Tiny`**

```trulic
Name: "hello.bin"
Content: [0x48, 0x69]  // Bytes
```

## Entities

### `Product`

**Identity:** `ProductId`

| Field | Type | Tags | Description |
|-------|------|------|-------------|
| `ProductId` | `Uuid` | — | — |
| `Name` | `String` | — | — |

**Example `Widget`**

```trulic
ProductId: "11111111-1111-1111-1111-111111111111"
Name: "Widget"
```

### `Customer`

**Identity:** `Email`

| Field | Type | Tags | Description |
|-------|------|------|-------------|
| `Email` | `Email` | — | — |
| `Name` | `String` | — | — |

### `Enrollment`

**Identity:** `StudentId`, `CourseId`

| Field | Type | Tags | Description |
|-------|------|------|-------------|
| `StudentId` | `Uuid` | — | — |
| `CourseId` | `Uuid` | — | — |
| `Grade` | `Option<String>` | — | — |

## Functions

### `pure AttachmentSize(a: Attachment): Integer`

**Obligations:** Happy paths 1/1

**Verified behaviors:**

- **Attachment size** _[verified]_
  - `Attachment.Tiny` == 2

### `pure DiscountTier(amount: Money): String`

**Obligations:** Happy paths 1/1

**Verified behaviors:**

- **Discount tiers** _[verified]_
  - `1000.00` == "platinum"
  - `100.00` == "gold"
  - `0.00` == "standard"

### `contextual CreateAuditStamp(userId: UserId): String`

**Obligations:** Happy paths 1/1

**Uses capabilities:** `Moment`, `CauseId`

**Verified behaviors:**

- **Audit stamp** _[verified]_
  - `("user-1", moment: "2026-02-01T10:00:00Z", causeId: "10000000-0000-0000-0000-000000000001")` == "user-1"

### `pure FirstPage(products: List<Product>): Page<Product>`

**Obligations:** Happy paths 1/1

**Verified behaviors:**

- **First page envelope** _[verified]_
  - `[Product.Widget]` is { PageNumber: 1, PageSize: 50, TotalCount: 1 }

## Trust

No trust entries.

