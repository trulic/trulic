# CI-PROOF-BYTES-1 validation

Published/base head:D44 `d44ba7a0ee291236d313e8598685b2189bd61514`. New runs use dirty test/doc source patches explicitly captured per command. Production source is unchanged;normal builds refresh its metadata to actualD44. No new-head full-core/coverage claim follows.

| Record | Actual result | Evidence |
|---|---|---|
| P1 published Linux red |1140=1116pass/24fail,unchanged statusFAILED |original-evidence.zip;cause.json;run42118578840/job127565215227 |
| P2 independent cause |nine terminators;LF221bytes/CRLF230bytes;all24failures differ only this field |confirm.py/cause.json;original pinned proof/metadata and both fixture byte forms archived |
| P3 local build/red |normal Release0warnings/0errors;37executed/35pass/2fail,nativeexit1 |build-red-status.json;red-status.json;red.trx;exact dirty-source patches |
| P4 correction/green |normal Release0warnings/0errors;37/37pass |build-green-status.json;green-status.json;green.trx |
| P5 full CLI |1177/1177pass;zero fail/skip;catalog and whole method multiplicities agree |full-cli-status.json;full-cli.trx;population-audit.json |
| P6 affected membership |871proof/report/policy rows included in the fresh full run;64real reports retained;all24CIproof routes independently derived |population-audit.json;no duplicate subset run |
| P7 retention |3632source inputs scanned;exact4test/doc inputs changed;7owned runtime modules/33270methods,resources and references equal;other31runtime DLLs byte-equal |retention.json;before/after-managed.json;before-source-inputs.json |
| P8 core coverage |all5old raw inputs byte-identical;old97.70/90.86doublemerge retained under original9472 attribution |retention.json;existing final-native/coverage-result.json/archive |
| P9 final authored readers |69independently expected cases after commit |readers-status.json/nativeTRX identifies exact committed corpus;compiled reader remains unchanged9472 |

Commands run in the prepared39a checkout with normal Release/analyzers,`-m:1 -nr:false -p:UseSharedCompilation=false`,sampled grids,UTC,four threads and unchanged runsettings. No heap/deadline/timeout/concurrency/exclusion/SDK/audit/dependency change. Formatter1.2.1 formats only the changed C# test file. The initial `dotnet csharpier` invocation was unavailable;its failed log/exit remain separate,then the installed csharpier.exe succeeded.

The same private assertion handles real full-registration reports and the LF/CRLF fixture grid.35cells=2valid/33refusals. Every7string JSON fields,wrong raw count,CRLF canonical-count-as-raw,truncated/altered proof,altered query,extra metadata,extra artifact and each3missing artifacts are covered. LF omits canonical-count-as-raw because that value equals its raw count. A separate population check rejects unknown properties/forms. Another fact derives the canonical golden length independently from the pinned proof.

Raw file length equals raw JSON before any display canonicalization. The display uses canonical LF proof bytes;the independently pinned canonical golden changes230to221 for that reason. Production Windows metadata remains230 and Linux metadata remains221. Whole query/proof and every other JSON field remain pinned;wrong sizes are never hidden by normalization. No OS-specific golden fork or arbitrary numeric replacement occurs.

Consumer audit:RegistrationReportTests is the only tracked whole proof-metadata golden consumer. ProofArtifactCommandTests already validates raw length,schema,status,identity and artifact paths;no edit. Generic GoldenFile text normalization remains unchanged. The two testing-guide entries describe this specific oracle rule;runtime/public documentation and schema stay unchanged.

Source/dependency/project/vendor/reference proof retains the earlier full7suite,coverage,upstream,extension,bench,shipping/license/root evidence at their actual sources. Metadata-only hashes/MVID/version stamps are explicit in retention.json. Linux published success/failure records stayD44;local LF fixtures are Windows tests,not a new Linux execution. Parent owns fresh independent delta review,one batched push and required current CI. Copilot review5792796318 has no open issue;no repeat request. CorrectionCONSUMED;no extension inferred. Usage unavailable.
