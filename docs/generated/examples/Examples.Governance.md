# Module: Examples.Governance

## Rationale

> This file groups typed tags , governance metadata , and safe boundary transformations . It keeps a small set of representative patterns .

## Tags

| Tag | Propagates | Blocks |
|-----|:---------:|--------|
| `@PII` | yes | — |
| `@Secret` | yes | Logging |
| `@Public` | no | — |
| `@DataOwner` | no | — |

## Errors

### `SecurityError`

- **`InvalidOperation`(Message: String)**

## Shapes

### `User`

| Field | Type | Tags | Description |
|-------|------|------|-------------|
| `Id` | `Uuid` | — | — |
| `Email` | `Email` | `@PII` | — |
| `FullName` | `String` | `@PII` | — |
| `PasswordHash` | `String` | `@Secret` | — |

**Examples:** `Standard`

### `PublicProfile`

| Field | Type | Tags | Description |
|-------|------|------|-------------|
| `Id` | `Uuid` | — | — |
| `DisplayName` | `String` | `@Public` | — |
| `EmailDomain` | `String` | `@Public` | — |

## Functions

### `pure ExtractEmailDomain(email: Email): String`

**Verified behaviors:**

- Extract domain keeps PII tag (1 assertion)

### `pure SanitizeForPublic(user: User): PublicProfile`

**Verified behaviors:**

- Sanitize profile (1 assertion)

