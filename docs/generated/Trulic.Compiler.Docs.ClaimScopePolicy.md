# Module: Trulic.Compiler.Docs.ClaimScopePolicy

## Rationale

> A page states the evidence the recorded claim result supports.
> The bindings and where condition state the scope beside the result.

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

## Module evidence

**Evidence:** 4 outcomes · 4 by rows · CC 4

**Mutation:** no variants

## Trust

No trust entries.

