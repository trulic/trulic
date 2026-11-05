# Round 1 validation

Working directory: C:/Users/ander/.t3/worktrees/trulic/t3-0162f727. Reviewed base fb9b867c6e80886415886ce3bf0963f95bb2f616. source-binding.json and source-tree.txt bind the dirty repair inputs; no run is relabelled as a clean-base execution. Final code differs from the passing LSP input only by removal of whitespace on an empty test line.

Native Windows, SDK 10.0.400, Release, TRULIC_GRIDS=sampled, DOTNET_PROCESSOR_COUNT=4, normal analyzers. Projects run sequentially. Each command captures LASTEXITCODE immediately. native-counts.json reconciles every TRX's complete result population against the counters. archive-manifest.json lists byte length and SHA256; every hex/gzip archive round-trips to the original bytes. Raw logs and TRXs remain locally available under this directory and are archived for clean-checkout review.

Commands use dotnet test src/<project> -c Release [--filter <selection>] --logger 'trx;LogFileName=<ID>.trx' --results-directory artifacts/ship-plan-1273/caller-provenance/round1 -m:1 -nr:false -p:UseSharedCompilation=false. e2e-docs2 uses the unchanged Release build with --no-build after the evidence-format repair.

| ID | Project / selection | Exit | Executed | Passed | Failed | Skipped |
|---|---|---:|---:|---:|---:|---:|
| red-confirmed | LSP / partial-callback theory and gated older diagnostic | 1 | 3 | 0 | 3 | 0 |
| red-wording | Verification / SharedWording_DoesNotReplaceAdmittedCallerContext | 1 | 1 | 0 | 1 | 0 |
| lsp2 | LSP / entire project | 0 | 1242 | 1242 | 0 | 0 |
| verification | Verification / CallerContextTests, CallerRowsTests, OutcomeObligationTests | 0 | 106 | 106 | 0 | 0 |
| cli | CLI / CallerProvenanceTests, CompileFixCommandTests | 0 | 67 | 67 | 0 | 0 |
| compiler-docs | Compiler / DocArtifactSchemaTests, DocEvidenceTests, DocumentationObligationPresentationTests | 0 | 34 | 34 | 0 | 0 |
| e2e-docs2 | E2E / CitationIntegrityTests, ProseSeverityClaimTests, DocsSnippetsCompilationTests | 0 | 41 | 41 | 0 | 0 |

The red-confirmed run executes the reviewed production behavior plus the no-op admission hook and test additions. Both partial cases pass their whole before/edit populations and Sentinel assertions, then fail after the close/refresh/reopen sequence because the former label disappears. The gated case fails the final whole latest-caller population. red-wording independently fails the shared reader's immutable-context contract before the fix. These establish P1-001/P1-002 before production repair.

Other retained attempts:
- red and red-partial2 include initial dependency-fixture expectation errors: the existing planner declines row suggestions for that fixture. The final regression pins that complete fallback rather than changing row planning.
- repair-lsp is an analyzer rejection for a private helper parameter type. The concrete parameter type is corrected; no analyzer is disabled.
- lsp has 1241 passes and one failure in the new Sentinel assertion, which took a second snapshot while callbacks advanced the generation. The test now asserts the complete accepted snapshot it waits for. No timeout changes or production workarounds occur.
- e2e-docs has 39 passes and two failures caused by the preceding commit's raw TRX. XML-encoded negative citation fixtures look like authored citations. The original raw TRX is preserved exactly in ../e2e-docs.trx.gz.hex, with ../archive-manifest.json. Only its tracked representation changes; the citation gate is unchanged. e2e-docs2 retakes the full selection after the archive is staged.

All prior phase evidence and consumed allowances remain intact. The archive repair is necessary adjacent work for this change's documentation gate; it changes no product behavior. The first-phase manifest and native counts retain the original raw-byte hashes.

The full LSP selection covers scheduler cancellation/drain and existing editor surfaces. The owner matrix explicitly covers all six authority/owner-state cells, with exact three retained/three removed counts. Existing four-state admission and current subject-only evidence tests remain in the passing selection. No exhaustive product of every syntax form and interleaving is claimed.

The approved CP1/CP2 dependency and combined native final gate remain parent prerequisites. No merge, push, PR, issue/comment, watcher, subagent or other-OS action occurs. Usage unavailable.

Final staged corpus check: e2e-staged repeats the 41-case E2E selection after the reports and archives enter the index. Exit 0; 41 pass, zero fail/skip; counters match all result rows. Its unchanged Release build remains valid. Per-test records live in the lossless native TRX archives; native-counts.json keeps the reconciled counts and source hashes without duplicating that population.
