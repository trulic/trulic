# mutation-run schema changelog

## 0.2

Adds the run's measurement facts, so a `--format json` consumer reads what
the console line and the exit code read rather than re-deriving it from the
per-variant outcomes: `UnassessedCount`, `NoIndependentOracleCount`, and
`Loss` (`NoLoss` | `VariantsLost` | `NothingAssessed` | `NothingDerived`).
All three are required.

## 0.1

Initial shape for the `compile mutate --format json` run artifact (ADR-0019):
run-level honesty figures (`EffectiveOracleSize`, `RefusedVerifyRowCount`,
`ExcludedTiers`), the denominator summary, and per-declaration variants with
edit rendering (operator, span, before/after), the native outcome, and the
per-variant honesty counters.
