# Complexity ceiling: independent review round 2

VERDICT: APPROVE — bounded code and C1–C3 repair only.

Reviewed head: `01df289f9c4a3acd8fe85eb978dd9e47cbf94fbf`.
Last reviewed head: `8f41bffe5423518b270104aeeba4d029482b37d0`.
Underlying base: `b3441358f76d127e98e079656777780375732621`.
Checkout: `C:/Users/ander/.t3/worktrees/trulic/t3-fa9c469c`; clean at entry.

Reviewed the last-reviewed-to-head delta, open findings, and affected consumers against the whole base context. Unchanged approved behavior is not re-reviewed. Read AGENTS.md, compiler/binder/parser/dogfood/diagnostic guidance, testing guidance, ship-plan review/validation procedures, round-one review/dispositions, grid evidence, source identities, validation and native reports. Only this report is written.

## Stable findings

- **C1 — resolved.** `TransitionOwners.cs:21–24` adds each local entry's fallback payload once outside the arrow sum. `LentFrom` excludes lender-owned payloads. Existing projected local clauses and callee boundaries remain intact. The eight fallback cases cross command/fact AST, plain/nested payload and one/two guarded arrows. They pin independent CC, exact warning count/message, coverage metadata, complete Cobertura XML and JSON CC agreement. The separate four decoration cases cross local/imported lenders and plain/nested clauses, with both overload identities and exact diagnostic attribution. Fact otherwise syntax remains inexpressible: the fact cases exercise the AST field with a constant condition, and do not establish parsed fact-fallback execution or fact-value binding. That limit is explicit in grid-evidence.md.
- **C2 — resolved.** `TrulicProjectConfigLoader.cs:633–674` validates the raw JSON number coefficient, fraction and signed exponent. It cancels trailing zeros before checking integrality and accumulates at most ten result digits with an Int32 overflow guard. It accepts integral decimal/exponent notation and large coefficients canceled by negative exponents without decimal rounding. Negative tokens, including negative zero, fail; zero fails after leading-zero removal. Non-number kinds fail before raw-token processing. JsonDocument owns number grammar, so invalid leading signs or malformed exponent forms cannot reach this helper as numbers. The exponent accumulator checks its bound before multiplication: its intermediate value remains bounded by roughly ten times the token length, safely within Int64. Huge positive/negative exponents cannot cancel within the coefficient's token length and fail. Work is linear in token length, not exponent magnitude. Existing configuration diagnostics and other sections retain their policy. Ten focused tokens include four demonstrated-red high-precision fractional cases and six controls; retained runtime/schema and severity cases cover ordinary boundaries.
- **C3 — resolved.** `ComplexityOwnerGridTests.cs` derives ten module declaration kinds from parser return types, separately inventories fourteen AST declaration records, and compares the complete node-bearing property census against 53 classified boundary properties. It refuses unfamiliar return shapes/types and properties rather than filtering them through the expected list. The measured owner enumerator does not define either population. Expected identity/kind/CC comes from authored source forms; expected locations come from source markers before parsing. Exact whole-owner comparisons and diagnostic counts cover 336 source cases and 984 valid threshold cells: 312 above, 336 equal, 336 below. The 24 maximum-zero exceptions and 32 omitted source cells are explicit: eight direct-field table cells and 24 fact otherwise cells. No coverage claim extends to alternate local-binding table constructions or parsed fact otherwise. Separate cases cover overloads, multiple fact entries, function/check collisions, imported/local decorations, updates and rejection roots. The omission controls remove an owner and replace a decision body with a linear body; both trigger the independent comparison with valid AST behavior, rather than a parser failure. These controls establish sensitivity to the stated omissions, not exhaustive mutation coverage of every boundary property.

No new C2x blocker, should or nit findings.

## Evidence checked

Inspection ran on native Windows 11. No broad tests or new production probes were needed after the supplied evidence and code inspection.

Decompressed and hashed all 37 manifest-listed native TRX archives. Every byte length and SHA256 matches native-archive-manifest.json. Every per-result outcome population agrees with native summary total/passed/failed counts; the recorded summary objects also match r1-native-counts.json. The fifteen historical reports present at the last-reviewed head match its Git content after CRLF/LF normalization. That historical comparison is not proof of pre-archive native byte identity: Git normalizes line endings. The archive hashes identify the preserved native byte streams.

Directly inspected these completed native reports, independently of their prose summaries:

| Selection | Passed / failed |
|---|---:|
| R1-G3 compiler | 575 / 0 |
| R1-G7 final boundary/grid | 345 / 0 |
| R1-C1f whole-output fallback | 8 / 0 |
| R1-W3 CLI | 8 / 0 |
| R1-W2 generator | 5 / 0 |
| R1-W1 LSP | 7 / 0 |
| R1-D2 staged documentation gates | 4 / 0 |

Counts overlap and are per invocation; they are not an aggregate distinct-test count. R1-B1/B2 logs show successful native Release compiler/verification builds with zero warnings/errors. Commands, captured process exits and staged-source applicability remain in validation.md; TRX alone does not establish a process exit or clean-head provenance.

The original source patch hash is `cdde4e90de3aeabd07a8853453e8299a85cd912d8f7d810bf5412e1cd2664dfa`. The repair patch hash is `c8c48d8d924288543b42e9f729d4b1b400cb37f580d052801e0309c450271b18`. Both match their identities. The repair patch is byte-equal to `git diff 8f41bffe..01df289f -- docs src vscode-extension`; this binds staged repair-source evidence to the reviewed committed source delta.

R1-C2 red has four exact value failures and six passing controls. R1-C1 retained-binary red has four nested count failures and four passing plain controls: expected/actual command 3/2 and 5/4; fact AST 4/3 and 6/5. The old binary's hash/timestamp identify it; it predates the exact review base. This supports omission sensitivity, not an exact clean-base differential. Earlier malformed parser/scope fixtures do not count as regressions. The broad verification run's one malformed fixture failure is preserved, followed by the corrected eight-case pass; it is not represented as a wholly passing broad rerun.

The original citation failure names runtime-generated invocation labels in TRX. Gzip routing preserves results without changing citation tests, exclusions or assertions. This is preservation of native evidence, not a test waiver. The staged documentation gate passes. No arbitrary-prose validation is inferred from citation gates. `git diff --check 8f41bffe..01df289f` passes.

## Boundaries and next action

Round 2 approves the scoped repair. Round 1 remains spent; the correction allowance remains unused. No underlying b344/#1280 behavior, transition reachability, SourceFileLocator, sampler or persistence/hash decision is reopened.

The parent must supply the approved immutable combined dependency head for `3fdb943d` and `f99216ba7ff6ed60c5f8953e53713adf4fafe26d`. Combined integration and its scoped review remain active. Final TRULIC3023 uniqueness/inventory reconciliation, root generated docs/mutation baseline regeneration, and the final integrated native Windows Release gate remain **PENDING**. Local code approval grants no PR readiness or umbrella completion. The umbrella remains active.

No production/test edit, commit, push, external message, subagent or watcher occurred. No monitoring is active. Usage: token/cost telemetry is unavailable; no totals or quota percentages are inferred. One independent reviewer, no delegated work.
