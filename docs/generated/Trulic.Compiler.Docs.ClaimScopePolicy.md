# Module: Trulic.Compiler.Docs.ClaimScopePolicy

[Source file](../../src/Trulic.Compiler/Docs/ClaimScopePolicy.trulic)

_Project: `src/Trulic.Compiler`_

## Rationale

> A page states the evidence the recorded claim result supports.
> The bindings and where condition state the scope beside the result.
> The HTML page gives each recorded result one badge class, so a sampled
> claim never takes the colour of a proven one.

## Scenarios

- Recorded evidence · `Describe` · verified
- One class for each claim result and module badge · `BadgeClass` · verified
- Other bracketed text is not a badge · `BadgeClass` · verified

**Evidence in this build** · source `de2b5908e2fc`

- **Build:** passed
- **Examples:** 22 passed ([Describe](Trulic.Compiler.Docs.ClaimScopePolicy.md#/declarations/function/4465736372696265) 10, [BadgeClass](Trulic.Compiler.Docs.ClaimScopePolicy.md#/declarations/function/4261646765436c617373) 12)
- **Claims about all inputs:** none
- **Outcomes:** 16 of 16 with passing evidence (16 by examples: [Describe](Trulic.Compiler.Docs.ClaimScopePolicy.md#/declarations/function/4465736372696265) 5, [BadgeClass](Trulic.Compiler.Docs.ClaimScopePolicy.md#/declarations/function/4261646765436c617373) 11)
- **Would we notice a change?** no changes tested
- **Assumptions and limits:** none listed in the trust report

## Private

Only this module uses these declarations: another module cannot import them, and the host cannot call or name them.

<a id="/declarations/function/4465736372696265"></a>

### `private pure Describe`(result: `String`): `String`

**Rule:** cases of `result`

| case | result | shown by |
|---|---|---|
| `"verified"` | `"listed examples checked"` | ["Recorded evidence", row 1](Trulic.Compiler.Docs.ClaimScopePolicy.md#/functions/Describe/verify/1/row/1) |
| `"proven"` | `"proved for every input in the stated scope; value comparisons assume applicable preconditions"` | ["Recorded evidence", row 2](Trulic.Compiler.Docs.ClaimScopePolicy.md#/functions/Describe/verify/1/row/2) |
| `"refused"` | `"Trulic could not decide the claim. This check gives no result for the business rule."` | ["Recorded evidence", row 6](Trulic.Compiler.Docs.ClaimScopePolicy.md#/functions/Describe/verify/1/row/6) |
| `"sampled"` | `"each assertion held on at least this many samples"` | ["Recorded evidence", row 3](Trulic.Compiler.Docs.ClaimScopePolicy.md#/functions/Describe/verify/1/row/3) |
| `_` | `""` | ["Recorded evidence", row 10](Trulic.Compiler.Docs.ClaimScopePolicy.md#/functions/Describe/verify/1/row/10), ["Recorded evidence", row 4](Trulic.Compiler.Docs.ClaimScopePolicy.md#/functions/Describe/verify/1/row/4), ["Recorded evidence", row 5](Trulic.Compiler.Docs.ClaimScopePolicy.md#/functions/Describe/verify/1/row/5), ["Recorded evidence", row 7](Trulic.Compiler.Docs.ClaimScopePolicy.md#/functions/Describe/verify/1/row/7), ["Recorded evidence", row 8](Trulic.Compiler.Docs.ClaimScopePolicy.md#/functions/Describe/verify/1/row/8), ["Recorded evidence", row 9](Trulic.Compiler.Docs.ClaimScopePolicy.md#/functions/Describe/verify/1/row/9) |

**Verified behaviors:**

- **Recorded evidence** _[verified]_ — listed examples checked
  - <a id="/functions/Describe/verify/1/row/1"></a>`"verified"` == "listed examples checked" _[verified]_ — returned `"listed examples checked"`
  - <a id="/functions/Describe/verify/1/row/2"></a>`"proven"` == "proved for every input in the stated scope; value comparisons assume applicable preconditions" _[verified]_ — returned `"proved for every input in the stated scope; value comparisons assume applicable preconditions"`
  - <a id="/functions/Describe/verify/1/row/3"></a>`"sampled"` == "each assertion held on at least this many samples" _[verified]_ — returned `"each assertion held on at least this many samples"`
  - <a id="/functions/Describe/verify/1/row/4"></a>`"not run"` == "" _[verified]_ — returned `""`
  - <a id="/functions/Describe/verify/1/row/5"></a>`"no result"` == "" _[verified]_ — returned `""`
  - <a id="/functions/Describe/verify/1/row/6"></a>`"refused"` == "Trulic could not decide the claim. This check gives no result for the business rule." _[verified]_ — returned `"Trulic could not decide the claim. This check gives no result for the business rule."`
  - <a id="/functions/Describe/verify/1/row/7"></a>`"unverified"` == "" _[verified]_ — returned `""`
  - <a id="/functions/Describe/verify/1/row/8"></a>`"failed"` == "" _[verified]_ — returned `""`
  - <a id="/functions/Describe/verify/1/row/9"></a>`"skipped: rows failed"` == "" _[verified]_ — returned `""`
  - <a id="/functions/Describe/verify/1/row/10"></a>`"unknown"` == "" _[verified]_ — returned `""`

**Evidence:** 5 outcomes · 5 by rows · CC 5

**Mutation:** No changes tested

<a id="/declarations/function/4261646765436c617373"></a>

### `private pure BadgeClass`(result: `String`): `String`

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
  - <a id="/functions/BadgeClass/verify/1/row/1"></a>`"verified"` == "verified" _[verified]_ — returned `"verified"`
  - <a id="/functions/BadgeClass/verify/1/row/2"></a>`"proven"` == "proven" _[verified]_ — returned `"proven"`
  - <a id="/functions/BadgeClass/verify/1/row/3"></a>`"sampled"` == "sampled" _[verified]_ — returned `"sampled"`
  - <a id="/functions/BadgeClass/verify/1/row/4"></a>`"refused"` == "refused" _[verified]_ — returned `"refused"`
  - <a id="/functions/BadgeClass/verify/1/row/5"></a>`"unverified"` == "unverified" _[verified]_ — returned `"unverified"`
  - <a id="/functions/BadgeClass/verify/1/row/6"></a>`"failed"` == "failed" _[verified]_ — returned `"failed"`
  - <a id="/functions/BadgeClass/verify/1/row/7"></a>`"not run"` == "not-run" _[verified]_ — returned `"not-run"`
  - <a id="/functions/BadgeClass/verify/1/row/8"></a>`"no result"` == "no-result" _[verified]_ — returned `"no-result"`
  - <a id="/functions/BadgeClass/verify/1/row/9"></a>`"skipped: rows failed"` == "skipped" _[verified]_ — returned `"skipped"`
  - <a id="/functions/BadgeClass/verify/1/row/10"></a>`"no claims"` == "no-claims" _[verified]_ — returned `"no-claims"`
- **Other bracketed text is not a badge** _[verified]_ — listed examples checked
  - <a id="/functions/BadgeClass/verify/2/row/1"></a>`"sic"` == "" _[verified]_ — returned `""`
  - <a id="/functions/BadgeClass/verify/2/row/2"></a>`""` == "" _[verified]_ — returned `""`

**Evidence:** 11 outcomes · 11 by rows · CC 11

**Mutation:** No changes tested

## Verification work

- `Trulic.Compiler.Docs.ClaimScopePolicy.Describe` arguments · routine check · reached the input budget. Distinct inputs 15 of 15, checked 15, excluded 0, lost 0. Evaluator calls 15. Evaluator only. Sources Example 10, Boundary 4, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Compiler.Docs.ClaimScopePolicy.BadgeClass` arguments · routine check · reached the input budget. Distinct inputs 15 of 15, checked 15, excluded 0, lost 0. Evaluator calls 15. Evaluator only. Sources Example 12, Boundary 6, Draw 1. Independent draws 1. Generator 5, seed 42.
- Exploration · questions 2, failures 0, unresolved 2.
- Inputs from the budget 30. Evaluator calls 30, emitted calls 0, reused observations 0.
- Engine agreements 0, shared defects 0, disagreements 0. Lost inputs 0.

Exploration does not prove a claim. Counts exclude fresh confirmation, reduction and draft comparisons. One input can have several sources.

<a id="/evidence"></a>

## Module evidence

**Evidence:** 16 outcomes · 16 by rows · CC 16

**Mutation:** No changes tested

## Trust

No trust entries.

