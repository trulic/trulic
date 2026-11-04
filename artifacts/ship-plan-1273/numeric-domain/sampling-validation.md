# #1285 sampling validation

Native Windows 10.0.26300, .NET SDK 10.0.400, Release. Each command captures `$LASTEXITCODE` immediately into its matching `.exit`; native TRX counters are checked for executed tests, failures and completion. Local `.log`/`.trx` files remain in this directory; committed native counts/source identity accompany this report. No Ubuntu or root mutation measurement.

## Red proof

| Run | Native result | Unfixed observable |
|---|---|---|
| sampling-red | 2 failed / 2 | Approved SMT-only implementation refuses Decimal division and the actual rank migration variants. These were the initial tests before sampler implementation. |
| sampling-gate-red | 3 failed, 1 passed / 4 | Temporarily restore only MutationGate.cs from approved 97fca while retaining the sampler. Missing sampled warning, ineffective error promotion and false Z3 witness attribution fail; suppression control passes. Restore the recorded gate patch afterwards. |
| sampling-scope-red | 1 failed / 1 | Flat caller function lookup reports EquivalentBySampling for imported private /3 versus caller-private /4. Correct result is Disproved. |
| sampling-payload-red | 1 failed / 1 | Evaluate a propagated foreign rejection payload with the root interpreter: differing /3 and /4 payloads falsely agree. Switch only payload evaluation back to the root interpreter for this control, then restore the declaring-module interpreter. |
| sampling-mapping-red | 1 failed / 1 | Temporarily remove only the sampled verdict arm in MutationPolicy.ApplyEquivalence. The whole 36-cell mapping grid observes Indistinguishable instead of EquivalentBySampling. Restore the arm afterwards. |
| sampling-payload-fault-red | 1 failed / 1 | Known overflow while evaluating a rejection payload incorrectly becomes interpreter loss. The shared-fault test expects EquivalentBySampling and observes Refused. Route payload exceptions through the same known-defect classification as body exceptions. |
| sampling-migration-population-red | 1 failed / 1 | Replace historical row 12 with a duplicate 13 while keeping twelve records. The explicit historical row inventory rejects the silently lost migration member. Restore the fixture afterwards. |

Initial syntax/analysis-invalid fixtures and intentional output-calibration failures are not regression red proof. The first payload fixture missed a rejection verify row; its corrected, analysis-clean fixture supplies the red result above. Throwaway CLI output printers were removed; whole-output assertions remain.

## Commands and green evidence

The final citation and focused runs add `--no-build` after their preceding successful builds. All test invocations use `dotnet test <project> -c Release --filter '<filter>' --logger 'trx;LogFileName=<run>.trx' --results-directory artifacts/ship-plan-1273/numeric-domain`, with stdout/stderr redirected to `<run>.log`.

| Run | Project / full filter | Result |
|---|---|---|
| sampling-affected-final2 | src/Trulic.Verification.Tests/Trulic.Verification.Tests.csproj; FullyQualifiedName~.Mutation\|FullyQualifiedName~.Smt\|FullyQualifiedName~VerificationPolicyCorpusTests | 2287 passed, 0 failed/skipped, exit 0 |
| sampling-cli-final2 | src/Trulic.Cli.Tests/Trulic.Cli.Tests.csproj; FullyQualifiedName~MutationGateTests\|FullyQualifiedName~MutationResults | 48 passed, 0 failed/skipped, exit 0 |
| sampling-final-focused2 | src/Trulic.Verification.Tests/Trulic.Verification.Tests.csproj; FullyQualifiedName~SampledEquivalenceTests\|FullyQualifiedName~MutationPolicyAdapterTests\|FullyQualifiedName~VerificationPolicyCorpusTests | 32 passed, 0 failed/skipped, exit 0 |
| sampling-citations-final2 | src/Trulic.Compiler.Tests.E2E/Trulic.Compiler.Tests.E2E.csproj; FullyQualifiedName~CitationIntegrityTests\|FullyQualifiedName~ProseSeverityClaimTests | 26 passed, 0 failed/skipped, exit 0 |

`dotnet src/Trulic.Cli/bin/Release/net10.0/trulic.dll compile fix --check`: exit 0, Nothing to fix across 36 files. This command writes nothing. `git diff --check`: exit 0.

`dotnet build src/Trulic.Cli/Trulic.Cli.csproj -c Release --no-restore`: exit 0, zero warnings/errors, including the final API comment cleanup.

Earlier affected run: 2281 executed, 2277 passed, four failed. Three expectations required the new sampled-refusal provenance / existing approved shared-fault witness. One scheduler overlap control timed out under concurrent native work. Its immediate focused rerun passed (77/77), and the final full affected run above also passes it. No scheduler code changed or causal repair is claimed. The final affected run includes all original fragment, check-domain, shared-defect, rejection, mapping/count, runner lifecycle and dogfood tests.

The final affected run repeats the complete relevant population after the payload-fault correction and record-field expansion. The final focused run also checks the last test-only strengthening of the historical row and unique-identity inventory. The final CLI run covers diagnostic-code ownership: the CLI consumes the sampler assessment's code rather than restating that decision.

The first citation/prose run executed 26 tests: 23 passed and 3 failed. A new fixed-code warning raise site made TRULIC3006 newly resolvable by that scanner; it then interpreted existing descriptions of Z3 refusal as Error claims and changed its pinned inventory. The final implementation consumes the assessment's diagnostic code at its owner, consistent with existing dynamic verification diagnostics. The scanner does not resolve dynamic codes; no broad prose-severity coverage is claimed for sampled equivalence. The CLI's full-output warning/error/none tests establish that behavior directly. No shared prose scanner/inventory or unrelated language section was changed. A subsequent run also detected one unintended duplicate severity pairing in this report's table; its wording now separates the diagnostic topics. The final citation/prose run passes all 26 tests.

## Reproduction/source attribution

Use the named tests in sampling-build-report.md; they are committed CI assertions. The migration fixture pins original identities/reasons from 013ceae5171cb6b94436da628ec575e9da634c0d and resolves them against current generated variants. It asserts 12 current variants, 8 declarations, two Proved, ten EquivalentBySampling, and each sample's 1000 attempted/compared, zero exclusions/loss, complete boundaries. Retired historical row 6 is separately pinned. Root mutation-baseline.json and generated docs have no phase diff. The two primary 47130d11 SmtEncoder lines were inspected but not applied here.

The final source hashes and all native counter summaries are recorded in sampling-source-identity.json and sampling-native-counts.json. Independent review and integrated root artifact/full gate work remain pending; this evidence covers this mechanism phase only.
