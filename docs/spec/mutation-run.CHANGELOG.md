# mutation-run schema changelog

## 0.7

`ExcludedTiers` names `ForallClaims` in place of `Proofs` and `Conjectures`
(#922). A `verify … forall` claim replaces both `proof` and `conjecture`. The
opt-in tier (`--with-proofs`) re-discharges the claims Z3 proved and the
claims the sampler held, so `ForallClaims` leaves the list under that tier and
only `ModuleVerificationConditions` stays.

## 0.6

Replaces the `EquivalenceUnassessed` Boolean with `EquivalenceAssessment`.
Refused checks now carry the diagnostic code and the precise refusal cause.

## 0.5

Adds `MatchArmResultStep` to the mutation-operation vocabulary. The operation
steps a `match` arm's zero-payload variant result to the next declared
zero-payload variant of the same union.

## 0.4

Adds `CollationCapabilityElision` to the mutation-operation vocabulary. The
operation replaces a contextual linguistic sort with its ordinal form.

## 0.3

Adds `IntrinsicCallReplacement` to the mutation-operation vocabulary. The new
operation identifies a type-preserving replacement of an intrinsic member.

## 0.2

Adds the run's measurement facts, so a `--format json` consumer reads what
the console line and the exit code read rather than re-deriving it from the
per-variant outcomes: `UnassessedCount`, `NoIndependentOracleCount`, and
`Loss` (`NoLoss` | `VariantsLost` | `NothingAssessed` | `NothingDerived`).
All three are required. `Loss` names its members through `$defs/loss`, beside
the other two enum definitions, so a generator reads one definition per
vocabulary.

## 0.1

Initial shape for the `compile mutate --format json` run artifact (ADR-0019):
run-level honesty figures (`EffectiveOracleSize`, `RefusedVerifyRowCount`,
`ExcludedTiers`), the denominator summary, and per-declaration variants with
edit rendering (operator, span, before/after), the native outcome, and the
per-variant honesty counters.
