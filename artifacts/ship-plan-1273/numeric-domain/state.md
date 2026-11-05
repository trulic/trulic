# Numeric-domain foundation for #1285

Pinned base: `013ceae5171cb6b94436da628ec575e9da634c0d`. Branch: `t3/narrow-numeric-kind-domain`. Prepared checkout verified clean, then fast-forwarded before edits. Remote main had advanced; the explicit requested pin governs this build.

Implementation-only, decide yourself. No other checkout, agent, push, PR, message, issue, bot request, merge or watch. Independent parent review follows this build. New-item review rounds: 0. Correction allowance: unused. Historical ledgers unchanged. Usage unavailable.

Requirements:
- R1: restrict NumericResult and SumResult operands to Integer and Decimal.
- R2: migrate every direct caller, adapter and bootstrap output; preserve numeric semantics.
- R3: demonstrate red, assert full mappings and counts, audit the cause and run affected native Windows checks.
- R4: preserve acceptance migration evidence and hand off the remaining integration.

Decision: add NumericKind with Integer and Decimal. Existing NumericWidth contains NotNumeric and cannot enforce this domain. Keep WidthOf as the name-classification owner; a thin C# switch translates its vocabulary. Reusing NumericWidth would retain an invalid operand state. A separate Trulic classifier would add a project-wide branch site; it is unnecessary. No ADR is contradicted (ADR-0007, ADR-0038). No language syntax or AST changes.

Scope: ScalarArithmeticPolicy.trulic, ExpressionTypes numeric adapter, generated NumericKind and ScalarArithmetic functions/manifest, focused tests. Primary #1277 builder owns transitions, proof reachability, schema/docs figures and shared branch IDs. The ScalarArithmetic branch-site sequence is unchanged, and no other generated module differs.

Sources read: AGENTS.md; compiler/binder/dogfood and testing guides; domain guide, CONTEXT.md, ADR-0007/0018/0038; ship-plan contract, scope, smallest fix, Build, Review and validation/review references. Issue #1285 body and empty comments via gh api. gh issue view fails on deprecated projectCards. Parent state at C:/Dev/trulic/artifacts/ship-plan-1273/state.md and recovered t3-13ce0e39/artifacts/ship-plan-1273/state-current.md; primary transition-followup/state.md. The parent state file is absent in this prepared checkout. Settled Q1–Q6 and the native-Windows-only contract remain intact.

Validation: see validation.md. Build phase complete. Independent review and integration remain pending. Root mutation-baseline.json and docs/generated remain unchanged by explicit scope. All 12 current Accepted entries remain; the historical 13-row migration set in #1285 is not rewritten.

Remaining #1285: integrate after #1277/#1280; measure the five numeric migration variants with the equivalence machinery; shared-defect equivalence, literal facts, String/shape handling and sampler; deterministic sampling decisions; verdict/count persistence and schema migration; remove Accepted only through that migration; diagnostics, sampled evidence and trust-report rendering, docs and complete migration tests. Regenerate root docs and baseline in serialized integration, preserving prior acceptance evidence. This foundation does not establish any solver verdict or complete #1285.
