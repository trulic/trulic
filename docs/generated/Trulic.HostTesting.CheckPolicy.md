# Module: Trulic.HostTesting.CheckPolicy

[Source file](../../src/Trulic.HostTesting/CheckPolicy.trulic)

_Project: `src/Trulic.HostTesting`_

## Scenarios

- a step needs at least one observation · `Step` · verified
- each case starts afresh unless the host omits a field · `AfterCase` · verified
- when the rule accepts · `CompareAnswer` · verified
- when the rule rejects · `CompareAnswer` · verified
- a missing, extra or different event changes the sequence · `CompareEvents` · verified
- case headings · `Heading` · verified
- case counts · `Summary` · verified
- count only observations that expose this part · `ExposureOf` · verified

**Evidence in this build** · source `c4d4bd6c87c9`

- **Build:** passed
- **Examples:** 39 passed ([Step](Trulic.HostTesting.CheckPolicy.md#/declarations/function/53746570) 4, [AfterCase](Trulic.HostTesting.CheckPolicy.md#/declarations/function/416674657243617365) 7, [CompareAnswer](Trulic.HostTesting.CheckPolicy.md#/declarations/function/436f6d70617265416e73776572) 10, [CompareEvents](Trulic.HostTesting.CheckPolicy.md#/declarations/function/436f6d706172654576656e7473) 5, [Heading](Trulic.HostTesting.CheckPolicy.md#/declarations/function/48656164696e67) 4, [Summary](Trulic.HostTesting.CheckPolicy.md#/declarations/function/53756d6d617279) 6, [ExposureOf](Trulic.HostTesting.CheckPolicy.md#/declarations/function/4578706f737572654f66) 3)
- **Claims about all inputs:** none
- **Outcomes:** 33 of 33 with passing evidence (33 by examples: [Step](Trulic.HostTesting.CheckPolicy.md#/declarations/function/53746570) 3, [AfterCase](Trulic.HostTesting.CheckPolicy.md#/declarations/function/416674657243617365) 4, [CompareAnswer](Trulic.HostTesting.CheckPolicy.md#/declarations/function/436f6d70617265416e73776572) 7, [CompareEvents](Trulic.HostTesting.CheckPolicy.md#/declarations/function/436f6d706172654576656e7473) 3, [Heading](Trulic.HostTesting.CheckPolicy.md#/declarations/function/48656164696e67) 4, [Summary](Trulic.HostTesting.CheckPolicy.md#/declarations/function/53756d6d617279) 8, [ExposureOf](Trulic.HostTesting.CheckPolicy.md#/declarations/function/4578706f737572654f66) 4)
- **Would we notice a change?** [30 changes](Trulic.HostTesting.CheckPolicy.md#/evidence) · 29 detected · 1 equivalent
- **Assumptions and limits:** none listed in the trust report

## Private

Only this module uses these declarations: another module cannot import them, and the host cannot call or name them.

<a id="/declarations/enum/4f7574636f6d65"></a>

### `private enum Outcome`

| Member | Value | Wire string |
|---|---|---|
| `Agrees` | 0 | `Agrees` |
| `Differs` | 1 | `Differs` |
| `NoVerdict` | 2 | `NoVerdict` |
| `NotRun` | 3 | `NotRun` |

<a id="/declarations/enum/52756e5374617465"></a>

### `private enum RunState`

| Member | Value | Wire string |
|---|---|---|
| `Passing` | 0 | `Passing` |
| `Failed` | 1 | `Failed` |
| `Stopped` | 2 | `Stopped` |

<a id="/declarations/enum/416e737765724b696e64"></a>

### `private enum AnswerKind`

| Member | Value | Wire string |
|---|---|---|
| `Accepted` | 0 | `Accepted` |
| `Rejected` | 1 | `Rejected` |
| `Named` | 2 | `Named` |
| `Detailed` | 3 | `Detailed` |
| `NotExposed` | 4 | `NotExposed` |

<a id="/declarations/enum/416e73776572436865636b"></a>

### `private enum AnswerCheck`

| Member | Value | Wire string |
|---|---|---|
| `Ignore` | 0 | `Ignore` |
| `Agree` | 1 | `Agree` |
| `UnexpectedAcceptance` | 2 | `UnexpectedAcceptance` |
| `UnexpectedRejection` | 3 | `UnexpectedRejection` |
| `NoReason` | 4 | `NoReason` |
| `CompareName` | 5 | `CompareName` |
| `CompareDetails` | 6 | `CompareDetails` |

<a id="/declarations/enum/4576656e74436865636b"></a>

### `private enum EventCheck`

| Member | Value | Wire string |
|---|---|---|
| `Agree` | 0 | `Agree` |
| `Payload` | 1 | `Payload` |
| `Sequence` | 2 | `Sequence` |

<a id="/declarations/enum/53636f7065"></a>

### `private enum Scope`

| Member | Value | Wire string |
|---|---|---|
| `Hidden` | 0 | `Hidden` |
| `Partial` | 1 | `Partial` |
| `Full` | 2 | `Full` |

<a id="/declarations/function/53746570"></a>

### `private pure Step`(compared: `Boolean`, differs: `Boolean`): [Outcome](Trulic.HostTesting.CheckPolicy.md#/declarations/enum/4f7574636f6d65)

**Rule:** decision table

| `compared` | `differs` | result | shown by |
|---|---|---|---|
| `false` | `_` | `Outcome.NoVerdict` | ["a step needs at least one observation", row 1](Trulic.HostTesting.CheckPolicy.md#/functions/Step/verify/1/row/1), ["a step needs at least one observation", row 2](Trulic.HostTesting.CheckPolicy.md#/functions/Step/verify/1/row/2) |
| `_` | `true` | `Outcome.Differs` | ["a step needs at least one observation", row 4](Trulic.HostTesting.CheckPolicy.md#/functions/Step/verify/1/row/4) |
| `_` | `_` | `Outcome.Agrees` | ["a step needs at least one observation", row 3](Trulic.HostTesting.CheckPolicy.md#/functions/Step/verify/1/row/3) |

**Verified behaviors:**

- **a step needs at least one observation** _[verified]_ — listed examples checked
  - <a id="/functions/Step/verify/1/row/1"></a>`(compared: false, differs: false)` == Outcome.NoVerdict _[verified]_ — returned a value
  - <a id="/functions/Step/verify/1/row/2"></a>`(compared: false, differs: true)` == Outcome.NoVerdict _[verified]_ — returned a value
  - <a id="/functions/Step/verify/1/row/3"></a>`(compared: true, differs: false)` == Outcome.Agrees _[verified]_ — returned a value
  - <a id="/functions/Step/verify/1/row/4"></a>`(compared: true, differs: true)` == Outcome.Differs _[verified]_ — returned a value

**Evidence:** 3 outcomes · 3 by rows · CC 3

**Mutation:** 5 changes · 5 caught by examples

- `(compared: Boolean, differs: Boolean) -> (differs: Boolean, compared: Boolean)` (occurrence 1) caught by `Trulic.HostTesting.CheckPolicy.Step` ["a step needs at least one observation", row 2](Trulic.HostTesting.CheckPolicy.md#/functions/Step/verify/1/row/2), `Trulic.HostTesting.CheckPolicy.Step` ["a step needs at least one observation", row 3](Trulic.HostTesting.CheckPolicy.md#/functions/Step/verify/1/row/3)
- `(false, _); (_, true) -> (_, true); (false, _)` (occurrence 1) caught by `Trulic.HostTesting.CheckPolicy.Step` ["a step needs at least one observation", row 2](Trulic.HostTesting.CheckPolicy.md#/functions/Step/verify/1/row/2)
- `Outcome.NoVerdict -> Outcome.NotRun` (occurrence 1) caught by `Trulic.HostTesting.CheckPolicy.Step` ["a step needs at least one observation", row 1](Trulic.HostTesting.CheckPolicy.md#/functions/Step/verify/1/row/1), `Trulic.HostTesting.CheckPolicy.Step` ["a step needs at least one observation", row 2](Trulic.HostTesting.CheckPolicy.md#/functions/Step/verify/1/row/2)
- `Outcome.Differs -> Outcome.NoVerdict` (occurrence 1) caught by `Trulic.HostTesting.CheckPolicy.Step` ["a step needs at least one observation", row 4](Trulic.HostTesting.CheckPolicy.md#/functions/Step/verify/1/row/4)
- `Outcome.Agrees -> Outcome.Differs` (occurrence 1) caught by `Trulic.HostTesting.CheckPolicy.Step` ["a step needs at least one observation", row 3](Trulic.HostTesting.CheckPolicy.md#/functions/Step/verify/1/row/3)

<a id="/declarations/function/416674657243617365"></a>

### `private pure AfterCase`(current: [RunState](Trulic.HostTesting.CheckPolicy.md#/declarations/enum/52756e5374617465), result: [Outcome](Trulic.HostTesting.CheckPolicy.md#/declarations/enum/4f7574636f6d65), missingField: `Boolean`): [RunState](Trulic.HostTesting.CheckPolicy.md#/declarations/enum/52756e5374617465)

Only an observation that omits a field stops later cases.
A later agreement cannot repair a previous failure.

**Rule:** decision table

| `current` | `result` | `missingField` | result | shown by |
|---|---|---|---|---|
| `Stopped` | `_` | `_` | `RunState.Stopped` | ["each case starts afresh unless the host omits a field", row 7](Trulic.HostTesting.CheckPolicy.md#/functions/AfterCase/verify/1/row/7) |
| `_` | `NoVerdict` | `true` | `RunState.Stopped` | ["each case starts afresh unless the host omits a field", row 4](Trulic.HostTesting.CheckPolicy.md#/functions/AfterCase/verify/1/row/4), ["each case starts afresh unless the host omits a field", row 6](Trulic.HostTesting.CheckPolicy.md#/functions/AfterCase/verify/1/row/6) |
| `_` | `Agrees` | `_` | `current` | ["each case starts afresh unless the host omits a field", row 1](Trulic.HostTesting.CheckPolicy.md#/functions/AfterCase/verify/1/row/1), ["each case starts afresh unless the host omits a field", row 5](Trulic.HostTesting.CheckPolicy.md#/functions/AfterCase/verify/1/row/5) |
| `_` | `_` | `_` | `RunState.Failed` | ["each case starts afresh unless the host omits a field", row 2](Trulic.HostTesting.CheckPolicy.md#/functions/AfterCase/verify/1/row/2), ["each case starts afresh unless the host omits a field", row 3](Trulic.HostTesting.CheckPolicy.md#/functions/AfterCase/verify/1/row/3) |

**Verified behaviors:**

- **each case starts afresh unless the host omits a field** _[verified]_ — listed examples checked
  - <a id="/functions/AfterCase/verify/1/row/1"></a>`(RunState.Passing, Outcome.Agrees, false)` == RunState.Passing _[verified]_ — returned a value
  - <a id="/functions/AfterCase/verify/1/row/2"></a>`(RunState.Passing, Outcome.Differs, false)` == RunState.Failed _[verified]_ — returned a value
  - <a id="/functions/AfterCase/verify/1/row/3"></a>`(RunState.Passing, Outcome.NoVerdict, false)` == RunState.Failed _[verified]_ — returned a value
  - <a id="/functions/AfterCase/verify/1/row/4"></a>`(RunState.Passing, Outcome.NoVerdict, true)` == RunState.Stopped _[verified]_ — returned a value
  - <a id="/functions/AfterCase/verify/1/row/5"></a>`(RunState.Failed, Outcome.Agrees, false)` == RunState.Failed _[verified]_ — returned a value
  - <a id="/functions/AfterCase/verify/1/row/6"></a>`(RunState.Failed, Outcome.NoVerdict, true)` == RunState.Stopped _[verified]_ — returned a value
  - <a id="/functions/AfterCase/verify/1/row/7"></a>`(RunState.Stopped, Outcome.NotRun, true)` == RunState.Stopped _[verified]_ — returned a value

**Evidence:** 4 outcomes · 4 by rows · CC 4

**Mutation:** 3 changes · 3 caught by examples

- `RunState.Stopped -> RunState.Passing` (occurrence 1) caught by `Trulic.HostTesting.CheckPolicy.AfterCase` ["each case starts afresh unless the host omits a field", row 7](Trulic.HostTesting.CheckPolicy.md#/functions/AfterCase/verify/1/row/7)
- `RunState.Stopped -> RunState.Passing` (occurrence 2) caught by `Trulic.HostTesting.CheckPolicy.AfterCase` ["each case starts afresh unless the host omits a field", row 4](Trulic.HostTesting.CheckPolicy.md#/functions/AfterCase/verify/1/row/4), `Trulic.HostTesting.CheckPolicy.AfterCase` ["each case starts afresh unless the host omits a field", row 6](Trulic.HostTesting.CheckPolicy.md#/functions/AfterCase/verify/1/row/6)
- `RunState.Failed -> RunState.Stopped` (occurrence 1) caught by `Trulic.HostTesting.CheckPolicy.AfterCase` ["each case starts afresh unless the host omits a field", row 2](Trulic.HostTesting.CheckPolicy.md#/functions/AfterCase/verify/1/row/2), `Trulic.HostTesting.CheckPolicy.AfterCase` ["each case starts afresh unless the host omits a field", row 3](Trulic.HostTesting.CheckPolicy.md#/functions/AfterCase/verify/1/row/3)

<a id="/declarations/function/436f6d70617265416e73776572"></a>

### `private pure CompareAnswer`(rejected: `Boolean`, answer: [AnswerKind](Trulic.HostTesting.CheckPolicy.md#/declarations/enum/416e737765724b696e64)): [AnswerCheck](Trulic.HostTesting.CheckPolicy.md#/declarations/enum/416e73776572436865636b)

**Rule:** decision table

| `rejected` | `answer` | result | shown by |
|---|---|---|---|
| `_` | `NotExposed` | `AnswerCheck.Ignore` | ["when the rule accepts", row 1](Trulic.HostTesting.CheckPolicy.md#/functions/CompareAnswer/verify/1/row/1), ["when the rule rejects", row 1](Trulic.HostTesting.CheckPolicy.md#/functions/CompareAnswer/verify/2/row/1) |
| `false` | `Accepted` | `AnswerCheck.Agree` | ["when the rule accepts", row 2](Trulic.HostTesting.CheckPolicy.md#/functions/CompareAnswer/verify/1/row/2) |
| `false` | `_` | `AnswerCheck.UnexpectedRejection` | ["when the rule accepts", row 3](Trulic.HostTesting.CheckPolicy.md#/functions/CompareAnswer/verify/1/row/3), ["when the rule accepts", row 4](Trulic.HostTesting.CheckPolicy.md#/functions/CompareAnswer/verify/1/row/4), ["when the rule accepts", row 5](Trulic.HostTesting.CheckPolicy.md#/functions/CompareAnswer/verify/1/row/5) |
| `true` | `Accepted` | `AnswerCheck.UnexpectedAcceptance` | ["when the rule rejects", row 2](Trulic.HostTesting.CheckPolicy.md#/functions/CompareAnswer/verify/2/row/2) |
| `true` | `Rejected` | `AnswerCheck.NoReason` | ["when the rule rejects", row 3](Trulic.HostTesting.CheckPolicy.md#/functions/CompareAnswer/verify/2/row/3) |
| `true` | `Named` | `AnswerCheck.CompareName` | ["when the rule rejects", row 4](Trulic.HostTesting.CheckPolicy.md#/functions/CompareAnswer/verify/2/row/4) |
| `true` | `Detailed` | `AnswerCheck.CompareDetails` | ["when the rule rejects", row 5](Trulic.HostTesting.CheckPolicy.md#/functions/CompareAnswer/verify/2/row/5) |

**Verified behaviors:**

- **when the rule accepts** _[verified]_ — listed examples checked
  - <a id="/functions/CompareAnswer/verify/1/row/1"></a>`(false, AnswerKind.NotExposed)` == AnswerCheck.Ignore _[verified]_ — returned a value
  - <a id="/functions/CompareAnswer/verify/1/row/2"></a>`(false, AnswerKind.Accepted)` == AnswerCheck.Agree _[verified]_ — returned a value
  - <a id="/functions/CompareAnswer/verify/1/row/3"></a>`(false, AnswerKind.Rejected)` == AnswerCheck.UnexpectedRejection _[verified]_ — returned a value
  - <a id="/functions/CompareAnswer/verify/1/row/4"></a>`(false, AnswerKind.Named)` == AnswerCheck.UnexpectedRejection _[verified]_ — returned a value
  - <a id="/functions/CompareAnswer/verify/1/row/5"></a>`(false, AnswerKind.Detailed)` == AnswerCheck.UnexpectedRejection _[verified]_ — returned a value
- **when the rule rejects** _[verified]_ — listed examples checked
  - <a id="/functions/CompareAnswer/verify/2/row/1"></a>`(true, AnswerKind.NotExposed)` == AnswerCheck.Ignore _[verified]_ — returned a value
  - <a id="/functions/CompareAnswer/verify/2/row/2"></a>`(true, AnswerKind.Accepted)` == AnswerCheck.UnexpectedAcceptance _[verified]_ — returned a value
  - <a id="/functions/CompareAnswer/verify/2/row/3"></a>`(true, AnswerKind.Rejected)` == AnswerCheck.NoReason _[verified]_ — returned a value
  - <a id="/functions/CompareAnswer/verify/2/row/4"></a>`(true, AnswerKind.Named)` == AnswerCheck.CompareName _[verified]_ — returned a value
  - <a id="/functions/CompareAnswer/verify/2/row/5"></a>`(true, AnswerKind.Detailed)` == AnswerCheck.CompareDetails _[verified]_ — returned a value

**Evidence:** 7 outcomes · 7 by rows · CC 7

**Mutation:** 8 changes · 8 caught by examples

- `(_, NotExposed); (false, _) -> (false, _); (_, NotExposed)` (occurrence 1) caught by `Trulic.HostTesting.CheckPolicy.CompareAnswer` ["when the rule accepts", row 1](Trulic.HostTesting.CheckPolicy.md#/functions/CompareAnswer/verify/1/row/1)
- `AnswerCheck.Ignore -> AnswerCheck.Agree` (occurrence 1) caught by `Trulic.HostTesting.CheckPolicy.CompareAnswer` ["when the rule accepts", row 1](Trulic.HostTesting.CheckPolicy.md#/functions/CompareAnswer/verify/1/row/1), `Trulic.HostTesting.CheckPolicy.CompareAnswer` ["when the rule rejects", row 1](Trulic.HostTesting.CheckPolicy.md#/functions/CompareAnswer/verify/2/row/1)
- `AnswerCheck.Agree -> AnswerCheck.UnexpectedAcceptance` (occurrence 1) caught by `Trulic.HostTesting.CheckPolicy.CompareAnswer` ["when the rule accepts", row 2](Trulic.HostTesting.CheckPolicy.md#/functions/CompareAnswer/verify/1/row/2)
- `AnswerCheck.UnexpectedRejection -> AnswerCheck.NoReason` (occurrence 1) caught by `Trulic.HostTesting.CheckPolicy.CompareAnswer` ["when the rule accepts", row 3](Trulic.HostTesting.CheckPolicy.md#/functions/CompareAnswer/verify/1/row/3), `Trulic.HostTesting.CheckPolicy.CompareAnswer` ["when the rule accepts", row 4](Trulic.HostTesting.CheckPolicy.md#/functions/CompareAnswer/verify/1/row/4), `Trulic.HostTesting.CheckPolicy.CompareAnswer` ["when the rule accepts", row 5](Trulic.HostTesting.CheckPolicy.md#/functions/CompareAnswer/verify/1/row/5)
- `AnswerCheck.UnexpectedAcceptance -> AnswerCheck.UnexpectedRejection` (occurrence 1) caught by `Trulic.HostTesting.CheckPolicy.CompareAnswer` ["when the rule rejects", row 2](Trulic.HostTesting.CheckPolicy.md#/functions/CompareAnswer/verify/2/row/2)
- `AnswerCheck.NoReason -> AnswerCheck.CompareName` (occurrence 1) caught by `Trulic.HostTesting.CheckPolicy.CompareAnswer` ["when the rule rejects", row 3](Trulic.HostTesting.CheckPolicy.md#/functions/CompareAnswer/verify/2/row/3)
- `AnswerCheck.CompareName -> AnswerCheck.CompareDetails` (occurrence 1) caught by `Trulic.HostTesting.CheckPolicy.CompareAnswer` ["when the rule rejects", row 4](Trulic.HostTesting.CheckPolicy.md#/functions/CompareAnswer/verify/2/row/4)
- `AnswerCheck.CompareDetails -> AnswerCheck.Ignore` (occurrence 1) caught by `Trulic.HostTesting.CheckPolicy.CompareAnswer` ["when the rule rejects", row 5](Trulic.HostTesting.CheckPolicy.md#/functions/CompareAnswer/verify/2/row/5)

<a id="/declarations/function/436f6d706172654576656e7473"></a>

### `private pure CompareEvents`(ruleHasNext: `Boolean`, hostHasNext: `Boolean`, sameCase: `Boolean`): [EventCheck](Trulic.HostTesting.CheckPolicy.md#/declarations/enum/4576656e74436865636b)

Compare the first events after the common prefix.

**Rule:** decision table

| `ruleHasNext` | `hostHasNext` | `sameCase` | result | shown by |
|---|---|---|---|---|
| `false` | `false` | `_` | `EventCheck.Agree` | ["a missing, extra or different event changes the sequence", row 1](Trulic.HostTesting.CheckPolicy.md#/functions/CompareEvents/verify/1/row/1) |
| `true` | `true` | `true` | `EventCheck.Payload` | ["a missing, extra or different event changes the sequence", row 5](Trulic.HostTesting.CheckPolicy.md#/functions/CompareEvents/verify/1/row/5) |
| `_` | `_` | `_` | `EventCheck.Sequence` | ["a missing, extra or different event changes the sequence", row 2](Trulic.HostTesting.CheckPolicy.md#/functions/CompareEvents/verify/1/row/2), ["a missing, extra or different event changes the sequence", row 3](Trulic.HostTesting.CheckPolicy.md#/functions/CompareEvents/verify/1/row/3), ["a missing, extra or different event changes the sequence", row 4](Trulic.HostTesting.CheckPolicy.md#/functions/CompareEvents/verify/1/row/4) |

**Verified behaviors:**

- **a missing, extra or different event changes the sequence** _[verified]_ — listed examples checked
  - <a id="/functions/CompareEvents/verify/1/row/1"></a>`(ruleHasNext: false, hostHasNext: false, sameCase: false)` == EventCheck.Agree _[verified]_ — returned a value
  - <a id="/functions/CompareEvents/verify/1/row/2"></a>`(ruleHasNext: true, hostHasNext: false, sameCase: false)` == EventCheck.Sequence _[verified]_ — returned a value
  - <a id="/functions/CompareEvents/verify/1/row/3"></a>`(ruleHasNext: false, hostHasNext: true, sameCase: false)` == EventCheck.Sequence _[verified]_ — returned a value
  - <a id="/functions/CompareEvents/verify/1/row/4"></a>`(ruleHasNext: true, hostHasNext: true, sameCase: false)` == EventCheck.Sequence _[verified]_ — returned a value
  - <a id="/functions/CompareEvents/verify/1/row/5"></a>`(ruleHasNext: true, hostHasNext: true, sameCase: true)` == EventCheck.Payload _[verified]_ — returned a value

**Evidence:** 3 outcomes · 3 by rows · CC 3

**Mutation:** 5 changes · 4 caught by examples · 1 proved equivalent

- `(hostHasNext: Boolean, sameCase: Boolean) -> (sameCase: Boolean, hostHasNext: Boolean)` (occurrence 1) caught by `Trulic.HostTesting.CheckPolicy.CompareEvents` ["a missing, extra or different event changes the sequence", row 3](Trulic.HostTesting.CheckPolicy.md#/functions/CompareEvents/verify/1/row/3)
- `EventCheck.Agree -> EventCheck.Payload` (occurrence 1) caught by `Trulic.HostTesting.CheckPolicy.CompareEvents` ["a missing, extra or different event changes the sequence", row 1](Trulic.HostTesting.CheckPolicy.md#/functions/CompareEvents/verify/1/row/1)
- `EventCheck.Payload -> EventCheck.Sequence` (occurrence 1) caught by `Trulic.HostTesting.CheckPolicy.CompareEvents` ["a missing, extra or different event changes the sequence", row 5](Trulic.HostTesting.CheckPolicy.md#/functions/CompareEvents/verify/1/row/5)
- `EventCheck.Sequence -> EventCheck.Agree` (occurrence 1) caught by `Trulic.HostTesting.CheckPolicy.CompareEvents` ["a missing, extra or different event changes the sequence", row 2](Trulic.HostTesting.CheckPolicy.md#/functions/CompareEvents/verify/1/row/2), `Trulic.HostTesting.CheckPolicy.CompareEvents` ["a missing, extra or different event changes the sequence", row 3](Trulic.HostTesting.CheckPolicy.md#/functions/CompareEvents/verify/1/row/3), `Trulic.HostTesting.CheckPolicy.CompareEvents` ["a missing, extra or different event changes the sequence", row 4](Trulic.HostTesting.CheckPolicy.md#/functions/CompareEvents/verify/1/row/4)

<a id="/declarations/function/48656164696e67"></a>

### `private pure Heading`(result: [Outcome](Trulic.HostTesting.CheckPolicy.md#/declarations/enum/4f7574636f6d65)): `String`

**Rule:** cases of `result`

| case | result | shown by |
|---|---|---|
| `Agrees` | `"AGREES"` | ["case headings", row 1](Trulic.HostTesting.CheckPolicy.md#/functions/Heading/verify/1/row/1) |
| `Differs` | `"DIFFERS"` | ["case headings", row 2](Trulic.HostTesting.CheckPolicy.md#/functions/Heading/verify/1/row/2) |
| `NoVerdict` | `"NO VERDICT"` | ["case headings", row 3](Trulic.HostTesting.CheckPolicy.md#/functions/Heading/verify/1/row/3) |
| `NotRun` | `"NOT RUN"` | ["case headings", row 4](Trulic.HostTesting.CheckPolicy.md#/functions/Heading/verify/1/row/4) |

**Verified behaviors:**

- **case headings** _[verified]_ — listed examples checked
  - <a id="/functions/Heading/verify/1/row/1"></a>`Outcome.Agrees` == "AGREES" _[verified]_ — returned `"AGREES"`
  - <a id="/functions/Heading/verify/1/row/2"></a>`Outcome.Differs` == "DIFFERS" _[verified]_ — returned `"DIFFERS"`
  - <a id="/functions/Heading/verify/1/row/3"></a>`Outcome.NoVerdict` == "NO VERDICT" _[verified]_ — returned `"NO VERDICT"`
  - <a id="/functions/Heading/verify/1/row/4"></a>`Outcome.NotRun` == "NOT RUN" _[verified]_ — returned `"NOT RUN"`

**Evidence:** 4 outcomes · 4 by rows · CC 4

**Mutation:** No changes tested

<a id="/declarations/function/53756d6d617279"></a>

### `private pure Summary`(result: [Outcome](Trulic.HostTesting.CheckPolicy.md#/declarations/enum/4f7574636f6d65), count: `Integer`): `String`

**Rule:** cases of `result`

| case | result | shown by |
|---|---|---|
| `Agrees` | `count == 1 ? "1 case agrees" : count.Text + " cases agree"` | ["case counts", row 1](Trulic.HostTesting.CheckPolicy.md#/functions/Summary/verify/1/row/1), ["case counts", row 2](Trulic.HostTesting.CheckPolicy.md#/functions/Summary/verify/1/row/2) |
| `Differs` | `count == 1 ? "1 case differs" : count.Text + " cases differ"` | ["case counts", row 3](Trulic.HostTesting.CheckPolicy.md#/functions/Summary/verify/1/row/3), ["case counts", row 4](Trulic.HostTesting.CheckPolicy.md#/functions/Summary/verify/1/row/4) |
| `NoVerdict` | `count.Text + " without a verdict"` | ["case counts", row 5](Trulic.HostTesting.CheckPolicy.md#/functions/Summary/verify/1/row/5) |
| `NotRun` | `count.Text + " not run"` | ["case counts", row 6](Trulic.HostTesting.CheckPolicy.md#/functions/Summary/verify/1/row/6) |

**Verified behaviors:**

- **case counts** _[verified]_ — listed examples checked
  - <a id="/functions/Summary/verify/1/row/1"></a>`(Outcome.Agrees, 1)` == "1 case agrees" _[verified]_ — returned a value
  - <a id="/functions/Summary/verify/1/row/2"></a>`(Outcome.Agrees, 2)` == "2 cases agree" _[verified]_ — returned a value
  - <a id="/functions/Summary/verify/1/row/3"></a>`(Outcome.Differs, 1)` == "1 case differs" _[verified]_ — returned a value
  - <a id="/functions/Summary/verify/1/row/4"></a>`(Outcome.Differs, 2)` == "2 cases differ" _[verified]_ — returned a value
  - <a id="/functions/Summary/verify/1/row/5"></a>`(Outcome.NoVerdict, 1)` == "1 without a verdict" _[verified]_ — returned a value
  - <a id="/functions/Summary/verify/1/row/6"></a>`(Outcome.NotRun, 2)` == "2 not run" _[verified]_ — returned a value

**Evidence:** 8 outcomes · 8 by rows · CC 6

**Mutation:** 2 changes · 2 caught by examples

- `== -> !=` (occurrence 1) caught by `Trulic.HostTesting.CheckPolicy.Summary` ["case counts", row 1](Trulic.HostTesting.CheckPolicy.md#/functions/Summary/verify/1/row/1), `Trulic.HostTesting.CheckPolicy.Summary` ["case counts", row 2](Trulic.HostTesting.CheckPolicy.md#/functions/Summary/verify/1/row/2)
- `== -> !=` (occurrence 2) caught by `Trulic.HostTesting.CheckPolicy.Summary` ["case counts", row 3](Trulic.HostTesting.CheckPolicy.md#/functions/Summary/verify/1/row/3), `Trulic.HostTesting.CheckPolicy.Summary` ["case counts", row 4](Trulic.HostTesting.CheckPolicy.md#/functions/Summary/verify/1/row/4)

<a id="/declarations/function/4578706f737572654f66"></a>

### `private pure ExposureOf`(compared: `Integer`, seen: `Integer`): [Scope](Trulic.HostTesting.CheckPolicy.md#/declarations/enum/53636f7065)

**Rule:** conditional

| when | result | shown by |
|---|---|---|
| compared is equal to 0 (`compared == 0`) | `Scope.Hidden` | ["count only observations that expose this part", row 1](Trulic.HostTesting.CheckPolicy.md#/functions/ExposureOf/verify/1/row/1) |
| compared is different from 0 | `compared == seen ? Scope.Full : Scope.Partial` | ["count only observations that expose this part", row 2](Trulic.HostTesting.CheckPolicy.md#/functions/ExposureOf/verify/1/row/2), ["count only observations that expose this part", row 3](Trulic.HostTesting.CheckPolicy.md#/functions/ExposureOf/verify/1/row/3) |

**Verified behaviors:**

- **count only observations that expose this part** _[verified]_ — listed examples checked
  - <a id="/functions/ExposureOf/verify/1/row/1"></a>`(compared: 0, seen: 1)` == Scope.Hidden _[verified]_ — returned a value
  - <a id="/functions/ExposureOf/verify/1/row/2"></a>`(compared: 1, seen: 2)` == Scope.Partial _[verified]_ — returned a value
  - <a id="/functions/ExposureOf/verify/1/row/3"></a>`(compared: 2, seen: 2)` == Scope.Full _[verified]_ — returned a value

**Evidence:** 4 outcomes · 4 by rows · CC 3

**Mutation:** 7 changes · 7 caught by examples

- `(compared: Integer, seen: Integer) -> (seen: Integer, compared: Integer)` (occurrence 1) caught by `Trulic.HostTesting.CheckPolicy.ExposureOf` ["count only observations that expose this part", row 1](Trulic.HostTesting.CheckPolicy.md#/functions/ExposureOf/verify/1/row/1)
- `if (compared == 0) { … } -> (removed)` (occurrence 1) caught by `Trulic.HostTesting.CheckPolicy.ExposureOf` ["count only observations that expose this part", row 1](Trulic.HostTesting.CheckPolicy.md#/functions/ExposureOf/verify/1/row/1)
- `== -> !=` (occurrence 1) caught by `Trulic.HostTesting.CheckPolicy.ExposureOf` ["count only observations that expose this part", row 1](Trulic.HostTesting.CheckPolicy.md#/functions/ExposureOf/verify/1/row/1), `Trulic.HostTesting.CheckPolicy.ExposureOf` ["count only observations that expose this part", row 2](Trulic.HostTesting.CheckPolicy.md#/functions/ExposureOf/verify/1/row/2), `Trulic.HostTesting.CheckPolicy.ExposureOf` ["count only observations that expose this part", row 3](Trulic.HostTesting.CheckPolicy.md#/functions/ExposureOf/verify/1/row/3)
- `Scope.Hidden -> Scope.Partial` (occurrence 1) caught by `Trulic.HostTesting.CheckPolicy.ExposureOf` ["count only observations that expose this part", row 1](Trulic.HostTesting.CheckPolicy.md#/functions/ExposureOf/verify/1/row/1)
- `== -> !=` (occurrence 2) caught by `Trulic.HostTesting.CheckPolicy.ExposureOf` ["count only observations that expose this part", row 2](Trulic.HostTesting.CheckPolicy.md#/functions/ExposureOf/verify/1/row/2), `Trulic.HostTesting.CheckPolicy.ExposureOf` ["count only observations that expose this part", row 3](Trulic.HostTesting.CheckPolicy.md#/functions/ExposureOf/verify/1/row/3)
- `Scope.Full -> Scope.Hidden` (occurrence 1) caught by `Trulic.HostTesting.CheckPolicy.ExposureOf` ["count only observations that expose this part", row 3](Trulic.HostTesting.CheckPolicy.md#/functions/ExposureOf/verify/1/row/3)
- `Scope.Partial -> Scope.Full` (occurrence 1) caught by `Trulic.HostTesting.CheckPolicy.ExposureOf` ["count only observations that expose this part", row 2](Trulic.HostTesting.CheckPolicy.md#/functions/ExposureOf/verify/1/row/2)

## Verification work

- `Trulic.HostTesting.CheckPolicy.Summary` arguments · routine check · reached the input budget. Distinct inputs 475 of 475, checked 475, excluded 0, lost 0. Evaluator calls 475. Evaluator only. Sources Example 6, Boundary 12, Draw 475. Independent draws 47. Generator 5, seed 42.
- `Trulic.HostTesting.CheckPolicy.ExposureOf` arguments · routine check · reached the input budget. Distinct inputs 475 of 475, checked 475, excluded 0, lost 0. Evaluator calls 475. Evaluator only. Sources Example 3, Boundary 13, Draw 466. Independent draws 47. Generator 5, seed 42.
- `Trulic.HostTesting.CheckPolicy.Step` arguments · routine check · checked the full admitted domain. Population 4 before admission. Distinct inputs 4 of 4, checked 4, excluded 0, lost 0. Evaluator calls 4. Evaluator only. Sources Example 4, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.HostTesting.CheckPolicy.AfterCase` arguments · routine check · checked the full admitted domain. Population 24 before admission. Distinct inputs 24 of 24, checked 24, excluded 0, lost 0. Evaluator calls 24. Evaluator only. Sources Example 7, Enumeration 23, Draw 2. Independent draws 2. Generator 5, seed 42.
- `Trulic.HostTesting.CheckPolicy.CompareAnswer` arguments · routine check · checked the full admitted domain. Population 10 before admission. Distinct inputs 10 of 10, checked 10, excluded 0, lost 0. Evaluator calls 10. Evaluator only. Sources Example 10, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.HostTesting.CheckPolicy.CompareEvents` arguments · routine check · checked the full admitted domain. Population 8 before admission. Distinct inputs 8 of 8, checked 8, excluded 0, lost 0. Evaluator calls 8. Evaluator only. Sources Example 5, Enumeration 6, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.HostTesting.CheckPolicy.Heading` arguments · routine check · checked the full admitted domain. Population 4 before admission. Distinct inputs 4 of 4, checked 4, excluded 0, lost 0. Evaluator calls 4. Evaluator only. Sources Example 4, Draw 1. Independent draws 1. Generator 5, seed 42.
- Exploration · questions 7, failures 0, unresolved 2.
- Inputs from the budget 1000. Evaluator calls 1000, emitted calls 0, reused observations 0.
- Engine agreements 0, shared defects 0, disagreements 0. Lost inputs 0.

Exploration does not prove a claim. Counts exclude fresh confirmation, reduction and draft comparisons. One input can have several sources.

<a id="/evidence"></a>

## Module evidence

**Evidence:** 33 outcomes · 33 by rows · CC 30

**Mutation:** 30 changes · 29 caught by examples · 1 proved equivalent

## Trust

No trust entries.

