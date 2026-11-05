# Final restored-runtime checkpoint: FAILED

The one authorized normal-source full LSP retake executes1257 cases:1255 pass and two fail, native exit1. All nine `ClosedRerunTests` cases pass. The complete case multiset matches the earlier full population; every outcome, execution ID and summary counter reconciles. No case is skipped or aborted. The stop condition prevents E2E discovery/execution, coverage merging and further testing. No retry or semantic repair follows.

| Failed case | Exact observed state | Duration |
|---|---|---:|
| `ObligationCodeLensProviderTests.LiveCodeLens_UsesVerifiedCallerRejections_AndDoesNotSuggestAHelperRow` | Assert.Equal:expected string array `["Lens.Private.Helper"]`; actual `KeyCollection<string, FunctionObligations> []`. Source line42. | 20.7356226s |
| `VerificationSchedulerTests.ApplyEditAsync_ProofClaimOnlyEdit_RedispatchesTheProof_NotTheVerify` | `condition not met before timeout`; WaitUntilAsync line474, test line200. | 20.1238753s |

These are new failed observables in the required retake, not confirmed causes. The run has no observer for dispatch counts, admission or pool timing at failure. It cannot determine why the private-owner map is empty or which dispatch progress condition stalls. No infrastructure attribution, timeout change, cleanup patch or source defect claim follows. CP-I2/F2 trigger remains UNEXPLAINED even though the nine closed-rerun controls pass here.

Execution Git head:d64ee5f338a4228e1f68028fa7379b4b977702d6. Reviewed source pin:f5c8ecef83d0d632a77c83a185816767f2a64806. Actual normal Release build source:d3983f276ed3a6d44cec85d3c65284b58d547aef. No fresh build occurs on the evidence-only head. The actual test assembly reports informational version0.2.1-alpha.0.452+d3983f276ed3a6d44cec85d3c65284b58d547aef, MVIDffd2436b-111b-406d-b162-77da971621eb, SHA2567fdf14198b5e305a822eec1f09fd7492699fdc4531ebc752918ce00e23757efc. Preflight records actual product/test image versions, MVIDs, references, deps and runtimeconfig hashes rather than assuming metadata identity.

Before execution, all143 restored source/normal-output byte hashes match. Both restored source Git blobs matchf5. All3462 non-artifact source-input hashes and43 raw root hashes match the source receipts. PE inspection finds none of the temporary observer members in the actual runtime images. The normal runtimeconfig retains server GC and ThreadPool.ThreadTimeoutMs=-1; it adds no heap limit or pool minimum/maximum override. All143 saved hashes and every inspected runtime image hash still match after the failed run. No tracked source changes occur.

Native Windows .NET10, existing normal Release/analyzer build inputs, sampled grids, DOTNET_PROCESSOR_COUNT4, four xUnit threads and repository settings remain unchanged. Test execution uses --no-build/--no-restore and the existing dotnet-coverage18.7 collector. The collector is required coverage machinery, not temporary diagnostic source instrumentation. The failed collector is preserved but is not eligible for a passing cohort. No heap/deadline/concurrency/exclusion/global-pool change occurs.

Independent source review APPROVESf5/d398, resolves PRF1-001/CP-PROOFS-1 in source and reports no remaining source finding. That approval does not certify this gate. Its full bytes and hash are preserved with the preflight proof. The published base remains61f009c; no external action occurs.

The retained/held matrix is [impact-matrix.md](impact-matrix.md). Full CLI315 and complete verification3712 remain attributed to their unchanged d3983 executions. Root295objects/611variants/191owners CC642/12whole migrations/13historical identities remain unchanged by inspection; no root command, regeneration or mutation measurement runs. Older full-gate/package results and compiler-unit coverage keep their original attribution. No new complete five-report cohort or threshold PASS exists.

The original normal LSP1255/2 failures and the separate instrumented1257 pass remain intact. The latter is diagnostic execution only. This final retake is a third distinct record with its own exact failures and actual restored runtime. No passing subset or earlier attempt replaces it. The final76-case authored-corpus retake is HELD after the native stop; previous76 results are not relabelled as this checkpoint's run.

All raw logs, TRX rows, coverage, metadata, input/source proof, source approval and exact failed outputs route through [archive-manifest.json](archive-manifest.json). Each gzip-hex archive has raw/encoded byte counts and SHA256 receipts with independently verified round-trip byte equality. A report-only cp1252 stdout rendering error occurs after reconciliation JSON is written; its note is preserved. It does not alter native exit1 or the successful case/counter reconciliation. Subsequent display reads the saved UTF-8 data; no test rerun occurs.

Parent cause/disposition checkpoint required. No push, inline resolution, readiness claim, merge, Copilot request, subagent, new checkout, other OS or process kill. Extension1 and correction remain CONSUMED; no extension2. Usage unavailable.
