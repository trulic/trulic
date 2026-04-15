# Module: Examples.AdvancedPatterns

## Rationale

> This file keeps common advanced patterns in one place : contextual capabilities , generic envelopes , and small binary payload handling .

## Types

### `UserId`

**Base type:** `String`

**Checks:** 1

## Shapes

### `Page`

| Field | Type | Tags | Description |
|-------|------|------|-------------|
| `Items` | `List<T>` | — | — |
| `PageNumber` | `Integer` | — | — |
| `PageSize` | `Integer` | — | — |
| `TotalCount` | `Integer` | — | — |

### `ApiResult`

| Field | Type | Tags | Description |
|-------|------|------|-------------|
| `Data` | `Option<T>` | — | — |
| `Message` | `String` | — | — |

### `Attachment`

| Field | Type | Tags | Description |
|-------|------|------|-------------|
| `Name` | `String` | — | — |
| `Content` | `Bytes` | — | — |

**Examples:** `Tiny`

## Entities

### `Product`

**Identity:** `ProductId`

| Field | Type | Tags | Description |
|-------|------|------|-------------|
| `ProductId` | `Uuid` | — | — |
| `Name` | `String` | — | — |

**Examples:** `Widget`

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

**Verified behaviors:**

- Attachment size (1 assertion)

### `contextual CreateAuditStamp(userId: UserId): String`

**Verified behaviors:**

- Audit stamp (1 assertion)

### `pure FirstPage(products: List<Product>): Page<Product>`

**Verified behaviors:**

- First page envelope (1 assertion)

