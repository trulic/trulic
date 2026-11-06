# Round 1 repair plan and ledger

Reviewed immutable head: fb9b867c6e80886415886ce3bf0963f95bb2f616. This is one review-loop repair batch under unchanged R1–R6. Round 1 is spent. This cause's correction allowance remains UNUSED; prior umbrella allowances remain consumed. No dependency integration or external actions are authorized here.

P1-001 — accepted blocker. Partial open-file populations cannot establish deletion or reliable hashes for unjudged owners whose dependencies may be closed. Add explicit population authority to the metadata updater. A partial refresh reconciles only the owners it actually measured; a complete current workspace reconciles all owner identities. Present measured owners still invalidate on hash changes. Add closed-callee and closed-dependency editor regressions with a separately judged Sentinel and complete messages/populations.

P1-002 — accepted blocker. Advisory history admission belongs to the coordinator lifecycle gate, not to shared wording. Capture a generation and open module references with reports; advance it for module, report, claim-result and entry reconciliation changes. Admit computed coverage only if the generation and references still match under the gate. Remove history writes from OutcomeObligationRule; the sequential CLI explicitly admits once before wording. Add a gated reader seam and a separate read-only wording regression. No scheduler redesign, new cache service or timeout increase.

The gated interleaving holds A's old Price population, admits fresh Checkout through B, removes Checkout's low evidence, then releases A. This ordering exposes the stale commit after the pre-edit refresh; releasing A before the next pre-edit refresh would let that refresh mask the defect. The final assertion requires the complete Checkout diagnostic and independent Other sentinel. The wording regression independently covers the second mutation route outside the lifecycle gate.

Status before fixes: both OPEN; demonstrated-red runs are pending. New red evidence and all failed attempts are retained under round1/. Parent owns fresh round 2, approved dependency integration, full native gate and publication/Copilot/CI. Usage unavailable.

Builder disposition after validation:

| ID | Round | Severity | Disposition | Evidence | Next |
|---|---:|---|---|---|---|
| P1-001 | 1 | blocker | fixed in this batch; independent disposition pending | red-confirmed: both theory rows fail before repair; lsp2 passes full 1242; verification passes the six-cell authority mapping | Parent round 2 |
| P1-002 | 1 | blocker | fixed in this batch; independent disposition pending | red-confirmed gated reader and red-wording fail before repair; lsp2 and verification pass | Parent round 2 |

Reviewed base remains fb9b867c. Repair source is bound by source-binding.json and the clean commit that contains this ledger. Normal round 1 is spent. This cause's correction allowance remains UNUSED. Scope R1–R6 is unchanged. No pending mutable dependency is integrated. Final native integration, Copilot and CI remain parent work. Usage unavailable.
