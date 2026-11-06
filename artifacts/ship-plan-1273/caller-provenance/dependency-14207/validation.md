# Focused native validation

Input: staged merge of approved2dd85bfd and only pinned14207f3. source-binding.json binds the resolved tree, 3435 non-artifact native hashes and exact first-parent patch. These are dirty-merge executions, not runs on either clean parent. No production/test source changes follow the measured snapshot.

Normal native Windows Release; SDK10.0.400; normal analyzers; sampled grids; DOTNET_PROCESSOR_COUNT=4; four xUnit threads; -m:1 -nr:false -p:UseSharedCompilation=false. Both solution and compiler-project builds exit0 with zero warnings/errors. The solution's incidental Debug child is not a Release test execution; the compiler-project build supplies its Release child. commands.jsonl and archived focused scripts preserve exact arguments, filters, settings and UTC start times. Immediate native exits are retained. No timeout/concurrency/heap/analyzer/exclusion reduction occurs.

| Lane | Executed | Passed | Failed | Skipped | Exit |
|---|---:|---:|---:|---:|---:|
| Compiler | 1331 | 1331 | 0 | 0 | 0 |
| Verification | 578 | 577 | 1 | 0 | 1 |
| CLI | 97 | 97 | 0 | 0 | 0 |
| LSP | 260 | 259 | 1 | 0 | 1 |
| Locator | 320 | 320 | 0 | 0 | 0 |
| Citation/output | 361 | 359 | 2 | 0 | 1 |
| Isolated closed-rerun recheck | 9 | 9 | 0 | 0 | 0 |

The six main lanes execute2947 cases with four failures; the nine recheck cases overlap the LSP population. Every runtime row, unique execution identity, native summary outcome/counter, class/method population, positive filter term and immediate exit reconciles in native-counts.json. Independent discovery method sets equal runtime sets; deferred theory display escaping is not an exact case-name oracle. All320 locator cases run without real remote probes.

checkpoint-finding.md records CP-I1 cache population assumption, CP-I2 unexplained gated timeout with passing unchanged recheck, CP-I3 missing incoming harness row, and CP-I4 historical raw evidence crossing the residual corpus. No failure is waived or repaired. One newly authored report phrase is corrected mechanically; the original failed report remains archived. Focused validation is NOT PASS and no final readiness claim follows.

F3 exits0 with the existing whole JSON, cold/warm channels, fresh helpers, native failure exits and counter controls. Its existing NU1903 package advisory remains visible. No audit/package policy change follows. The final seven suites, five coverage collectors, full E2E, root regeneration and benchmark gate remain HELD for parent disposition/source review and resource sequencing. Existing red and failed history retains original source attribution. Usage unavailable.

Staged-corpus follow-through: all26citation/prose cases pass, exit0, with complete rows and counters reconciled in closure-counts.json. These overlap the361case lane and do not repair or waive its harness/residual failures.
