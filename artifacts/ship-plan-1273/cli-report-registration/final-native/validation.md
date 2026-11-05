# Validation index

Execution source: `9472cd0748ce18586f7623f7aec85e08a053bbf6`; prepared39a checkout only. Source/test/build inputs remain byte-identical to round1 approval. Evidence-only commits do not restamp runtime results.

| Record | Authority / complete output | Status |
|---|---|---|
| N1 normal build | build.log/build.exit; toolchain.json/dotnet-info.txt | Release0warnings/0errors |
| N2 source/project populations | frozen-reviewed-inputs.json; project-population.json; expected-populations.json; catalog-population-comparison.json | 3575 inputs;7 projects;14 named deferred methods add190 rows;no unknown/omitted methods |
| N3 eight suite invocations | suite-status.json; TestResults/*.trx; gate-native-counts.json | 67520 pass; all rows/counters/execution IDs/full method multiplicities agree |
| N4 coverage | coverage-inputs.json; coverage-result.json; coverage-component-census.json; five raw inputs/two raw merges | all6 totals equal;97.70/90.86;unchanged policy |
| N5 extension | extension-commands.jsonl; extension-results.json; extension-audit.json |463pass;17source files;15unchanged snapshots;lint/install/bundle0 |
| N6 benchmarks/helpers | shipping-status.json; gate-benchmark-result.json; helper-retention.json; telemetry-audit.json |39/182;four affected fresh helpers pass;10 prior executions and16 F3 controls retain attribution |
| N7 source/identity/license | gate-receipt.json; runtime-retention.json; upstream-retention.json; source.patch; shipping-test-bindings.json |147upstream files;exact2file39/-75patch;MIT/OpenCLI;474upstream retained atCEE;91compiled checksums match |
| N8 reproducibility/closure | rebuild-hashes.json; shipping-output-manifest.json; cli-closure.log; package-probe.json |two explicit equal DLL/PDB snapshots;normal/test/publish/tool agree;37managed/48selected files;no-solver/generator package pass |
| N9 falsification controls | provenance-negative.json; negative-results/*.trx; raw stdout/stderr |external positive1pass;source and coordinated drift each1expected failure;official original-package shadow refused |
| N10 native contracts | native-final/receipt.json; mergedmain-ec102/native-current/receipt.json; runtime-retention.json |2fresh metadata/shipping controls;12unchanged native controls retainCEE;whole4reports/proof/counters |
| N11 root | root-commands.jsonl; root-before.json; root-result.json; cold/warm whole outputs |43raw/42pages/295objects/611variants unchanged;191owners/CC642;12migrations;actual report-first routes |
| N12 dependency warning | dependency-graph-audit.json; test-compare.log; primary advisory URL |20normal graphs exclude obsolete Git/original CLI/ILCompiler;unchanged main helper NU1903 disclosed |
| N13 committed corpus | final-corpus-status.json/final-corpus-receipt.json and native TRX/log |69 /69 pass on committed b672572b;runtime9472;no source change |

The evidence archive manifest pins raw commands,exits,logs,TRX,coverage,whole root/native outputs,source/reader maps and diagnostic scripts. Publish/package binaries remain local ignored outputs,with full file/entry hashes. Negative fixtures stay outside the checkout. Historical archives remain unchanged.

`reader-corrections.json` names every gate-relevant failed attempt and its exact scope. Intentional negative-control exits remain failures of altered fixtures. Old full48199/3fail,original16/21/189/690/3-control histories,merged34-output red and firstEC2citation failures retain their original receipts. None is relabeled green.

The final corpus pass checks actual committed authored records with the unchanged9472 Release E2E assembly. Its69-method denominator comes from the independent full expected population. Subsequent receipt-only changes need explicit input/source identity;no broad suite repetition follows unchanged code.

Other OS and real Linux process/proc/cgroup/signal/ABBA/trace paths are CI-only. Current published CI and Copilot have not run for this independent CLI change. Round1 APPROVE/correctionUNUSED;usage unavailable.
