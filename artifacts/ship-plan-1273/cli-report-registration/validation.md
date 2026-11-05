# CLI-REPORT-1 validation index

All commands use the prepared39a checkout and pinned775 base. The implementation runs below use the dirty implementation based on0964a6359579115072c7e6dcd87c70589cc85c0d. integrated/source-inputs.json binds every source/build/test input to its bytes; the implementation commit contains those same bytes. Final-head-receipt.json records the later clean-head metadata rebuild, native runs and package equality separately. No earlier run is relabelled as that clean head.

Common build settings: Release, -m:1 -nr:false -p:UseSharedCompilation=false; no analyzer, timeout, heap, SDK or concurrency changes. Tests set TRULIC_GRIDS=sampled and pass -- xUnit.MaxParallelThreads=4. All counts reconcile actual TRX rows/outcomes with native Counters in integrated/test-counters.json. Executed populations have zero skips/aborts unless a failed historical result explicitly says otherwise.

| ID | Command/selection | Exit and result | Complete evidence |
|---|---|---|---|
| I-BUILD | dotnet build src/Trulic.sln -c Release -m:1 -nr:false -p:UseSharedCompilation=false |0;0 warnings/errors | integrated/build-solution.log/.exit |
| I-CLI | dotnet test src/Trulic.Cli.Tests/Trulic.Cli.Tests.csproj -c Release --no-build --no-restore; no filter |0;1133/1133 | integrated/cli-complete.trx/.log/.exit |
| I-UPSTREAM | dotnet test dependency/upstream055/.../Spectre.Console.Cli.Tests.csproj -c Release -f net10.0 -m:1 -nr:false -p:UseSharedCompilation=false -p:TargetFrameworks=net10.0 |0;474/474 | integrated/upstream-integrated.trx/.log/.exit |
| I-E2E | dotnet test src/Trulic.Compiler.Tests.E2E/Trulic.Compiler.Tests.E2E.csproj -c Release --no-build --no-restore; filter below |0;97/97 | integrated/e2e-integrated-green.trx/.log/.exit |
| I-BOOTSTRAP | dotnet test src/Trulic.Compiler.Tests/Trulic.Compiler.Tests.csproj -c Release -m:1 -nr:false -p:UseSharedCompilation=false; FullyQualifiedName~BootstrapSnapshotTests |0;1/1 | integrated/bootstrap-integrated.trx/.log/.exit |
| I-BRANCH-RED | same CLI project --no-build; VendorBranchArgumentTests with branch-positional discriminator temporarily absent |1;17pass/16fail;33rows | integrated/branch-grid-red.trx |
| I-BRANCH-GREEN | rebuilt restored vendor; VendorBranchArgumentTests, VendoredSpectreTests and MermaidScriptTests |0;38/38 | integrated/vendor-grid-restored.trx |
| I-SOURCE-RED | SourcePopulation test with unpatched source comment mutation |1;1failed | integrated/source-drift.trx |
| I-COORDINATED-RED | SourcePopulation test with patched source plus current manifest hash mutation |1;1failed at independent original identity | integrated/coordinated-drift.trx |
| I-CLOSURE | dotnet publish/pack src/Trulic.Cli/Trulic.Cli.csproj -c Release --no-build --no-restore; python eng/verify-cli-package.py --build ... --publish ... --packages ... |0;37 managed assemblies/48 files match | integrated/preflight-{publish,pack,closure}.log/.exit |
| I-PACKAGE-RED | same verifier after appending one byte to a copied published Spectre DLL; restored in finally |1; exact publish DLL hash mismatch | integrated/package-drift-red.log/.exit |
| I-SELECTOR | python .github/ci/test-select-changes.py |0;6 tests | integrated/selector.log |

The E2E filter is: FullyQualifiedName~CitationIntegrityTests|FullyQualifiedName~ProseSeverityClaimTests|FullyQualifiedName~UnfalsifiableSurfaceTaxonomyTests|FullyQualifiedName~CiChangeSelectionTests|FullyQualifiedName~DocsSnippetsCompilationTests|FullyQualifiedName~DocSnippetGateTests.

The pinned upstream suite uses unmodified474 test cases and goldens, the existing invariant-English adapter, and project references to the integrated source project. The ignored upstream build drops its obsolete Source Link package; the product never imports that build graph. This is a local upstream replay, not a claim that all upstream tests are committed to Trulic CI. Permanent33 branch cases and source/provenance checks run in normal CLI CI. The full upstream suite must be replayed on dependency updates.

Historical failure records retained:
- integrated-causal:804rows/803pass/1fail was an authored caret-count expectation typo; corrected before green.
- cli-full:1100rows/1099pass/1fail exposed a private Mermaid test root walker after notices were copied. The shared repository locator fixes it.
- cli-integrated-green:1133rows/1132pass/1fail had an IOException deleting a query file in unchanged ProofLogCheckerTests. proof-cleanup-recheck passes9/9; I-CLI later passes1133/1133. No timeout/retry/cleanup policy or product code changes conceal it.
- vendor-grid-green was an invalid incremental replay of the v1 DLL after restoring an older source timestamp;16failures remain. Explicit vendor Rebuild and I-BRANCH-GREEN establish restored v2.
- e2e-focused:97rows/95pass/2fail found dead temporary probe names inside historical raw logs/TRX and the old validation record. historical-raw-outputs.zip preserves all16 original records byte-for-byte with paths and hashes; original paths now contain archive pointers. No gate exclusion or fake test type was added.
- build-first preserves the scoped upstream analyzer-mode mismatch; the vendor project retains upstream SDK latest mode while all Trulic analysis settings remain unchanged.

