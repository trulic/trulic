# Native validation

All runs use the existing Windows checkout, .NET10, normal Release/analyzers, sampled grids, four xUnit threads, serial MSBuild, node reuse off and shared compilation off. The source head is 873e6f44b6ed87d29d34b88afd15c74b1a5dbc26. No observer, heap/deadline/concurrency reduction, timeout change, skip, exclusion, cache/ACL/package/global-pool change, process kill, or new checkout occurs.

| Record | Native result | Population and limit |
|---|---|---|
| CI524 supplied log | Linux LSP 1283pass/1fail, exit 1 | exact final Sentinel assertion; no retry |
| instrumented-build | exit 0;0warnings/0errors | dirty instrumentation on524; not normal source |
| instrumented-observation | exit 0;1284pass | exact whole old population; healthy observation only, not gate |
| red-build/red-gated | build 0; test1;0pass/2fail | exploratory sticky-predicate snapshot loss; complete raw failures retained |
| red-condition-build/red-condition-gated | build 0; test1;0pass/2fail | exact original assertion against unchanged helper; test patch committed822abaf1 |
| normal-build | exit 0;0warnings/0errors | actual immutable 873e6f44b6ed87d29d34b88afd15c74b1a5dbc26 |
| normal-native-test/normal-collector | both immediate exit 0;1286pass/0fail/0skip | full TRX rows, summary/counters, unique IDs/definitions, class/method and whole case population reconcile |
| normal-helper-controls | exit 0 expectations | two accepted conditions pass after one read each; never-true fails after unchanged 30 seconds |
| managed audit | exit 0 |37 images; only LSP test methods change;51configs agree; no observer |
| coverage merges | both exit 0 | exact 5 inputs; all 6totals agree;97.71% lines/90.91% branches; bars97/90.5 |
| staged corpus | final76-case closure | the final receipt requires immediate native exit 0, exact old 76-case multiset, whole E2E membership and complete counters before evidence commit |

The raw command arrays, UTC start/end times, tested heads, dirty patch hashes, native statuses, source input inventory and runtime image hashes are archived through `archive-manifest.json`. `normal-native-test.json` records the test process return before any subsequent command; `normal-collector.json` records the collector separately. No old or failed LSP collector enters the current cohort. The final corpus record uses the current filesystem/staged authored tree and explicitly retains its actuala0f3 host build.

The normal LSP denominator is the full previous1284-case population plus exactly two new false/true theory rows. The caller class has26 cases. No previous case disappears. See the complete rows, definitions, class/method maps and independent expected multiset in the counts route.

All old normal failures, healthy instrumented observations, access-denial receipts, distinct R1 launch files and regression reds remain. The exact CI callback/order and older natural timeout/access-denial triggers remain unproven. No passing observation is relabeled as a trigger proof or a normal gate. Parent review and current CI remain separate requirements.

ReportGenerator notes that an ephemeral compiler-test RegexGenerator source file is absent from disk. The retained report still supplies its line/branch records. No record, input, exclusion or threshold is removed. Both merges preserve the same totals; the complete logs retain the warning.
