# Module: Examples.Governance

_Project: `examples`_

**Imports:** [Examples.Shared](Examples.Shared.md)

## Rationale

> This file groups typed tags, governance metadata, and safe boundary
> transformations. It keeps a small set of representative patterns.

## Scenarios

- Extract domain returns the domain · `ExtractEmailDomain` · verified
- Redaction masks the email · `RedactEmail` · verified
- Name redaction returns a placeholder · `RedactName` · verified
- Sanitize profile · `SanitizeForPublic` · verified

**Evidence in this build** · source `561451ec5a8d`

- **Build:** passed
- **Examples:** 4 passed ([ExtractEmailDomain](Examples.Governance.md#/declarations/function/45787472616374456d61696c446f6d61696e) 1, [RedactEmail](Examples.Governance.md#/declarations/function/526564616374456d61696c) 1, [RedactName](Examples.Governance.md#/declarations/function/5265646163744e616d65) 1, [SanitizeForPublic](Examples.Governance.md#/declarations/function/53616e6974697a65466f725075626c6963) 1)
- **Claims about all inputs:** none
- **Outcomes:** no branch outcomes to cover
- **Would we notice a change?** no changes tested
- **Assumptions and limits:** none listed in the trust report

## Functions

<a id="/declarations/function/45787472616374456d61696c446f6d61696e"></a>

### `pure ExtractEmailDomain`(email: @PII [Email](Examples.Shared.md#/declarations/alias/456d61696c)): `Option<String>`

**Rule:** `[redacted]`

**Verified behaviors:**

- **Extract domain returns the domain** _[verified]_ — listed examples checked
  - `[redacted]` == [redacted] _[verified]_ — returned a value

**Evidence:** no branch outcomes to cover · CC 1

**Mutation:** No changes tested

<a id="/declarations/function/526564616374456d61696c"></a>

### `pure RedactEmail`(\_email: @PII [Email](Examples.Shared.md#/declarations/alias/456d61696c)): @Public `String`

**Fulfills:** [PRIV-14](https://example.com/privacy/14)

**Rule:** `"***"`

**Called by Trulic functions:** [Examples.Governance.SanitizeForPublic](Examples.Governance.md#/declarations/function/53616e6974697a65466f725075626c6963)

**Verified behaviors:**

- **Redaction masks the email** _[verified]_ — listed examples checked — fulfills [PRIV-14](https://example.com/privacy/14)
  - `[redacted]` == "\*\*\*" _[verified]_ — returned a value

**Evidence:** no branch outcomes to cover · CC 1

**Mutation:** No changes tested

<a id="/declarations/function/5265646163744e616d65"></a>

### `pure RedactName`(\_name: @PII `String`): @Public `String`

**Rule:** `"Member"`

**Called by Trulic functions:** [Examples.Governance.SanitizeForPublic](Examples.Governance.md#/declarations/function/53616e6974697a65466f725075626c6963)

**Verified behaviors:**

- **Name redaction returns a placeholder** _[verified]_ — listed examples checked
  - `[redacted]` == "Member" _[verified]_ — returned a value

**Evidence:** no branch outcomes to cover · CC 1

**Mutation:** No changes tested

<a id="/declarations/function/53616e6974697a65466f725075626c6963"></a>

### `pure SanitizeForPublic`(user: [User](Examples.Governance.md#/declarations/shape/55736572)): [PublicProfile](Examples.Governance.md#/declarations/shape/5075626c696350726f66696c65)

**Fulfills:** [PRIV-12](https://example.com/privacy/12)

**Rule:** `[redacted]`

**Calls:** [Examples.Governance.RedactEmail](Examples.Governance.md#/declarations/function/526564616374456d61696c), [Examples.Governance.RedactName](Examples.Governance.md#/declarations/function/5265646163744e616d65)

**Verified behaviors:**

- **Sanitize profile** _[verified]_ — listed examples checked
  - `User.Standard` is { DisplayName: "Member", EmailDomain: "\*\*\*" } _[verified]_ — returned a value
    - checks `result.DisplayName`, `result.EmailDomain`

**Evidence:** no branch outcomes to cover · CC 1

**Mutation:** No changes tested

## Tags

| Tag | Propagates | Declares `redacts` | Blocks | Parameters |
|-----|:---------:|:----------------:|--------|------------|
| `@PII` | yes | yes | `@Public` | — |
| `@Secret` | yes | yes | — | — |
| `@Public` | no | no | — | — |
| `@DataOwner` | no | no | — | `Team: String`, `Contact: String` |

## Errors

<a id="/declarations/error/53656375726974794572726f72"></a>

### `SecurityError`

- **`InvalidOperation`(Message: `String`)**

## Shapes

<a id="/declarations/shape/55736572"></a>

### `User`

**Tags:** `@DataOwner(Team: "Compliance", Contact: "dpo@example.com")`

| Field | Type | Tags |
|-------|------|------|
| `Id` | `Uuid` | — |
| `Email` | [Email](Examples.Shared.md#/declarations/alias/456d61696c) | `@PII` |
| `FullName` | `String` | `@PII` |
| `PasswordHash` | `String` | `@Secret` |

**Example `Standard`**

```trulic
Id: "11111111-1111-1111-1111-111111111111"
Email: [redacted]
FullName: [redacted]
PasswordHash: [redacted]
```

<a id="/declarations/shape/5075626c696350726f66696c65"></a>

### `PublicProfile`

| Field | Type | Tags |
|-------|------|------|
| `Id` | `Uuid` | — |
| `DisplayName` | `String` | `@Public` |
| `EmailDomain` | `String` | `@Public` |

## Verification work

- `Examples.Governance.ExtractEmailDomain` arguments · routine check · reached the input budget. Distinct inputs 17 of 17, checked 17, excluded 0, lost 0. Input details withheld. Evaluator calls 17. Evaluator only. Sources Example 1, Boundary 11, Draw 10. Independent draws 1. Generator 5, seed withheld.
- `Examples.Governance.RedactEmail` arguments · routine check · reached the input budget. Distinct inputs 17 of 17, checked 17, excluded 0, lost 0. Input details withheld. Evaluator calls 17. Evaluator only. Sources Example 1, Boundary 11, Draw 10. Independent draws 1. Generator 5, seed withheld.
- `Examples.Governance.RedactName` arguments · routine check · reached the input budget. Distinct inputs 17 of 17, checked 17, excluded 0, lost 0. Input details withheld. Evaluator calls 17. Evaluator only. Sources Example 1, Boundary 3, Draw 16. Independent draws 1. Generator 5, seed withheld.
- `Examples.Governance.SanitizeForPublic` arguments · routine check · reached the input budget. Distinct inputs 17 of 17, checked 17, excluded 0, lost 0. Input details withheld. Evaluator calls 17. Evaluator only. Sources Example 1, Boundary 16, Draw 1. Independent draws 1. Generator 5, seed withheld.
- Exploration · questions 4, failures 0, unresolved 4.
- Inputs from the budget 68. Evaluator calls 68, emitted calls 0, reused observations 0.
- Engine agreements 0, shared defects 0, disagreements 0. Lost inputs 0.

Exploration does not prove a claim. Counts exclude fresh confirmation, reduction and draft comparisons. One input can have several sources.

<a id="/evidence"></a>

## Module evidence

**Evidence:** no branch outcomes to cover · CC 4

**Mutation:** No changes tested

## Trust

No trust entries.

