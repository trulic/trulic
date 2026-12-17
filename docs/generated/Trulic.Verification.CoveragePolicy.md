# Module: Trulic.Verification.CoveragePolicy

_Project: `src/Trulic.Verification`_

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

**Claims:** verified

## Functions

<a id="/declarations/function/45766964656e63654f66"></a>

### `pure EvidenceOf`(byRow: `Boolean`, byProof: `Boolean`, bySample: `Boolean`, byUnverified: `Boolean`, dead: `Boolean`): [OutcomeEvidence](Trulic.Verification.CoveragePolicy.md#/declarations/union/4f7574636f6d6545766964656e6365)

The strongest evidence of what reaches one outcome or line: a row
before a proof, a proof before a sample, a sample before an Unverified
row, any of them before a dead path, and a dead path before nothing
(Unestablished).

**Rule:**

<details><summary>Source</summary>

```trulic
{
    if (byRow) {
        return OutcomeEvidence.ByExample
    } else if (byProof) {
        return OutcomeEvidence.ByProofOnly
    } else if (bySample) {
        return OutcomeEvidence.SampledOnly
    } else if (byUnverified) {
        return OutcomeEvidence.UnverifiedOnly
    } else if (dead) {
        return OutcomeEvidence.Dead
    }
    return OutcomeEvidence.Unestablished
}
```

</details>

**Verified behaviors:**

- **Evidence precedence over every combination** _[verified]_ — listed examples checked
  - `(byRow: true, byProof: true, bySample: true, byUnverified: true, dead: true)` == OutcomeEvidence.ByExample _[verified]_ — returned a value
  - `(byRow: true, byProof: true, bySample: true, byUnverified: true, dead: false)` == OutcomeEvidence.ByExample _[verified]_ — returned a value
  - `(byRow: true, byProof: true, bySample: true, byUnverified: false, dead: true)` == OutcomeEvidence.ByExample _[verified]_ — returned a value
  - `(byRow: true, byProof: true, bySample: true, byUnverified: false, dead: false)` == OutcomeEvidence.ByExample _[verified]_ — returned a value
  - `(byRow: true, byProof: true, bySample: false, byUnverified: true, dead: true)` == OutcomeEvidence.ByExample _[verified]_ — returned a value
  - `(byRow: true, byProof: true, bySample: false, byUnverified: true, dead: false)` == OutcomeEvidence.ByExample _[verified]_ — returned a value
  - `(byRow: true, byProof: true, bySample: false, byUnverified: false, dead: true)` == OutcomeEvidence.ByExample _[verified]_ — returned a value
  - `(byRow: true, byProof: true, bySample: false, byUnverified: false, dead: false)` == OutcomeEvidence.ByExample _[verified]_ — returned a value
  - `(byRow: true, byProof: false, bySample: true, byUnverified: true, dead: true)` == OutcomeEvidence.ByExample _[verified]_ — returned a value
  - `(byRow: true, byProof: false, bySample: true, byUnverified: true, dead: false)` == OutcomeEvidence.ByExample _[verified]_ — returned a value
  - `(byRow: true, byProof: false, bySample: true, byUnverified: false, dead: true)` == OutcomeEvidence.ByExample _[verified]_ — returned a value
  - `(byRow: true, byProof: false, bySample: true, byUnverified: false, dead: false)` == OutcomeEvidence.ByExample _[verified]_ — returned a value
  - `(byRow: true, byProof: false, bySample: false, byUnverified: true, dead: true)` == OutcomeEvidence.ByExample _[verified]_ — returned a value
  - `(byRow: true, byProof: false, bySample: false, byUnverified: true, dead: false)` == OutcomeEvidence.ByExample _[verified]_ — returned a value
  - `(byRow: true, byProof: false, bySample: false, byUnverified: false, dead: true)` == OutcomeEvidence.ByExample _[verified]_ — returned a value
  - `(byRow: true, byProof: false, bySample: false, byUnverified: false, dead: false)` == OutcomeEvidence.ByExample _[verified]_ — returned a value
  - `(byRow: false, byProof: true, bySample: true, byUnverified: true, dead: true)` == OutcomeEvidence.ByProofOnly _[verified]_ — returned a value
  - `(byRow: false, byProof: true, bySample: true, byUnverified: true, dead: false)` == OutcomeEvidence.ByProofOnly _[verified]_ — returned a value
  - `(byRow: false, byProof: true, bySample: true, byUnverified: false, dead: true)` == OutcomeEvidence.ByProofOnly _[verified]_ — returned a value
  - `(byRow: false, byProof: true, bySample: true, byUnverified: false, dead: false)` == OutcomeEvidence.ByProofOnly _[verified]_ — returned a value
  - `(byRow: false, byProof: true, bySample: false, byUnverified: true, dead: true)` == OutcomeEvidence.ByProofOnly _[verified]_ — returned a value
  - `(byRow: false, byProof: true, bySample: false, byUnverified: true, dead: false)` == OutcomeEvidence.ByProofOnly _[verified]_ — returned a value
  - `(byRow: false, byProof: true, bySample: false, byUnverified: false, dead: true)` == OutcomeEvidence.ByProofOnly _[verified]_ — returned a value
  - `(byRow: false, byProof: true, bySample: false, byUnverified: false, dead: false)` == OutcomeEvidence.ByProofOnly _[verified]_ — returned a value
  - `(byRow: false, byProof: false, bySample: true, byUnverified: true, dead: true)` == OutcomeEvidence.SampledOnly _[verified]_ — returned a value
  - `(byRow: false, byProof: false, bySample: true, byUnverified: true, dead: false)` == OutcomeEvidence.SampledOnly _[verified]_ — returned a value
  - `(byRow: false, byProof: false, bySample: true, byUnverified: false, dead: true)` == OutcomeEvidence.SampledOnly _[verified]_ — returned a value
  - `(byRow: false, byProof: false, bySample: true, byUnverified: false, dead: false)` == OutcomeEvidence.SampledOnly _[verified]_ — returned a value
  - `(byRow: false, byProof: false, bySample: false, byUnverified: true, dead: true)` == OutcomeEvidence.UnverifiedOnly _[verified]_ — returned a value
  - `(byRow: false, byProof: false, bySample: false, byUnverified: true, dead: false)` == OutcomeEvidence.UnverifiedOnly _[verified]_ — returned a value
  - `(byRow: false, byProof: false, bySample: false, byUnverified: false, dead: true)` == OutcomeEvidence.Dead _[verified]_ — returned a value
  - `(byRow: false, byProof: false, bySample: false, byUnverified: false, dead: false)` == OutcomeEvidence.Unestablished _[verified]_ — returned a value

