# Module: Examples.Governance

## Rationale

> This file groups typed tags, governance metadata, and safe boundary
> transformations. It keeps a small set of representative patterns.

**Claims:** verified

## Functions

### `pure ExtractEmailDomain(email: @PII Email): String`

**Rule:** `email.split("@")[1]`

**Verified behaviors:**

- **Extract domain keeps PII tag** _[verified]_
  - `"alice@example.com"` is "example.com" tagged [@PII]

**Evidence:** no decision · CC 1

**Mutation:** no variants

### `pure RedactEmail(email: @PII Email): @Public String`

**Fulfills:** [PRIV-14](https://example.com/privacy/14)

**Rule:** `"***"`

**Verified behaviors:**

- **Redaction declassifies** _[verified]_ — fulfills [PRIV-14](https://example.com/privacy/14)
  - `"alice@example.com"` is "***" not tagged [@PII]

**Evidence:** no decision · CC 1

**Mutation:** no variants

### `pure RedactName(name: @PII String): @Public String`

**Rule:** `"Member"`

**Verified behaviors:**

- **Name redaction declassifies** _[verified]_
  - `"Alice Smith"` is "Member" not tagged [@PII]

**Evidence:** no decision · CC 1

**Mutation:** no variants

### `pure SanitizeForPublic(user: User): PublicProfile`

**Fulfills:** [PRIV-12](https://example.com/privacy/12)

**Rule:**

```trulic
PublicProfile {
    Id: user.Id,
    DisplayName: RedactName(user.FullName),
    EmailDomain: RedactEmail(user.Email),
}
```

**Verified behaviors:**

- **Sanitize profile** _[verified]_
  - `User.Standard` is { DisplayName: "Member", EmailDomain: "***" }

**Evidence:** no decision · CC 1

**Mutation:** no variants

## Tags

| Tag | Propagates | Blocks | Parameters |
|-----|:---------:|--------|------------|
| `@PII` | yes | — | — |
| `@Secret` | yes | Logging | — |
| `@Public` | no | — | — |
| `@DataOwner` | no | — | `Team: String`, `Contact: String` |

## Errors

### `SecurityError`

- **`InvalidOperation`(Message: String)**

## Shapes

### `User`

**Tags:** `@DataOwner(Team: "Compliance", Contact: "dpo@example.com")`

| Field | Type | Tags |
|-------|------|------|
| `Id` | `Uuid` | — |
| `Email` | `Email` | `@PII` |
| `FullName` | `String` | `@PII` |
| `PasswordHash` | `String` | `@Secret` |

**Example `Standard`**

```trulic
Id: "11111111-1111-1111-1111-111111111111"
Email: "alice@example.com"
FullName: "Alice Smith"
PasswordHash: [redacted]
```

### `PublicProfile`

| Field | Type | Tags |
|-------|------|------|
| `Id` | `Uuid` | — |
| `DisplayName` | `String` | `@Public` |
| `EmailDomain` | `String` | `@Public` |

## Module evidence

**Evidence:** no decision · CC 4

**Mutation:** no variants

## Trust

No trust entries.

