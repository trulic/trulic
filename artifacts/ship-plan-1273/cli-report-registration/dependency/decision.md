# CLI-REPORT-1 dependency prototype decision

The released upgrade does not fix the contract. A two-file owner correction on the existing0.55.0 source line now passes the contract and upstream tests. Shipping a fork/source build/package replacement still needs the coordinator decision required by the brief. No permanent dependency replacement is installed.

## Exact proposed change

[owner055.patch](owner055.patch):39added/75removed lines across CommandExecutor.cs and CommandTreeParser.cs. Source pin: official package0.55.0 repository commit6f30fcabec457a6e5c10870cefb62fe8259ecb1c. The patch:

- Selects the actual registered default while consuming the existing token stream, after the branch's own positional arguments/options.
- Preserves explicit children and help on ancestors; default help renders the owning branch.
- Deletes both synthetic-argument insertion paths, including the unconditional strict repair loop. It never invents an option value or rewrites the caller's arguments.

The Trulic integration needs only the already accepted UseStrictParsing configuration line and the chosen dependency replacement. Original branch/default/fix registration, Program, command settings and protected Execute APIs can stay unchanged. No second application parser, private marker heuristic or new invocation dispatcher is needed.

owner055-patch-manifest.json records exact original archive-entry hashes, patched disk-byte hashes and normalized-LF hashes separately. apply-owner-patch.py and both pinned upstream archives remain ignored local diagnostics. The unified patch and MIT license are review artifacts, not shipped source vendoring.

## Released alternative

