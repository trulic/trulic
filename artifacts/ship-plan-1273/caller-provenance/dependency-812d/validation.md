# Native integration validation

Actual immutable build/test source: `20c3a5840b7c8fdbf8bcac8b03057125f1ac0911`. The final evidence descendant preserves these source inputs; it is not a new build or execution head. All native gates use Windows .NET10, normal Release/analyzers, sampled grids, four xUnit threads, processor count4, serial MSBuild, node reuse off and shared compilation off on explicit build commands. Existing in-test build commands remain unchanged. No source/test implementation edit, timeout/heap/concurrency/exclusion reduction or native test retry occurs.

| Gate | Pass / total | Native result |
|---|---:|---|
| Compiler | 12842 | test0, collector0 |
| LSP | 1286 | test0, collector0 |
| CLI | 354 | test0 |
| Explicit CI-colored caller overlap | 24 | test0; GITHUB_ACTIONS/CI true, NO_COLOR absent |
| Verification SMT | 2101 | test0, collector0 |
| Verification rest | 1635 | test0, collector0 |
| E2E | 49215 | test0, collector0 |
| Analyzers | 69 | test0 |
| Framework, including nine dogfood cases | 412 | test0 |

All seven projects execute 67914 unique cases with zero failures/skips. Verification partitions are disjoint and complete. The24 colored-caller cases overlap CLI; they are not added again. The final76 authored-corpus cases overlap E2E and are not added again. That final staged closure requires its own native0/76-case receipt before evidence commit. No old collector or retained test result supplies this current seven-project matrix.

The denominator comes from the independent solution/project census and compiled Fact/DataAttribute enumeration. Actual per-method row counts equal that complete map. All TRX rows, execution IDs, test definitions, outcome/counter mappings, completion states, class/method maps and actual full display-name multisets remain archived. Ordinary list-tests logs are separate: they defer some theory rows and format Unicode differently. `pretest-evidence.md` records that limit and the helper refinements. Synthetic copied-record controls accept1 whole population and reject3 missing/duplicate/outcome mutations. Those controls are not native test cases.

Both ReportGenerator 5.5.11 merges use exactly five fresh collectors and agree on all six totals. Lines: 281922/288524 (97.71%). Branches: 106159/116758 (90.92%). The unchanged bars are97% and 90.5%. Full merge logs preserve generated-source warnings. Smoke output and its independent method census remain in their native receipt.

The full source/path audit, current managed inventory and pre/post output hashes preserve actual version/MVID/configuration distinctions. No arbitrary PE/PDB or package-byte equality claim follows. The current explicit Release child/project builds finish before compiler discovery/test; DLL/PDB prehashes match Release. Both actual launch JSON files are retained without a full-equivalence claim. Earlier R1's original prebuild claim remains withdrawn.

All43 generated/root/baseline blobs equal incoming main. Current JSON inspection is 297 declarations, 622 variants, 192 owners and CC677. No root measurement, baseline update or regeneration occurs. Historical migration counts keep their original execution attribution.

All original failed native/CI runs and healthy diagnostic observations remain. No original callback order, older natural LSP trigger or access-denial cause is proved by this integration. The one parent-owned fresh integration-preservation review and current-head CI remain prerequisites. No external action is taken. See `archive-manifest.json` for lossless raw routes and `final-source-receipt.json` for the final source/authored/runtime reconciliation.

The post-run audit records13 changed files, all under the existing CLI publish directory refreshed by E2E publish routes. All37 normal managed image hashes and all child pretest files remain exact. Both child launch JSON comparisons are false; their whole contents remain. No full launch-configuration equality is claimed. A first hash helper compared uppercase/lowercase SHA text; digest bytes confirm zero managed image differences.
