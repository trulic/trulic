# Issue 1278 acceptance audit

Verdict: **CONFIRMED GAP** for prior-caller provenance in TRULIC3005. Caller-credit refresh and callee-directed fixes are fulfilled in this bounded scenario. Keep the provenance requirement open under issue 1278; the CC gate cannot waive it. No issue wording or acceptance condition changes.

Source head: `eada22434ae57598c6248011d7cd6bc7370c3047`. The probe executes existing frozen 9f Release outputs with artifact-only code. source-and-binary-binding.json records source/blob and copied binary hashes. All thirteen inspected source files match 9f/eada. Twelve also match incoming immutable 2be; TrulicCoverage differs only in four upper CC metadata additions, with unchanged caller-credit logic. The exact diff is archived. No production/test edit, production build, broad suite or dependency merge occurs during the audit.

The parent supplies this issue contract: “TRULIC3005 inside a callee names caller rows that took the outcome before, because a caller edit can make it fire in an untouched function; compile fix inserts on the callee.” Current-coverage refresh alone does not satisfy that explicit provenance requirement.

The probe reuses the compiled Lib/App fixture constants from CallerRowGatingTests. Only Price's row changes from `(-3) == 0` to `(500) == 100`; lib text stays unchanged. Other's independent untaken outcome remains in both complete lists, so an uncomputed/empty callee list cannot pass.

Complete live messages before the caller edit:

```text
TRULIC3005 (11,16): Clamp: then branch of `if (n > 100)` (line 11) is reached by no verify row. The inputs (n = 101) reach it: `trulic compile fix` adds the row `(101) == ___`, and the expected value is yours to state
TRULIC3005 (22,14): Other: then branch of `if (n > 9)` (line 22) is reached by no verify row. The inputs (n = 10) reach it: `trulic compile fix` adds the row `(10) == ___`, and the expected value is yours to state
```

Complete live messages after the caller edit:

```text
TRULIC3005 (8,14): Clamp: then branch of `if (n < 0)` (line 8) is reached by no verify row. The inputs (n = -1000) reach it: `trulic compile fix` adds the row `(-1000) == ___`, and the expected value is yours to state
TRULIC3005 (22,14): Other: then branch of `if (n > 9)` (line 22) is reached by no verify row. The inputs (n = 10) reach it: `trulic compile fix` adds the row `(10) == ___`, and the expected value is yours to state
```

The low outcome was previously taken by Price's row, but its new whole diagnostic names neither Price nor the `price` block nor the former row. Help is generic:

```text
add a verify row whose path takes it, or a `verify … forall` claim that reaches it; a row of a function that calls `Clamp` counts too
```

Published row data holds only the suggested callee owner/row and current entry hash. CallerRowGatingTests.AnEditOfTheCallersRow_RefreshesTheCalleesFile asserts refresh and the exact generic LowOwed/OtherOwed messages; it does not assert prior-caller provenance.

The actual editor action is ``Add verify row `(-1000) == ___` to Clamp``. Its only destination is `file:///lib.trulic`, version 1. Its insertion writes `(-1000) == ___` in Clamp. RowSuggestion.Rewrite applies two owner insertions in lib (Clamp plus independent Other), zero in app; the caller output remains byte-identical. observation.json holds complete messages, editor ranges/text and both rewritten module outputs. This proves this two-module destination case, not every quick-fix form.

The shared owner audit finds:

- OutcomeObligationRule.Check receives modules/current coverage/config and row-suggestion inputs. Untaken words the generic finding and Help. VerifyRunner and LiveVerificationCoordinator both use it; neither supplies prior caller context.
- CurrentOutcomeCoverage excludes stale reports by hashes and recomputes current caller evidence. RecordDeadOutcomes unions Ran(previous)/Ran(report) only to find files to refresh, then replaces the report. No former row reaches diagnostic wording.
- TrulicCoverage.ThroughCallers holds current verified caller evidence, only for ByExample outcomes no own row took. An unmet current outcome has no prior ThroughCallers payload. CallerRows labels/quotes current callers for docs/mutation evidence; no consumer attaches former rows to TRULIC3005.
- ProofCache stores claim discharge/reached-outcome data, not a prior caller-row ledger. Mutation untaken keys contain no prior row identities. No inspected alternative owner implements the requirement.
- RowSuggestion owns the shared callee row plan and module routing. The editor validates its owner/hash and edits that document. SuggestedRowQuickFixTests covers whole edits, shared planning, staleness/version and severity, chiefly same-document fixtures. This audit supplies bounded two-module evidence without changing those tests.
- Public-own-row requirements remain a separate existing ContractValidator/OutcomeObligationTests scope. This audit does not reopen or remove them.

Smallest repair direction, pending coordinator authorization: keep OutcomeObligationRule as the shared wording owner. Accept prior caller-credit context bound to the unchanged callee/body/outcome identity, and name formerly credited caller rows in newly unmet findings. Reuse CallerRows label/quote/redaction ownership. Retain the snapshot before LSP replaces reports. Prior context must never discharge current obligations.

A transient previous-context adapter can satisfy an editor session. It cannot by itself satisfy separate CLI processes. Complete CLI behavior needs an explicit persistent caller-credit snapshot/replay owner; the current API/proof cache does not provide it. Decide lifetime, invalidation, absent-history behavior and redaction before implementation. Preserve overload/transition/callee identities, current evidence admission and numeric persistence/hash fields. Do not put this incidental history in the mutation verdict schema.

Future regressions must pin the formerly credited caller/block/row in the new whole message after a caller-only edit; unchanged callee location; CLI/editor agreement; callee-only fix; changed/stale/deleted/renamed identities; multiple callers; absent history and redaction. The before/after population must be independently observed.

Exact final commands:

```powershell
$env:DOTNET_PROCESSOR_COUNT='4'; $env:TRULIC_GRIDS='sampled'
dotnet build artifacts/ship-plan-1273/acceptance-1278/Probe.csproj -c Release -m:1 -nr:false -p:UseSharedCompilation=false
$buildStatus=$LASTEXITCODE
dotnet artifacts/ship-plan-1273/acceptance-1278/bin/Release/net10.0/Probe.dll artifacts/ship-plan-1273/acceptance-1278
$probeStatus=$LASTEXITCODE
```

Final artifact-only build: exit 0, zero warnings/errors. Final bounded run: exit 0. The first build fails on the internal editor handler; reflection invokes it without an access change. The first run times out. Instrumented cold execution identifies missing copied solver-worker runtime configuration/deps; copying those unchanged files repairs only the artifact host. Failed sources/logs/exits remain archived. This does not diagnose F2's original full-LSP first-entry trigger. No production timeout/concurrency change occurs.

This is one-off acceptance investigation evidence, not a new CI test or feature claim. archive-manifest.json preserves raw sources/logs/fixtures through lossless hex-gzip with SHA256/bytes. No external issue action, subagent or semantic repair occurs. CC approval and the CONSUMED allowance stay unchanged. The parent sequences pinned dependency integration next; the confirmed provenance gap stays open in issue 1278's own work item.
