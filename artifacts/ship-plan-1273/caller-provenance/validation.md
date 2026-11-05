# Validation

All commands use this prepared worktree, native Windows .NET SDK 10.0.400, Release, TRULIC_GRIDS=sampled and DOTNET_PROCESSOR_COUNT=4. Normal analyzers remain enabled. Test projects run separately with -m:1 -nr:false; all post-red builds also use -p:UseSharedCompilation=false. Every process exit is captured immediately in <run>.exit. Each TRX's per-test outcomes are reconciled against its counters in [the lossless native-counts archive](native-counts.json.gz.hex); correction-14207/historical-routing.json records exact bytes and hashes.

Base is 2be30580. Runs execute the local dirty implementation; they are not clean-base measurements. production-tree.txt records the staged source tree before artifact reports. Earlier failed builds and test runs retain their original reports. None is relabelled as final-head evidence.

Commands: dotnet test src/<project> -c Release --filter <filter> --logger 'trx;LogFileName=<id>.trx' --results-directory artifacts/ship-plan-1273/caller-provenance -m:1 -nr:false -p:UseSharedCompilation=false.

| ID | Project / filter | Purpose |
|---|---|---|
| red | Trulic.Lsp.Tests / AnEditOfTheCallersRow_RefreshesTheCalleesFile | Exactly one test fails on unchanged production wording before the fix. |
| verification-final2 | Trulic.Verification.Tests / CallerContextTests, CallerRowsTests, OutcomeObligationTests | Owner, history, secret metadata and existing subject-only credit. |
| context-completion | Trulic.Verification.Tests / CallerContextTests | Adds exact prune population assertions after the prior owner run. |
| editor-completion | Trulic.Lsp.Tests / CallerRowGatingTests, SuggestedRowQuickFixTests, VerificationSchedulerConcurrencyTests | Whole populations, checked/transition labels, fix target, lifecycle. |
| [cli-final2](cli-final2.trx.gz.hex) | Trulic.Cli.Tests / CallerProvenanceTests, CompileFixCommandTests | Independent CLI processes, repeat failure and whole callee fix. |
| compiler-docs | Trulic.Compiler.Tests / DocArtifactSchemaTests, DocEvidenceTests, DocumentationObligationPresentationTests | Artifact and obligation presentation compatibility. |
| e2e-docs | Trulic.Compiler.Tests.E2E / CitationIntegrityTests, ProseSeverityClaimTests, DocsSnippetsCompilationTests | Documentation references, restricted severity claims and snippets. |

Earlier exploratory records: editor is an analyzer rejection (cancellation token argument order). verification is a fixture failure (private import). verification2 exposes a test's escaped-JSON version replacement error. editor3 exposes the checked-owner message expectation that the new contract changes. cli is an analyzer rejection (Async suffix). verification-final exposes a fixture missing its Secret tag declaration. These are corrected without disabling analyzers or weakening expected outcomes. Their logs/exits remain in this directory.

The manual CLI runs cli-before, cli-after and cli-repeat execute separate trulic.dll processes over the original two-module acceptance fixture. All exit 1 for the expected outstanding TRULIC3005 errors. The before diagnostic population is high Clamp plus Other; the after/repeat population is low Clamp with Price/price/7:5 plus unchanged Other. These are one-off observations; CallerProvenanceTests supplies permanent independent-process coverage.

The CLI build exits zero with no warnings/errors. git diff --check passes. No source language, generator output, dogfooded policy or dependency changes occur. The full native gate is intentionally pending parent-approved CP1/CP2 integration, as required by the brief. Other OS execution, publication, Copilot, CI and merge are outside this phase; none is claimed.

The focused selections are not a full Cartesian grid. The build report names their population and limits. Usage telemetry is unavailable.

Evidence format follow-up: the original e2e-docs.trx bytes now live in e2e-docs.trx.gz.hex, with archive-manifest.json. The raw XML embeds negative citation fixtures and cannot remain an authored tracked surface. The decoded bytes and original hashes are unchanged. round1/validation.md records the gate failure and successful rerun; first-phase measurements are not relabelled.

Authorized evidence routing: only cli-final2.trx and native-counts.json move to their same-name .gz.hex envelopes. Decode hex then gzip; the uncompressed original records and source attribution remain unchanged. See [routing receipts](correction-14207/historical-routing.json). Historical reviews refer to original run IDs; use these archive routes for their underlying records.
