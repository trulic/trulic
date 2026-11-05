# #1282 local build report

Base: b3441358f76d127e98e079656777780375732621. Source identity: source-identity.txt / source.patch.gz. Local implementation only; no PR, push, external write or delegated worker.

## Requirements and evidence

- Optional complexity.max, no default or language syntax: ComplexityConfigTests.ThresholdIsStrictAndOptional and RuntimeAndEditorAgree. Positive Int32 boundaries and malformed section/value cases use the existing config errors and warnings. Integral decimal/exponent notation parity is a demonstrated-red follow-through.
- Shared per-owner threshold, fresh local TRULIC3023, default Warning: EveryOwnerUsesTheSameStrictThreshold covers function, alias, shape, entity, command and fact owners, each below/at/above its threshold. It pins target/kind/CC, location and exact diagnostic counts. CeilingUsesOrdinarySeverityMapping pins the full function message and all five severity states.
- Shared channels: CompileCommandTests.ComplexityCeiling_UsesConfiguredBuildSeverity maps default/warning/error/info/none to exit 0/0/1/0/0; the generator and LSP tests assert their complete new-code severity/count mapping.
- Shared owner population: move DocOutcomeOwners from CodeGen to Analysis with original source location. CheckOwners and TransitionOwners retain their identities. No second owner list, callee expansion, extern pseudo-owner or mutation-evidence rewrite.
- Count correction: demonstrated-red checks (expected 4, actual 1) and transition value (expected 2, actual 1) now use CyclomaticComplexity's evaluated-node walk. Transition guards, checks, targets and updates consume that counter; inherited owners retain their local projected clauses. BranchSites and existing CC tests remain intact. TransitionDecorationTests pins the locally checked decoration's corrected value.
- Cobertura: FunctionCoverage retains source CC from the shared descriptor. Exported classes use it; packages/root sum it. Missing metadata refuses instead of returning zero; an empty report has total zero. CoberturaReport_PinsTheWholeDocument demonstrated red with 0 versus 3 before the exporter fix. FactGroup_ReportsEveryArm_AndProjectIdsStayUnique asserts complete 2/2/1/4 owner values, class/package/root sums and JSON/evidence/module/system agreement, including a zero-outcome command.
- Primary source errors decline the module's ceiling diagnostics while retaining their primary error. Band-3 evidence errors do not remove the source CC lint. No coverage configuration, owner exemption or new syntax.
- Canonical language/coverage/CONTEXT docs, editor schema, generated diagnostic inventories and new policy bootstrap updated. Doc artifact schema is unchanged because emitted fields are unchanged.

## Limits and next action

INTEGRATIONREQUIRED: parent-provided combined approved primary + numeric/evidence head; reconcile TRULIC3023 uniqueness and diagnostic inventories; regenerate root mutation-baseline/docs once; independent review and final integrated native Windows Release gate. No broad final gate ran in this independent phase. Primary transition reachability and SourceFileLocator, persisted mutation fields/verdicts/hash fixes, root docs and baseline remain untouched.

Item review round 0; correction unused; historical ledgers preserved. See validation.md for exact commands, statuses and native reports. Usage telemetry unavailable; no token or cost figures inferred. Entire umbrella remains active.
