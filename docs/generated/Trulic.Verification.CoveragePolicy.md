# Module: Trulic.Verification.CoveragePolicy

## Rationale

> Single source of truth for which evidence source coverage credits a
> decision outcome or a line with (#1276): of what reaches it, the
> strongest kind wins, in the order by example, by proof only, sampled
> only, dead, unestablished. A row is an executed example; a proven forall claim
> covers every input of its domain; a sampled one held on the cases it
> ran; a dead outcome is one Z3 proves no legal input reaches, which a
> path some evidence reaches cannot be. Source coverage calls the function
> generated from this module; the C# adapter translates vocabulary only.

## Unions

### `OutcomeEvidence`

The evidence that establishes a decision outcome or a line, strongest
first.

- **`ByExample`** — An executed verify row took it.
- **`ByProofOnly`** — No row took it; the domain of a proven forall claim reaches it.
- **`SampledOnly`** — No row took it and no proof reaches it; a sampled claim's run took it.
- **`Dead`** — Z3 proves that no legal input reaches it, and nothing else does.
- **`Unestablished`** — Nothing establishes it.

## Functions

### `pure EvidenceOf(byRow: Boolean, byProof: Boolean, bySample: Boolean, dead: Boolean): OutcomeEvidence`

The strongest evidence of what reaches one outcome or line: a row
before a proof, a proof before a sample, any of them before a dead
path, and a dead path before nothing (Unestablished).

**Obligations:** Happy paths 2/2

**Verified behaviors:**

- **Evidence precedence over every combination** _[verified]_
  - `(true, true, true, true)` == OutcomeEvidence.ByExample
  - `(true, true, true, false)` == OutcomeEvidence.ByExample
  - `(true, true, false, true)` == OutcomeEvidence.ByExample
  - `(true, true, false, false)` == OutcomeEvidence.ByExample
  - `(true, false, true, true)` == OutcomeEvidence.ByExample
  - `(true, false, true, false)` == OutcomeEvidence.ByExample
  - `(true, false, false, true)` == OutcomeEvidence.ByExample
  - `(true, false, false, false)` == OutcomeEvidence.ByExample
  - `(false, true, true, true)` == OutcomeEvidence.ByProofOnly
  - `(false, true, true, false)` == OutcomeEvidence.ByProofOnly
  - `(false, true, false, true)` == OutcomeEvidence.ByProofOnly
  - `(false, true, false, false)` == OutcomeEvidence.ByProofOnly
  - `(false, false, true, true)` == OutcomeEvidence.SampledOnly
  - `(false, false, true, false)` == OutcomeEvidence.SampledOnly
  - `(false, false, false, true)` == OutcomeEvidence.Dead
  - `(false, false, false, false)` == OutcomeEvidence.Unestablished

## Trust

No trust entries.

