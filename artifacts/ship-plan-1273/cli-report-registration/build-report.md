# CLI-REPORT-1 build report

Current round1 approval and frozen-source final Windows gate: [final-native/build-report.md](final-native/build-report.md). Earlier sections preserve implementation decisions and actual historical attribution.

The integrated source fixes repeated report-first parsing, strict missing values and ancestor help at the dependency owner. Product configuration adds UseStrictParsing and a project reference; Program, command registration and settings retain their original shapes. See validation.md for every command, full output and observed failure.

The user-visible tradeoff is strict unknown-option rejection. Callers must correct/remove unsupported options. Existing root help/version shortcuts retain precedence. Canonical user policy lives in docs/getting-started.md; no generic ADR is added.

Upstream identity: Spectre.Console.Cli0.55.0, official commit6f30fcabec457a6e5c10870cefb62fe8259ecb1c. The official archive SHA256 is12ebB5f749ee0e3d5de8fb84507afD528217b9a7eb16065e54af3e145cc6e3c0 (case-insensitive). upstream.json pins the exact archive and147 original/current files. The separate owner.patch changes only CommandExecutor and CommandTreeParser,39 additions/75 deletions. Official source is otherwise byte-identical, including resource whitespace/line endings. An authored-only diff whitespace check passes; a whole-tree check reports preserved upstream whitespace and raw CRLF patch lines, not new authored formatting.

The committed upstream project population is147files/395199bytes:135C# sources,11resx resources and the original project retained as provenance. Trulic adds a small build adapter, manifest, patch, published upstream signing key and MIT/OpenCLI notices. The adapter builds net10.0 only. Console and Testing remain0.55.2; OpenCli.Sources remains upstream0.6.0. Its runtime dependencies propagate; source/build assets stay private.

The source project imports normal Trulic build settings. Only its AnalysisLevel retains the original upstream SDK latest mode. Trulic recommended rules, security/reliability escalation, warnings-as-errors and audit policy remain unchanged. No NoWarn/audit suppression or SDK change is introduced. The unnecessary upstream Source Link build graph is not imported; Microsoft.Build.Tasks.Git10.0.201 and NU1902 are absent from the integrated product graph. The solution build reports zero warnings/errors.

Assembly identity remains Spectre.Console.Cli, Version0.0.0.0, public key token170fe27f8af98a30. InformationalVersion0.55.0-trulic.1 identifies the patch and actual Trulic build SHA. SDK Source Link maps patched files to that Trulic commit. Separate assembly attributes retain upstream repository/version/commit. The public signing key preserves compatibility; it does not establish authenticity. The final receipt pins actual output hashes and the two identical-context rebuilds.

Normal build, publish and tool package use the corrected project assembly exactly once. The closure check compares all managed/runtime-target/native files, patched symbols and notices. It fails when a copied DLL changes. CI routes third_party edits to .NET and runs the source/patch/provenance checks in the normal CLI suite, then publish/pack closure. No archive fetch, new feed, opaque DLL, IL hook, private application marker or second parser ships.

Accepted CLI population: four command registrations and seven declared options, independently reflected and compared with exact expected forms. Full registration covers690 legal help cells,16 invalid report cells,64 valid report cells, supported Boolean/value/array options, default/fix/direct-init routes, unknowns and missing/illegal syntax. The only omitted help cells are30 impossible between placements with one option group. Report fixtures execute real row+forall claims and compare whole TRX/JUnit/Cobertura/checked-proof artifacts and exact redundant counters. New33 branch cases protect the positional distinction discovered by the upstream suite;16 cases demonstrated red before restoration.

The complete CLI suite passes1133/1133; upstream474/474, affected E2E97/97 and bootstrap1/1 pass. All prior failures remain recorded, including a transient unchanged proof-cleanup file lock and the successful full rerun. No assertion, timeout, concurrency setting or help golden is weakened. Required notice copying exposed one test-only root walker; it now uses the existing shared locator.

