# #1282 round 1 repaired build

Repair base 8f41bffe5423518b270104aeeba4d029482b37d0; underlying base b3441358f76d127e98e079656777780375732621. See round1-repair.md for stable C1/C2/C3 dispositions and grid-evidence.md for exact axes/limitations. Original reports and source identity are preserved.

C1 counts local fallback expression decisions once at TransitionOwners. C2 validates exact JSON decimal tokens before bounded Int32 conversion. C3 replaces the six-family self-comparison with a parser-derived independent population, source-marked expectations and omission mutants. Production changes stay in the two existing owners; no new general framework, syntax, owner list or diagnostic is introduced.

Affected native Windows Release checks use normal analyzers. The compiler selection passes 575 tests; the final strengthened grid passes 345. CLI/generator/LSP severity mappings pass 8/5/7. The broad coverage/evidence run passes 226 of 227 with one malformed AST-only fixture; its corrected eight-case fallback selection passes, including complete Cobertura output. The unmodified 223 coverage/evidence cases remain green. Targeted documentation gates pass after byte-preserving native-report archival. Exact commands, failures, provenance and report archives are in validation.md.

Round 1 remains spent; correction unused. This is a repaired local phase, not an approval or final umbrella gate. Next: parent's combined immutable approved integration head, diagnostic reconciliation, root regeneration, scoped re-check and final native Windows Release gate. No push/PR/external requests/subagents. Usage telemetry unavailable.
