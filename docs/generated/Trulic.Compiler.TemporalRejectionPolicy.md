# Module: Trulic.Compiler.TemporalRejectionPolicy

[Source file](../../src/Trulic.Compiler/TemporalRejectionPolicy.trulic)

_Project: `src/Trulic.Compiler`_

## Scenarios

- Constructors that rule out rejection · `RulesOutRejection` · verified
- Arguments that keep the declared channel · `RulesOutRejection` · verified

**Evidence in this build** · source `9d0c53cd7780`

- **Build:** passed
- **Examples:** 10 passed ([RulesOutRejection](Trulic.Compiler.TemporalRejectionPolicy.md#/declarations/function/52756c65734f757452656a656374696f6e) 10)
- **Claims about all inputs:** none
- **Outcomes:** 5 of 5 with passing evidence (5 by examples: [RulesOutRejection](Trulic.Compiler.TemporalRejectionPolicy.md#/declarations/function/52756c65734f757452656a656374696f6e) 5)
- **Would we notice a change?** [6 changes](Trulic.Compiler.TemporalRejectionPolicy.md#/evidence) · 6 detected
- **Assumptions and limits:** none listed in the trust report

## Private

Only this module uses these declarations: another module cannot import them, and the host cannot call or name them.

<a id="/declarations/function/52756c65734f757452656a656374696f6e"></a>

### `private pure RulesOutRejection`(channel: `String`, constructor: `String`, zeroMonthCounts: `Boolean`): `Boolean`

Whether a built-in constructor rules out all kinds of a temporal rejection.

**Rule:** decision table

| `channel` | `constructor` | `zeroMonthCounts` | result | shown by |
|---|---|---|---|---|
| `"CalendarShiftFault"` | `"CalendarDuration.Days"` | `_` | `true` | ["Constructors that rule out rejection", row 1](Trulic.Compiler.TemporalRejectionPolicy.md#/functions/RulesOutRejection/verify/1/row/1) |
| `"CalendarShiftFault"` | `"CalendarDuration.Of"` | `true` | `true` | ["Constructors that rule out rejection", row 2](Trulic.Compiler.TemporalRejectionPolicy.md#/functions/RulesOutRejection/verify/1/row/2) |
| `"DaylightSavingFault"` | `"Zone.Utc"` | `_` | `true` | ["Constructors that rule out rejection", row 3](Trulic.Compiler.TemporalRejectionPolicy.md#/functions/RulesOutRejection/verify/1/row/3) |
| `"DaylightSavingFault"` | `"Zone.FixedOffset"` | `_` | `true` | ["Constructors that rule out rejection", row 4](Trulic.Compiler.TemporalRejectionPolicy.md#/functions/RulesOutRejection/verify/1/row/4) |
| `_` | `_` | `_` | `false` | ["Arguments that keep the declared channel", row 1](Trulic.Compiler.TemporalRejectionPolicy.md#/functions/RulesOutRejection/verify/2/row/1), ["Arguments that keep the declared channel", row 2](Trulic.Compiler.TemporalRejectionPolicy.md#/functions/RulesOutRejection/verify/2/row/2), ["Arguments that keep the declared channel", row 3](Trulic.Compiler.TemporalRejectionPolicy.md#/functions/RulesOutRejection/verify/2/row/3), ["Arguments that keep the declared channel", row 4](Trulic.Compiler.TemporalRejectionPolicy.md#/functions/RulesOutRejection/verify/2/row/4), ["Arguments that keep the declared channel", row 5](Trulic.Compiler.TemporalRejectionPolicy.md#/functions/RulesOutRejection/verify/2/row/5), ["Arguments that keep the declared channel", row 6](Trulic.Compiler.TemporalRejectionPolicy.md#/functions/RulesOutRejection/verify/2/row/6) |

**Verified behaviors:**

- **Constructors that rule out rejection** _[verified]_ — listed examples checked
  - <a id="/functions/RulesOutRejection/verify/1/row/1"></a>`(channel: "CalendarShiftFault", constructor: "CalendarDuration.Days", zeroMonthCounts: false)` == true _[verified]_ — returned `true`
  - <a id="/functions/RulesOutRejection/verify/1/row/2"></a>`(channel: "CalendarShiftFault", constructor: "CalendarDuration.Of", zeroMonthCounts: true)` == true _[verified]_ — returned `true`
  - <a id="/functions/RulesOutRejection/verify/1/row/3"></a>`(channel: "DaylightSavingFault", constructor: "Zone.Utc", zeroMonthCounts: false)` == true _[verified]_ — returned `true`
  - <a id="/functions/RulesOutRejection/verify/1/row/4"></a>`(channel: "DaylightSavingFault", constructor: "Zone.FixedOffset", zeroMonthCounts: false)` == true _[verified]_ — returned `true`
- **Arguments that keep the declared channel** _[verified]_ — listed examples checked
  - <a id="/functions/RulesOutRejection/verify/2/row/1"></a>`(channel: "CalendarShiftFault", constructor: "CalendarDuration.Of", zeroMonthCounts: false)` == false _[verified]_ — returned `false`
  - <a id="/functions/RulesOutRejection/verify/2/row/2"></a>`(channel: "CalendarShiftFault", constructor: "CalendarDuration.Months", zeroMonthCounts: true)` == false _[verified]_ — returned `false`
  - <a id="/functions/RulesOutRejection/verify/2/row/3"></a>`(channel: "CalendarShiftFault", constructor: "CalendarDuration.Years", zeroMonthCounts: true)` == false _[verified]_ — returned `false`
  - <a id="/functions/RulesOutRejection/verify/2/row/4"></a>`(channel: "DaylightSavingFault", constructor: "Zone.Of", zeroMonthCounts: false)` == false _[verified]_ — returned `false`
  - <a id="/functions/RulesOutRejection/verify/2/row/5"></a>`(channel: "CalendarShiftFault", constructor: "Zone.Utc", zeroMonthCounts: false)` == false _[verified]_ — returned `false`
  - <a id="/functions/RulesOutRejection/verify/2/row/6"></a>`(channel: "DaylightSavingFault", constructor: "CalendarDuration.Days", zeroMonthCounts: false)` == false _[verified]_ — returned `false`

**Evidence:** 5 outcomes · 5 by rows · CC 5

**Mutation:** 6 changes · 6 caught by examples

- `(channel: String, constructor: String) -> (constructor: String, channel: String)` (occurrence 1) caught by `Trulic.Compiler.TemporalRejectionPolicy.RulesOutRejection` ["Constructors that rule out rejection", row 1](Trulic.Compiler.TemporalRejectionPolicy.md#/functions/RulesOutRejection/verify/1/row/1), `Trulic.Compiler.TemporalRejectionPolicy.RulesOutRejection` ["Constructors that rule out rejection", row 2](Trulic.Compiler.TemporalRejectionPolicy.md#/functions/RulesOutRejection/verify/1/row/2), `Trulic.Compiler.TemporalRejectionPolicy.RulesOutRejection` ["Constructors that rule out rejection", row 3](Trulic.Compiler.TemporalRejectionPolicy.md#/functions/RulesOutRejection/verify/1/row/3), `Trulic.Compiler.TemporalRejectionPolicy.RulesOutRejection` ["Constructors that rule out rejection", row 4](Trulic.Compiler.TemporalRejectionPolicy.md#/functions/RulesOutRejection/verify/1/row/4)
- `true -> false` (occurrence 1) caught by `Trulic.Compiler.TemporalRejectionPolicy.RulesOutRejection` ["Constructors that rule out rejection", row 1](Trulic.Compiler.TemporalRejectionPolicy.md#/functions/RulesOutRejection/verify/1/row/1)
- `true -> false` (occurrence 2) caught by `Trulic.Compiler.TemporalRejectionPolicy.RulesOutRejection` ["Constructors that rule out rejection", row 2](Trulic.Compiler.TemporalRejectionPolicy.md#/functions/RulesOutRejection/verify/1/row/2)
- `true -> false` (occurrence 3) caught by `Trulic.Compiler.TemporalRejectionPolicy.RulesOutRejection` ["Constructors that rule out rejection", row 3](Trulic.Compiler.TemporalRejectionPolicy.md#/functions/RulesOutRejection/verify/1/row/3)
- `true -> false` (occurrence 4) caught by `Trulic.Compiler.TemporalRejectionPolicy.RulesOutRejection` ["Constructors that rule out rejection", row 4](Trulic.Compiler.TemporalRejectionPolicy.md#/functions/RulesOutRejection/verify/1/row/4)
- `false -> true` (occurrence 1) caught by `Trulic.Compiler.TemporalRejectionPolicy.RulesOutRejection` ["Arguments that keep the declared channel", row 1](Trulic.Compiler.TemporalRejectionPolicy.md#/functions/RulesOutRejection/verify/2/row/1), `Trulic.Compiler.TemporalRejectionPolicy.RulesOutRejection` ["Arguments that keep the declared channel", row 2](Trulic.Compiler.TemporalRejectionPolicy.md#/functions/RulesOutRejection/verify/2/row/2), `Trulic.Compiler.TemporalRejectionPolicy.RulesOutRejection` ["Arguments that keep the declared channel", row 3](Trulic.Compiler.TemporalRejectionPolicy.md#/functions/RulesOutRejection/verify/2/row/3), `Trulic.Compiler.TemporalRejectionPolicy.RulesOutRejection` ["Arguments that keep the declared channel", row 4](Trulic.Compiler.TemporalRejectionPolicy.md#/functions/RulesOutRejection/verify/2/row/4), `Trulic.Compiler.TemporalRejectionPolicy.RulesOutRejection` ["Arguments that keep the declared channel", row 5](Trulic.Compiler.TemporalRejectionPolicy.md#/functions/RulesOutRejection/verify/2/row/5), `Trulic.Compiler.TemporalRejectionPolicy.RulesOutRejection` ["Arguments that keep the declared channel", row 6](Trulic.Compiler.TemporalRejectionPolicy.md#/functions/RulesOutRejection/verify/2/row/6)

## Verification work

- `Trulic.Compiler.TemporalRejectionPolicy.RulesOutRejection` arguments · routine check · reached the input budget. Distinct inputs 15 of 15, checked 15, excluded 0, lost 0. Evaluator calls 15. Evaluator only. Sources Example 10, Boundary 4, Draw 1. Independent draws 1. Generator 5, seed 42.
- Exploration · questions 1, failures 0, unresolved 1.
- Inputs from the budget 15. Evaluator calls 15, emitted calls 0, reused observations 0.
- Engine agreements 0, shared defects 0, disagreements 0. Lost inputs 0.

Exploration does not prove a claim. Counts exclude fresh confirmation, reduction and draft comparisons. One input can have several sources.

<a id="/evidence"></a>

## Module evidence

**Evidence:** 5 outcomes · 5 by rows · CC 5

**Mutation:** 6 changes · 6 caught by examples

## Trust

No trust entries.