Maintenance owner role: Trulic CLI dependency maintenance. The canonical update/retirement procedure is third_party/Spectre.Console.Cli/README.md. Parent accepts the source footprint in exchange for builds without source-archive acquisition or a new feed. Released0.57.2 fails the proven contract; its API migration is unnecessary here. Vendoring ends only after a released package passes the regression checks.

The source, build adapter, runtime closure, strict policy, tests, goldens and documentation require a fresh parent independent review. Local review0/correctionUNUSED; other consumed budgets remain unchanged. No PR, push, external review, message, issue, merge, extra checkout/agent/OS or process kill occurs. Root generated docs/baseline remain unchanged. Usage unavailable.

## Current-main CI and harness composition

The review candidate also composes official main18e0, as authorized before the first review. The original eba implementation/receipts remain unchanged. main1321-integration/ records every incoming path, the three automatic joins, complete project/reference/source ownership, affected native checks and retention limits. The integration adds no runtime/parser/package/SDK policy. Current-head readiness comes from its final receipt; older executions retain their original attribution.

## Bounded current-main checkpoint follow-through

The first full official18e0 E2E run completes48199 cases with three failures: two historical live-fixture root collisions and one new CLI test host-name qualification. Read main1321-integration/routing-correction.md. The corrections archive19 historical inputs with exact source attribution, qualify two System.DateTime calls, and change no runtime/parser/package policy. Focused fresh gates and explicit complete input/IL/reference proof define current readiness; the failed full execution remains a failure. Parent's later merged-main ec102008 input is recorded but NOT adopted; parent reconciliation remains before the first PR/full review. Review0/correctionUNUSED; no external action.

## Completed bounded18e0 checkpoint

See main1321-integration/final-report.md and final-receipt.json. Fresh d5d focused E2E3610/3610, CLI registration/help/vendor840/840,14 portable helper commands,16fallback controls,14external-temp native CLI controls,48-file publish/package closure and two matching rebuilds pass. The original57d full E2E48199/48196pass/3fail remains failed; every failed case passes focused, and complete source/reader/39-image150175-method proof bounds retention of unaffected rows. Original eba1133CLI/474upstream/1bootstrap stays attributed to eba. The final record/taxonomy change adds no compiled implementation and does not restamp existing runtime evidence. Parent must reconcile ec102008 before FIRST full independent review/PR. Review0/correctionUNUSED. No external action; usage unavailable.

## Authorized merged-main EC integration

Pinned ec102008948d939ad2716d10542ed599710bd706 is now the sole new input. See mergedmain-ec102/requirements.md and merge-authorities.json. Main runtime/schema/generated/baseline/CC/numeric authorities survive exact; the entire vendor147-file/two-file-patch/strict registration/license/build seam survives. A792-case dirty merged-source red run has758pass/34expected-observable failures before correcting source CC and mutation wording. Final fresh full CLI/E2E/upstream/bootstrap/native/package evidence follows only after stable composition. All prior executions remain historical, not renamed green. No caller-history feature, rebase/flatten/cascade/push. FIRST review0/correctionUNUSED; no external action; usage unavailable.

## Completed CURRENTMAIN EC implementation

Pinned ec102008 is fully integrated. See mergedmain-ec102/build-report.md, validation.md and final-receipt.json. Fresh unfiltered fullCLI1140/1140, fullE2E48218/48218, upstream474/474, bootstrap1/1, reader31/31,14safe native commands,48-file normal/publish/tool closure and two identical-context rebuilds pass. CEE is the actual compiled source/build/native head;0ea contains only lossless historical-ledger routing and the fresh fullE2E reader context. Main's687 canonical paths and the156 vendor paths retain exact authorities. The preceding34 expected-output red cases and firstEC fullE2E two citation failures remain failed historical runs, with exact source attribution and a new full green rerun. No skipped tests, weaker assertions, gate exclusions or policy changes.

Ready for parent FIRST FULL independent review of the complete vendor/build/parser/public-contract/integration/test/golden/doc/license/provenance diff. CLIreview0/correctionUNUSED; other budgets consumed unchanged. No more merged-main input is pending for this requested pin. Parent owns all publication/review/CI/merge actions. No external action, rebase, flatten, cascade, extra checkout/agent/OS or process kill. Usage unavailable.
