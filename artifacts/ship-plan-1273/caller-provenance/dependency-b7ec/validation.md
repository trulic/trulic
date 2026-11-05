# Focused validation plan and attribution

Input: staged merge of caller 97c8a3c2 and approved CP1/CP2 b7ecbba4. source-binding.json names the merged tree and integration.patch hash. This is not a clean-parent test run and not the final umbrella gate. Working directory is this prepared caller worktree.

Build: dotnet build src/Trulic.sln -c Release -m:1 -nr:false -p:UseSharedCompilation=false. Normal analyzers, SDK from sdk.txt, DOTNET_PROCESSOR_COUNT=4 and TRULIC_GRIDS=sampled. No test executes as part of this build command.

Focused tests use dotnet test src/<project>/<project>.csproj -c Release --no-build --no-restore --filter <selection> --results-directory <this-directory> --logger trx;LogFileName=<id>.trx -- xUnit.MaxParallelThreads=4 RunConfiguration.TreatNoTestsAsError=true. Run projects sequentially; capture native exit immediately. Reconcile complete result populations, individual outcomes and every summary counter. Preserve the original logs and lossless archives; no prior result is relabelled.

| Planned ID | Selection | Reason |
|---|---|---|
| owner | Verification: DocEvidenceIdentityTests, CallerContextTests, CallerRowsTests, OutcomeObligationTests | CP1 canonical checked/transition owners; CP2 actual proof/sample host+entry+kind; all four result states; caller metadata authority/current-credit boundaries. |
| lsp | LSP: CallerRowGatingTests, SuggestedRowQuickFixTests, VerificationSchedulerConcurrencyTests, ClosedRerunTests, LiveVerificationCoordinatorTests, ObligationCodeLensProviderTests | Auto-merged constructor at current coverage; latest-label generation, closed dependency retention, cancellation/drain, whole diagnostic/edit surfaces and measured obligations. |
| cli | CLI: EvidencePersistenceTests, CallerProvenanceTests, CompileFixCommandTests | Cold/warm owner persistence and severity, independent-process history, repeat failure, whole callee-only fix outputs. Fixtures use their own temporary roots; this is not root regeneration. |
| compiler-output | Compiler: DocArtifactSchemaTests, DocEvidenceTests, DocSurfacingAndRedactionTests, DocumentationObligationPresentationTests | Whole evidence output/schema compatibility; descriptions and canonical owner/recorded-host joins. |
| citation-output | E2E: CitationIntegrityTests, ProseSeverityClaimTests, HarnessAltitudeAuditTests, GateProvenanceAuditTests, OutputValidationInventoryTests, UnfalsifiableSurfaceTaxonomyTests, DocsSnippetsCompilationTests, DocCommentOwnershipTests | Manual documentation union, required identity-harness registration, citations and complete output/documentation surface. This is a filter, not the full E2E population. |

No new tests or behavior changes are planned. The approved sources already contain the red controls and independent full mappings. Retain their source attribution; this integration only retakes their composition.

Do not run all seven suites, the five collectors/coverage merge, full E2E, benchmark smoke or root compile/update-baseline. The extern population input remains held and may change descriptors. Full final validation, any integration-delta review, mandatory Copilot/current-head CI and the READY handoff remain parent work. This cause's correction allowance remains UNUSED. Usage unavailable.

## Combined execution result

The normal Release solution build exits 0 with zero warnings and errors. sdk.txt records 10.0.400. No test source or production source changes after the bound merged tree. Every focused test process exits 0; every result row is Passed and every remaining counter is zero. native-counts.json records the complete counters, report hashes and per-class populations. Selected class sets match the intended filters exactly.

| ID | Executed | Passed | Failed | Skipped | Exit |
|---|---:|---:|---:|---:|---:|
| owner | 138 | 138 | 0 | 0 | 0 |
| lsp | 105 | 105 | 0 | 0 | 0 |
| cli | 79 | 79 | 0 | 0 | 0 |
| compiler-output | 64 | 64 | 0 | 0 | 0 |
| citation-output | 91 | 91 | 0 | 0 | 0 |

Owner cases consist of the existing 106 caller/current-obligation cases and all 32 dependency identity cases. LSP includes all six selected classes, including the nine scheduler concurrency and nine closed-rerun cases. CLI includes all 12 persistence cases, the independent-process caller case and 66 compile-fix cases. These are focused combined-input executions; they do not certify the held complete owner population or replace full final suites.

commands.jsonl preserves exact native invocations, start/completion, merge parents, input tree and exits. archive-manifest.json records byte lengths, SHA256 and verified lossless hex/gzip round trips for commands, the integration patch, build, SDK and TRX/log/exit evidence. Raw negative-fixture reports stay outside the authored tracked corpus. Prior red and failed evidence remains untouched in the caller and dependency histories. This phase adds no behavior fix, so it requires no new before-fix regression demonstration.

Manual conflict resolution is documentation-only. git diff --check passes and the worktree has no unstaged source/data drift. The copied dependency review and gate validation match the hashes in source-binding.json; their large native passes retain their original f45/b7 attribution.

Staged corpus follow-through: staged-citations retakes the 16 citation and 10 prose cases after the reports and copied dependency evidence enter the index. All 26 pass, exit 0, no failures/skips; individual rows and every counter agree. This overlaps the 91-case output selection, not an additional unique population. Its code/binaries are unchanged; commands and source records bind the staged authored corpus separately. No failed native test or analyzer run occurs in this integration phase. The merge command's exit 1 records the expected documentation conflict, resolved before build/testing.