Original16/21/189/690/3 and owner055v1/v2 histories, exact source attribution and accidental root-write restoration remain in historical-raw-outputs.zip, state.CHANGELOG.md, help-checkpoint.md, public-seams-checkpoint.md and dependency/evidence.zip. The original reviewed product source stays pinned775 in those investigations. See historical-raw-outputs.json for byte identities. No historical failed candidate is called final green.

Final exact-head commands, hashes, native CWD/root boundaries and full output paths are in integrated/final-head-receipt.json. Reproducibility applies only to two explicit identical-context Release rebuilds on this Windows checkout, SDK and head. No cross-context or other-OS claim is made. Root generated documentation and mutation-baseline.json are unchanged; no mutation measurement is taken. No full seven-suite or coverage gate is repeated. Fresh parent independent review remains next; local review0/correctionUNUSED.

## Authorized official-main18e0 integration

The prior I-* executions remain attributed to the eba source implementation and final eba receipt. They are not combined-head executions. Read main1321-integration/validation.md and its final receipt for affected fresh runs and the complete source/reference/managed-body retention proof. Only official18e0 enters; the merge changes37 CI/harness/docs/helper paths. All CLI/vendor source, settings, goldens, dependencies and SDK/analyzer policies remain unchanged. No claim of whole-binary equality follows a changed build SHA.

## Bounded current-main checkpoint follow-through

The first full official18e0 E2E run completes48199 cases with three failures: two historical live-fixture root collisions and one new CLI test host-name qualification. Read main1321-integration/routing-correction.md. The corrections archive19 historical inputs with exact source attribution, qualify two System.DateTime calls, and change no runtime/parser/package policy. Focused fresh gates and explicit complete input/IL/reference proof define current readiness; the failed full execution remains a failure. Parent's later merged-main ec102008 input is recorded but NOT adopted; parent reconciliation remains before the first PR/full review. Review0/correctionUNUSED; no external action.

## Completed bounded18e0 checkpoint

See main1321-integration/final-report.md and final-receipt.json. Fresh d5d focused E2E3610/3610, CLI registration/help/vendor840/840,14 portable helper commands,16fallback controls,14external-temp native CLI controls,48-file publish/package closure and two matching rebuilds pass. The original57d full E2E48199/48196pass/3fail remains failed; every failed case passes focused, and complete source/reader/39-image150175-method proof bounds retention of unaffected rows. Original eba1133CLI/474upstream/1bootstrap stays attributed to eba. The final record/taxonomy change adds no compiled implementation and does not restamp existing runtime evidence. Parent must reconcile ec102008 before FIRST full independent review/PR. Review0/correctionUNUSED. No external action; usage unavailable.

## Authorized merged-main EC integration

Pinned ec102008948d939ad2716d10542ed599710bd706 is now the sole new input. See mergedmain-ec102/requirements.md and merge-authorities.json. Main runtime/schema/generated/baseline/CC/numeric authorities survive exact; the entire vendor147-file/two-file-patch/strict registration/license/build seam survives. A792-case dirty merged-source red run has758pass/34expected-observable failures before correcting source CC and mutation wording. Final fresh full CLI/E2E/upstream/bootstrap/native/package evidence follows only after stable composition. All prior executions remain historical, not renamed green. No caller-history feature, rebase/flatten/cascade/push. FIRST review0/correctionUNUSED; no external action; usage unavailable.

## Completed CURRENTMAIN EC implementation

Pinned ec102008 is fully integrated. See mergedmain-ec102/build-report.md, validation.md and final-receipt.json. Fresh unfiltered fullCLI1140/1140, fullE2E48218/48218, upstream474/474, bootstrap1/1, reader31/31,14safe native commands,48-file normal/publish/tool closure and two identical-context rebuilds pass. CEE is the actual compiled source/build/native head;0ea contains only lossless historical-ledger routing and the fresh fullE2E reader context. Main's687 canonical paths and the156 vendor paths retain exact authorities. The preceding34 expected-output red cases and firstEC fullE2E two citation failures remain failed historical runs, with exact source attribution and a new full green rerun. No skipped tests, weaker assertions, gate exclusions or policy changes.

Ready for parent FIRST FULL independent review of the complete vendor/build/parser/public-contract/integration/test/golden/doc/license/provenance diff. CLIreview0/correctionUNUSED; other budgets consumed unchanged. No more merged-main input is pending for this requested pin. Parent owns all publication/review/CI/merge actions. No external action, rebase, flatten, cascade, extra checkout/agent/OS or process kill. Usage unavailable.

## Round1 approval and final native gate

Current authoritative index: final-native/validation.md. Runtime9472 is the frozen reviewed source;fresh67520cases from7complete projects pass with5fresh coverage inputs/two equal97.70/90.86 merges. Source/project/golden/policy inputs remain unchanged. Actual commands,whole outputs,TRX counters,independent populations,shipping/root/identity/license checks,retained-source proof and the separate main-helper SDKwarning are recorded there. Final69committed-corpus reader cases precede handoff. Round1 APPROVE/correctionUNUSED;Copilot/fullpublishedCI remain parent-owned and unrun. Usage unavailable.
