# Module: Trulic.Verification.DiscoveryPolicy

[Source file](../../src/Trulic.Verification/DiscoveryPolicy.trulic)

_Project: `src/Trulic.Verification`_

## Scenarios

- both engines agree · `Judge` · verified
- a missing answer settles nothing · `Judge` · verified
- a contradiction is never a finding about the rule · `Judge` · verified
- a repeatable answer · `Saves` · verified
- an upper limit · `AlreadyStated` · verified
- a strict upper limit · `AlreadyStated` · verified
- a lower limit · `AlreadyStated` · verified
- a strict lower limit · `AlreadyStated` · verified

**Evidence in this build** · source `2275c00c7502`

- **Build:** passed
- **Examples:** 34 passed ([Judge](Trulic.Verification.DiscoveryPolicy.md#/declarations/function/4a75646765) 9, [Saves](Trulic.Verification.DiscoveryPolicy.md#/declarations/function/5361766573) 5, [AlreadyStated](Trulic.Verification.DiscoveryPolicy.md#/declarations/function/416c7265616479537461746564) 20)
- **Claims about all inputs:** none
- **Outcomes:** 11 of 11 with passing evidence (11 by examples: [Judge](Trulic.Verification.DiscoveryPolicy.md#/declarations/function/4a75646765) 4, [AlreadyStated](Trulic.Verification.DiscoveryPolicy.md#/declarations/function/416c7265616479537461746564) 7)
- **Would we notice a change?** [24 changes](Trulic.Verification.DiscoveryPolicy.md#/evidence) · 24 detected
- **Assumptions and limits:** none listed in the trust report

## Functions

<a id="/declarations/function/4a75646765"></a>

### `pure Judge`(proof: [ProofAnswer](Trulic.Verification.DiscoveryPolicy.md#/declarations/enum/50726f6f66416e73776572), run: [RunAnswer](Trulic.Verification.DiscoveryPolicy.md#/declarations/enum/52756e416e73776572)): [Answer](Trulic.Verification.DiscoveryPolicy.md#/declarations/enum/416e73776572)

Only two engines together settle a candidate. A contradiction points to a fault in Trulic.

**Rule:** decision table

| `proof` | `run` | result | shown by |
|---|---|---|---|
| `_` | `Contradicts` | `Answer.Contradicted` | ["a contradiction is never a finding about the rule", row 1](Trulic.Verification.DiscoveryPolicy.md#/functions/Judge/verify/3/row/1), ["a contradiction is never a finding about the rule", row 2](Trulic.Verification.DiscoveryPolicy.md#/functions/Judge/verify/3/row/2), ["a contradiction is never a finding about the rule", row 3](Trulic.Verification.DiscoveryPolicy.md#/functions/Judge/verify/3/row/3) |
| `Holds` | `Supports` | `Answer.Confirmed` | ["both engines agree", row 1](Trulic.Verification.DiscoveryPolicy.md#/functions/Judge/verify/1/row/1) |
| `Fails` | `Supports` | `Answer.Disproved` | ["both engines agree", row 2](Trulic.Verification.DiscoveryPolicy.md#/functions/Judge/verify/1/row/2) |
| `_` | `_` | `Answer.Undecided` | ["a missing answer settles nothing", row 1](Trulic.Verification.DiscoveryPolicy.md#/functions/Judge/verify/2/row/1), ["a missing answer settles nothing", row 2](Trulic.Verification.DiscoveryPolicy.md#/functions/Judge/verify/2/row/2), ["a missing answer settles nothing", row 3](Trulic.Verification.DiscoveryPolicy.md#/functions/Judge/verify/2/row/3), ["a missing answer settles nothing", row 4](Trulic.Verification.DiscoveryPolicy.md#/functions/Judge/verify/2/row/4) |

**Verified behaviors:**

- **both engines agree** _[verified]_ — listed examples checked
  - <a id="/functions/Judge/verify/1/row/1"></a>`(ProofAnswer.Holds, RunAnswer.Supports)` == Answer.Confirmed _[verified]_ — returned a value
  - <a id="/functions/Judge/verify/1/row/2"></a>`(ProofAnswer.Fails, RunAnswer.Supports)` == Answer.Disproved _[verified]_ — returned a value
- **a missing answer settles nothing** _[verified]_ — listed examples checked
  - <a id="/functions/Judge/verify/2/row/1"></a>`(ProofAnswer.Holds, RunAnswer.Silent)` == Answer.Undecided _[verified]_ — returned a value
  - <a id="/functions/Judge/verify/2/row/2"></a>`(ProofAnswer.Fails, RunAnswer.Silent)` == Answer.Undecided _[verified]_ — returned a value
  - <a id="/functions/Judge/verify/2/row/3"></a>`(ProofAnswer.Open, RunAnswer.Supports)` == Answer.Undecided _[verified]_ — returned a value
  - <a id="/functions/Judge/verify/2/row/4"></a>`(ProofAnswer.Open, RunAnswer.Silent)` == Answer.Undecided _[verified]_ — returned a value
- **a contradiction is never a finding about the rule** _[verified]_ — listed examples checked
  - <a id="/functions/Judge/verify/3/row/1"></a>`(ProofAnswer.Holds, RunAnswer.Contradicts)` == Answer.Contradicted _[verified]_ — returned a value
  - <a id="/functions/Judge/verify/3/row/2"></a>`(ProofAnswer.Fails, RunAnswer.Contradicts)` == Answer.Contradicted _[verified]_ — returned a value
  - <a id="/functions/Judge/verify/3/row/3"></a>`(ProofAnswer.Open, RunAnswer.Contradicts)` == Answer.Contradicted _[verified]_ — returned a value

**Evidence:** 4 outcomes · 4 by rows · CC 4

**Mutation:** 4 changes · 4 caught by examples

- `Answer.Contradicted -> Answer.Confirmed` (occurrence 1) caught by `Trulic.Verification.DiscoveryPolicy.Judge` ["a contradiction is never a finding about the rule", row 1](Trulic.Verification.DiscoveryPolicy.md#/functions/Judge/verify/3/row/1), `Trulic.Verification.DiscoveryPolicy.Judge` ["a contradiction is never a finding about the rule", row 2](Trulic.Verification.DiscoveryPolicy.md#/functions/Judge/verify/3/row/2), `Trulic.Verification.DiscoveryPolicy.Judge` ["a contradiction is never a finding about the rule", row 3](Trulic.Verification.DiscoveryPolicy.md#/functions/Judge/verify/3/row/3)
- `Answer.Confirmed -> Answer.Disproved` (occurrence 1) caught by `Trulic.Verification.DiscoveryPolicy.Judge` ["both engines agree", row 1](Trulic.Verification.DiscoveryPolicy.md#/functions/Judge/verify/1/row/1)
- `Answer.Disproved -> Answer.Undecided` (occurrence 1) caught by `Trulic.Verification.DiscoveryPolicy.Judge` ["both engines agree", row 2](Trulic.Verification.DiscoveryPolicy.md#/functions/Judge/verify/1/row/2)
- `Answer.Undecided -> Answer.Contradicted` (occurrence 1) caught by `Trulic.Verification.DiscoveryPolicy.Judge` ["a missing answer settles nothing", row 1](Trulic.Verification.DiscoveryPolicy.md#/functions/Judge/verify/2/row/1), `Trulic.Verification.DiscoveryPolicy.Judge` ["a missing answer settles nothing", row 2](Trulic.Verification.DiscoveryPolicy.md#/functions/Judge/verify/2/row/2), `Trulic.Verification.DiscoveryPolicy.Judge` ["a missing answer settles nothing", row 3](Trulic.Verification.DiscoveryPolicy.md#/functions/Judge/verify/2/row/3), `Trulic.Verification.DiscoveryPolicy.Judge` ["a missing answer settles nothing", row 4](Trulic.Verification.DiscoveryPolicy.md#/functions/Judge/verify/2/row/4)

<a id="/declarations/function/5361766573"></a>

### `pure Saves`(answer: [Answer](Trulic.Verification.DiscoveryPolicy.md#/declarations/enum/416e73776572), interrupted: `Boolean`): `Boolean`

A saved answer must be the one that the same source gets again. A clock, a lost worker or an engine that stops can change the answer.

**Rule:** `!interrupted && answer != Answer.Contradicted`

**Verified behaviors:**

- **a repeatable answer** _[verified]_ — listed examples checked
  - <a id="/functions/Saves/verify/1/row/1"></a>`(Answer.Confirmed, false)` == true _[verified]_ — returned a value
  - <a id="/functions/Saves/verify/1/row/2"></a>`(Answer.Disproved, false)` == true _[verified]_ — returned a value
  - <a id="/functions/Saves/verify/1/row/3"></a>`(Answer.Undecided, false)` == true _[verified]_ — returned a value
  - <a id="/functions/Saves/verify/1/row/4"></a>`(Answer.Contradicted, false)` == false _[verified]_ — returned a value
  - <a id="/functions/Saves/verify/1/row/5"></a>`(Answer.Undecided, true)` == false _[verified]_ — returned a value

**Evidence:** no branch outcomes to cover · CC 1

**Mutation:** 4 changes · 4 caught by examples

- `&& -> ||` (occurrence 1) caught by `Trulic.Verification.DiscoveryPolicy.Saves` ["a repeatable answer", row 4](Trulic.Verification.DiscoveryPolicy.md#/functions/Saves/verify/1/row/4), `Trulic.Verification.DiscoveryPolicy.Saves` ["a repeatable answer", row 5](Trulic.Verification.DiscoveryPolicy.md#/functions/Saves/verify/1/row/5)
- `!interrupted -> interrupted` (occurrence 1) caught by `Trulic.Verification.DiscoveryPolicy.Saves` ["a repeatable answer", row 1](Trulic.Verification.DiscoveryPolicy.md#/functions/Saves/verify/1/row/1), `Trulic.Verification.DiscoveryPolicy.Saves` ["a repeatable answer", row 2](Trulic.Verification.DiscoveryPolicy.md#/functions/Saves/verify/1/row/2), `Trulic.Verification.DiscoveryPolicy.Saves` ["a repeatable answer", row 3](Trulic.Verification.DiscoveryPolicy.md#/functions/Saves/verify/1/row/3), `Trulic.Verification.DiscoveryPolicy.Saves` ["a repeatable answer", row 5](Trulic.Verification.DiscoveryPolicy.md#/functions/Saves/verify/1/row/5)
- `!= -> ==` (occurrence 1) caught by `Trulic.Verification.DiscoveryPolicy.Saves` ["a repeatable answer", row 1](Trulic.Verification.DiscoveryPolicy.md#/functions/Saves/verify/1/row/1), `Trulic.Verification.DiscoveryPolicy.Saves` ["a repeatable answer", row 2](Trulic.Verification.DiscoveryPolicy.md#/functions/Saves/verify/1/row/2), `Trulic.Verification.DiscoveryPolicy.Saves` ["a repeatable answer", row 3](Trulic.Verification.DiscoveryPolicy.md#/functions/Saves/verify/1/row/3), `Trulic.Verification.DiscoveryPolicy.Saves` ["a repeatable answer", row 4](Trulic.Verification.DiscoveryPolicy.md#/functions/Saves/verify/1/row/4)
- `Answer.Contradicted -> Answer.Confirmed` (occurrence 1) caught by `Trulic.Verification.DiscoveryPolicy.Saves` ["a repeatable answer", row 1](Trulic.Verification.DiscoveryPolicy.md#/functions/Saves/verify/1/row/1), `Trulic.Verification.DiscoveryPolicy.Saves` ["a repeatable answer", row 4](Trulic.Verification.DiscoveryPolicy.md#/functions/Saves/verify/1/row/4)

<a id="/declarations/function/416c7265616479537461746564"></a>

### `pure AlreadyStated`(side: [Side](Trulic.Verification.DiscoveryPolicy.md#/declarations/enum/53696465), comparison: [Comparison](Trulic.Verification.DiscoveryPolicy.md#/declarations/enum/436f6d70617269736f6e), stated: `Rational`, limit: `Rational`, whole: `Boolean`): `Boolean`

Whether the author's comparison with `stated` already gives the limit. A whole number below 13 is at most 12.

**Rule:** decision table

| `side` | `comparison` | result | shown by |
|---|---|---|---|
| `AtMost` | `LessOrEqual` | `stated <= limit` | ["an upper limit", row 1](Trulic.Verification.DiscoveryPolicy.md#/functions/AlreadyStated/verify/1/row/1), ["an upper limit", row 2](Trulic.Verification.DiscoveryPolicy.md#/functions/AlreadyStated/verify/1/row/2) |
| `AtMost` | `Equal` | `stated <= limit` | ["an upper limit", row 3](Trulic.Verification.DiscoveryPolicy.md#/functions/AlreadyStated/verify/1/row/3), ["an upper limit", row 4](Trulic.Verification.DiscoveryPolicy.md#/functions/AlreadyStated/verify/1/row/4) |
| `AtMost` | `Less` | `stated <= limit \|\| whole && stated <= limit + 1` | ["a strict upper limit", row 1](Trulic.Verification.DiscoveryPolicy.md#/functions/AlreadyStated/verify/2/row/1), ["a strict upper limit", row 2](Trulic.Verification.DiscoveryPolicy.md#/functions/AlreadyStated/verify/2/row/2), ["a strict upper limit", row 3](Trulic.Verification.DiscoveryPolicy.md#/functions/AlreadyStated/verify/2/row/3), ["a strict upper limit", row 4](Trulic.Verification.DiscoveryPolicy.md#/functions/AlreadyStated/verify/2/row/4) |
| `AtLeast` | `GreaterOrEqual` | `stated >= limit` | ["a lower limit", row 1](Trulic.Verification.DiscoveryPolicy.md#/functions/AlreadyStated/verify/3/row/1), ["a lower limit", row 2](Trulic.Verification.DiscoveryPolicy.md#/functions/AlreadyStated/verify/3/row/2) |
| `AtLeast` | `Equal` | `stated >= limit` | ["a lower limit", row 3](Trulic.Verification.DiscoveryPolicy.md#/functions/AlreadyStated/verify/3/row/3), ["a lower limit", row 4](Trulic.Verification.DiscoveryPolicy.md#/functions/AlreadyStated/verify/3/row/4) |
| `AtLeast` | `Greater` | `stated >= limit \|\| whole && stated >= limit - 1` | ["a strict lower limit", row 1](Trulic.Verification.DiscoveryPolicy.md#/functions/AlreadyStated/verify/4/row/1), ["a strict lower limit", row 2](Trulic.Verification.DiscoveryPolicy.md#/functions/AlreadyStated/verify/4/row/2), ["a strict lower limit", row 3](Trulic.Verification.DiscoveryPolicy.md#/functions/AlreadyStated/verify/4/row/3), ["a strict lower limit", row 4](Trulic.Verification.DiscoveryPolicy.md#/functions/AlreadyStated/verify/4/row/4) |
| `_` | `_` | `false` | ["a lower limit", row 5](Trulic.Verification.DiscoveryPolicy.md#/functions/AlreadyStated/verify/3/row/5), ["a lower limit", row 6](Trulic.Verification.DiscoveryPolicy.md#/functions/AlreadyStated/verify/3/row/6), ["an upper limit", row 5](Trulic.Verification.DiscoveryPolicy.md#/functions/AlreadyStated/verify/1/row/5), ["an upper limit", row 6](Trulic.Verification.DiscoveryPolicy.md#/functions/AlreadyStated/verify/1/row/6) |

**Verified behaviors:**

- **an upper limit** _[verified]_ — listed examples checked
  - <a id="/functions/AlreadyStated/verify/1/row/1"></a>`(side: Side.AtMost, comparison: Comparison.LessOrEqual, stated: 12, limit: 12, whole: true)` == true _[verified]_ — returned a value
  - <a id="/functions/AlreadyStated/verify/1/row/2"></a>`(side: Side.AtMost, comparison: Comparison.LessOrEqual, stated: 13, limit: 12, whole: true)` == false _[verified]_ — returned `false`
  - <a id="/functions/AlreadyStated/verify/1/row/3"></a>`(side: Side.AtMost, comparison: Comparison.Equal, stated: 12, limit: 12, whole: false)` == true _[verified]_ — returned a value
  - <a id="/functions/AlreadyStated/verify/1/row/4"></a>`(side: Side.AtMost, comparison: Comparison.Equal, stated: 13, limit: 12, whole: false)` == false _[verified]_ — returned `false`
  - <a id="/functions/AlreadyStated/verify/1/row/5"></a>`(side: Side.AtMost, comparison: Comparison.GreaterOrEqual, stated: 12, limit: 12, whole: true)` == false _[verified]_ — returned `false`
  - <a id="/functions/AlreadyStated/verify/1/row/6"></a>`(side: Side.AtMost, comparison: Comparison.Greater, stated: 12, limit: 12, whole: true)` == false _[verified]_ — returned `false`
- **a strict upper limit** _[verified]_ — listed examples checked
  - <a id="/functions/AlreadyStated/verify/2/row/1"></a>`(side: Side.AtMost, comparison: Comparison.Less, stated: 12, limit: 12, whole: false)` == true _[verified]_ — returned a value
  - <a id="/functions/AlreadyStated/verify/2/row/2"></a>`(side: Side.AtMost, comparison: Comparison.Less, stated: 13, limit: 12, whole: false)` == false _[verified]_ — returned `false`
  - <a id="/functions/AlreadyStated/verify/2/row/3"></a>`(side: Side.AtMost, comparison: Comparison.Less, stated: 13, limit: 12, whole: true)` == true _[verified]_ — returned a value
  - <a id="/functions/AlreadyStated/verify/2/row/4"></a>`(side: Side.AtMost, comparison: Comparison.Less, stated: 14, limit: 12, whole: true)` == false _[verified]_ — returned `false`
- **a lower limit** _[verified]_ — listed examples checked
  - <a id="/functions/AlreadyStated/verify/3/row/1"></a>`(side: Side.AtLeast, comparison: Comparison.GreaterOrEqual, stated: 5, limit: 5, whole: true)` == true _[verified]_ — returned a value
  - <a id="/functions/AlreadyStated/verify/3/row/2"></a>`(side: Side.AtLeast, comparison: Comparison.GreaterOrEqual, stated: 4, limit: 5, whole: true)` == false _[verified]_ — returned `false`
  - <a id="/functions/AlreadyStated/verify/3/row/3"></a>`(side: Side.AtLeast, comparison: Comparison.Equal, stated: 5, limit: 5, whole: false)` == true _[verified]_ — returned a value
  - <a id="/functions/AlreadyStated/verify/3/row/4"></a>`(side: Side.AtLeast, comparison: Comparison.Equal, stated: 4, limit: 5, whole: false)` == false _[verified]_ — returned `false`
  - <a id="/functions/AlreadyStated/verify/3/row/5"></a>`(side: Side.AtLeast, comparison: Comparison.LessOrEqual, stated: 5, limit: 5, whole: true)` == false _[verified]_ — returned `false`
  - <a id="/functions/AlreadyStated/verify/3/row/6"></a>`(side: Side.AtLeast, comparison: Comparison.Less, stated: 5, limit: 5, whole: true)` == false _[verified]_ — returned `false`
- **a strict lower limit** _[verified]_ — listed examples checked
  - <a id="/functions/AlreadyStated/verify/4/row/1"></a>`(side: Side.AtLeast, comparison: Comparison.Greater, stated: 5, limit: 5, whole: false)` == true _[verified]_ — returned a value
  - <a id="/functions/AlreadyStated/verify/4/row/2"></a>`(side: Side.AtLeast, comparison: Comparison.Greater, stated: 4, limit: 5, whole: false)` == false _[verified]_ — returned `false`
  - <a id="/functions/AlreadyStated/verify/4/row/3"></a>`(side: Side.AtLeast, comparison: Comparison.Greater, stated: 4, limit: 5, whole: true)` == true _[verified]_ — returned a value
  - <a id="/functions/AlreadyStated/verify/4/row/4"></a>`(side: Side.AtLeast, comparison: Comparison.Greater, stated: 3, limit: 5, whole: true)` == false _[verified]_ — returned `false`

**Generated questions**

Ask the policy owner for the expected result. Each replay shows what the current rule does.

- <a id="/declarations/function/416c7265616479537461746564/questions/C183B6A25CD96F384B783BF96F10A677C6B17D8453AC3B882395C0BE28638C2E"></a>**Should AlreadyStated return a value when stated is -0.01?**
  `AlreadyStated(Side.AtLeast, Comparison.GreaterOrEqual, -0.01, 5, true)` returned `false`. Based on ["a lower limit", row 1](Trulic.Verification.DiscoveryPolicy.md#/functions/AlreadyStated/verify/3/row/1).
- <a id="/declarations/function/416c7265616479537461746564/questions/86821C5BED6EBAFAAD98307752CB48C140B9DC5671BE8F74462B3D90EEF39897"></a>**What should AlreadyStated do when stated is 0.00?**
  `AlreadyStated(Side.AtLeast, Comparison.GreaterOrEqual, 0.00, 5, true)` returned `false`. Based on ["a lower limit", row 1](Trulic.Verification.DiscoveryPolicy.md#/functions/AlreadyStated/verify/3/row/1).
- <a id="/declarations/function/416c7265616479537461746564/questions/27F41036A3508FFB5C4F9237C33D8754316013638DC929A77509C53D2401B14B"></a>**What should AlreadyStated do when stated is 0.01?**
  `AlreadyStated(Side.AtLeast, Comparison.GreaterOrEqual, 0.01, 5, true)` returned `false`. Based on ["a lower limit", row 1](Trulic.Verification.DiscoveryPolicy.md#/functions/AlreadyStated/verify/3/row/1).
- <a id="/declarations/function/416c7265616479537461746564/questions/ABD16BD61BFB384A03BA300E7D5A38AE6F489D911713AFF44034297BDF4C898A"></a>**What should AlreadyStated do when stated is 5.01?**
  `AlreadyStated(Side.AtLeast, Comparison.GreaterOrEqual, 5.01, 5, true)` returned `true`. Based on ["a lower limit", row 1](Trulic.Verification.DiscoveryPolicy.md#/functions/AlreadyStated/verify/3/row/1).
- <a id="/declarations/function/416c7265616479537461746564/questions/2F19A768139E08D44BC3C126EFB6D37F554B98EBD6C8545A3297B5B30699EDE9"></a>**What should AlreadyStated do when stated is 4.99?**
  `AlreadyStated(Side.AtLeast, Comparison.GreaterOrEqual, 4.99, 5, true)` returned `false`. Based on ["a lower limit", row 1](Trulic.Verification.DiscoveryPolicy.md#/functions/AlreadyStated/verify/3/row/1).

**Evidence:** 7 outcomes · 7 by rows · CC 7

**Mutation:** 16 changes · 16 caught by examples

- `(stated: Rational, limit: Rational) -> (limit: Rational, stated: Rational)` (occurrence 1) caught by `Trulic.Verification.DiscoveryPolicy.AlreadyStated` ["a lower limit", row 2](Trulic.Verification.DiscoveryPolicy.md#/functions/AlreadyStated/verify/3/row/2), `Trulic.Verification.DiscoveryPolicy.AlreadyStated` ["a lower limit", row 4](Trulic.Verification.DiscoveryPolicy.md#/functions/AlreadyStated/verify/3/row/4), `Trulic.Verification.DiscoveryPolicy.AlreadyStated` ["a strict lower limit", row 2](Trulic.Verification.DiscoveryPolicy.md#/functions/AlreadyStated/verify/4/row/2), `Trulic.Verification.DiscoveryPolicy.AlreadyStated` ["a strict lower limit", row 4](Trulic.Verification.DiscoveryPolicy.md#/functions/AlreadyStated/verify/4/row/4), `Trulic.Verification.DiscoveryPolicy.AlreadyStated` ["a strict upper limit", row 2](Trulic.Verification.DiscoveryPolicy.md#/functions/AlreadyStated/verify/2/row/2), `Trulic.Verification.DiscoveryPolicy.AlreadyStated` ["a strict upper limit", row 4](Trulic.Verification.DiscoveryPolicy.md#/functions/AlreadyStated/verify/2/row/4), `Trulic.Verification.DiscoveryPolicy.AlreadyStated` ["an upper limit", row 2](Trulic.Verification.DiscoveryPolicy.md#/functions/AlreadyStated/verify/1/row/2), `Trulic.Verification.DiscoveryPolicy.AlreadyStated` ["an upper limit", row 4](Trulic.Verification.DiscoveryPolicy.md#/functions/AlreadyStated/verify/1/row/4)
- `<= -> <` (occurrence 1) caught by `Trulic.Verification.DiscoveryPolicy.AlreadyStated` ["an upper limit", row 1](Trulic.Verification.DiscoveryPolicy.md#/functions/AlreadyStated/verify/1/row/1)
- `<= -> <` (occurrence 2) caught by `Trulic.Verification.DiscoveryPolicy.AlreadyStated` ["an upper limit", row 3](Trulic.Verification.DiscoveryPolicy.md#/functions/AlreadyStated/verify/1/row/3)
- `|| -> &&` (occurrence 1) caught by `Trulic.Verification.DiscoveryPolicy.AlreadyStated` ["a strict upper limit", row 1](Trulic.Verification.DiscoveryPolicy.md#/functions/AlreadyStated/verify/2/row/1), `Trulic.Verification.DiscoveryPolicy.AlreadyStated` ["a strict upper limit", row 3](Trulic.Verification.DiscoveryPolicy.md#/functions/AlreadyStated/verify/2/row/3)
- `<= -> <` (occurrence 3) caught by `Trulic.Verification.DiscoveryPolicy.AlreadyStated` ["a strict upper limit", row 1](Trulic.Verification.DiscoveryPolicy.md#/functions/AlreadyStated/verify/2/row/1)
- `&& -> ||` (occurrence 1) caught by `Trulic.Verification.DiscoveryPolicy.AlreadyStated` ["a strict upper limit", row 2](Trulic.Verification.DiscoveryPolicy.md#/functions/AlreadyStated/verify/2/row/2), `Trulic.Verification.DiscoveryPolicy.AlreadyStated` ["a strict upper limit", row 4](Trulic.Verification.DiscoveryPolicy.md#/functions/AlreadyStated/verify/2/row/4)
- `<= -> <` (occurrence 4) caught by `Trulic.Verification.DiscoveryPolicy.AlreadyStated` ["a strict upper limit", row 3](Trulic.Verification.DiscoveryPolicy.md#/functions/AlreadyStated/verify/2/row/3)
- `+ -> -` (occurrence 1) caught by `Trulic.Verification.DiscoveryPolicy.AlreadyStated` ["a strict upper limit", row 3](Trulic.Verification.DiscoveryPolicy.md#/functions/AlreadyStated/verify/2/row/3)
- `>= -> >` (occurrence 1) caught by `Trulic.Verification.DiscoveryPolicy.AlreadyStated` ["a lower limit", row 1](Trulic.Verification.DiscoveryPolicy.md#/functions/AlreadyStated/verify/3/row/1)
- `>= -> >` (occurrence 2) caught by `Trulic.Verification.DiscoveryPolicy.AlreadyStated` ["a lower limit", row 3](Trulic.Verification.DiscoveryPolicy.md#/functions/AlreadyStated/verify/3/row/3)
- `|| -> &&` (occurrence 2) caught by `Trulic.Verification.DiscoveryPolicy.AlreadyStated` ["a strict lower limit", row 1](Trulic.Verification.DiscoveryPolicy.md#/functions/AlreadyStated/verify/4/row/1), `Trulic.Verification.DiscoveryPolicy.AlreadyStated` ["a strict lower limit", row 3](Trulic.Verification.DiscoveryPolicy.md#/functions/AlreadyStated/verify/4/row/3)
- `>= -> >` (occurrence 3) caught by `Trulic.Verification.DiscoveryPolicy.AlreadyStated` ["a strict lower limit", row 1](Trulic.Verification.DiscoveryPolicy.md#/functions/AlreadyStated/verify/4/row/1)
- `&& -> ||` (occurrence 2) caught by `Trulic.Verification.DiscoveryPolicy.AlreadyStated` ["a strict lower limit", row 2](Trulic.Verification.DiscoveryPolicy.md#/functions/AlreadyStated/verify/4/row/2), `Trulic.Verification.DiscoveryPolicy.AlreadyStated` ["a strict lower limit", row 4](Trulic.Verification.DiscoveryPolicy.md#/functions/AlreadyStated/verify/4/row/4)
- `>= -> >` (occurrence 4) caught by `Trulic.Verification.DiscoveryPolicy.AlreadyStated` ["a strict lower limit", row 3](Trulic.Verification.DiscoveryPolicy.md#/functions/AlreadyStated/verify/4/row/3)
- `- -> +` (occurrence 1) caught by `Trulic.Verification.DiscoveryPolicy.AlreadyStated` ["a strict lower limit", row 3](Trulic.Verification.DiscoveryPolicy.md#/functions/AlreadyStated/verify/4/row/3)
- `false -> true` (occurrence 1) caught by `Trulic.Verification.DiscoveryPolicy.AlreadyStated` ["a lower limit", row 5](Trulic.Verification.DiscoveryPolicy.md#/functions/AlreadyStated/verify/3/row/5), `Trulic.Verification.DiscoveryPolicy.AlreadyStated` ["a lower limit", row 6](Trulic.Verification.DiscoveryPolicy.md#/functions/AlreadyStated/verify/3/row/6), `Trulic.Verification.DiscoveryPolicy.AlreadyStated` ["an upper limit", row 5](Trulic.Verification.DiscoveryPolicy.md#/functions/AlreadyStated/verify/1/row/5), `Trulic.Verification.DiscoveryPolicy.AlreadyStated` ["an upper limit", row 6](Trulic.Verification.DiscoveryPolicy.md#/functions/AlreadyStated/verify/1/row/6)

## Enums

<a id="/declarations/enum/50726f6f66416e73776572"></a>

### `ProofAnswer`

The solver's answer about a candidate, for every input that the rule accepts.

| Member | Value | Wire string |
|---|---|---|
| `Holds` | 0 | `Holds` |
| `Fails` | 1 | `Fails` |
| `Open` | 2 | `Open` |

<a id="/declarations/enum/52756e416e73776572"></a>

### `RunAnswer`

What the interpreter showed about the solver's answer. A check that did not run is silent.

| Member | Value | Wire string |
|---|---|---|
| `Supports` | 0 | `Supports` |
| `Contradicts` | 1 | `Contradicts` |
| `Silent` | 2 | `Silent` |

<a id="/declarations/enum/416e73776572"></a>

### `Answer`

| Member | Value | Wire string |
|---|---|---|
| `Confirmed` | 0 | `Confirmed` |
| `Disproved` | 1 | `Disproved` |
| `Undecided` | 2 | `Undecided` |
| `Contradicted` | 3 | `Contradicted` |

<a id="/declarations/enum/53696465"></a>

### `Side`

| Member | Value | Wire string |
|---|---|---|
| `AtMost` | 0 | `AtMost` |
| `AtLeast` | 1 | `AtLeast` |

<a id="/declarations/enum/436f6d70617269736f6e"></a>

### `Comparison`

| Member | Value | Wire string |
|---|---|---|
| `Less` | 0 | `Less` |
| `LessOrEqual` | 1 | `LessOrEqual` |
| `Greater` | 2 | `Greater` |
| `GreaterOrEqual` | 3 | `GreaterOrEqual` |
| `Equal` | 4 | `Equal` |

## Verification work

- `Trulic.Verification.DiscoveryPolicy.AlreadyStated` arguments · routine check · reached the input budget. Distinct inputs 41 of 41, checked 41, excluded 0, lost 0. Evaluator calls 41. Evaluator only. Sources Example 20, Boundary 17, Draw 4. Independent draws 4. Generator 5, seed 42.
- `Trulic.Verification.DiscoveryPolicy.Judge` arguments · routine check · checked the full admitted domain. Population 9 before admission. Distinct inputs 9 of 9, checked 9, excluded 0, lost 0. Evaluator calls 9. Evaluator only. Sources Example 9, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Verification.DiscoveryPolicy.Saves` arguments · routine check · checked the full admitted domain. Population 8 before admission. Distinct inputs 8 of 8, checked 8, excluded 0, lost 0. Evaluator calls 8. Evaluator only. Sources Example 5, Enumeration 8, Draw 1. Independent draws 1. Generator 5, seed 42.
- Exploration · questions 3, failures 0, unresolved 1.
- Inputs from the budget 58. Evaluator calls 58, emitted calls 0, reused observations 0.
- Engine agreements 0, shared defects 0, disagreements 0. Lost inputs 0.

Exploration does not prove a claim. Counts exclude fresh confirmation, reduction and draft comparisons. One input can have several sources.

<a id="/evidence"></a>

## Module evidence

**Evidence:** 11 outcomes · 11 by rows · CC 12

**Mutation:** 24 changes · 24 caught by examples

## Trust

No trust entries.

