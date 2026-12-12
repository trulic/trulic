# Module: Trulic.Compiler.Docs.ClaimScopePolicy

_Project: `src/Trulic.Compiler`_

## Rationale

> A page states the evidence the recorded claim result supports.
> The bindings and where condition state the scope beside the result.
> The HTML page gives each recorded result one badge class, so a sampled
> claim never takes the colour of a proven one.

**Claims:** verified

## Functions

<a id="/declarations/function/4465736372696265"></a>

### `pure Describe`(result: `String`): `String`

**Rule:** cases of `result`

| case | result | shown by |
|---|---|---|
| `"verified"` | `"listed examples checked"` | ["Recorded evidence", row 1](Trulic.Compiler.Docs.ClaimScopePolicy.md#/functions/Describe/verify/1/row/1) |
| `"proven"` | `"proved for every input in the stated scope; value comparisons assume applicable preconditions"` | ["Recorded evidence", row 2](Trulic.Compiler.Docs.ClaimScopePolicy.md#/functions/Describe/verify/1/row/2) |
| `"sampled"` | `"random samples checked; not a proof"` | ["Recorded evidence", row 3](Trulic.Compiler.Docs.ClaimScopePolicy.md#/functions/Describe/verify/1/row/3) |
| `_` | `""` | ["Recorded evidence", row 10](Trulic.Compiler.Docs.ClaimScopePolicy.md#/functions/Describe/verify/1/row/10), ["Recorded evidence", row 4](Trulic.Compiler.Docs.ClaimScopePolicy.md#/functions/Describe/verify/1/row/4), ["Recorded evidence", row 5](Trulic.Compiler.Docs.ClaimScopePolicy.md#/functions/Describe/verify/1/row/5), ["Recorded evidence", row 6](Trulic.Compiler.Docs.ClaimScopePolicy.md#/functions/Describe/verify/1/row/6), ["Recorded evidence", row 7](Trulic.Compiler.Docs.ClaimScopePolicy.md#/functions/Describe/verify/1/row/7), ["Recorded evidence", row 8](Trulic.Compiler.Docs.ClaimScopePolicy.md#/functions/Describe/verify/1/row/8), ["Recorded evidence", row 9](Trulic.Compiler.Docs.ClaimScopePolicy.md#/functions/Describe/verify/1/row/9) |

**Verified behaviors:**

- **Recorded evidence** _[verified]_ — listed examples checked
  - <a id="/functions/Describe/verify/1/row/1"></a>`"verified"` == "listed examples checked"
  - <a id="/functions/Describe/verify/1/row/2"></a>`"proven"` == "proved for every input in the stated scope; value comparisons assume applicable preconditions"
  - <a id="/functions/Describe/verify/1/row/3"></a>`"sampled"` == "random samples checked; not a proof"
  - <a id="/functions/Describe/verify/1/row/4"></a>`"not run"` == ""
  - <a id="/functions/Describe/verify/1/row/5"></a>`"no result"` == ""
  - <a id="/functions/Describe/verify/1/row/6"></a>`"refused"` == ""
  - <a id="/functions/Describe/verify/1/row/7"></a>`"unverified"` == ""
  - <a id="/functions/Describe/verify/1/row/8"></a>`"failed"` == ""
  - <a id="/functions/Describe/verify/1/row/9"></a>`"skipped: rows failed"` == ""
  - <a id="/functions/Describe/verify/1/row/10"></a>`"unknown"` == ""

**Evidence:** 4 outcomes · 4 by rows · CC 4

**Mutation:** no variants

<a id="/declarations/function/4261646765436c617373"></a>

### `pure BadgeClass`(result: `String`): `String`

**Rule:** cases of `result`

| case | result | shown by |
|---|---|---|
| `"verified"` | `"verified"` | ["One class for each claim result and module badge", row 1](Trulic.Compiler.Docs.ClaimScopePolicy.md#/functions/BadgeClass/verify/1/row/1) |
| `"proven"` | `"proven"` | ["One class for each claim result and module badge", row 2](Trulic.Compiler.Docs.ClaimScopePolicy.md#/functions/BadgeClass/verify/1/row/2) |
| `"sampled"` | `"sampled"` | ["One class for each claim result and module badge", row 3](Trulic.Compiler.Docs.ClaimScopePolicy.md#/functions/BadgeClass/verify/1/row/3) |
| `"refused"` | `"refused"` | ["One class for each claim result and module badge", row 4](Trulic.Compiler.Docs.ClaimScopePolicy.md#/functions/BadgeClass/verify/1/row/4) |
| `"unverified"` | `"unverified"` | ["One class for each claim result and module badge", row 5](Trulic.Compiler.Docs.ClaimScopePolicy.md#/functions/BadgeClass/verify/1/row/5) |
| `"failed"` | `"failed"` | ["One class for each claim result and module badge", row 6](Trulic.Compiler.Docs.ClaimScopePolicy.md#/functions/BadgeClass/verify/1/row/6) |
| `"not run"` | `"not-run"` | ["One class for each claim result and module badge", row 7](Trulic.Compiler.Docs.ClaimScopePolicy.md#/functions/BadgeClass/verify/1/row/7) |
| `"no result"` | `"no-result"` | ["One class for each claim result and module badge", row 8](Trulic.Compiler.Docs.ClaimScopePolicy.md#/functions/BadgeClass/verify/1/row/8) |
| `"skipped: rows failed"` | `"skipped"` | ["One class for each claim result and module badge", row 9](Trulic.Compiler.Docs.ClaimScopePolicy.md#/functions/BadgeClass/verify/1/row/9) |
| `"no claims"` | `"no-claims"` | ["One class for each claim result and module badge", row 10](Trulic.Compiler.Docs.ClaimScopePolicy.md#/functions/BadgeClass/verify/1/row/10) |
| `_` | `""` | ["Other bracketed text is not a badge", row 1](Trulic.Compiler.Docs.ClaimScopePolicy.md#/functions/BadgeClass/verify/2/row/1), ["Other bracketed text is not a badge", row 2](Trulic.Compiler.Docs.ClaimScopePolicy.md#/functions/BadgeClass/verify/2/row/2) |

**Verified behaviors:**

- **One class for each claim result and module badge** _[verified]_ — listed examples checked
  - <a id="/functions/BadgeClass/verify/1/row/1"></a>`"verified"` == "verified"
  - <a id="/functions/BadgeClass/verify/1/row/2"></a>`"proven"` == "proven"
  - <a id="/functions/BadgeClass/verify/1/row/3"></a>`"sampled"` == "sampled"
  - <a id="/functions/BadgeClass/verify/1/row/4"></a>`"refused"` == "refused"
  - <a id="/functions/BadgeClass/verify/1/row/5"></a>`"unverified"` == "unverified"
  - <a id="/functions/BadgeClass/verify/1/row/6"></a>`"failed"` == "failed"
  - <a id="/functions/BadgeClass/verify/1/row/7"></a>`"not run"` == "not-run"
  - <a id="/functions/BadgeClass/verify/1/row/8"></a>`"no result"` == "no-result"
  - <a id="/functions/BadgeClass/verify/1/row/9"></a>`"skipped: rows failed"` == "skipped"
  - <a id="/functions/BadgeClass/verify/1/row/10"></a>`"no claims"` == "no-claims"
- **Other bracketed text is not a badge** _[verified]_ — listed examples checked
  - <a id="/functions/BadgeClass/verify/2/row/1"></a>`"sic"` == ""
  - <a id="/functions/BadgeClass/verify/2/row/2"></a>`""` == ""

**Evidence:** 11 outcomes · 11 by rows · CC 11

**Mutation:** no variants

## Module evidence

**Evidence:** 15 outcomes · 15 by rows · CC 15

**Mutation:** no variants

## Trust

No trust entries.