**Evidence:** 10 outcomes · 10 by rows · CC 6

**Mutation:** 15 variants · 15 by rows

<a id="/declarations/function/436f756e7473496e5265706f7274"></a>

### `pure CountsInReport`(evidence: [OutcomeEvidence](Trulic.Verification.CoveragePolicy.md#/declarations/union/4f7574636f6d6545766964656e6365)): `Boolean`

Whether a coverage report counts an outcome or a line with this
evidence as covered: what ran, ran.

**Rule:** cases of `evidence`

| case | result | shown by |
|---|---|---|
| `Dead` | `false` | ["Report credit per evidence kind", row 5](Trulic.Verification.CoveragePolicy.md#/functions/CountsInReport/verify/1/row/5) |
| `Unestablished` | `false` | ["Report credit per evidence kind", row 6](Trulic.Verification.CoveragePolicy.md#/functions/CountsInReport/verify/1/row/6) |
| `_` | `true` | ["Report credit per evidence kind", row 1](Trulic.Verification.CoveragePolicy.md#/functions/CountsInReport/verify/1/row/1), ["Report credit per evidence kind", row 2](Trulic.Verification.CoveragePolicy.md#/functions/CountsInReport/verify/1/row/2), ["Report credit per evidence kind", row 3](Trulic.Verification.CoveragePolicy.md#/functions/CountsInReport/verify/1/row/3), ["Report credit per evidence kind", row 4](Trulic.Verification.CoveragePolicy.md#/functions/CountsInReport/verify/1/row/4) |

**Verified behaviors:**

- **Report credit per evidence kind** _[verified]_ — listed examples checked
  - <a id="/functions/CountsInReport/verify/1/row/1"></a>`OutcomeEvidence.ByExample` == true _[verified]_ — returned `true`
  - <a id="/functions/CountsInReport/verify/1/row/2"></a>`OutcomeEvidence.ByProofOnly` == true _[verified]_ — returned `true`
  - <a id="/functions/CountsInReport/verify/1/row/3"></a>`OutcomeEvidence.SampledOnly` == true _[verified]_ — returned `true`
  - <a id="/functions/CountsInReport/verify/1/row/4"></a>`OutcomeEvidence.UnverifiedOnly` == true _[verified]_ — returned `true`
  - <a id="/functions/CountsInReport/verify/1/row/5"></a>`OutcomeEvidence.Dead` == false _[verified]_ — returned `false`
  - <a id="/functions/CountsInReport/verify/1/row/6"></a>`OutcomeEvidence.Unestablished` == false _[verified]_ — returned `false`

**Evidence:** 3 outcomes · 3 by rows · CC 3

**Mutation:** 3 variants · 3 by rows

<a id="/declarations/function/4d656574734f626c69676174696f6e"></a>

### `pure MeetsObligation`(evidence: [OutcomeEvidence](Trulic.Verification.CoveragePolicy.md#/declarations/union/4f7574636f6d6545766964656e6365)): `Boolean`

Whether evidence of this kind meets a coverage obligation. An Unverified
row meets none: a crash is no evidence of the outcome's result.

**Rule:** cases of `evidence`

| case | result | shown by |
|---|---|---|
| `ByExample` | `true` | ["Obligation credit per evidence kind", row 1](Trulic.Verification.CoveragePolicy.md#/functions/MeetsObligation/verify/1/row/1) |
| `ByProofOnly` | `true` | ["Obligation credit per evidence kind", row 2](Trulic.Verification.CoveragePolicy.md#/functions/MeetsObligation/verify/1/row/2) |
| `SampledOnly` | `true` | ["Obligation credit per evidence kind", row 3](Trulic.Verification.CoveragePolicy.md#/functions/MeetsObligation/verify/1/row/3) |
| `_` | `false` | ["Obligation credit per evidence kind", row 4](Trulic.Verification.CoveragePolicy.md#/functions/MeetsObligation/verify/1/row/4), ["Obligation credit per evidence kind", row 5](Trulic.Verification.CoveragePolicy.md#/functions/MeetsObligation/verify/1/row/5), ["Obligation credit per evidence kind", row 6](Trulic.Verification.CoveragePolicy.md#/functions/MeetsObligation/verify/1/row/6) |

**Verified behaviors:**

- **Obligation credit per evidence kind** _[verified]_ — listed examples checked
  - <a id="/functions/MeetsObligation/verify/1/row/1"></a>`OutcomeEvidence.ByExample` == true _[verified]_ — returned `true`
  - <a id="/functions/MeetsObligation/verify/1/row/2"></a>`OutcomeEvidence.ByProofOnly` == true _[verified]_ — returned `true`
  - <a id="/functions/MeetsObligation/verify/1/row/3"></a>`OutcomeEvidence.SampledOnly` == true _[verified]_ — returned `true`
  - <a id="/functions/MeetsObligation/verify/1/row/4"></a>`OutcomeEvidence.UnverifiedOnly` == false _[verified]_ — returned `false`
  - <a id="/functions/MeetsObligation/verify/1/row/5"></a>`OutcomeEvidence.Dead` == false _[verified]_ — returned `false`
  - <a id="/functions/MeetsObligation/verify/1/row/6"></a>`OutcomeEvidence.Unestablished` == false _[verified]_ — returned `false`

**Evidence:** 4 outcomes · 4 by rows · CC 4

**Mutation:** 4 variants · 4 by rows

## Unions

<a id="/declarations/union/4f7574636f6d6545766964656e6365"></a>

### `OutcomeEvidence`

The evidence that establishes a decision outcome or a line, strongest
first.

- **`ByExample`** — An executed verify row took it.
- **`ByProofOnly`** — No row took it; the domain of a proven forall claim reaches it.
- **`SampledOnly`** — No row took it and no proof reaches it; a sampled claim's run took it.
- **`UnverifiedOnly`** — No row, proof or sample establishes it; an Unverified row ran it.
- **`Dead`** — Z3 proves that no legal input reaches it, and nothing else does.
- **`Unestablished`** — Nothing establishes it.

## Module evidence

**Evidence:** 17 outcomes · 17 by rows · CC 13

**Mutation:** 22 variants · 22 by rows

## Trust

No trust entries.

