# CLI-REPORT-1 independent review, round 1

VERDICT: APPROVE

Reviewed head: `9472cd0748ce18586f7623f7aec85e08a053bbf6`.
Pinned base: `ec102008948d939ad2716d10542ed599710bd706`.
Actual compiled/build/native source: `cee0a59676276f8be3c6225968fe804e917ca78c`.
Reviewer: gpt-6.1-sol, high effort. Usage: unavailable.

No blocker or should finding. No CLI-R1 finding IDs assigned. This is the first complete independent review; the CLI correction allowance remains unused. Numeric, CC and caller allowances remain unchanged.

## Scope and method

Reviewed the entire actual base-to-head feature diff, surrounding dependency consumers and the current-main integration evidence. This includes strict registration, the complete vendor adapter/source provenance, central references, solution wiring, CI selection/package closure, tests, all new snapshots, user policy, notices and historical evidence routing. The checkout was clean before review.

Read AGENTS.md, compiler ownership/build/analyzer/binder/dogfooding guidance, testing output/matrix/population/probe guidance, the ship-plan skill and review/validation references, publication state and the requested implementation/decision/current-main records. Historical prototype reports retain their original status; the mergedmain-ec102 records define current implementation status.

Only read-only source/evidence inspection ran. No test/build/native CLI rerun was needed: no concrete suspected defect remained after inspection. Reader scripts checked archive hashes, source identities and raw test XML. An initial reader assumed the red archive manifest used `entry`; that manifest uses `path`. This reader error did not change any evidence or product file.

## Contract assessment

- The parser selects a registered branch default directly from tokens. It preserves explicit children, branch options and branch positional ownership. The executor no longer inserts synthetic arguments or retries with a fabricated marker. Missing required option values fail before command execution.
- Ancestor help survives default/explicit-child selection. Help bypasses binding and execution after valid syntax parsing. Strict unknown-option refusal and root help/version precedence agree with docs/getting-started.md and complete diagnostics/help assertions.
- Audited selection consumers: model/parameter construction, tree argument/option lookup, tokenizer and remaining arguments, value binding, required-parameter validation, executor, suggestions and help/model exports. Negative numeric strings, equals values, case rules, arrays and separators continue through the existing tokenizer/binder owners. No application token heuristic or second parser appears.
- Full registration retains compile, compile fix, init and lsp, seven declared options, compile default and direct init behavior. The independent option census fails on unfamiliar declarations; existing help discovery independently checks registration/type completeness.
- The permanent grids cover 690 legal help cells with 30 explicitly impossible between placements, 16 invalid report cells, 64 valid report cells and 33 branch cases. Invalid repeated reports assert the first kind; valid repeated reports assert every requested output. The branch discriminator's preserved red run has 16 failures out of 33, followed by restored green evidence.
- Real row and forall claims produce complete TRX/JUnit/Cobertura and Checked proof artifacts. Structural assertions and whole snapshots protect subjects, outcomes, redundant counters, coverage and proof bytes. Normalization is limited to validated volatile identifiers/timestamps, workspace/platform paths, table timing and equivalent XML formatting/prefixes; semantic report fields remain compared.

## Dependency and distribution assessment

Independently read the retained official archive and verified its SHA256 against upstream.json. Independently enumerated its project subtree and the vendored filesystem: all 147 files and every original/current hash agree. Only CommandExecutor.cs and CommandTreeParser.cs differ. The shipped patch is byte-identical to approved dependency/owner055.patch (+39/-75). Other upstream files remain byte-exact.

The net10 source adapter replaces only the Spectre CLI package. Console/Testing 0.55.2 and OpenCli.Sources 0.6.0 remain. Private source/build assets and propagated runtime dependencies have the intended separation. The original upstream project is provenance, not an imported build. Trulic analyzer/security/reliability/audit/SDK policies remain unchanged; AnalysisLevel=latest is scoped to the vendored project. The obsolete upstream Source Link tool graph is absent without suppression.

Assembly identity, public signing identity, actual Trulic Source Link/informational SHA and separate upstream metadata have permanent checks. The public key does not claim authenticity. Notices propagate through normal output, publish and tool packaging. The package verifier derives its runtime population from deps metadata and compares the complete selected closure. Its preserved negative control fails on a changed published parser DLL. Source and coordinated-manifest drift controls also fail as intended. third_party edits route to .NET CI; normal CLI tests and publish/pack verification exercise the shipped surfaces.

The canonical vendor README records the maintenance owner, update procedure, source footprint and retirement after a verified released fix. The accepted vendoring decision requires no new dependency route, legal assignment or application-domain abstraction.

## Evidence reconciled

Primary navigation: [current validation](mergedmain-ec102/validation.md), [receipt](mergedmain-ec102/final-receipt.json), [raw evidence manifest](mergedmain-ec102/evidence-manifest.json), [TRX reconciliation](mergedmain-ec102/trx-reconciliation.json), [source audit](mergedmain-ec102/source-audit.json), [native receipt](mergedmain-ec102/native-current/receipt.json), [original validation and negative controls](validation.md).

Independently parsed raw archived TRX rows and compared Passed/Failed totals with native counters:

| Execution | Actual rows | Result |
|---|---:|---|
| Full CLI | 1140 | all passed |
| Full E2E fresh rerun | 48218 | all passed |
| Patched upstream | 474 | all passed |
| Bootstrap | 1 | passed |
| Reader preflight / final readers | 31 / 31 | all passed |
| Original upstream missing-value/help controls | 7 | 4 passed, 3 failed |
| Restored controls | 7 | all passed |
| Current-main registration before expectation correction | 792 | 758 passed, 34 failed |
| First current-main full E2E | 48218 | 48216 passed, 2 failed |

The raw full CLI contains exactly 690 help, 64 valid report, 16 invalid report, 33 branch and three public missing-value rows. All 259 full E2E class populations match the raw TRX. The independently recorded catalog/deferred-theory expansion explains the discovery/execution difference.

All 3575 recorded source inputs match the present filesystem. No src/third_party/eng/.github implementation diff exists from CEE to this reviewed head. Independently checked all 687 canonical main mode/blob authorities against HEAD. The current evidence archive hash and all 105 entry sizes/hashes match; both archived merge ledgers also match their original entry sizes/hashes.

Inspected normal Release success/zero-warning output and recorded process exits, four-thread/sampled-grid commands, 14 safe external native controls, complete report/proof outputs, 37-managed/48-file closure and two matching same-context DLL/PDB rebuild receipts. These remain attributed to CEE, with the later E2E reader context attributed separately. Historical fixtures/ledgers retain lossless archives instead of changing root discovery or weakening corpus/citation gates. Both original current-main failure runs remain failures; the unfiltered green E2E is a distinct execution.

## Limits and parent next action

Windows evidence does not certify real Linux process/proc/cgroup/signal/ABBA/trace or other-OS execution. No fresh seven-suite/five-coverage gate is claimed. The unchanged upstream suite is a local replay and maintenance obligation; permanent CLI regressions/provenance/package checks are the shipped CI coverage. Rebuild equality applies only to the measured identical context. These are explicit accepted limits, not unresolved implementation findings.

No builder correction batch is required. Parent records round 1 approval, completes the applicable final exact-head local gate, updates the STE draft with the required local-review line, creates the draft, obtains mandatory Copilot review on the validated head, resolves findings and obtains current required CI toward READY. Required final gates remain required; this review does not grant merge authority or reuse an earlier stack's merge authority.

Only this review report was written. No source/test/docs change, commit, push, PR, comment, Copilot request, watch, checkout, process kill, other OS or subagent action occurred.
