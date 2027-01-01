# Module: Trulic.Verification.CoveragePolicy

[Source file](../../src/Trulic.Verification/CoveragePolicy.trulic)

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

## Scenarios

- Evidence precedence over every combination · `EvidenceOf` · verified
- Report credit per evidence kind · `CountsInReport` · verified
- Obligation credit per evidence kind · `MeetsObligation` · verified
- each source of line evidence · `ReportLine` · verified

**Evidence in this build** · source `6fbde467a6ef`

- **Build:** passed
- **Examples:** 50 passed ([EvidenceOf](Trulic.Verification.CoveragePolicy.md#/declarations/function/45766964656e63654f66) 32, [CountsInReport](Trulic.Verification.CoveragePolicy.md#/declarations/function/436f756e7473496e5265706f7274) 6, [MeetsObligation](Trulic.Verification.CoveragePolicy.md#/declarations/function/4d656574734f626c69676174696f6e) 6, [ReportLine](Trulic.Verification.CoveragePolicy.md#/declarations/function/5265706f72744c696e65) 6)
- **Claims about all inputs:** none
- **Outcomes:** 22 of 22 with passing evidence (22 by examples: [EvidenceOf](Trulic.Verification.CoveragePolicy.md#/declarations/function/45766964656e63654f66) 10, [CountsInReport](Trulic.Verification.CoveragePolicy.md#/declarations/function/436f756e7473496e5265706f7274) 3, [MeetsObligation](Trulic.Verification.CoveragePolicy.md#/declarations/function/4d656574734f626c69676174696f6e) 4, [ReportLine](Trulic.Verification.CoveragePolicy.md#/declarations/function/5265706f72744c696e65) 5)
- **Would we notice a change?** [27 changes](Trulic.Verification.CoveragePolicy.md#/evidence) · 27 detected
- **Assumptions and limits:** none listed in the trust report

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
  - <a id="/functions/EvidenceOf/verify/1/row/1"></a>`(byRow: true, byProof: true, bySample: true, byUnverified: true, dead: true)` == OutcomeEvidence.ByExample _[verified]_ — returned a value
  - <a id="/functions/EvidenceOf/verify/1/row/2"></a>`(byRow: true, byProof: true, bySample: true, byUnverified: true, dead: false)` == OutcomeEvidence.ByExample _[verified]_ — returned a value
  - <a id="/functions/EvidenceOf/verify/1/row/3"></a>`(byRow: true, byProof: true, bySample: true, byUnverified: false, dead: true)` == OutcomeEvidence.ByExample _[verified]_ — returned a value
  - <a id="/functions/EvidenceOf/verify/1/row/4"></a>`(byRow: true, byProof: true, bySample: true, byUnverified: false, dead: false)` == OutcomeEvidence.ByExample _[verified]_ — returned a value
  - <a id="/functions/EvidenceOf/verify/1/row/5"></a>`(byRow: true, byProof: true, bySample: false, byUnverified: true, dead: true)` == OutcomeEvidence.ByExample _[verified]_ — returned a value
  - <a id="/functions/EvidenceOf/verify/1/row/6"></a>`(byRow: true, byProof: true, bySample: false, byUnverified: true, dead: false)` == OutcomeEvidence.ByExample _[verified]_ — returned a value
  - <a id="/functions/EvidenceOf/verify/1/row/7"></a>`(byRow: true, byProof: true, bySample: false, byUnverified: false, dead: true)` == OutcomeEvidence.ByExample _[verified]_ — returned a value
  - <a id="/functions/EvidenceOf/verify/1/row/8"></a>`(byRow: true, byProof: true, bySample: false, byUnverified: false, dead: false)` == OutcomeEvidence.ByExample _[verified]_ — returned a value
  - <a id="/functions/EvidenceOf/verify/1/row/9"></a>`(byRow: true, byProof: false, bySample: true, byUnverified: true, dead: true)` == OutcomeEvidence.ByExample _[verified]_ — returned a value
  - <a id="/functions/EvidenceOf/verify/1/row/10"></a>`(byRow: true, byProof: false, bySample: true, byUnverified: true, dead: false)` == OutcomeEvidence.ByExample _[verified]_ — returned a value
  - <a id="/functions/EvidenceOf/verify/1/row/11"></a>`(byRow: true, byProof: false, bySample: true, byUnverified: false, dead: true)` == OutcomeEvidence.ByExample _[verified]_ — returned a value
  - <a id="/functions/EvidenceOf/verify/1/row/12"></a>`(byRow: true, byProof: false, bySample: true, byUnverified: false, dead: false)` == OutcomeEvidence.ByExample _[verified]_ — returned a value
  - <a id="/functions/EvidenceOf/verify/1/row/13"></a>`(byRow: true, byProof: false, bySample: false, byUnverified: true, dead: true)` == OutcomeEvidence.ByExample _[verified]_ — returned a value
  - <a id="/functions/EvidenceOf/verify/1/row/14"></a>`(byRow: true, byProof: false, bySample: false, byUnverified: true, dead: false)` == OutcomeEvidence.ByExample _[verified]_ — returned a value
  - <a id="/functions/EvidenceOf/verify/1/row/15"></a>`(byRow: true, byProof: false, bySample: false, byUnverified: false, dead: true)` == OutcomeEvidence.ByExample _[verified]_ — returned a value
  - <a id="/functions/EvidenceOf/verify/1/row/16"></a>`(byRow: true, byProof: false, bySample: false, byUnverified: false, dead: false)` == OutcomeEvidence.ByExample _[verified]_ — returned a value
  - <a id="/functions/EvidenceOf/verify/1/row/17"></a>`(byRow: false, byProof: true, bySample: true, byUnverified: true, dead: true)` == OutcomeEvidence.ByProofOnly _[verified]_ — returned a value
  - <a id="/functions/EvidenceOf/verify/1/row/18"></a>`(byRow: false, byProof: true, bySample: true, byUnverified: true, dead: false)` == OutcomeEvidence.ByProofOnly _[verified]_ — returned a value
  - <a id="/functions/EvidenceOf/verify/1/row/19"></a>`(byRow: false, byProof: true, bySample: true, byUnverified: false, dead: true)` == OutcomeEvidence.ByProofOnly _[verified]_ — returned a value
  - <a id="/functions/EvidenceOf/verify/1/row/20"></a>`(byRow: false, byProof: true, bySample: true, byUnverified: false, dead: false)` == OutcomeEvidence.ByProofOnly _[verified]_ — returned a value
  - <a id="/functions/EvidenceOf/verify/1/row/21"></a>`(byRow: false, byProof: true, bySample: false, byUnverified: true, dead: true)` == OutcomeEvidence.ByProofOnly _[verified]_ — returned a value
  - <a id="/functions/EvidenceOf/verify/1/row/22"></a>`(byRow: false, byProof: true, bySample: false, byUnverified: true, dead: false)` == OutcomeEvidence.ByProofOnly _[verified]_ — returned a value
  - <a id="/functions/EvidenceOf/verify/1/row/23"></a>`(byRow: false, byProof: true, bySample: false, byUnverified: false, dead: true)` == OutcomeEvidence.ByProofOnly _[verified]_ — returned a value
  - <a id="/functions/EvidenceOf/verify/1/row/24"></a>`(byRow: false, byProof: true, bySample: false, byUnverified: false, dead: false)` == OutcomeEvidence.ByProofOnly _[verified]_ — returned a value
  - <a id="/functions/EvidenceOf/verify/1/row/25"></a>`(byRow: false, byProof: false, bySample: true, byUnverified: true, dead: true)` == OutcomeEvidence.SampledOnly _[verified]_ — returned a value
  - <a id="/functions/EvidenceOf/verify/1/row/26"></a>`(byRow: false, byProof: false, bySample: true, byUnverified: true, dead: false)` == OutcomeEvidence.SampledOnly _[verified]_ — returned a value
  - <a id="/functions/EvidenceOf/verify/1/row/27"></a>`(byRow: false, byProof: false, bySample: true, byUnverified: false, dead: true)` == OutcomeEvidence.SampledOnly _[verified]_ — returned a value
  - <a id="/functions/EvidenceOf/verify/1/row/28"></a>`(byRow: false, byProof: false, bySample: true, byUnverified: false, dead: false)` == OutcomeEvidence.SampledOnly _[verified]_ — returned a value
  - <a id="/functions/EvidenceOf/verify/1/row/29"></a>`(byRow: false, byProof: false, bySample: false, byUnverified: true, dead: true)` == OutcomeEvidence.UnverifiedOnly _[verified]_ — returned a value
  - <a id="/functions/EvidenceOf/verify/1/row/30"></a>`(byRow: false, byProof: false, bySample: false, byUnverified: true, dead: false)` == OutcomeEvidence.UnverifiedOnly _[verified]_ — returned a value
  - <a id="/functions/EvidenceOf/verify/1/row/31"></a>`(byRow: false, byProof: false, bySample: false, byUnverified: false, dead: true)` == OutcomeEvidence.Dead _[verified]_ — returned a value
  - <a id="/functions/EvidenceOf/verify/1/row/32"></a>`(byRow: false, byProof: false, bySample: false, byUnverified: false, dead: false)` == OutcomeEvidence.Unestablished _[verified]_ — returned a value

**Evidence:** 10 outcomes · 10 by rows · CC 6

**Mutation:** 15 changes · 15 caught by examples

- `(byRow: Boolean, byProof: Boolean) -> (byProof: Boolean, byRow: Boolean)` (occurrence 1) caught by `Trulic.Verification.CoveragePolicy.EvidenceOf` ["Evidence precedence over every combination", row 10](Trulic.Verification.CoveragePolicy.md#/functions/EvidenceOf/verify/1/row/10), `Trulic.Verification.CoveragePolicy.EvidenceOf` ["Evidence precedence over every combination", row 11](Trulic.Verification.CoveragePolicy.md#/functions/EvidenceOf/verify/1/row/11), `Trulic.Verification.CoveragePolicy.EvidenceOf` ["Evidence precedence over every combination", row 12](Trulic.Verification.CoveragePolicy.md#/functions/EvidenceOf/verify/1/row/12), `Trulic.Verification.CoveragePolicy.EvidenceOf` ["Evidence precedence over every combination", row 13](Trulic.Verification.CoveragePolicy.md#/functions/EvidenceOf/verify/1/row/13), `Trulic.Verification.CoveragePolicy.EvidenceOf` ["Evidence precedence over every combination", row 14](Trulic.Verification.CoveragePolicy.md#/functions/EvidenceOf/verify/1/row/14), `Trulic.Verification.CoveragePolicy.EvidenceOf` ["Evidence precedence over every combination", row 15](Trulic.Verification.CoveragePolicy.md#/functions/EvidenceOf/verify/1/row/15), `Trulic.Verification.CoveragePolicy.EvidenceOf` ["Evidence precedence over every combination", row 16](Trulic.Verification.CoveragePolicy.md#/functions/EvidenceOf/verify/1/row/16), `Trulic.Verification.CoveragePolicy.EvidenceOf` ["Evidence precedence over every combination", row 17](Trulic.Verification.CoveragePolicy.md#/functions/EvidenceOf/verify/1/row/17), `Trulic.Verification.CoveragePolicy.EvidenceOf` ["Evidence precedence over every combination", row 18](Trulic.Verification.CoveragePolicy.md#/functions/EvidenceOf/verify/1/row/18), `Trulic.Verification.CoveragePolicy.EvidenceOf` ["Evidence precedence over every combination", row 19](Trulic.Verification.CoveragePolicy.md#/functions/EvidenceOf/verify/1/row/19), `Trulic.Verification.CoveragePolicy.EvidenceOf` ["Evidence precedence over every combination", row 20](Trulic.Verification.CoveragePolicy.md#/functions/EvidenceOf/verify/1/row/20), `Trulic.Verification.CoveragePolicy.EvidenceOf` ["Evidence precedence over every combination", row 21](Trulic.Verification.CoveragePolicy.md#/functions/EvidenceOf/verify/1/row/21), `Trulic.Verification.CoveragePolicy.EvidenceOf` ["Evidence precedence over every combination", row 22](Trulic.Verification.CoveragePolicy.md#/functions/EvidenceOf/verify/1/row/22), `Trulic.Verification.CoveragePolicy.EvidenceOf` ["Evidence precedence over every combination", row 23](Trulic.Verification.CoveragePolicy.md#/functions/EvidenceOf/verify/1/row/23), `Trulic.Verification.CoveragePolicy.EvidenceOf` ["Evidence precedence over every combination", row 24](Trulic.Verification.CoveragePolicy.md#/functions/EvidenceOf/verify/1/row/24), `Trulic.Verification.CoveragePolicy.EvidenceOf` ["Evidence precedence over every combination", row 9](Trulic.Verification.CoveragePolicy.md#/functions/EvidenceOf/verify/1/row/9)
- `(byProof: Boolean, bySample: Boolean) -> (bySample: Boolean, byProof: Boolean)` (occurrence 1) caught by `Trulic.Verification.CoveragePolicy.EvidenceOf` ["Evidence precedence over every combination", row 21](Trulic.Verification.CoveragePolicy.md#/functions/EvidenceOf/verify/1/row/21), `Trulic.Verification.CoveragePolicy.EvidenceOf` ["Evidence precedence over every combination", row 22](Trulic.Verification.CoveragePolicy.md#/functions/EvidenceOf/verify/1/row/22), `Trulic.Verification.CoveragePolicy.EvidenceOf` ["Evidence precedence over every combination", row 23](Trulic.Verification.CoveragePolicy.md#/functions/EvidenceOf/verify/1/row/23), `Trulic.Verification.CoveragePolicy.EvidenceOf` ["Evidence precedence over every combination", row 24](Trulic.Verification.CoveragePolicy.md#/functions/EvidenceOf/verify/1/row/24), `Trulic.Verification.CoveragePolicy.EvidenceOf` ["Evidence precedence over every combination", row 25](Trulic.Verification.CoveragePolicy.md#/functions/EvidenceOf/verify/1/row/25), `Trulic.Verification.CoveragePolicy.EvidenceOf` ["Evidence precedence over every combination", row 26](Trulic.Verification.CoveragePolicy.md#/functions/EvidenceOf/verify/1/row/26), `Trulic.Verification.CoveragePolicy.EvidenceOf` ["Evidence precedence over every combination", row 27](Trulic.Verification.CoveragePolicy.md#/functions/EvidenceOf/verify/1/row/27), `Trulic.Verification.CoveragePolicy.EvidenceOf` ["Evidence precedence over every combination", row 28](Trulic.Verification.CoveragePolicy.md#/functions/EvidenceOf/verify/1/row/28)
- `(bySample: Boolean, byUnverified: Boolean) -> (byUnverified: Boolean, bySample: Boolean)` (occurrence 1) caught by `Trulic.Verification.CoveragePolicy.EvidenceOf` ["Evidence precedence over every combination", row 27](Trulic.Verification.CoveragePolicy.md#/functions/EvidenceOf/verify/1/row/27), `Trulic.Verification.CoveragePolicy.EvidenceOf` ["Evidence precedence over every combination", row 28](Trulic.Verification.CoveragePolicy.md#/functions/EvidenceOf/verify/1/row/28), `Trulic.Verification.CoveragePolicy.EvidenceOf` ["Evidence precedence over every combination", row 29](Trulic.Verification.CoveragePolicy.md#/functions/EvidenceOf/verify/1/row/29), `Trulic.Verification.CoveragePolicy.EvidenceOf` ["Evidence precedence over every combination", row 30](Trulic.Verification.CoveragePolicy.md#/functions/EvidenceOf/verify/1/row/30)
- `(byUnverified: Boolean, dead: Boolean) -> (dead: Boolean, byUnverified: Boolean)` (occurrence 1) caught by `Trulic.Verification.CoveragePolicy.EvidenceOf` ["Evidence precedence over every combination", row 30](Trulic.Verification.CoveragePolicy.md#/functions/EvidenceOf/verify/1/row/30), `Trulic.Verification.CoveragePolicy.EvidenceOf` ["Evidence precedence over every combination", row 31](Trulic.Verification.CoveragePolicy.md#/functions/EvidenceOf/verify/1/row/31)
- `if (byRow) -> if (!byRow)` (occurrence 1) caught by `Trulic.Verification.CoveragePolicy.EvidenceOf` ["Evidence precedence over every combination", row 1](Trulic.Verification.CoveragePolicy.md#/functions/EvidenceOf/verify/1/row/1), `Trulic.Verification.CoveragePolicy.EvidenceOf` ["Evidence precedence over every combination", row 10](Trulic.Verification.CoveragePolicy.md#/functions/EvidenceOf/verify/1/row/10), `Trulic.Verification.CoveragePolicy.EvidenceOf` ["Evidence precedence over every combination", row 11](Trulic.Verification.CoveragePolicy.md#/functions/EvidenceOf/verify/1/row/11), `Trulic.Verification.CoveragePolicy.EvidenceOf` ["Evidence precedence over every combination", row 12](Trulic.Verification.CoveragePolicy.md#/functions/EvidenceOf/verify/1/row/12), `Trulic.Verification.CoveragePolicy.EvidenceOf` ["Evidence precedence over every combination", row 13](Trulic.Verification.CoveragePolicy.md#/functions/EvidenceOf/verify/1/row/13), `Trulic.Verification.CoveragePolicy.EvidenceOf` ["Evidence precedence over every combination", row 14](Trulic.Verification.CoveragePolicy.md#/functions/EvidenceOf/verify/1/row/14), `Trulic.Verification.CoveragePolicy.EvidenceOf` ["Evidence precedence over every combination", row 15](Trulic.Verification.CoveragePolicy.md#/functions/EvidenceOf/verify/1/row/15), `Trulic.Verification.CoveragePolicy.EvidenceOf` ["Evidence precedence over every combination", row 16](Trulic.Verification.CoveragePolicy.md#/functions/EvidenceOf/verify/1/row/16), `Trulic.Verification.CoveragePolicy.EvidenceOf` ["Evidence precedence over every combination", row 17](Trulic.Verification.CoveragePolicy.md#/functions/EvidenceOf/verify/1/row/17), `Trulic.Verification.CoveragePolicy.EvidenceOf` ["Evidence precedence over every combination", row 18](Trulic.Verification.CoveragePolicy.md#/functions/EvidenceOf/verify/1/row/18), `Trulic.Verification.CoveragePolicy.EvidenceOf` ["Evidence precedence over every combination", row 19](Trulic.Verification.CoveragePolicy.md#/functions/EvidenceOf/verify/1/row/19), `Trulic.Verification.CoveragePolicy.EvidenceOf` ["Evidence precedence over every combination", row 2](Trulic.Verification.CoveragePolicy.md#/functions/EvidenceOf/verify/1/row/2), `Trulic.Verification.CoveragePolicy.EvidenceOf` ["Evidence precedence over every combination", row 20](Trulic.Verification.CoveragePolicy.md#/functions/EvidenceOf/verify/1/row/20), `Trulic.Verification.CoveragePolicy.EvidenceOf` ["Evidence precedence over every combination", row 21](Trulic.Verification.CoveragePolicy.md#/functions/EvidenceOf/verify/1/row/21), `Trulic.Verification.CoveragePolicy.EvidenceOf` ["Evidence precedence over every combination", row 22](Trulic.Verification.CoveragePolicy.md#/functions/EvidenceOf/verify/1/row/22), `Trulic.Verification.CoveragePolicy.EvidenceOf` ["Evidence precedence over every combination", row 23](Trulic.Verification.CoveragePolicy.md#/functions/EvidenceOf/verify/1/row/23), `Trulic.Verification.CoveragePolicy.EvidenceOf` ["Evidence precedence over every combination", row 24](Trulic.Verification.CoveragePolicy.md#/functions/EvidenceOf/verify/1/row/24), `Trulic.Verification.CoveragePolicy.EvidenceOf` ["Evidence precedence over every combination", row 25](Trulic.Verification.CoveragePolicy.md#/functions/EvidenceOf/verify/1/row/25), `Trulic.Verification.CoveragePolicy.EvidenceOf` ["Evidence precedence over every combination", row 26](Trulic.Verification.CoveragePolicy.md#/functions/EvidenceOf/verify/1/row/26), `Trulic.Verification.CoveragePolicy.EvidenceOf` ["Evidence precedence over every combination", row 27](Trulic.Verification.CoveragePolicy.md#/functions/EvidenceOf/verify/1/row/27), `Trulic.Verification.CoveragePolicy.EvidenceOf` ["Evidence precedence over every combination", row 28](Trulic.Verification.CoveragePolicy.md#/functions/EvidenceOf/verify/1/row/28), `Trulic.Verification.CoveragePolicy.EvidenceOf` ["Evidence precedence over every combination", row 29](Trulic.Verification.CoveragePolicy.md#/functions/EvidenceOf/verify/1/row/29), `Trulic.Verification.CoveragePolicy.EvidenceOf` ["Evidence precedence over every combination", row 3](Trulic.Verification.CoveragePolicy.md#/functions/EvidenceOf/verify/1/row/3), `Trulic.Verification.CoveragePolicy.EvidenceOf` ["Evidence precedence over every combination", row 30](Trulic.Verification.CoveragePolicy.md#/functions/EvidenceOf/verify/1/row/30), `Trulic.Verification.CoveragePolicy.EvidenceOf` ["Evidence precedence over every combination", row 31](Trulic.Verification.CoveragePolicy.md#/functions/EvidenceOf/verify/1/row/31), `Trulic.Verification.CoveragePolicy.EvidenceOf` ["Evidence precedence over every combination", row 32](Trulic.Verification.CoveragePolicy.md#/functions/EvidenceOf/verify/1/row/32), `Trulic.Verification.CoveragePolicy.EvidenceOf` ["Evidence precedence over every combination", row 4](Trulic.Verification.CoveragePolicy.md#/functions/EvidenceOf/verify/1/row/4), `Trulic.Verification.CoveragePolicy.EvidenceOf` ["Evidence precedence over every combination", row 5](Trulic.Verification.CoveragePolicy.md#/functions/EvidenceOf/verify/1/row/5), `Trulic.Verification.CoveragePolicy.EvidenceOf` ["Evidence precedence over every combination", row 6](Trulic.Verification.CoveragePolicy.md#/functions/EvidenceOf/verify/1/row/6), `Trulic.Verification.CoveragePolicy.EvidenceOf` ["Evidence precedence over every combination", row 7](Trulic.Verification.CoveragePolicy.md#/functions/EvidenceOf/verify/1/row/7), `Trulic.Verification.CoveragePolicy.EvidenceOf` ["Evidence precedence over every combination", row 8](Trulic.Verification.CoveragePolicy.md#/functions/EvidenceOf/verify/1/row/8), `Trulic.Verification.CoveragePolicy.EvidenceOf` ["Evidence precedence over every combination", row 9](Trulic.Verification.CoveragePolicy.md#/functions/EvidenceOf/verify/1/row/9)
- `OutcomeEvidence.ByExample -> OutcomeEvidence.ByProofOnly` (occurrence 1) caught by `Trulic.Verification.CoveragePolicy.EvidenceOf` ["Evidence precedence over every combination", row 1](Trulic.Verification.CoveragePolicy.md#/functions/EvidenceOf/verify/1/row/1), `Trulic.Verification.CoveragePolicy.EvidenceOf` ["Evidence precedence over every combination", row 10](Trulic.Verification.CoveragePolicy.md#/functions/EvidenceOf/verify/1/row/10), `Trulic.Verification.CoveragePolicy.EvidenceOf` ["Evidence precedence over every combination", row 11](Trulic.Verification.CoveragePolicy.md#/functions/EvidenceOf/verify/1/row/11), `Trulic.Verification.CoveragePolicy.EvidenceOf` ["Evidence precedence over every combination", row 12](Trulic.Verification.CoveragePolicy.md#/functions/EvidenceOf/verify/1/row/12), `Trulic.Verification.CoveragePolicy.EvidenceOf` ["Evidence precedence over every combination", row 13](Trulic.Verification.CoveragePolicy.md#/functions/EvidenceOf/verify/1/row/13), `Trulic.Verification.CoveragePolicy.EvidenceOf` ["Evidence precedence over every combination", row 14](Trulic.Verification.CoveragePolicy.md#/functions/EvidenceOf/verify/1/row/14), `Trulic.Verification.CoveragePolicy.EvidenceOf` ["Evidence precedence over every combination", row 15](Trulic.Verification.CoveragePolicy.md#/functions/EvidenceOf/verify/1/row/15), `Trulic.Verification.CoveragePolicy.EvidenceOf` ["Evidence precedence over every combination", row 16](Trulic.Verification.CoveragePolicy.md#/functions/EvidenceOf/verify/1/row/16), `Trulic.Verification.CoveragePolicy.EvidenceOf` ["Evidence precedence over every combination", row 2](Trulic.Verification.CoveragePolicy.md#/functions/EvidenceOf/verify/1/row/2), `Trulic.Verification.CoveragePolicy.EvidenceOf` ["Evidence precedence over every combination", row 3](Trulic.Verification.CoveragePolicy.md#/functions/EvidenceOf/verify/1/row/3), `Trulic.Verification.CoveragePolicy.EvidenceOf` ["Evidence precedence over every combination", row 4](Trulic.Verification.CoveragePolicy.md#/functions/EvidenceOf/verify/1/row/4), `Trulic.Verification.CoveragePolicy.EvidenceOf` ["Evidence precedence over every combination", row 5](Trulic.Verification.CoveragePolicy.md#/functions/EvidenceOf/verify/1/row/5), `Trulic.Verification.CoveragePolicy.EvidenceOf` ["Evidence precedence over every combination", row 6](Trulic.Verification.CoveragePolicy.md#/functions/EvidenceOf/verify/1/row/6), `Trulic.Verification.CoveragePolicy.EvidenceOf` ["Evidence precedence over every combination", row 7](Trulic.Verification.CoveragePolicy.md#/functions/EvidenceOf/verify/1/row/7), `Trulic.Verification.CoveragePolicy.EvidenceOf` ["Evidence precedence over every combination", row 8](Trulic.Verification.CoveragePolicy.md#/functions/EvidenceOf/verify/1/row/8), `Trulic.Verification.CoveragePolicy.EvidenceOf` ["Evidence precedence over every combination", row 9](Trulic.Verification.CoveragePolicy.md#/functions/EvidenceOf/verify/1/row/9)
- `if (byProof) -> if (!byProof)` (occurrence 1) caught by `Trulic.Verification.CoveragePolicy.EvidenceOf` ["Evidence precedence over every combination", row 17](Trulic.Verification.CoveragePolicy.md#/functions/EvidenceOf/verify/1/row/17), `Trulic.Verification.CoveragePolicy.EvidenceOf` ["Evidence precedence over every combination", row 18](Trulic.Verification.CoveragePolicy.md#/functions/EvidenceOf/verify/1/row/18), `Trulic.Verification.CoveragePolicy.EvidenceOf` ["Evidence precedence over every combination", row 19](Trulic.Verification.CoveragePolicy.md#/functions/EvidenceOf/verify/1/row/19), `Trulic.Verification.CoveragePolicy.EvidenceOf` ["Evidence precedence over every combination", row 20](Trulic.Verification.CoveragePolicy.md#/functions/EvidenceOf/verify/1/row/20), `Trulic.Verification.CoveragePolicy.EvidenceOf` ["Evidence precedence over every combination", row 21](Trulic.Verification.CoveragePolicy.md#/functions/EvidenceOf/verify/1/row/21), `Trulic.Verification.CoveragePolicy.EvidenceOf` ["Evidence precedence over every combination", row 22](Trulic.Verification.CoveragePolicy.md#/functions/EvidenceOf/verify/1/row/22), `Trulic.Verification.CoveragePolicy.EvidenceOf` ["Evidence precedence over every combination", row 23](Trulic.Verification.CoveragePolicy.md#/functions/EvidenceOf/verify/1/row/23), `Trulic.Verification.CoveragePolicy.EvidenceOf` ["Evidence precedence over every combination", row 24](Trulic.Verification.CoveragePolicy.md#/functions/EvidenceOf/verify/1/row/24), `Trulic.Verification.CoveragePolicy.EvidenceOf` ["Evidence precedence over every combination", row 25](Trulic.Verification.CoveragePolicy.md#/functions/EvidenceOf/verify/1/row/25), `Trulic.Verification.CoveragePolicy.EvidenceOf` ["Evidence precedence over every combination", row 26](Trulic.Verification.CoveragePolicy.md#/functions/EvidenceOf/verify/1/row/26), `Trulic.Verification.CoveragePolicy.EvidenceOf` ["Evidence precedence over every combination", row 27](Trulic.Verification.CoveragePolicy.md#/functions/EvidenceOf/verify/1/row/27), `Trulic.Verification.CoveragePolicy.EvidenceOf` ["Evidence precedence over every combination", row 28](Trulic.Verification.CoveragePolicy.md#/functions/EvidenceOf/verify/1/row/28), `Trulic.Verification.CoveragePolicy.EvidenceOf` ["Evidence precedence over every combination", row 29](Trulic.Verification.CoveragePolicy.md#/functions/EvidenceOf/verify/1/row/29), `Trulic.Verification.CoveragePolicy.EvidenceOf` ["Evidence precedence over every combination", row 30](Trulic.Verification.CoveragePolicy.md#/functions/EvidenceOf/verify/1/row/30), `Trulic.Verification.CoveragePolicy.EvidenceOf` ["Evidence precedence over every combination", row 31](Trulic.Verification.CoveragePolicy.md#/functions/EvidenceOf/verify/1/row/31), `Trulic.Verification.CoveragePolicy.EvidenceOf` ["Evidence precedence over every combination", row 32](Trulic.Verification.CoveragePolicy.md#/functions/EvidenceOf/verify/1/row/32)
- `OutcomeEvidence.ByProofOnly -> OutcomeEvidence.SampledOnly` (occurrence 1) caught by `Trulic.Verification.CoveragePolicy.EvidenceOf` ["Evidence precedence over every combination", row 17](Trulic.Verification.CoveragePolicy.md#/functions/EvidenceOf/verify/1/row/17), `Trulic.Verification.CoveragePolicy.EvidenceOf` ["Evidence precedence over every combination", row 18](Trulic.Verification.CoveragePolicy.md#/functions/EvidenceOf/verify/1/row/18), `Trulic.Verification.CoveragePolicy.EvidenceOf` ["Evidence precedence over every combination", row 19](Trulic.Verification.CoveragePolicy.md#/functions/EvidenceOf/verify/1/row/19), `Trulic.Verification.CoveragePolicy.EvidenceOf` ["Evidence precedence over every combination", row 20](Trulic.Verification.CoveragePolicy.md#/functions/EvidenceOf/verify/1/row/20), `Trulic.Verification.CoveragePolicy.EvidenceOf` ["Evidence precedence over every combination", row 21](Trulic.Verification.CoveragePolicy.md#/functions/EvidenceOf/verify/1/row/21), `Trulic.Verification.CoveragePolicy.EvidenceOf` ["Evidence precedence over every combination", row 22](Trulic.Verification.CoveragePolicy.md#/functions/EvidenceOf/verify/1/row/22), `Trulic.Verification.CoveragePolicy.EvidenceOf` ["Evidence precedence over every combination", row 23](Trulic.Verification.CoveragePolicy.md#/functions/EvidenceOf/verify/1/row/23), `Trulic.Verification.CoveragePolicy.EvidenceOf` ["Evidence precedence over every combination", row 24](Trulic.Verification.CoveragePolicy.md#/functions/EvidenceOf/verify/1/row/24)
- `if (bySample) -> if (!bySample)` (occurrence 1) caught by `Trulic.Verification.CoveragePolicy.EvidenceOf` ["Evidence precedence over every combination", row 25](Trulic.Verification.CoveragePolicy.md#/functions/EvidenceOf/verify/1/row/25), `Trulic.Verification.CoveragePolicy.EvidenceOf` ["Evidence precedence over every combination", row 26](Trulic.Verification.CoveragePolicy.md#/functions/EvidenceOf/verify/1/row/26), `Trulic.Verification.CoveragePolicy.EvidenceOf` ["Evidence precedence over every combination", row 27](Trulic.Verification.CoveragePolicy.md#/functions/EvidenceOf/verify/1/row/27), `Trulic.Verification.CoveragePolicy.EvidenceOf` ["Evidence precedence over every combination", row 28](Trulic.Verification.CoveragePolicy.md#/functions/EvidenceOf/verify/1/row/28), `Trulic.Verification.CoveragePolicy.EvidenceOf` ["Evidence precedence over every combination", row 29](Trulic.Verification.CoveragePolicy.md#/functions/EvidenceOf/verify/1/row/29), `Trulic.Verification.CoveragePolicy.EvidenceOf` ["Evidence precedence over every combination", row 30](Trulic.Verification.CoveragePolicy.md#/functions/EvidenceOf/verify/1/row/30), `Trulic.Verification.CoveragePolicy.EvidenceOf` ["Evidence precedence over every combination", row 31](Trulic.Verification.CoveragePolicy.md#/functions/EvidenceOf/verify/1/row/31), `Trulic.Verification.CoveragePolicy.EvidenceOf` ["Evidence precedence over every combination", row 32](Trulic.Verification.CoveragePolicy.md#/functions/EvidenceOf/verify/1/row/32)
- `OutcomeEvidence.SampledOnly -> OutcomeEvidence.UnverifiedOnly` (occurrence 1) caught by `Trulic.Verification.CoveragePolicy.EvidenceOf` ["Evidence precedence over every combination", row 25](Trulic.Verification.CoveragePolicy.md#/functions/EvidenceOf/verify/1/row/25), `Trulic.Verification.CoveragePolicy.EvidenceOf` ["Evidence precedence over every combination", row 26](Trulic.Verification.CoveragePolicy.md#/functions/EvidenceOf/verify/1/row/26), `Trulic.Verification.CoveragePolicy.EvidenceOf` ["Evidence precedence over every combination", row 27](Trulic.Verification.CoveragePolicy.md#/functions/EvidenceOf/verify/1/row/27), `Trulic.Verification.CoveragePolicy.EvidenceOf` ["Evidence precedence over every combination", row 28](Trulic.Verification.CoveragePolicy.md#/functions/EvidenceOf/verify/1/row/28)
- `if (byUnverified) -> if (!byUnverified)` (occurrence 1) caught by `Trulic.Verification.CoveragePolicy.EvidenceOf` ["Evidence precedence over every combination", row 29](Trulic.Verification.CoveragePolicy.md#/functions/EvidenceOf/verify/1/row/29), `Trulic.Verification.CoveragePolicy.EvidenceOf` ["Evidence precedence over every combination", row 30](Trulic.Verification.CoveragePolicy.md#/functions/EvidenceOf/verify/1/row/30), `Trulic.Verification.CoveragePolicy.EvidenceOf` ["Evidence precedence over every combination", row 31](Trulic.Verification.CoveragePolicy.md#/functions/EvidenceOf/verify/1/row/31), `Trulic.Verification.CoveragePolicy.EvidenceOf` ["Evidence precedence over every combination", row 32](Trulic.Verification.CoveragePolicy.md#/functions/EvidenceOf/verify/1/row/32)
- `OutcomeEvidence.UnverifiedOnly -> OutcomeEvidence.Dead` (occurrence 1) caught by `Trulic.Verification.CoveragePolicy.EvidenceOf` ["Evidence precedence over every combination", row 29](Trulic.Verification.CoveragePolicy.md#/functions/EvidenceOf/verify/1/row/29), `Trulic.Verification.CoveragePolicy.EvidenceOf` ["Evidence precedence over every combination", row 30](Trulic.Verification.CoveragePolicy.md#/functions/EvidenceOf/verify/1/row/30)
- `if (dead) { … } -> (removed)` (occurrence 1) caught by `Trulic.Verification.CoveragePolicy.EvidenceOf` ["Evidence precedence over every combination", row 31](Trulic.Verification.CoveragePolicy.md#/functions/EvidenceOf/verify/1/row/31)
- `OutcomeEvidence.Dead -> OutcomeEvidence.Unestablished` (occurrence 1) caught by `Trulic.Verification.CoveragePolicy.EvidenceOf` ["Evidence precedence over every combination", row 31](Trulic.Verification.CoveragePolicy.md#/functions/EvidenceOf/verify/1/row/31)
- `OutcomeEvidence.Unestablished -> OutcomeEvidence.ByExample` (occurrence 1) caught by `Trulic.Verification.CoveragePolicy.EvidenceOf` ["Evidence precedence over every combination", row 32](Trulic.Verification.CoveragePolicy.md#/functions/EvidenceOf/verify/1/row/32)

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

**Mutation:** 3 changes · 3 caught by examples

- `false -> true` (occurrence 1) caught by `Trulic.Verification.CoveragePolicy.CountsInReport` ["Report credit per evidence kind", row 5](Trulic.Verification.CoveragePolicy.md#/functions/CountsInReport/verify/1/row/5)
- `false -> true` (occurrence 2) caught by `Trulic.Verification.CoveragePolicy.CountsInReport` ["Report credit per evidence kind", row 6](Trulic.Verification.CoveragePolicy.md#/functions/CountsInReport/verify/1/row/6)
- `true -> false` (occurrence 1) caught by `Trulic.Verification.CoveragePolicy.CountsInReport` ["Report credit per evidence kind", row 1](Trulic.Verification.CoveragePolicy.md#/functions/CountsInReport/verify/1/row/1), `Trulic.Verification.CoveragePolicy.CountsInReport` ["Report credit per evidence kind", row 2](Trulic.Verification.CoveragePolicy.md#/functions/CountsInReport/verify/1/row/2), `Trulic.Verification.CoveragePolicy.CountsInReport` ["Report credit per evidence kind", row 3](Trulic.Verification.CoveragePolicy.md#/functions/CountsInReport/verify/1/row/3), `Trulic.Verification.CoveragePolicy.CountsInReport` ["Report credit per evidence kind", row 4](Trulic.Verification.CoveragePolicy.md#/functions/CountsInReport/verify/1/row/4)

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

**Mutation:** 4 changes · 4 caught by examples

- `true -> false` (occurrence 1) caught by `Trulic.Verification.CoveragePolicy.MeetsObligation` ["Obligation credit per evidence kind", row 1](Trulic.Verification.CoveragePolicy.md#/functions/MeetsObligation/verify/1/row/1)
- `true -> false` (occurrence 2) caught by `Trulic.Verification.CoveragePolicy.MeetsObligation` ["Obligation credit per evidence kind", row 2](Trulic.Verification.CoveragePolicy.md#/functions/MeetsObligation/verify/1/row/2)
- `true -> false` (occurrence 3) caught by `Trulic.Verification.CoveragePolicy.MeetsObligation` ["Obligation credit per evidence kind", row 3](Trulic.Verification.CoveragePolicy.md#/functions/MeetsObligation/verify/1/row/3)
- `false -> true` (occurrence 1) caught by `Trulic.Verification.CoveragePolicy.MeetsObligation` ["Obligation credit per evidence kind", row 4](Trulic.Verification.CoveragePolicy.md#/functions/MeetsObligation/verify/1/row/4), `Trulic.Verification.CoveragePolicy.MeetsObligation` ["Obligation credit per evidence kind", row 5](Trulic.Verification.CoveragePolicy.md#/functions/MeetsObligation/verify/1/row/5), `Trulic.Verification.CoveragePolicy.MeetsObligation` ["Obligation credit per evidence kind", row 6](Trulic.Verification.CoveragePolicy.md#/functions/MeetsObligation/verify/1/row/6)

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

## Private

Only this module uses these declarations: another module cannot import them, and the host cannot call or name them.

<a id="/declarations/enum/4c696e655265706f7274"></a>

### `private enum LineReport`

| Member | Value | Wire string |
|---|---|---|
| `Omit` | 0 | `Omit` |
| `Plain` | 1 | `Plain` |
| `Proven` | 2 | `Proven` |
| `Sampled` | 3 | `Sampled` |
| `Unverified` | 4 | `Unverified` |

<a id="/declarations/function/5265706f72744c696e65"></a>

### `private pure ReportLine`(evidence: [OutcomeEvidence](Trulic.Verification.CoveragePolicy.md#/declarations/union/4f7574636f6d6545766964656e6365)): [LineReport](Trulic.Verification.CoveragePolicy.md#/declarations/enum/4c696e655265706f7274)

Cobertura includes a line without evidence so that it counts against the rate.

**Rule:** cases of `evidence`

| case | result | shown by |
|---|---|---|
| `Dead` | `LineReport.Omit` | ["each source of line evidence", row 1](Trulic.Verification.CoveragePolicy.md#/functions/ReportLine/verify/1/row/1) |
| `ByProofOnly` | `LineReport.Proven` | ["each source of line evidence", row 3](Trulic.Verification.CoveragePolicy.md#/functions/ReportLine/verify/1/row/3) |
| `SampledOnly` | `LineReport.Sampled` | ["each source of line evidence", row 4](Trulic.Verification.CoveragePolicy.md#/functions/ReportLine/verify/1/row/4) |
| `UnverifiedOnly` | `LineReport.Unverified` | ["each source of line evidence", row 5](Trulic.Verification.CoveragePolicy.md#/functions/ReportLine/verify/1/row/5) |
| `_` | `LineReport.Plain` | ["each source of line evidence", row 2](Trulic.Verification.CoveragePolicy.md#/functions/ReportLine/verify/1/row/2), ["each source of line evidence", row 6](Trulic.Verification.CoveragePolicy.md#/functions/ReportLine/verify/1/row/6) |

**Verified behaviors:**

- **each source of line evidence** _[verified]_ — listed examples checked
  - <a id="/functions/ReportLine/verify/1/row/1"></a>`OutcomeEvidence.Dead` == LineReport.Omit _[verified]_ — returned a value
  - <a id="/functions/ReportLine/verify/1/row/2"></a>`OutcomeEvidence.ByExample` == LineReport.Plain _[verified]_ — returned a value
  - <a id="/functions/ReportLine/verify/1/row/3"></a>`OutcomeEvidence.ByProofOnly` == LineReport.Proven _[verified]_ — returned a value
  - <a id="/functions/ReportLine/verify/1/row/4"></a>`OutcomeEvidence.SampledOnly` == LineReport.Sampled _[verified]_ — returned a value
  - <a id="/functions/ReportLine/verify/1/row/5"></a>`OutcomeEvidence.UnverifiedOnly` == LineReport.Unverified _[verified]_ — returned a value
  - <a id="/functions/ReportLine/verify/1/row/6"></a>`OutcomeEvidence.Unestablished` == LineReport.Plain _[verified]_ — returned a value

**Evidence:** 5 outcomes · 5 by rows · CC 5

**Mutation:** 5 changes · 5 caught by examples

- `LineReport.Omit -> LineReport.Plain` (occurrence 1) caught by `Trulic.Verification.CoveragePolicy.ReportLine` ["each source of line evidence", row 1](Trulic.Verification.CoveragePolicy.md#/functions/ReportLine/verify/1/row/1)
- `LineReport.Proven -> LineReport.Sampled` (occurrence 1) caught by `Trulic.Verification.CoveragePolicy.ReportLine` ["each source of line evidence", row 3](Trulic.Verification.CoveragePolicy.md#/functions/ReportLine/verify/1/row/3)
- `LineReport.Sampled -> LineReport.Unverified` (occurrence 1) caught by `Trulic.Verification.CoveragePolicy.ReportLine` ["each source of line evidence", row 4](Trulic.Verification.CoveragePolicy.md#/functions/ReportLine/verify/1/row/4)
- `LineReport.Unverified -> LineReport.Omit` (occurrence 1) caught by `Trulic.Verification.CoveragePolicy.ReportLine` ["each source of line evidence", row 5](Trulic.Verification.CoveragePolicy.md#/functions/ReportLine/verify/1/row/5)
- `LineReport.Plain -> LineReport.Proven` (occurrence 1) caught by `Trulic.Verification.CoveragePolicy.ReportLine` ["each source of line evidence", row 2](Trulic.Verification.CoveragePolicy.md#/functions/ReportLine/verify/1/row/2), `Trulic.Verification.CoveragePolicy.ReportLine` ["each source of line evidence", row 6](Trulic.Verification.CoveragePolicy.md#/functions/ReportLine/verify/1/row/6)

## Verification work

- `Trulic.Verification.CoveragePolicy.EvidenceOf` arguments · routine check · reached the input budget. Population 32 before admission. Distinct inputs 10 of 10, checked 10, excluded 0, lost 0. Evaluator calls 10. Evaluator only. Sources Example 9, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Verification.CoveragePolicy.CountsInReport` arguments · routine check · checked the full admitted domain. Population 6 before admission. Distinct inputs 6 of 6, checked 6, excluded 0, lost 0. Evaluator calls 6. Evaluator only. Sources Example 6, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Verification.CoveragePolicy.MeetsObligation` arguments · routine check · checked the full admitted domain. Population 6 before admission. Distinct inputs 6 of 6, checked 6, excluded 0, lost 0. Evaluator calls 6. Evaluator only. Sources Example 6, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Verification.CoveragePolicy.ReportLine` arguments · routine check · checked the full admitted domain. Population 6 before admission. Distinct inputs 6 of 6, checked 6, excluded 0, lost 0. Evaluator calls 6. Evaluator only. Sources Example 6, Draw 1. Independent draws 1. Generator 5, seed 42.
- Exploration · questions 4, failures 0, unresolved 1.
- Inputs from the budget 28. Evaluator calls 28, emitted calls 0, reused observations 0.
- Engine agreements 0, shared defects 0, disagreements 0. Lost inputs 0.

Exploration does not prove a claim. Counts exclude fresh confirmation, reduction and draft comparisons. One input can have several sources.

<a id="/evidence"></a>

## Module evidence

**Evidence:** 22 outcomes · 22 by rows · CC 18

**Mutation:** 27 changes · 27 caught by examples

## Trust

No trust entries.