[Official NuGet0.57.2](https://www.nuget.org/packages/Spectre.Console.Cli/0.57.2) pins source9c88a343b8ce622e9fda4e4334b2057d773d90c9 and requires Spectre.Console0.57.2. Console/Testing0.57.2 alignment was tested centrally. The four command Execute overrides also require protected→public migration. This is experimental migration cost, not a reason to prefer a broken model.

The unchanged product does not compile against that API; stable/run.log records four access-modifier errors and zero test execution. An ignored source fixture applies only those API adaptations and the same root registration/strict setting. stable/stable-adapted2.trx executes794rows:98pass/696fail. The original leaf and root-default missing-value controls still execute with an injected value. All690report-help cells differ from the branch page, and the known help-before-boolean control fails. Three authored expectation differences are recorded separately (two diagnostic contexts and empty-equals tokenization). The64real report cases still pass; this does not make the released parser safe.

[Upstream issue82](https://github.com/spectreconsole/spectre.console.cli/issues/82) describes the missing-value defect. The official main commit read equals9c88a343 and retains the insertion loop. The primary PR query returns85(exit-code docs),76(pair defaults),78(required-option diagnostic wording); no verified released correction for this mechanism was found. This is not a claim that every historical version was executed. The GitHub releases API returns404 for the0.57.2 tag; the NuGet metadata and Git tag establish the released package/source pin.

## Proof and limits

| Execution | Exit | Executed/pass/fail | Attribution |
|---|---:|---|---|
| Original0.55 source rebuild, same seven controls |1|7/4/3|Two missing-value no-op executions and lost compile help reproduce red.|
| Restored owner-v2 source, same controls |0|7/7/0|No source/input change except the two owner files; log destinations differ to preserve history.|
| Corrected0.57 owner prototype |0|803/803/0|Focused contract plus existing help goldens; dependency experiment only.|
| Corrected0.55 owner prototype v1 |0|803/803/0|Backport avoids Console/API migration.|
| Corrected0.55 owner prototype v2, complete CLI suite |0|1097/1097/0|Includes all303existing CLI tests plus794new cases.|
| Corrected0.55 upstream net10 suite v2 |0|474/474/0|Upstream assertions/goldens unchanged; ambient culture pinned to invariant English.|

Every TRX row/outcome reconciles with summary counters in receipts/test-counters.json; skips/aborts are zero for these completed runs. Before v2, upstream tests expose eight branch-positional selection regressions plus language-sensitive snapshot failures. Both failed runs and source-v1 patch remain archived. V2 adds the branch-argument distinction; no baseline or assertion is weakened. The690help cells cross leading context/count/spelling/kind/position/alias, with30illegal single-group between cells explicitly omitted. Seven option properties and four shipped command registrations have an independent reflected census. Fifteen malformed/missing/illegal-fix spellings pin whole diagnostics and native -1 exits. Existing root help/version shortcuts remain explicit.

Real row+forall fixtures retain complete TRX/JUnit/Cobertura/checked-proof snapshots, exact artifact sets and counter consistency. No WithoutClaims path or fabricated success is used. Native controls run from a poisoned isolated system with a .git boundary: help-before/between/after, repeated invalid kinds, missing value, illegal fix report, unknown options and root shortcuts all return expected exits and write nothing. The normal Release executable also writes all four requested reports in an isolated real system:2Verified,1coverage line/2hits/0branches,1checked proof. Native runtimeconfig SHA equals the unmodified product's. final-input-hashes.json binds the final native controls/reports and confirms unchanged inputs after execution.

Prototype native/whole outputs, test TRX, original failures, exact source/metadata and commands are in evidence.zip. No new repo-root write-capable experiment, native init execution, process kill, OS setup, timeout/heap/concurrency/analyzer/audit change or external action occurs. The prior accidental root compile stays historical failed-help evidence only. Full product doc/citation/E2E gates and independent review remain required after integration; passing fixture suites do not certify an unchosen shipping route.

## License, footprint and maintenance decision

The pinned Spectre source carries [MIT](owner-LICENSE.md). Preserve its copyright/license notice when distributing source or a compiled derivative. Its existing OpenCli.Sources0.6.0 dependency also declares MIT and compiles its license text. No third-party code is relicensed.

A literal source-build integration carries147CLI project files:135C# files,11resource files and1project, about397KB before the correction, plus license/build metadata, signing resources and the existing OpenCLI source dependency. The behavioral patch remains two files. The source archives, decompiled third-party code, keys and bulk sources remain ignored; none is installed/committed as a runtime dependency.

Recommend retaining the0.55line and approving a repo-owned source-build integration from the pinned archive plus this patch, rather than the unrelated0.57Console/API migration. The coordinator must choose its distribution form:

- Pinned source archive+patch build: small tracked patch/receipt/build script, but CI gains a source acquisition/cache/build surface and must pin every input and license.
- Vendored source project: about147files plus metadata/notices; avoids archive acquisition at build time, but takes ongoing upstream/security and analyzer-policy ownership.
- Maintained fork package: requires an owned package identity/feed/release process, provenance/license/SBOM handling and source/package mapping. No such feed or package is created here.
- Hold for a verified upstream release: no current released fix is demonstrated; this leaves CLI-REPORT-1 incomplete.

Every route needs regression CI, a named maintenance owner and independent source/integration review. Resolve build metadata/Source Link before publication: archive builds currently append the surrounding Trulic checkout SHA to informational version, not the pinned upstream SHA. The upstream0.55 build-tool graph also reports NU1902 for Microsoft.Build.Tasks.Git10.0.201; it is not a runtime dependency and was not suppressed/upgraded. A shipping build must select and validate its build-tool policy explicitly.

Reproducibility is measured locally: two identical explicit net10 Release Rebuild commands yield identical owner DLL SHA7D8BB928FB9302F2EFD7065889B8764BF53FF9F386CB82306546B582506AC78E. A comparison against a different preceding project-reference build context was unequal and remains recorded; no cross-context/platform bit-reproducibility claim is made. That hash matches the owner DLL bound to final native execution. See reproduce.md and receipts/rebuild-owner055-repeat.json.

Product code/central versions are restored byte-identical to pinned775; the normal product/test build passes. Review0; correctionUNUSED. Numeric/CC consumed allowances unchanged. Next: coordinator chooses the permanent dependency route, then integrate, complete affected doc/citation/E2E checks and obtain fresh independent review before PR work. Usage unavailable.
