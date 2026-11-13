# Module: Trulic.Verification.CoveragePolicy

## Rationale

> Single source of truth for which evidence source coverage credits a
> decision outcome or a line with (#1276), and what each kind is worth: of
> what reaches it, the strongest kind wins, in the order by example, by
> proof only, sampled only, unverified only, dead, unestablished. A row is
> an executed example; a proven forall claim covers every input of its
> domain; a sampled one held on the cases it ran; an Unverified row ran the
> code but finished with no judged result (#1281); a dead outcome is one Z3
> proves no legal input reaches, which a path some evidence reaches cannot
> be. The report counts every kind but dead and unestablished; an
> obligation is met by a row, a proof or a sample, not by an Unverified
> row. Source coverage calls the functions generated from this module; the
> C# adapter translates vocabulary only.

## Unions

### `OutcomeEvidence`

The evidence that establishes a decision outcome or a line, strongest
first.

- **`ByExample`** — An executed verify row took it.
- **`ByProofOnly`** — No row took it; the domain of a proven forall claim reaches it.
- **`SampledOnly`** — No row took it and no proof reaches it; a sampled claim's run took it.
- **`UnverifiedOnly`** — No row, proof or sample establishes it; an Unverified row ran it.
- **`Dead`** — Z3 proves that no legal input reaches it, and nothing else does.
- **`Unestablished`** — Nothing establishes it.

## Functions

### `pure EvidenceOf(byRow: Boolean, byProof: Boolean, bySample: Boolean, byUnverified: Boolean, dead: Boolean): OutcomeEvidence`

The strongest evidence of what reaches one outcome or line: a row
before a proof, a proof before a sample, a sample before an Unverified
row, any of them before a dead path, and a dead path before nothing
(Unestablished).

**Verified behaviors:**

- **Evidence precedence over every combination** _[verified]_
  - `(byRow: true, byProof: true, bySample: true, byUnverified: true, dead: true)` == OutcomeEvidence.ByExample
  - `(byRow: true, byProof: true, bySample: true, byUnverified: true, dead: false)` == OutcomeEvidence.ByExample
  - `(byRow: true, byProof: true, bySample: true, byUnverified: false, dead: true)` == OutcomeEvidence.ByExample
  - `(byRow: true, byProof: true, bySample: true, byUnverified: false, dead: false)` == OutcomeEvidence.ByExample
  - `(byRow: true, byProof: true, bySample: false, byUnverified: true, dead: true)` == OutcomeEvidence.ByExample
  - `(byRow: true, byProof: true, bySample: false, byUnverified: true, dead: false)` == OutcomeEvidence.ByExample
  - `(byRow: true, byProof: true, bySample: false, byUnverified: false, dead: true)` == OutcomeEvidence.ByExample
  - `(byRow: true, byProof: true, bySample: false, byUnverified: false, dead: false)` == OutcomeEvidence.ByExample
  - `(byRow: true, byProof: false, bySample: true, byUnverified: true, dead: true)` == OutcomeEvidence.ByExample
  - `(byRow: true, byProof: false, bySample: true, byUnverified: true, dead: false)` == OutcomeEvidence.ByExample
  - `(byRow: true, byProof: false, bySample: true, byUnverified: false, dead: true)` == OutcomeEvidence.ByExample
  - `(byRow: true, byProof: false, bySample: true, byUnverified: false, dead: false)` == OutcomeEvidence.ByExample
  - `(byRow: true, byProof: false, bySample: false, byUnverified: true, dead: true)` == OutcomeEvidence.ByExample
  - `(byRow: true, byProof: false, bySample: false, byUnverified: true, dead: false)` == OutcomeEvidence.ByExample
  - `(byRow: true, byProof: false, bySample: false, byUnverified: false, dead: true)` == OutcomeEvidence.ByExample
  - `(byRow: true, byProof: false, bySample: false, byUnverified: false, dead: false)` == OutcomeEvidence.ByExample
  - `(byRow: false, byProof: true, bySample: true, byUnverified: true, dead: true)` == OutcomeEvidence.ByProofOnly
  - `(byRow: false, byProof: true, bySample: true, byUnverified: true, dead: false)` == OutcomeEvidence.ByProofOnly
  - `(byRow: false, byProof: true, bySample: true, byUnverified: false, dead: true)` == OutcomeEvidence.ByProofOnly
  - `(byRow: false, byProof: true, bySample: true, byUnverified: false, dead: false)` == OutcomeEvidence.ByProofOnly
  - `(byRow: false, byProof: true, bySample: false, byUnverified: true, dead: true)` == OutcomeEvidence.ByProofOnly
  - `(byRow: false, byProof: true, bySample: false, byUnverified: true, dead: false)` == OutcomeEvidence.ByProofOnly
  - `(byRow: false, byProof: true, bySample: false, byUnverified: false, dead: true)` == OutcomeEvidence.ByProofOnly
  - `(byRow: false, byProof: true, bySample: false, byUnverified: false, dead: false)` == OutcomeEvidence.ByProofOnly
  - `(byRow: false, byProof: false, bySample: true, byUnverified: true, dead: true)` == OutcomeEvidence.SampledOnly
  - `(byRow: false, byProof: false, bySample: true, byUnverified: true, dead: false)` == OutcomeEvidence.SampledOnly
  - `(byRow: false, byProof: false, bySample: true, byUnverified: false, dead: true)` == OutcomeEvidence.SampledOnly
  - `(byRow: false, byProof: false, bySample: true, byUnverified: false, dead: false)` == OutcomeEvidence.SampledOnly
  - `(byRow: false, byProof: false, bySample: false, byUnverified: true, dead: true)` == OutcomeEvidence.UnverifiedOnly
  - `(byRow: false, byProof: false, bySample: false, byUnverified: true, dead: false)` == OutcomeEvidence.UnverifiedOnly
  - `(byRow: false, byProof: false, bySample: false, byUnverified: false, dead: true)` == OutcomeEvidence.Dead
  - `(byRow: false, byProof: false, bySample: false, byUnverified: false, dead: false)` == OutcomeEvidence.Unestablished

**Evidence:** 10 outcomes · 10 by rows · CC 6

**Mutation:** 15 variants · 15 by rows

### `pure CountsInReport(evidence: OutcomeEvidence): Boolean`

Whether a coverage report counts an outcome or a line with this
evidence as covered: what ran, ran.

**Verified behaviors:**

- **Report credit per evidence kind** _[verified]_
  - `OutcomeEvidence.ByExample` == true
  - `OutcomeEvidence.ByProofOnly` == true
  - `OutcomeEvidence.SampledOnly` == true
  - `OutcomeEvidence.UnverifiedOnly` == true
  - `OutcomeEvidence.Dead` == false
  - `OutcomeEvidence.Unestablished` == false

**Evidence:** 3 outcomes · 3 by rows · CC 3

**Mutation:** 3 variants · 3 by rows

### `pure MeetsObligation(evidence: OutcomeEvidence): Boolean`

Whether evidence of this kind meets a coverage obligation. An Unverified
row meets none: a crash is no evidence of the outcome's result.

**Verified behaviors:**

- **Obligation credit per evidence kind** _[verified]_
  - `OutcomeEvidence.ByExample` == true
  - `OutcomeEvidence.ByProofOnly` == true
  - `OutcomeEvidence.SampledOnly` == true
  - `OutcomeEvidence.UnverifiedOnly` == false
  - `OutcomeEvidence.Dead` == false
  - `OutcomeEvidence.Unestablished` == false

**Evidence:** 4 outcomes · 4 by rows · CC 4

**Mutation:** 4 variants · 4 by rows

## Module evidence

**Evidence:** 17 outcomes · 17 by rows · CC 13

**Mutation:** 22 variants · 22 by rows

## Trust

No trust entries.

