# CP-PROOFS-1 native validation checkpoint

Published base:61f009c5513d1fcf06fc1d0b494b87a0d65df505. Committed execution source:d3983f276ed3a6d44cec85d3c65284b58d547aef. The source commit contains the bounded repair and canonical documentation. Later evidence commits must preserve every non-artifact input.

Native Windows .NET SDK10.0.400; Release with normal analyzers, sampled grids, DOTNET_PROCESSOR_COUNT4, four xUnit threads and repository runsettings. Serial MSBuild uses -m:1 -nr:false -p:UseSharedCompilation=false. No heap, deadline, timeout, concurrency or exclusion changes. Every native exit is captured immediately. Commands, environment, working directory, source head, times and complete outputs route through [archive-manifest.json](archive-manifest.json).

| Record | Executed | Passed | Failed | Native exit |
|---|---:|---:|---:|---:|
| Normal solution build | not a test run | zero warnings/errors | none | 0 |
| Red CLI matrix, unfixed production | 4 | 2 | 2 | 1 |
| Red original runner matrix, unfixed production | 26 | 24 | 2 | 1 |
| Red expanded runner matrix, unfixed production | 44 | 40 | 4 | 1 |
| Focused working-fix runner | 44 | 44 | 0 | 0 |
| Focused working-fix CLI provenance | 5 | 5 | 0 | 0 |
| Full CLI, committed source | 315 | 315 | 0 | 0 |
| Verification SMT partition, committed source | 2091 | 2091 | 0 | 0 |
| Verification remaining partition, committed source | 1621 | 1621 | 0 | 0 |
| Full LSP, committed source | 1257 | 1255 | 2 | 1 |

The complete current runs execute5284 cases:5282 pass and two fail. The verification partitions are disjoint and total3712. These totals do not add overlapping focused or red runs. The case multisets equal the independently retained complete populations plus exactly four CLI and44 runner cases. All per-test outcomes, unique execution IDs, summary states/counters, class/method populations and immediate exits reconcile. [native-counts.json](native-counts.json) supplies the compact census; the manifest routes complete TRX files and reconciliation data.

The full remaining verification partition includes all13 `CallerContextTests`,41 `CallerRowsTests`,22 `CallerCreditFallbackTests` and44 `RunnerHistoryRootTests`. Full CLI includes five `CallerProvenanceTests` and five `ProofArtifactCommandTests`. All24 `CallerRowGatingTests` pass inside the failed full LSP run. No passing class subset replaces the full LSP gate.

The two failures are `ClosedRerunTests.UnansweredRun_RetriesTheSameHash`, failure inputs2 and3. Both throw TimeoutException at line70, the second fake's Entered wait. The entire nine-case class executes; seven pass. The test source, coordinator implementation and managed bodies are unchanged. This locates the failed observable; it does not establish the cause. The fresh failures remain UNEXPLAINED alongside the retained CP-I2/F2 history. No retry, test weakening, source repair or causal claim follows.

The native exit1 stops the planned serial gate before E2E discovery/execution. The expected full E2E population remains48218. Its refresh is HELD. The previous E2E collector is invalidated by the changed VerifyRunner input. Two fresh verification reports and the failed full LSP report are preserved; the compiler-unit collector remains attributed to actual0c14. No current five-report cohort or coverage threshold PASS exists. Neither merge runs. The old97.70/90.87 result remains historical.

Earlier setup failures remain intact. The initial CLI build failed CA1869 before test execution. The next four-case attempt mixed two incorrect test-oracle columns with two genuine proof-report failures. Disposition.md records the correction before the clean regression red. Working-fix green runs remain attributed to their recorded patch, not silently to a later commit.

The complete source audit proves eight changed non-artifact paths, one production owner,926 unchanged configuration/schema/DSL inputs and43 unchanged raw root hashes. All295 baseline objects,611 whole variants,191 owners CC642,12 whole migrations and13 historical identities retain their exact file contents. No root measurement or regeneration runs. The30-image managed audit finds only the two authorized runner method differences in the three verifier images; all other method bodies, resources and reference identities match. Version/MVID changes remain explicit; this is not whole-binary equality.

All raw logs, TRXs, working sources, patches, source/reader inventories and process observations use lossless gzip-hex archives. Each receipt records uncompressed bytes/SHA256 and encoded bytes/SHA256. Independent reread/decompression verifies complete byte equality before staging. No failed history is removed, and no residual exception or gate exclusion is added.

The bounded authored-corpus check passes all76 cases, exit0. Every row/counter and the complete prior case population agree; corpus-counts.json records the seven-class closure. This is a bounded selection, not the held full E2E run. Parent independent delta review is required before any push. Full LSP, E2E and the refreshed coverage gate remain blockers. Extension1 and the previous correction are CONSUMED; all earlier review counts and budgets remain unchanged. No remote action occurs. Usage is unavailable.
